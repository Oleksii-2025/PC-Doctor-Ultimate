using System.Text.Json;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Security;
using PcDoctor.Core.Startup;

namespace PcDoctor.Application.Startup;

public interface IStartupService
{
    /// <summary>Чтение всех поддерживаемых источников автозагрузки. Ничего не изменяет.</summary>
    Task<StartupScanResult> ScanAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Включает или отключает запись, которую пользователь видел и подтвердил.
    /// Сама запись автозагрузки не изменяется и не удаляется — меняется только отметка StartupApproved.
    /// </summary>
    Task<StartupChangeResult> SetEnabledAsync(StartupEntry confirmedEntry, bool enable, CancellationToken cancellationToken = default);
}

/// <summary>
/// Автозагрузка: сканирование (HKCU/HKLM Run, RunOnce — только просмотр, папки «Автозагрузка»)
/// и обратимое включение/отключение тем же механизмом, что использует Диспетчер задач Windows.
/// </summary>
public sealed partial class StartupService(
    IStartupRegistry registry,
    IStartupFolderReader folders,
    IExecutableInspector inspector,
    IStartupChangeLog changeLog,
    IAuditLog auditLog,
    StartupFolders startupFolders,
    TimeProvider timeProvider,
    ILogger<StartupService> logger) : IStartupService, IDisposable
{
    /// <summary>Изменения выполняются строго по одному.</summary>
    private readonly SemaphoreSlim _changeGate = new(1, 1);

    public void Dispose() => _changeGate.Dispose();

    public Task<StartupScanResult> ScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(cancellationToken), cancellationToken);

    public async Task<StartupChangeResult> SetEnabledAsync(StartupEntry confirmedEntry, bool enable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmedEntry);
        await _changeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ChangeAsync(confirmedEntry, enable, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _changeGate.Release();
        }
    }

    private StartupScanResult Scan(CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        var unavailable = new List<StartupSource>();

        foreach (var source in Enum.GetValues<StartupSource>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                entries.AddRange(ReadSource(source));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                LogSourceUnavailable(logger, source, ex.Message);
                unavailable.Add(source);
            }
        }

        return new StartupScanResult(entries, unavailable, timeProvider.GetUtcNow());
    }

    /// <summary>Записи одного источника.</summary>
    private IEnumerable<StartupEntry> ReadSource(StartupSource source)
    {
        var approvals = ReadApprovals(source);

        if (StartupSources.IsFolder(source))
        {
            foreach (var item in folders.ReadItems(StartupSources.FolderKind(source)))
            {
                yield return CreateFolderEntry(source, item, approvals);
            }

            yield break;
        }

        foreach (var value in registry.ReadValues(StartupSources.EntriesLocation(source)) ?? [])
        {
            if (string.IsNullOrEmpty(value.Name))
            {
                continue; // Значение «(По умолчанию)» не является записью автозагрузки.
            }

            yield return CreateRegistryEntry(source, value, approvals);
        }
    }

    /// <summary>Отметки StartupApproved: имя → значение. <c>null</c> — раздел недоступен (состояние неизвестно).</summary>
    private Dictionary<string, RegistryValue>? ReadApprovals(StartupSource source)
    {
        if (StartupSources.ApprovalLocation(source) is not { } location)
        {
            return [];
        }

        try
        {
            return (registry.ReadValues(location) ?? []).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private StartupEntry CreateRegistryEntry(StartupSource source, RegistryValue value, Dictionary<string, RegistryValue>? approvals)
    {
        if (value.Text is not { } command)
        {
            // Неверный тип значения: Windows такую запись не выполнит — показываем как повреждённую.
            return Corrupted(source, value.Name, value.Data?.ToString() ?? string.Empty, approvals);
        }

        return Classify(source, value.Name, command, null, approvals);
    }

    private StartupEntry CreateFolderEntry(StartupSource source, StartupFolderItem item, Dictionary<string, RegistryValue>? approvals)
    {
        if (item.IsUnreadable || item.TargetPath is null)
        {
            return Corrupted(source, item.FileName, item.FullPath, approvals);
        }

        var command = item.Arguments.Length > 0 ? $"\"{item.TargetPath}\" {item.Arguments}" : $"\"{item.TargetPath}\"";
        return Classify(source, item.FileName, command, item.TargetPath, approvals);
    }

    private StartupEntry Classify(StartupSource source, string name, string command, string? knownExecutable, Dictionary<string, RegistryValue>? approvals)
    {
        var (parsedExecutable, arguments) = StartupCommandLine.Split(command, inspector.Exists, startupFolders.SystemDirectory);
        var executablePath = knownExecutable is not null ? Environment.ExpandEnvironmentVariables(knownExecutable) : parsedExecutable;

        var executable = executablePath is null ? ExecutableInfo.Missing : inspector.Inspect(executablePath);
        var protection = StartupRules.Protection(executablePath, arguments, executable, startupFolders);
        var warnings = StartupRules.Warnings(executablePath, arguments, executable, protection, startupFolders).ToList();

        var (state, disabledAt, approvalData) = ApprovalState(name, approvals);
        if (state == StartupState.Unknown)
        {
            warnings.Add(StartupWarning.UnknownState);
        }

        return new StartupEntry(source, name, command, executablePath, executable, state, disabledAt, approvalData, protection, warnings);
    }

    private static StartupEntry Corrupted(StartupSource source, string name, string command, Dictionary<string, RegistryValue>? approvals)
    {
        var (state, disabledAt, approvalData) = ApprovalState(name, approvals);
        return new StartupEntry(source, name, command, null, ExecutableInfo.Missing, state, disabledAt, approvalData,
            StartupProtection.None, [StartupWarning.CorruptedEntry]);
    }

    private static (StartupState State, DateTimeOffset? DisabledAt, byte[]? Data) ApprovalState(string name, Dictionary<string, RegistryValue>? approvals)
    {
        if (approvals is null)
        {
            return (StartupState.Unknown, null, null);
        }

        if (!approvals.TryGetValue(name, out var value))
        {
            return (StartupState.Enabled, null, null);
        }

        var data = value.Bytes;
        var (state, disabledAt) = StartupApproval.Parse(present: true, data);
        return (state, disabledAt, data ?? []);
    }

    private async Task<StartupChangeResult> ChangeAsync(StartupEntry confirmed, bool enable, CancellationToken cancellationToken)
    {
        // 1. Перечитываем запись: изменять можно только то, что пользователь видел и подтвердил.
        StartupEntry? current;
        try
        {
            current = ReadSource(confirmed.Source).FirstOrDefault(e => string.Equals(e.Name, confirmed.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new StartupChangeResult(StartupChangeStatus.AccessDenied);
        }

        if (current is null)
        {
            return new StartupChangeResult(StartupChangeStatus.EntryMissing);
        }

        if (!string.Equals(current.Command, confirmed.Command, StringComparison.Ordinal)
            || !SameBytes(current.ApprovalData, confirmed.ApprovalData))
        {
            return new StartupChangeResult(StartupChangeStatus.EntryChanged, current);
        }

        // 2. Проверки безопасности.
        if (current.IsReadOnly || current.IsCorrupted || StartupSources.ApprovalLocation(current.Source) is not { } location)
        {
            return new StartupChangeResult(StartupChangeStatus.NotSupported, current);
        }

        if (!enable && current.Protection != StartupProtection.None)
        {
            return new StartupChangeResult(StartupChangeStatus.Protected, current);
        }

        if ((enable && current.State == StartupState.Enabled) || (!enable && current.State == StartupState.Disabled))
        {
            return new StartupChangeResult(StartupChangeStatus.AlreadyInState, current);
        }

        // 3. Права: без повышения прав ничего не меняем и не запрашиваем их автоматически.
        if (!registry.CanWrite(location))
        {
            return new StartupChangeResult(
                StartupSources.IsMachineWide(current.Source) ? StartupChangeStatus.RequiresElevation : StartupChangeStatus.AccessDenied,
                current);
        }

        // 4. Новое значение отметки. При включении — по возможности возвращаем исходные байты.
        var now = timeProvider.GetUtcNow();
        var newData = enable
            ? await RestoredEnabledDataAsync(current.Id, cancellationToken).ConfigureAwait(false)
            : StartupApproval.CreateDisabled(now);

        // 5. Сначала — данные для восстановления. Нет резервной записи — нет изменения.
        // Командная строка может содержать токены или пароли — в базу сохраняется замаскированный текст.
        var record = new StartupChangeRecord(current.Id, current.Source, current.Name, SecretRedactor.Redact(current.Command),
            enable ? "Enable" : "Disable", current.ApprovalData, newData, now);
        try
        {
            await changeLog.SaveAsync(record, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Любая ошибка сохранения резервной записи отменяет изменение.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogBackupFailed(logger, ex, current.Id);
            return new StartupChangeResult(StartupChangeStatus.BackupFailed, current);
        }

        // 6. Запись отметки и проверка результата.
        try
        {
            registry.WriteBinary(location, current.Name, newData);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new StartupChangeResult(
                StartupSources.IsMachineWide(current.Source) ? StartupChangeStatus.RequiresElevation : StartupChangeStatus.AccessDenied,
                current);
        }
        catch (IOException ex)
        {
            LogWriteFailed(logger, ex, current.Id);
            return new StartupChangeResult(StartupChangeStatus.Failed, current);
        }

        var updated = ReadSource(current.Source).FirstOrDefault(e => string.Equals(e.Name, current.Name, StringComparison.OrdinalIgnoreCase));
        var succeeded = updated is not null && SameBytes(updated.ApprovalData, newData);
        await WriteAuditAsync(current, enable, succeeded).ConfigureAwait(false);
        LogChanged(logger, current.Id, enable, succeeded);

        return new StartupChangeResult(succeeded ? StartupChangeStatus.Success : StartupChangeStatus.Failed, updated ?? current);
    }

    /// <summary>
    /// Данные для включения: если до первого изменения PC Doctor у записи была отметка «включено»,
    /// возвращаются её исходные байты; иначе — стандартная отметка «включено».
    /// </summary>
    private async Task<byte[]> RestoredEnabledDataAsync(string entryId, CancellationToken cancellationToken)
    {
        try
        {
            var original = await changeLog.FindOriginalAsync(entryId, cancellationToken).ConfigureAwait(false);
            if (original?.PreviousApproval is { } previous && StartupApproval.IsEnabled(previous))
            {
                return previous;
            }
        }
#pragma warning disable CA1031 // Нет журнала — используем стандартную отметку «включено».
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogBackupFailed(logger, ex, entryId);
        }

        return StartupApproval.CreateEnabled();
    }

    private async Task WriteAuditAsync(StartupEntry entry, bool enable, bool succeeded)
    {
        try
        {
            await auditLog.WriteAsync(new AuditEntry(
                "Startup",
                enable ? "Enable" : "Disable",
                entry.Id,
                succeeded ? "Completed" : "Failed",
                JsonSerializer.Serialize(new { source = entry.Source.ToString(), entry.Name, command = SecretRedactor.Redact(entry.Command) }))).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ошибка журнала не отменяет уже выполненное изменение.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogBackupFailed(logger, ex, entry.Id);
        }
    }

    private static bool SameBytes(byte[]? a, byte[]? b) =>
        (a is null && b is null) || (a is not null && b is not null && a.AsSpan().SequenceEqual(b));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Startup source {Source} is unavailable: {Reason}")]
    private static partial void LogSourceUnavailable(ILogger logger, StartupSource source, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save startup change record for {EntryId}")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception, string entryId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to write startup approval for {EntryId}")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string entryId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup entry {EntryId} enable={Enable}: success={Success}")]
    private static partial void LogChanged(ILogger logger, string entryId, bool enable, bool success);
}

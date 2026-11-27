using System.Globalization;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Security;

namespace PcDoctor.Application.ActionLog;

public enum ActionLogClearStatus
{
    Success,
    Cancelled,
    Failed,
}

public sealed record ActionLogClearResult(ActionLogClearStatus Status, int DeletedCount = 0);

public enum ActionLogExportStatus
{
    Success,
    InvalidPath,
    OverwriteNotConfirmed,
    AccessDenied,
    FileInUse,
    Cancelled,
    Failed,
}

/// <param name="ExportedCount">Сколько записей попало в файл.</param>
/// <param name="TotalMatching">Сколько записей подходит под фильтр; больше <paramref name="ExportedCount"/>, если сработал предел выгрузки.</param>
public sealed record ActionLogExportResult(ActionLogExportStatus Status, string? Path = null, int ExportedCount = 0, int TotalMatching = 0)
{
    public bool IsTruncated => TotalMatching > ExportedCount;
}

public interface IActionLogService
{
    /// <summary>Записи журнала с фильтрами; цель и подробности повторно проходят маскировку секретов.</summary>
    Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Полная очистка журнала. Без подтверждения пользователя ничего не удаляется.
    /// После очистки в журнале остаётся одна запись о ней с числом удалённых записей.
    /// Файлы резервных копий базы и другие таблицы не затрагиваются.
    /// </summary>
    Task<ActionLogClearResult> ClearAsync(bool confirmedByUser, CancellationToken cancellationToken = default);

    /// <summary>
    /// Экспорт записей, подходящих под фильтр (не более <see cref="ActionLogQuery.MaxLimit"/>), в CSV.
    /// Файл сначала пишется во временный рядом с целевым; существующий файл без подтверждения не заменяется.
    /// </summary>
    Task<ActionLogExportResult> ExportCsvAsync(
        ActionLogQuery query, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default);

    /// <summary>
    /// Экспорт уже отобранных записей в заданном порядке — ровно того, что пользователь видит на странице
    /// (фильтры, поиск, сортировка). Записи повторно проходят маскировку секретов.
    /// </summary>
    Task<ActionLogExportResult> ExportCsvAsync(
        IReadOnlyList<ActionLogRecord> records, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default);
}

/// <summary>
/// Чтение, очистка и экспорт журнала действий. Собственные записи сервиса (очистка, экспорт)
/// пишутся без путей к файлам; ошибка записи в журнал не нарушает основную операцию.
/// </summary>
public sealed partial class ActionLogService(
    IActionLogStore store,
    IAuditLog auditLog,
    ILogger<ActionLogService> logger) : IActionLogService
{
    public const string ClearAction = "Clear";
    public const string ExportCsvAction = "ExportCsv";

    public async Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = await store.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        return page with { Records = [.. page.Records.Select(Redact)] };
    }

    public Task<ActionLogClearResult> ClearAsync(bool confirmedByUser, CancellationToken cancellationToken = default)
    {
        if (!confirmedByUser)
        {
            throw new InvalidOperationException("Clearing the action log requires explicit user confirmation.");
        }

        return ClearCoreAsync(cancellationToken);
    }

    private async Task<ActionLogClearResult> ClearCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Удаление и запись об очистке — одна транзакция: либо оба изменения, либо ни одного.
            var deleted = await store.ClearAsync(
                count => new AuditEntry(ActionLogCategories.ActionLog, ClearAction, null, ActionLogOutcomes.Completed, Json("deleted", count)),
                cancellationToken).ConfigureAwait(false);
            LogCleared(logger, deleted);
            return new ActionLogClearResult(ActionLogClearStatus.Success, deleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ActionLogClearResult(ActionLogClearStatus.Cancelled);
        }
#pragma warning disable CA1031 // Ошибка базы: журнал остаётся прежним (транзакция откатилась), пользователь видит сообщение.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogClearFailed(logger, ex);
            await WriteAuditSafelyAsync(new AuditEntry(
                ActionLogCategories.ActionLog, ClearAction, null, ActionLogOutcomes.Failed, Reason("Error"))).ConfigureAwait(false);
            return new ActionLogClearResult(ActionLogClearStatus.Failed);
        }
    }

    public async Task<ActionLogExportResult> ExportCsvAsync(
        ActionLogQuery query, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await ExportAndAuditAsync(
            ct => QueryAsync(query with { Limit = ActionLogQuery.MaxLimit }, ct), targetPath, overwriteConfirmed, format, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ActionLogExportResult> ExportCsvAsync(
        IReadOnlyList<ActionLogRecord> records, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var page = new ActionLogPage([.. records.Select(Redact)], records.Count);
        return await ExportAndAuditAsync(_ => Task.FromResult(page), targetPath, overwriteConfirmed, format, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ActionLogExportResult> ExportAndAuditAsync(
        Func<CancellationToken, Task<ActionLogPage>> load, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(format);

        var result = await ExportCoreAsync(load, targetPath, overwriteConfirmed, format, cancellationToken).ConfigureAwait(false);

        // Запрос подтверждения замены — не ошибка и не действие: в журнал не пишется.
        if (result.Status != ActionLogExportStatus.OverwriteNotConfirmed)
        {
            var (outcome, details) = result.Status switch
            {
                ActionLogExportStatus.Success => (ActionLogOutcomes.Completed, Json("records", result.ExportedCount)),
                ActionLogExportStatus.Cancelled => (ActionLogOutcomes.Cancelled, (string?)null),
                _ => (ActionLogOutcomes.Failed, Reason(result.Status.ToString())),
            };
            await WriteAuditSafelyAsync(new AuditEntry(ActionLogCategories.ActionLog, ExportCsvAction, null, outcome, details)).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<ActionLogExportResult> ExportCoreAsync(
        Func<CancellationToken, Task<ActionLogPage>> load, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken)
    {
        if (!IsValidTarget(targetPath))
        {
            return new ActionLogExportResult(ActionLogExportStatus.InvalidPath);
        }

        if (File.Exists(targetPath))
        {
            if (!overwriteConfirmed)
            {
                return new ActionLogExportResult(ActionLogExportStatus.OverwriteNotConfirmed, targetPath);
            }

            // Файл мог остаться открытым в Excel — тогда заменить его нельзя.
            if (CheckReplaceable(targetPath) is { } blocked)
            {
                return new ActionLogExportResult(blocked, targetPath);
            }
        }

        var directory = Path.GetDirectoryName(targetPath)!;
        var temporary = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await load(cancellationToken).ConfigureAwait(false);

            int written;
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                written = await ActionLogCsvWriter.WriteAsync(stream, format, page.Records, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, targetPath, overwrite: overwriteConfirmed);
            LogExported(logger, written);
            return new ActionLogExportResult(ActionLogExportStatus.Success, targetPath, written, page.TotalMatching);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DeleteTemporary(temporary);
            return new ActionLogExportResult(ActionLogExportStatus.Cancelled, targetPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex);
            return new ActionLogExportResult(ActionLogExportStatus.AccessDenied, targetPath);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex);
            return new ActionLogExportResult(ActionLogExportStatus.FileInUse, targetPath);
        }
#pragma warning disable CA1031 // Любая ошибка чтения журнала или записи файла: временный файл удаляется, целевой не меняется.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex);
            return new ActionLogExportResult(ActionLogExportStatus.Failed, targetPath);
        }
    }

    /// <summary>Повторная маскировка при отображении и экспорте: старые записи могли попасть в журнал до маскировки.</summary>
    private static ActionLogRecord Redact(ActionLogRecord record) =>
        record with
        {
            Target = record.Target is null ? null : SecretRedactor.Redact(record.Target),
            Details = record.Details is null ? null : SecretRedactor.Redact(record.Details),
        };

    /// <summary>Запись в журнал не должна ломать основную операцию: ошибка только логируется.</summary>
    private async Task WriteAuditSafelyAsync(AuditEntry entry)
    {
        try
        {
            // Без токена отмены: отменённую операцию тоже нужно отметить в журнале.
            await auditLog.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAuditFailed(logger, ex, entry.Category, entry.Action);
        }
    }

    private static string Json(string name, int value) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"{name}\":{value}}}");

    private static string Reason(string reason) => $"{{\"reason\":\"{reason}\"}}";

    private static bool IsValidTarget(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(path) is { } directory
        && Directory.Exists(directory);

    private static ActionLogExportStatus? CheckReplaceable(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return null;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return ActionLogExportStatus.FileInUse;
        }
        catch (UnauthorizedAccessException)
        {
            return ActionLogExportStatus.AccessDenied;
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) и ERROR_LOCK_VIOLATION (33).</summary>
    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private static void DeleteTemporary(string temporary)
    {
        try
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Временный скрытый файл останется — на целевой файл и журнал это не влияет.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Action log cleared, {Count} records deleted")]
    private static partial void LogCleared(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Action log clear failed")]
    private static partial void LogClearFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Action log exported to CSV, {Count} records")]
    private static partial void LogExported(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Action log CSV export failed")]
    private static partial void LogExportFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit entry {Category}/{Action} could not be written")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception, string category, string action);
}

using System.Globalization;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Reports;

namespace PcDoctor.Application.Reports;

public interface IReportExportService
{
    /// <summary>
    /// Создаёт PDF-отчёт по сохранённой проверке.
    /// </summary>
    /// <param name="overwriteConfirmed">
    /// Пользователь подтвердил замену существующего файла. Без подтверждения существующий файл не изменяется.
    /// </param>
    Task<ReportExportResult> ExportAsync(long runId, string targetPath, bool overwriteConfirmed, CancellationToken cancellationToken = default);
}

/// <summary>
/// Экспорт в PDF: отчёт сначала пишется во временный файл рядом с целевым и только после
/// успешной записи переименовывается — частично записанный или повреждённый PDF не появляется,
/// существующий файл не перезаписывается без подтверждения, а история проверок не изменяется
/// (кроме сохранения пути к новому отчёту).
/// </summary>
public sealed partial class ReportExportService(
    IDiagnosticReportRepository repository,
    IReportContentBuilder contentBuilder,
    IPdfReportWriter writer,
    IAuditLog auditLog,
    TimeProvider timeProvider,
    ILogger<ReportExportService> logger) : IReportExportService
{
    public Task<ReportExportResult> ExportAsync(long runId, string targetPath, bool overwriteConfirmed, CancellationToken cancellationToken = default) =>
        Task.Run(() => ExportAndAuditAsync(runId, targetPath, overwriteConfirmed, cancellationToken), cancellationToken);

    /// <summary>
    /// Неудачный или отменённый экспорт тоже попадает в журнал действий — без пути к файлу, только причина.
    /// Запрос подтверждения замены файла — не ошибка и в журнал не пишется.
    /// </summary>
    private async Task<ReportExportResult> ExportAndAuditAsync(long runId, string targetPath, bool overwriteConfirmed, CancellationToken cancellationToken)
    {
        ReportExportResult result;
        try
        {
            result = await ExportCoreAsync(runId, targetPath, overwriteConfirmed, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await WriteAuditSafelyAsync(runId, "Cancelled", null).ConfigureAwait(false);
            throw;
        }

        if (result.Status is not (ReportExportStatus.Success or ReportExportStatus.OverwriteNotConfirmed))
        {
            await WriteAuditSafelyAsync(runId, "Failed", $"{{\"reason\":\"{result.Status}\"}}").ConfigureAwait(false);
        }

        return result;
    }

    private async Task WriteAuditSafelyAsync(long runId, string outcome, string? details)
    {
        try
        {
            await auditLog.WriteAsync(new AuditEntry("Report", "ExportPdf",
                runId.ToString(CultureInfo.InvariantCulture), outcome, details), CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ошибка журнала не должна менять результат экспорта.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAuditFailed(logger, ex, runId);
        }
    }

    private async Task<ReportExportResult> ExportCoreAsync(long runId, string targetPath, bool overwriteConfirmed, CancellationToken cancellationToken)
    {
        if (!IsValidTarget(targetPath))
        {
            return new ReportExportResult(ReportExportStatus.InvalidPath);
        }

        var run = await repository.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return new ReportExportResult(ReportExportStatus.NotFound);
        }

        if (File.Exists(targetPath))
        {
            if (!overwriteConfirmed)
            {
                return new ReportExportResult(ReportExportStatus.OverwriteNotConfirmed, targetPath);
            }

            // Отчёт мог остаться открытым в просмотрщике PDF — тогда заменить его нельзя.
            if (CheckReplaceable(targetPath) is { } blocked)
            {
                return new ReportExportResult(blocked, targetPath);
            }
        }

        var directory = Path.GetDirectoryName(targetPath)!;
        var temporary = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var document = contentBuilder.Build(run, timeProvider.GetUtcNow());
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writer.Write(document, stream);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, targetPath, overwrite: overwriteConfirmed);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex, runId);
            return new ReportExportResult(ReportExportStatus.AccessDenied, targetPath);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex, runId);
            return new ReportExportResult(ReportExportStatus.FileInUse, targetPath);
        }
#pragma warning disable CA1031 // Любая ошибка формирования PDF: временный файл удаляется, история не затрагивается.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DeleteTemporary(temporary);
            LogExportFailed(logger, ex, runId);
            return new ReportExportResult(ReportExportStatus.Failed, targetPath);
        }

        try
        {
            await repository.SetReportPathAsync(runId, targetPath, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Отчёт уже создан — ошибка записи пути не делает его недействительным.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogExportFailed(logger, ex, runId);
        }

        // Запись об успехе — отдельно от сохранения пути: одна ошибка не скрывает другую запись.
        await WriteAuditSafelyAsync(runId, "Completed", null).ConfigureAwait(false);

        LogExported(logger, runId);
        return new ReportExportResult(ReportExportStatus.Success, targetPath);
    }

    private static bool IsValidTarget(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(path) is { } directory
        && Directory.Exists(directory);

    /// <summary>Можно ли заменить существующий файл: не открыт ли он другой программой и есть ли права. Файл не изменяется.</summary>
    private static ReportExportStatus? CheckReplaceable(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return null;
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return ReportExportStatus.FileInUse;
        }
        catch (UnauthorizedAccessException)
        {
            return ReportExportStatus.AccessDenied;
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) и ERROR_LOCK_VIOLATION (33).</summary>
    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>Удаляет только собственный временный файл этой операции.</summary>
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
            // Временный скрытый файл останется — на историю и существующие отчёты это не влияет.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "PDF report exported for run {RunId}")]
    private static partial void LogExported(ILogger logger, long runId);

    [LoggerMessage(Level = LogLevel.Error, Message = "PDF report export failed for run {RunId}")]
    private static partial void LogExportFailed(ILogger logger, Exception exception, long runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit entry for PDF export of run {RunId} could not be written")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception, long runId);
}

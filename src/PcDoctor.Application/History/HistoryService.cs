using Microsoft.Extensions.Logging;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Application.History;

public interface IHistoryService
{
    /// <summary>Все сохранённые проверки (новые сверху) — данные на момент каждой проверки.</summary>
    Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Сохранённая проверка без пересчёта по текущему состоянию компьютера.</summary>
    Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет одну запись истории. Требует явного подтверждения пользователя;
    /// созданные PDF-отчёты на диске не удаляются.
    /// </summary>
    /// <exception cref="InvalidOperationException">Удаление не подтверждено.</exception>
    Task<bool> DeleteAsync(long id, bool confirmedByUser, CancellationToken cancellationToken = default);
}

public sealed partial class HistoryService(
    IDiagnosticReportRepository repository,
    IDiagnosticsService diagnostics,
    IAuditLog auditLog,
    ILogger<HistoryService> logger) : IHistoryService
{
    public Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default) =>
        repository.ListAsync(cancellationToken);

    public Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        repository.GetAsync(id, cancellationToken);

    public async Task<bool> DeleteAsync(long id, bool confirmedByUser, CancellationToken cancellationToken = default)
    {
        if (!confirmedByUser)
        {
            throw new InvalidOperationException("Deleting a history entry requires explicit user confirmation.");
        }

        var deleted = await repository.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return false;
        }

        LogDeleted(logger, id);
        try
        {
            await auditLog.WriteAsync(new AuditEntry("History", "DeleteRun", id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Completed", null), cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ошибка журнала не отменяет уже выполненное удаление.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAuditFailed(logger, ex);
        }

        // Главный экран показывает последнюю проверку — она могла быть удалена.
        await diagnostics.ReloadLatestAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "History entry {Id} deleted by user")]
    private static partial void LogDeleted(ILogger logger, long id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to write history audit entry")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception);
}

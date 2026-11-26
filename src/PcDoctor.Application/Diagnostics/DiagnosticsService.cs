using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Application.Diagnostics;

/// <summary>Ход выполнения диагностики.</summary>
/// <param name="Completed">Сколько проверок уже завершено.</param>
public sealed record DiagnosticProgress(CheckCategory Current, int Completed, int Total);

public interface IDiagnosticsService
{
    /// <summary>Идёт ли сейчас проверка.</summary>
    bool IsRunning { get; }

    /// <summary>Последний отчёт (из памяти или базы данных).</summary>
    DiagnosticReport? LatestReport { get; }

    /// <summary>Проверка запущена. Может прийти из фонового потока.</summary>
    event EventHandler? RunStarted;

    /// <summary>Переход к очередной проверке. Может прийти из фонового потока.</summary>
    event EventHandler<DiagnosticProgress>? ProgressChanged;

    /// <summary>Проверка завершена (успешно или с ошибкой). Может прийти из фонового потока.</summary>
    event EventHandler<DiagnosticReport?>? RunCompleted;

    Task<DiagnosticReport?> LoadLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>Последний отчёт изменился без новой проверки (например, запись удалена из истории).</summary>
    event EventHandler<DiagnosticReport?>? LatestReportChanged;

    /// <summary>Перечитывает последний отчёт из истории.</summary>
    Task<DiagnosticReport?> ReloadLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Запускает все проверки. Если проверка уже идёт — возвращает её же задачу,
    /// а не запускает вторую параллельно.
    /// </summary>
    Task<DiagnosticReport> RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Выполняет проверки по очереди (чтобы они не искажали замер загрузки процессора),
/// изолирует сбой отдельной проверки, считает оценку и сохраняет отчёт.
/// </summary>
public sealed partial class DiagnosticsService(
    IEnumerable<IDiagnosticCheck> checks,
    IDiagnosticReportRepository repository,
    TimeProvider timeProvider,
    ILogger<DiagnosticsService> logger) : IDiagnosticsService
{
    /// <summary>Максимальное время одной проверки.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(60);

    private readonly IReadOnlyList<IDiagnosticCheck> _checks = [.. checks];
    private readonly Lock _gate = new();
    private Task<DiagnosticReport>? _current;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _current is { IsCompleted: false };
            }
        }
    }

    public DiagnosticReport? LatestReport { get; private set; }

    public event EventHandler? RunStarted;

    public event EventHandler<DiagnosticProgress>? ProgressChanged;

    public event EventHandler<DiagnosticReport?>? RunCompleted;

    public event EventHandler<DiagnosticReport?>? LatestReportChanged;

    public async Task<DiagnosticReport?> LoadLatestAsync(CancellationToken cancellationToken = default)
    {
        LatestReport ??= await repository.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        return LatestReport;
    }

    public async Task<DiagnosticReport?> ReloadLatestAsync(CancellationToken cancellationToken = default)
    {
        LatestReport = await repository.GetLatestAsync(cancellationToken).ConfigureAwait(false);
        LatestReportChanged?.Invoke(this, LatestReport);
        return LatestReport;
    }

    public Task<DiagnosticReport> RunAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_current is { IsCompleted: false })
            {
                return _current;
            }

            _current = RunCoreAsync(cancellationToken);
            return _current;
        }
    }

    private async Task<DiagnosticReport> RunCoreAsync(CancellationToken cancellationToken)
    {
        // Отпускаем вызывающий поток (UI) сразу — проверки выполняются в фоне.
        await Task.Yield();
        RunStarted?.Invoke(this, EventArgs.Empty);
        LogRunStarted(logger, _checks.Count);

        DiagnosticReport? report = null;
        try
        {
            var started = timeProvider.GetUtcNow();
            var results = new List<CheckResult>();

            for (var i = 0; i < _checks.Count; i++)
            {
                var check = _checks[i];
                ProgressChanged?.Invoke(this, new DiagnosticProgress(check.Category, i, _checks.Count));
                results.AddRange(await RunCheckAsync(check, cancellationToken).ConfigureAwait(false));
            }

            if (_checks.Count > 0)
            {
                ProgressChanged?.Invoke(this, new DiagnosticProgress(_checks[^1].Category, _checks.Count, _checks.Count));
            }

            report = new DiagnosticReport(started, timeProvider.GetUtcNow(), HealthScoreCalculator.Calculate(results), results);
            LatestReport = report;
            LogRunCompleted(logger, report.Score.Value, report.CriticalCount, report.WarningCount,
                (report.CompletedUtc - report.StartedUtc).TotalSeconds);

            try
            {
                await repository.SaveAsync(report, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Отчёт уже показан пользователю — ошибка сохранения не должна его терять.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSaveFailed(logger, ex);
            }

            return report;
        }
        finally
        {
            RunCompleted?.Invoke(this, report);
        }
    }

    private async Task<IReadOnlyList<CheckResult>> RunCheckAsync(IDiagnosticCheck check, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            var results = await check.RunAsync(timeout.Token).ConfigureAwait(false);
            LogCheckCompleted(logger, check.Id, results.Count);
            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Сбой одной проверки не должен прерывать остальные.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCheckFailed(logger, ex, check.Id);
            return [CheckResult.Failed(check.Id, check.Category)];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics started: {CheckCount} checks")]
    private static partial void LogRunStarted(ILogger logger, int checkCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Check {CheckId} completed with {ResultCount} results")]
    private static partial void LogCheckCompleted(ILogger logger, string checkId, int resultCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "Check {CheckId} failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception, string checkId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics completed: score {Score}, critical {Critical}, warnings {Warnings}, {Seconds:0.0} s")]
    private static partial void LogRunCompleted(ILogger logger, int score, int critical, int warnings, double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save diagnostic report")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);
}

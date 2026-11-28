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
/// <para>
/// Каждая проверка ограничена по времени (<see cref="CheckTimeout"/>, по <see cref="TimeProvider"/>). Если проверка
/// не уложилась в срок, диагностика продолжается без неё (результат «Проверка не выполнена»), а сама операция
/// получает сигнал отмены. Синхронный вызов Windows (WMI, журнал событий) прервать нельзя, поэтому такая операция
/// остаётся «незавершённой»: она учитывается, её исключение явно наблюдается, а повторные запуски диагностики
/// не начинают ту же проверку, пока прежняя операция не завершилась, — не больше одной зависшей операции на проверку.
/// </para>
/// </summary>
/// <param name="checkTimeout">Срок одной проверки; по умолчанию <see cref="CheckTimeout"/> (параметр для тестов).</param>
public sealed partial class DiagnosticsService(
    IEnumerable<IDiagnosticCheck> checks,
    IDiagnosticReportRepository repository,
    TimeProvider timeProvider,
    ILogger<DiagnosticsService> logger,
    TimeSpan? checkTimeout = null) : IDiagnosticsService
{
    /// <summary>Максимальное время одной проверки.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(60);

    private readonly IReadOnlyList<IDiagnosticCheck> _checks = [.. checks];
    private readonly TimeSpan _checkTimeout = ValidateTimeout(checkTimeout ?? CheckTimeout);
    private readonly Lock _gate = new();
    private Task<DiagnosticReport>? _current;

    /// <summary>
    /// Операции проверок, которые ещё выполняются (по <see cref="IDiagnosticCheck.Id"/>), в том числе брошенные
    /// после тайм-аута. Запись удаляется только после завершения самой операции (сразу после ожидания или её продолжением).
    /// Под <see cref="_gate"/>.
    /// </summary>
    private readonly Dictionary<string, CheckOperation> _inFlight = new(StringComparer.Ordinal);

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
        cancellationToken.ThrowIfCancellationRequested();

        CheckOperation operation;
        lock (_gate)
        {
            // Прежняя операция этой проверки ещё не завершилась (зависла после тайм-аута) — вторую не начинаем.
            // Проверка и регистрация — под одной блокировкой, а запись удаляется только для завершившейся операции,
            // поэтому одновременное завершение старой операции и новый запуск не приводят к двум операциям.
            if (_inFlight.ContainsKey(check.Id))
            {
                LogCheckStillRunning(logger, check.Id);
                return [CheckResult.Failed(check.Id, check.Category)];
            }

            operation = CheckOperation.Start(check, cancellationToken);
            _inFlight.Add(check.Id, operation);
        }

        // Продолжение подключается после регистрации: если операция уже завершилась, оно выполнится сразу и само удалит запись.
        _ = operation.Task.ContinueWith(
            completed => OnOperationCompleted(operation, completed),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            var results = await operation.Task.WaitAsync(_checkTimeout, timeProvider, cancellationToken).ConfigureAwait(false);

            // Операция завершилась — снимаем её с учёта сразу, не дожидаясь продолжения:
            // следующий запуск диагностики не должен принять её за зависшую.
            Retire(operation);
            LogCheckCompleted(logger, check.Id, results.Count);
            return results;
        }
        catch (TimeoutException)
        {
            // Срок вышел: проверка не дала результата — «не выполнена», а не «в норме». Операции отправляется сигнал отмены;
            // если она не реагирует (синхронный вызов Windows), она остаётся в _inFlight до завершения.
            CancelOperation(operation);
            LogCheckTimedOut(logger, check.Id, _checkTimeout.TotalSeconds);
            return [CheckResult.Failed(check.Id, check.Category)];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена пользователем: операция тоже получает сигнал; незавершённая остаётся учтённой.
            CancelOperation(operation);
            throw;
        }
#pragma warning disable CA1031 // Сбой одной проверки не должен прерывать остальные.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (operation.Task.IsCompleted)
            {
                Retire(operation);
            }

            LogCheckFailed(logger, ex, check.Id);
            return [CheckResult.Failed(check.Id, check.Category)];
        }
    }

    /// <summary>
    /// Продолжение завершившейся операции (в срок или после тайм-аута): исключение явно наблюдается,
    /// затем операция снимается с учёта.
    /// </summary>
    private void OnOperationCompleted(CheckOperation operation, Task<IReadOnlyList<CheckResult>> completed)
    {
        // Чтение Exception помечает исключение наблюдаемым — ошибки обрабатываются здесь явно,
        // а не через TaskScheduler.UnobservedTaskException.
        var error = completed.Exception;
        try
        {
            if (operation.IsAbandoned)
            {
                if (error is not null)
                {
                    LogAbandonedCheckFailed(logger, error.GetBaseException(), operation.CheckId);
                }
                else
                {
                    LogAbandonedCheckFinished(logger, operation.CheckId);
                }
            }
        }
#pragma warning disable CA1031 // Сбой журнала не должен оставить операцию учтённой навсегда или выйти из продолжения необработанным.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Записать некуда: журнал и есть источник ошибки. Операция всё равно снимается с учёта ниже.
        }
        finally
        {
            Retire(operation);
        }
    }

    /// <summary>
    /// Сигнал отмены операции. Ошибки обработчиков отмены записываются в журнал, а не пробрасываются;
    /// сбой самого журнала тоже не выходит наружу — он не должен прервать диагностику (ветка тайм-аута)
    /// или заменить <see cref="OperationCanceledException"/> (ветка отмены пользователем).
    /// </summary>
    private void CancelOperation(CheckOperation operation)
    {
        if (operation.Cancellation.RequestCancel() is not { } callbackErrors)
        {
            return;
        }

        try
        {
            LogCancelCallbackFailed(logger, callbackErrors, operation.CheckId);
        }
#pragma warning disable CA1031 // Записать некуда: журнал и есть источник ошибки; сигнал отмены уже отправлен.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Снимает завершившуюся операцию с учёта (повторный вызов безопасен) и освобождает источник токена —
    /// только теперь, когда операция его больше не использует. Удаляется только своя запись.
    /// </summary>
    private void Retire(CheckOperation operation)
    {
        lock (_gate)
        {
            if (_inFlight.TryGetValue(operation.CheckId, out var current) && ReferenceEquals(current, operation))
            {
                _inFlight.Remove(operation.CheckId);
            }
        }

        operation.Cancellation.Dispose();
    }

    private static TimeSpan ValidateTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        return timeout;
    }

    /// <summary>Одна операция проверки и её источник отмены.</summary>
    private sealed class CheckOperation
    {
        private CheckOperation(string checkId, OperationCancellation cancellation, Task<IReadOnlyList<CheckResult>> task)
        {
            CheckId = checkId;
            Cancellation = cancellation;
            Task = task;
        }

        public string CheckId { get; }

        public OperationCancellation Cancellation { get; }

        public Task<IReadOnlyList<CheckResult>> Task { get; }

        /// <summary>Ожидание операции прекращено (тайм-аут или отмена), а сама она ещё могла выполняться.</summary>
        public bool IsAbandoned => Cancellation.CancellationRequested;

        /// <summary>
        /// Запуск в пуле потоков: синхронная часть проверки не выполняется под блокировкой и в вызывающем потоке.
        /// </summary>
        public static CheckOperation Start(IDiagnosticCheck check, CancellationToken cancellationToken)
        {
            var cancellation = new OperationCancellation(cancellationToken);
            var token = cancellation.Token;
            var task = System.Threading.Tasks.Task.Run(() => check.RunAsync(token), CancellationToken.None);
            return new CheckOperation(check.Id, cancellation, task);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics started: {CheckCount} checks")]
    private static partial void LogRunStarted(ILogger logger, int checkCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Check {CheckId} completed with {ResultCount} results")]
    private static partial void LogCheckCompleted(ILogger logger, string checkId, int resultCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "Check {CheckId} failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception, string checkId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Check {CheckId} did not finish within {Seconds} s; it was cancelled and reported as not completed")]
    private static partial void LogCheckTimedOut(ILogger logger, string checkId, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Check {CheckId} was skipped: its previous operation is still running")]
    private static partial void LogCheckStillRunning(ILogger logger, string checkId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Abandoned check {CheckId} failed after its timeout")]
    private static partial void LogAbandonedCheckFailed(ILogger logger, Exception exception, string checkId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Abandoned check {CheckId} has finished; it can run again")]
    private static partial void LogAbandonedCheckFinished(ILogger logger, string checkId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancellation handlers of check {CheckId} failed")]
    private static partial void LogCancelCallbackFailed(ILogger logger, Exception exception, string checkId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics completed: score {Score}, critical {Critical}, warnings {Warnings}, {Seconds:0.0} s")]
    private static partial void LogRunCompleted(ILogger logger, int score, int critical, int warnings, double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save diagnostic report")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Источник отмены для операции, которая может пережить своё ожидание (зависший синхронный вызов Windows).
/// <list type="bullet">
/// <item><see cref="RequestCancel"/> можно вызывать из нескольких потоков одновременно (тайм-аут, отмена пользователем)
/// и после завершения операции — лишние вызовы безопасны. Отмена внешнего токена проходит через тот же
/// <see cref="RequestCancel"/> (собственная регистрация, а не связанный источник), поэтому подчиняется тем же правилам.</item>
/// <item><see cref="Dispose"/> означает «операция завершилась». Источник освобождается ровно один раз и только когда
/// операция завершилась и ни один вызов отмены уже не выполняется: <c>Dispose</c> источника никогда не пересекается
/// с его <c>Cancel</c> (по контракту <see cref="CancellationTokenSource"/> это недопустимо).</item>
/// <item>Во время <c>Cancel</c> блокировка не держится: обработчики отмены выполняются синхронно и могут сразу
/// завершить операцию — тогда освобождение откладывается до выхода из <c>Cancel</c>, без взаимоблокировки.</item>
/// </list>
/// </summary>
public sealed class OperationCancellation : IDisposable
{
    private readonly CancellationTokenSource _source = new();
    private readonly Lock _sync = new();
    private readonly CancellationTokenRegistration _external;
    private int _activeCancels;
    private bool _completed;
    private bool _disposed;
    private bool _cancellationRequested;

    /// <param name="linkedTo">Внешний токен (например, отмена пользователем), который тоже отменяет операцию.</param>
    public OperationCancellation(CancellationToken linkedTo)
    {
        // Токен запоминается сразу: после освобождения источника его свойство Token недоступно.
        Token = _source.Token;

        // Не связанный источник: при отмене внешнего токена источник отменялся бы в обход RequestCancel, и освобождение
        // могло бы совпасть с его Cancel(). Регистрация направляет внешнюю отмену через RequestCancel. Ошибки обработчиков
        // при этом не возвращаются тому, кто отменил внешний токен (их некому записать) — операция всё равно отменена.
        // Если внешний токен уже отменён, обработчик выполнится сразу, внутри Register (все поля уже инициализированы).
        _external = linkedTo.Register(static state => _ = ((OperationCancellation)state!).RequestCancel(), this);
    }

    public CancellationToken Token { get; }

    /// <summary>Хотя бы раз вызвана <see cref="RequestCancel"/>.</summary>
    public bool CancellationRequested
    {
        get
        {
            lock (_sync)
            {
                return _cancellationRequested;
            }
        }
    }

    /// <summary>Источник освобождён (для проверки в тестах).</summary>
    public bool IsDisposed
    {
        get
        {
            lock (_sync)
            {
                return _disposed;
            }
        }
    }

    /// <summary>
    /// Сигнал отмены операции. После завершения операции ничего не делает.
    /// </summary>
    /// <returns>Исключения обработчиков отмены, если они были; иначе <c>null</c>.</returns>
    public AggregateException? RequestCancel()
    {
        lock (_sync)
        {
            _cancellationRequested = true;
            if (_completed)
            {
                return null;
            }

            _activeCancels++;
        }

        AggregateException? callbackErrors = null;
        try
        {
            // Без блокировки: обработчики отмены могут синхронно завершить операцию и вызвать Dispose.
            _source.Cancel();
        }
        catch (AggregateException ex)
        {
            callbackErrors = ex;
        }
        finally
        {
            bool dispose;
            lock (_sync)
            {
                _activeCancels--;
                dispose = TakeDisposal();
            }

            if (dispose)
            {
                Release();
            }
        }

        return callbackErrors;
    }

    /// <summary>Операция завершилась: источник освобождается сейчас или сразу после последнего выполняющегося вызова отмены.</summary>
    public void Dispose()
    {
        bool dispose;
        lock (_sync)
        {
            _completed = true;
            dispose = TakeDisposal();
        }

        if (dispose)
        {
            Release();
        }
    }

    /// <summary>
    /// Однократное освобождение (вызывается только после <see cref="TakeDisposal"/> = <c>true</c>): сначала снимается
    /// регистрация на внешнем токене — если её обработчик сейчас выполняется в другом потоке, снятие дождётся его
    /// окончания; затем освобождается собственный источник, который ни один Cancel() в этот момент уже не использует.
    /// </summary>
    private void Release()
    {
        _external.Dispose();
        _source.Dispose();
    }

    /// <summary>Под <see cref="_sync"/>: можно ли освободить источник сейчас (и только один раз).</summary>
    private bool TakeDisposal()
    {
        if (!_completed || _activeCancels > 0 || _disposed)
        {
            return false;
        }

        _disposed = true;
        return true;
    }
}

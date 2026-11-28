using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Tests.Fakes;

namespace PcDoctor.Core.Tests.Diagnostics;

/// <summary>
/// Тайм-ауты проверок: зависшая проверка (не реагирует на токен, как синхронный вызов WMI) не блокирует диагностику,
/// не даёт ложного «в норме», не запускается повторно параллельно себе, а её исключения явно наблюдаются.
/// Время — управляемое (<see cref="FakeTimeProvider"/>).
/// </summary>
public sealed class DiagnosticsTimeoutTests : IDisposable
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(60);

    /// <summary>Защита теста от зависания: реальное время на ожидание результата.</summary>
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(15);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryReportRepository _repository = new();
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    private DiagnosticsService Create(params IDiagnosticCheck[] checks) =>
        new(checks, _repository, _time, NullLogger<DiagnosticsService>.Instance, CheckLimit);

    private HangingCheck Hanging(CheckCategory category, Exception? errorAfterRelease = null)
    {
        var check = new HangingCheck(category, errorAfterRelease);
        _disposables.Add(check);
        return check;
    }

    /// <summary>
    /// Сдвигает управляемое время, пока запуск не завершится: таймер ожидания создаётся асинхронно,
    /// поэтому одного сдвига до его создания может быть недостаточно.
    /// </summary>
    private async Task<T> AdvanceUntilCompletedAsync<T>(Task<T> task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TestGuard)
        {
            _time.Advance(CheckLimit);
            await Task.Delay(10);
        }

        return await task.WaitAsync(TestGuard);
    }

    /// <summary>Повторяет запуск, пока зависшая проверка не будет снята с учёта после своего завершения.</summary>
    private static async Task<DiagnosticReport> RunUntilAsync(DiagnosticsService service, Func<DiagnosticReport, bool> done)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var report = await service.RunAsync().WaitAsync(TestGuard);
            if (done(report) || watch.Elapsed > TestGuard)
            {
                return report;
            }

            await Task.Delay(10);
        }
    }

    private static bool IsNotCompleted(CheckResult result) =>
        CheckResult.IsFailed(result) && result.Severity == Severity.Warning;

    [Fact]
    public void Timeout_MustBePositive_AndDefaultsTo60Seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), DiagnosticsService.CheckTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DiagnosticsService([], _repository, _time, NullLogger<DiagnosticsService>.Instance, TimeSpan.Zero));
    }

    [Fact]
    public async Task HungCheck_TimesOut_DiagnosticsCompletes_AndIsNotReportedAsOk()
    {
        var hanging = Hanging(CheckCategory.DriveHealth);
        var service = Create(new FakeCheck(CheckCategory.Cpu), hanging.AsCheck(), new FakeCheck(CheckCategory.EventLog));

        var report = await AdvanceUntilCompletedAsync(service.RunAsync());

        // Зависшая проверка — «не выполнена» (не «в норме»), остальные выполнены, отчёт сохранён.
        var drive = Assert.Single(report.Results, r => r.Category == CheckCategory.DriveHealth);
        Assert.True(IsNotCompleted(drive));
        Assert.DoesNotContain(report.Results, r => r.Category == CheckCategory.DriveHealth && r.Severity == Severity.Ok);
        Assert.Contains(report.Results, r => r.Category == CheckCategory.Cpu && r.Severity == Severity.Ok);
        Assert.Contains(report.Results, r => r.Category == CheckCategory.EventLog && r.Severity == Severity.Ok);
        Assert.False(service.IsRunning);
        Assert.Same(report, Assert.Single(_repository.Saved));

        // Оценка не выглядит как «хорошее состояние», а невыполненная проверка — среди того, что требует внимания.
        Assert.True(report.Score.Value <= HealthScoreCalculator.MaxScoreWhenIncomplete);
        Assert.NotEqual(Severity.Ok, report.Score.Severity);
        Assert.Contains(drive, report.Issues);

        // Операция получила сигнал отмены, даже если не может на него отреагировать.
        Assert.True(hanging.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task AllFiveChecksHung_ScoreIsNotGood_AndEveryCheckIsListed()
    {
        var hung = Enum.GetValues<CheckCategory>().Select(c => Hanging(c)).ToList();
        var service = Create([.. hung.Select(h => h.AsCheck())]);

        var report = await AdvanceUntilCompletedAsync(service.RunAsync());

        Assert.Equal(5, report.Results.Count);
        Assert.All(report.Results, r => Assert.True(IsNotCompleted(r)));
        Assert.Equal(60, report.Score.Value);
        Assert.Equal(Severity.Warning, report.Score.Severity);
        Assert.Equal(5, report.Issues.Count());
    }

    [Fact]
    public async Task LoggerFailingInCompletionContinuation_IsObserved_AndCheckIsStillRetired()
    {
        var unobserved = 0;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => x.Message == ThrowingLogger.Message))
            {
                Interlocked.Increment(ref unobserved);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var hanging = Hanging(CheckCategory.DriveHealth);
            var logger = new ThrowingLogger();
            var service = new DiagnosticsService([hanging.AsCheck()], _repository, _time, logger, CheckLimit);
            await AdvanceUntilCompletedAsync(service.RunAsync());

            // Операция завершается после тайм-аута; запись в журнал из продолжения бросает исключение.
            hanging.Release();
            var report = await RunUntilAsync(service, r => r.Results.Single().Severity == Severity.Ok);

            Assert.True(logger.Thrown > 0, "The logger must have failed in the continuation.");
            Assert.Equal(Severity.Ok, Assert.Single(report.Results).Severity); // операция снята с учёта и выполнена снова
            Assert.Equal(2, hanging.Runs);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task LoggerFailing_WhenCancellationHandlersFail_OnTimeout_DoesNotBreakDiagnostics()
    {
        // Тайм-аут → сигнал отмены → обработчик отмены в проверке бросает исключение → запись об этом в журнал тоже падает.
        var check = new FailingHandlerCheck(CheckCategory.DriveHealth);
        var logger = new ThrowingLogger("LogCancelCallbackFailed");
        var service = new DiagnosticsService([check, new FakeCheck(CheckCategory.Memory)], _repository, _time, logger, CheckLimit);

        var report = await AdvanceUntilCompletedAsync(service.RunAsync());

        Assert.True(logger.Thrown > 0, "Logging the failed cancellation handlers must have been attempted.");
        Assert.True(IsNotCompleted(Assert.Single(report.Results, r => r.Category == CheckCategory.DriveHealth)));
        Assert.Contains(report.Results, r => r.Category == CheckCategory.Memory && r.Severity == Severity.Ok);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task UserCancellation_WithFailingHandlersAndFailingLogger_StillThrowsOperationCanceled()
    {
        var check = new FailingHandlerCheck(CheckCategory.DriveHealth);
        var logger = new ThrowingLogger("LogCancelCallbackFailed");
        var service = new DiagnosticsService([check], _repository, _time, logger, CheckLimit);
        using var cancellation = new CancellationTokenSource();

        var run = service.RunAsync(cancellation.Token);
        await check.Started.WaitAsync(TestGuard);
        var cancelError = Record.Exception(cancellation.Cancel); // ошибки обработчиков не возвращаются отменившему

        Assert.Null(cancelError);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TestGuard));
        Assert.IsNotType<InvalidOperationException>(error);
        Assert.False(service.IsRunning);
    }

    /// <summary>Проверка, чей обработчик отмены бросает исключение; ждёт отмены честно.</summary>
    private sealed class FailingHandlerCheck(CheckCategory category) : IDiagnosticCheck
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => $"failing-handler.{category}";

        public CheckCategory Category => category;

        public Task Started => _started.Task;

        public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => throw new InvalidOperationException("cancellation handler failed"));
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [FakeCheck.Result(category, Severity.Ok)];
        }
    }

    /// <summary>Журнал, который бросает исключение при записи событий с заданным префиксом имени.</summary>
    private sealed class ThrowingLogger(string eventPrefix = "LogAbandoned") : Microsoft.Extensions.Logging.ILogger<DiagnosticsService>
    {
        public const string Message = "logger failure in continuation";

        private int _thrown;

        public int Thrown => Volatile.Read(ref _thrown);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name?.StartsWith(eventPrefix, StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref _thrown);
                throw new InvalidOperationException(Message);
            }
        }
    }

    [Fact]
    public async Task AfterTimeout_NewRunIsANewTask_AndHungCheckIsNotStartedAgain()
    {
        var hanging = Hanging(CheckCategory.DriveHealth);
        var service = Create(hanging.AsCheck(), new FakeCheck(CheckCategory.Memory));

        var first = service.RunAsync();
        await AdvanceUntilCompletedAsync(first);

        // Повторный запуск не ждёт зависшую операцию и не начинает вторую — время даже не нужно сдвигать.
        var second = service.RunAsync();
        Assert.NotSame(first, second);
        var report = await second.WaitAsync(TestGuard);

        Assert.True(IsNotCompleted(Assert.Single(report.Results, r => r.Category == CheckCategory.DriveHealth)));
        Assert.Contains(report.Results, r => r.Category == CheckCategory.Memory && r.Severity == Severity.Ok);
        Assert.Equal(1, hanging.Runs);
        Assert.Equal(1, hanging.MaxConcurrent);
    }

    [Fact]
    public async Task RepeatedRuns_WhileCheckIsHung_NeverAccumulateOperations()
    {
        var hanging = Hanging(CheckCategory.EventLog);
        var service = Create(hanging.AsCheck());
        await AdvanceUntilCompletedAsync(service.RunAsync());

        for (var i = 0; i < 5; i++)
        {
            var report = await service.RunAsync().WaitAsync(TestGuard);
            Assert.True(IsNotCompleted(Assert.Single(report.Results)));
        }

        Assert.Equal(1, hanging.Runs);
        Assert.Equal(1, hanging.MaxConcurrent);
    }

    [Fact]
    public async Task HungCheck_AfterItFinally_Finishes_RunsAgainNormally()
    {
        var hanging = Hanging(CheckCategory.DriveHealth);
        var service = Create(hanging.AsCheck());
        await AdvanceUntilCompletedAsync(service.RunAsync());

        hanging.Release(); // Windows наконец ответила: операция завершается и снимается с учёта.
        var report = await RunUntilAsync(service, r => r.Results.Single().Severity == Severity.Ok);

        Assert.Equal(Severity.Ok, Assert.Single(report.Results).Severity);
        Assert.Equal(2, hanging.Runs);
        Assert.Equal(1, hanging.MaxConcurrent);
    }

    [Fact]
    public async Task AbandonedCheck_FailingLater_IsObservedExplicitly()
    {
        var marker = $"abandoned-{Guid.NewGuid():N}";
        var unobserved = 0;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => x.Message == marker))
            {
                Interlocked.Increment(ref unobserved);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var hanging = Hanging(CheckCategory.DriveHealth, new InvalidOperationException(marker));
            var service = Create(hanging.AsCheck());
            await AdvanceUntilCompletedAsync(service.RunAsync());

            hanging.Release(); // операция падает уже после тайм-аута
            await RunUntilAsync(service, _ => hanging.Runs == 2);
            Assert.Equal(2, hanging.Runs);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task CooperativeCheck_IsCancelledOnTimeout_AndCanRunAgain()
    {
        var slow = new CooperativeSlowCheck(CheckCategory.Memory);
        var service = Create(slow);

        var report = await AdvanceUntilCompletedAsync(service.RunAsync());
        Assert.True(IsNotCompleted(Assert.Single(report.Results)));
        Assert.True(slow.LastToken.IsCancellationRequested);

        // Проверка отреагировала на отмену и завершилась — следующий запуск выполняет её снова
        // (а не пропускает как зависшую). Пока она не снята с учёта, запуск её пропускает — повторяем.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (slow.Runs < 2 && watch.Elapsed < TestGuard)
        {
            await AdvanceUntilCompletedAsync(service.RunAsync());
        }

        Assert.Equal(2, slow.Runs);
    }

    [Fact]
    public async Task UserCancellation_DuringHungCheck_Propagates_AndDoesNotAllowASecondOperation()
    {
        var hanging = Hanging(CheckCategory.DriveHealth);
        var service = Create(hanging.AsCheck());
        using var cancellation = new CancellationTokenSource();

        var run = service.RunAsync(cancellation.Token);
        await hanging.Started.WaitAsync(TestGuard);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TestGuard));
        Assert.False(service.IsRunning);
        Assert.True(hanging.LastToken.IsCancellationRequested);

        // Брошенная после отмены операция ещё висит — новый запуск её не дублирует.
        var report = await service.RunAsync().WaitAsync(TestGuard);
        Assert.True(IsNotCompleted(Assert.Single(report.Results)));
        Assert.Equal(1, hanging.Runs);
    }

    [Fact]
    public async Task NormalChecks_AreNotAffected_ByTheTimeoutMachinery()
    {
        var check = new FakeCheck(CheckCategory.Cpu, Severity.Warning);
        var service = Create(check);

        for (var i = 0; i < 10; i++)
        {
            var report = await service.RunAsync().WaitAsync(TestGuard);
            Assert.Equal(Severity.Warning, Assert.Single(report.Results).Severity);
        }

        Assert.Equal(10, check.Runs);
    }
}

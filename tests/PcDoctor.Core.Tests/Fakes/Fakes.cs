using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Tests.Fakes;

internal sealed class InMemoryReportRepository : IDiagnosticReportRepository
{
    private readonly List<StoredDiagnosticRun> _runs = [];
    private long _nextId = 1;

    /// <summary>Сохранённые отчёты в порядке сохранения.</summary>
    public List<DiagnosticReport> Saved => [.. _runs.Select(r => r.Report)];

    public bool FailOnSave { get; set; }

    public bool FailOnSetPath { get; set; }

    public Task<long> SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default)
    {
        if (FailOnSave)
        {
            throw new InvalidOperationException("Disk is full");
        }

        var id = _nextId++;
        _runs.Add(new StoredDiagnosticRun(id, report, null));
        return Task.FromResult(id);
    }

    public Task<DiagnosticReport?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_runs.LastOrDefault()?.Report);

    public Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoredDiagnosticRun>>([.. _runs.OrderByDescending(r => r.Report.CompletedUtc).ThenByDescending(r => r.Id)]);

    public Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_runs.FirstOrDefault(r => r.Id == id));

    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_runs.RemoveAll(r => r.Id == id) > 0);

    public Task SetReportPathAsync(long id, string path, CancellationToken cancellationToken = default)
    {
        if (FailOnSetPath)
        {
            throw new IOException("database is locked");
        }

        var index = _runs.FindIndex(r => r.Id == id);
        if (index >= 0)
        {
            _runs[index] = _runs[index] with { ReportPath = path };
        }

        return Task.CompletedTask;
    }
}

/// <summary>Проверка с заданным результатом, задержкой или исключением.</summary>
internal sealed class FakeCheck(
    CheckCategory category,
    Severity severity = Severity.Ok,
    Exception? error = null,
    TimeSpan? delay = null) : IDiagnosticCheck
{
    public int Runs { get; private set; }

    public string Id => $"fake.{category}";

    public CheckCategory Category => category;

    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        Runs++;
        if (delay is { } d)
        {
            await Task.Delay(d, cancellationToken);
        }

        if (error is not null)
        {
            throw error;
        }

        return [Result(category, severity)];
    }

    public static CheckResult Result(CheckCategory category, Severity severity) =>
        new($"fake.{category}", category, severity, "T", "D", null, []);
}

/// <summary>
/// Проверка, которая «зависает» как синхронный вызов Windows: блокирует поток и не реагирует на токен,
/// пока тест её не отпустит. Считает вызовы и одновременные выполнения.
/// </summary>
internal sealed class HangingCheck(CheckCategory category, Exception? errorAfterRelease = null) : IDisposable
{
    private readonly ManualResetEventSlim _release = new(false);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _runs;
    private int _running;
    private int _maxConcurrent;

    public string Id => $"hanging.{category}";

    public CheckCategory Category => category;

    public int Runs => Volatile.Read(ref _runs);

    public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

    /// <summary>Завершается, когда начался первый вызов.</summary>
    public Task Started => _started.Task;

    public CancellationToken LastToken { get; private set; }

    public IDiagnosticCheck AsCheck() => new Adapter(this);

    public void Release() => _release.Set();

    public void Dispose()
    {
        _release.Set();
        _release.Dispose();
    }

    private IReadOnlyList<CheckResult> Run(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runs);
        var running = Interlocked.Increment(ref _running);
        InterlockedMax(ref _maxConcurrent, running);
        LastToken = cancellationToken;
        _started.TrySetResult();
        try
        {
            _release.Wait(CancellationToken.None); // токен намеренно не используется — как зависший вызов WMI
            if (errorAfterRelease is not null)
            {
                throw errorAfterRelease;
            }

            return [FakeCheck.Result(category, Severity.Ok)];
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private sealed class Adapter(HangingCheck owner) : IDiagnosticCheck
    {
        public string Id => owner.Id;

        public CheckCategory Category => owner.Category;

        public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken) =>
            Task.Run(() => owner.Run(cancellationToken), CancellationToken.None);
    }
}

/// <summary>Проверка, которая ждёт бесконечно, но честно реагирует на токен отмены.</summary>
internal sealed class CooperativeSlowCheck(CheckCategory category) : IDiagnosticCheck
{
    private int _runs;

    public string Id => $"slow.{category}";

    public CheckCategory Category => category;

    public int Runs => Volatile.Read(ref _runs);

    public CancellationToken LastToken { get; private set; }

    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runs);
        LastToken = cancellationToken;
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return [FakeCheck.Result(category, Severity.Ok)];
    }
}

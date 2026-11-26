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

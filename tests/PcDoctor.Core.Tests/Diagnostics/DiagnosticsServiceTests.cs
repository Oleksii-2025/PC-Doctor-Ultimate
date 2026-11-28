using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Tests.Fakes;

namespace PcDoctor.Core.Tests.Diagnostics;

public class DiagnosticsServiceTests
{
    private static DiagnosticsService Create(InMemoryReportRepository repository, params IDiagnosticCheck[] checks) =>
        new(checks, repository, TimeProvider.System, NullLogger<DiagnosticsService>.Instance);

    [Fact]
    public async Task Run_CollectsResults_ScoresAndSaves()
    {
        var repository = new InMemoryReportRepository();
        var service = Create(repository,
            new FakeCheck(CheckCategory.Cpu),
            new FakeCheck(CheckCategory.Memory, Severity.Warning));

        var report = await service.RunAsync();

        Assert.Equal(2, report.Results.Count);
        Assert.Equal(100 - HealthScoreCalculator.WarningPenalty, report.Score.Value);
        Assert.Same(report, Assert.Single(repository.Saved));
        Assert.Same(report, service.LatestReport);
        Assert.True(report.CompletedUtc >= report.StartedUtc);
    }

    [Fact]
    public async Task FailingCheck_IsIsolated_AndReportedAsNotCompleted()
    {
        var service = Create(new InMemoryReportRepository(),
            new FakeCheck(CheckCategory.Cpu, error: new InvalidOperationException("boom")),
            new FakeCheck(CheckCategory.Memory));

        var report = await service.RunAsync();

        // Сбой одной проверки не прерывает остальные, но и не даёт «хорошего состояния»:
        // «не выполнена» — предупреждение, оценка не выше 79.
        var failed = Assert.Single(report.Results, r => r.Category == CheckCategory.Cpu);
        Assert.Equal("Check_Failed_Title", failed.TitleKey);
        Assert.Equal(Severity.Warning, failed.Severity);
        Assert.Contains(report.Results, r => r.Category == CheckCategory.Memory && r.Severity == Severity.Ok);
        Assert.Equal(HealthScoreCalculator.MaxScoreWhenIncomplete, report.Score.Value);
        Assert.Contains(failed, report.Issues);
    }

    [Fact]
    public async Task AllFiveChecksNotCompleted_ReportIsNotGood_AndListsEveryCheck()
    {
        var service = Create(new InMemoryReportRepository(),
            [.. Enum.GetValues<CheckCategory>().Select(c => new FakeCheck(c, error: new TimeoutException()))]);

        var report = await service.RunAsync();

        Assert.Equal(5, report.Results.Count);
        Assert.All(report.Results, r => Assert.True(CheckResult.IsFailed(r)));
        Assert.Equal(60, report.Score.Value);
        Assert.NotEqual(Severity.Ok, report.Score.Severity);
        Assert.Equal(5, report.Issues.Count()); // главный экран покажет их в «Требует внимания»
        Assert.Equal(0, report.OkCount);
    }

    [Fact]
    public async Task AccessDenied_InCheck_DoesNotFailTheRun()
    {
        var service = Create(new InMemoryReportRepository(),
            new FakeCheck(CheckCategory.EventLog, error: new UnauthorizedAccessException()));

        var report = await service.RunAsync();

        Assert.Equal("Check_Failed_Title", Assert.Single(report.Results).TitleKey);
    }

    [Fact]
    public async Task SaveFailure_StillReturnsReport()
    {
        var repository = new InMemoryReportRepository { FailOnSave = true };
        var service = Create(repository, new FakeCheck(CheckCategory.Cpu));

        var report = await service.RunAsync();

        Assert.NotNull(report);
        Assert.Same(report, service.LatestReport);
    }

    [Fact]
    public async Task ConcurrentRuns_ShareOneExecution()
    {
        var check = new FakeCheck(CheckCategory.Cpu, delay: TimeSpan.FromMilliseconds(200));
        var service = Create(new InMemoryReportRepository(), check);

        var first = service.RunAsync();
        var second = service.RunAsync();
        Assert.True(service.IsRunning);

        Assert.Same(first, second);
        await first;
        Assert.Equal(1, check.Runs);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Run_RaisesStartedProgressAndCompleted()
    {
        var service = Create(new InMemoryReportRepository(), new FakeCheck(CheckCategory.Cpu), new FakeCheck(CheckCategory.Memory));
        var events = new List<string>();
        service.RunStarted += (_, _) => events.Add("started");
        service.ProgressChanged += (_, p) => events.Add($"progress {p.Completed}/{p.Total}");
        service.RunCompleted += (_, r) => events.Add(r is null ? "failed" : "completed");

        await service.RunAsync();

        Assert.Equal(["started", "progress 0/2", "progress 1/2", "progress 2/2", "completed"], events);
    }

    [Fact]
    public async Task LoadLatest_ReadsFromRepository()
    {
        var repository = new InMemoryReportRepository();
        var saved = new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(77), []);
        await repository.SaveAsync(saved);

        var loaded = await Create(repository).LoadLatestAsync();

        Assert.Same(saved, loaded);
    }
}

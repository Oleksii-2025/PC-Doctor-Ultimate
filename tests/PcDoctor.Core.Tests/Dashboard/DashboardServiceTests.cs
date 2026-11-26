using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Dashboard;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.SystemInfo;
using PcDoctor.Core.Tests.Fakes;

namespace PcDoctor.Core.Tests.Dashboard;

public class DashboardServiceTests
{
    private static readonly SystemOverview Overview =
        new("PC", "Windows 11 Pro", "10.0.26200.0", true, 8, TimeSpan.FromHours(1), 16L << 30, null);

    [Fact]
    public async Task GetSnapshot_HasNoReport_BeforeFirstCheck()
    {
        var diagnostics = new DiagnosticsService([], new InMemoryReportRepository(), TimeProvider.System, NullLogger<DiagnosticsService>.Instance);
        var service = new DashboardService(new StubProvider(Overview), diagnostics, NullLogger<DashboardService>.Instance);

        var snapshot = await service.GetSnapshotAsync();

        Assert.Same(Overview, snapshot.Overview);
        Assert.Null(snapshot.LatestReport);
    }

    [Fact]
    public async Task GetSnapshot_ReturnsSavedReport()
    {
        var repository = new InMemoryReportRepository();
        var saved = new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(90), []);
        await repository.SaveAsync(saved);
        var diagnostics = new DiagnosticsService([], repository, TimeProvider.System, NullLogger<DiagnosticsService>.Instance);
        var service = new DashboardService(new StubProvider(Overview), diagnostics, NullLogger<DashboardService>.Instance);

        var snapshot = await service.GetSnapshotAsync();

        Assert.Same(saved, snapshot.LatestReport);
    }

    private sealed class StubProvider(SystemOverview overview) : ISystemOverviewProvider
    {
        public Task<SystemOverview> GetOverviewAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(overview);
    }
}

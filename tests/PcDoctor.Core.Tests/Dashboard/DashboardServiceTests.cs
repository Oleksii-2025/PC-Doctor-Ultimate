using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Dashboard;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.SystemInfo;

namespace PcDoctor.Core.Tests.Dashboard;

public class DashboardServiceTests
{
    [Fact]
    public async Task GetSnapshot_ReturnsOverview_AndNoScoreBeforeFirstCheck()
    {
        var overview = new SystemOverview("PC", "Windows 11 Pro", "10.0.26200.0", true, 8, TimeSpan.FromHours(1), 16L << 30, null);
        var service = new DashboardService(new StubProvider(overview), NullLogger<DashboardService>.Instance);

        var snapshot = await service.GetSnapshotAsync();

        Assert.Same(overview, snapshot.Overview);
        Assert.Null(snapshot.HealthScore);
        Assert.Null(snapshot.LastCheckUtc);
    }

    private sealed class StubProvider(SystemOverview overview) : ISystemOverviewProvider
    {
        public Task<SystemOverview> GetOverviewAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(overview);
    }
}

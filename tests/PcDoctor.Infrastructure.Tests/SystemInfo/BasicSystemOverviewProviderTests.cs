using PcDoctor.Infrastructure.SystemInfo;

namespace PcDoctor.Infrastructure.Tests.SystemInfo;

public class BasicSystemOverviewProviderTests
{
    [Fact]
    public async Task GetOverview_ReturnsPlausibleValues()
    {
        var overview = await new BasicSystemOverviewProvider().GetOverviewAsync();

        Assert.False(string.IsNullOrWhiteSpace(overview.MachineName));
        Assert.StartsWith("Windows", overview.OsDescription, StringComparison.Ordinal);
        Assert.True(overview.LogicalProcessorCount > 0);
        Assert.True(overview.TotalMemoryBytes > 0);
        Assert.True(overview.Uptime > TimeSpan.Zero);
        Assert.NotNull(overview.SystemDrive);
        Assert.InRange(overview.SystemDrive.UsedPercent, 0, 100);
    }

    [Fact]
    public async Task GetOverview_ReportsWindows11_OnWindows11Builds()
    {
        var overview = await new BasicSystemOverviewProvider().GetOverviewAsync();

        if (Environment.OSVersion.Version.Build >= 22000)
        {
            Assert.Contains("Windows 11", overview.OsDescription, StringComparison.Ordinal);
        }
    }
}

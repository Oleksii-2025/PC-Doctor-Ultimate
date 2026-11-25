namespace PcDoctor.Infrastructure.Tests;

public class EnvironmentSmokeTests
{
    [Fact]
    public void Tests_RunOnWindows()
    {
        Assert.True(OperatingSystem.IsWindows());
    }
}

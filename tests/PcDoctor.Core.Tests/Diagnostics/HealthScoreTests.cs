using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Tests.Diagnostics;

public class HealthScoreTests
{
    [Theory]
    [InlineData(100, Severity.Ok)]
    [InlineData(80, Severity.Ok)]
    [InlineData(79, Severity.Warning)]
    [InlineData(50, Severity.Warning)]
    [InlineData(49, Severity.Critical)]
    [InlineData(0, Severity.Critical)]
    public void Severity_DependsOnThresholds(int value, Severity expected)
    {
        Assert.Equal(expected, new HealthScore(value).Severity);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Constructor_RejectsOutOfRangeValues(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HealthScore(value));
    }
}

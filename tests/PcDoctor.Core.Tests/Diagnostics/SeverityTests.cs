using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Tests.Diagnostics;

public class SeverityTests
{
    [Fact]
    public void Severity_IsOrderedFromOkToCritical()
    {
        Assert.True(Severity.Ok < Severity.Info);
        Assert.True(Severity.Info < Severity.Warning);
        Assert.True(Severity.Warning < Severity.Critical);
    }
}

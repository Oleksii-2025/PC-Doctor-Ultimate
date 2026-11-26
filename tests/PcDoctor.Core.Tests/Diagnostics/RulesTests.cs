using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.Core.Tests.Diagnostics;

public class CpuRulesTests
{
    [Theory]
    [InlineData(10, Severity.Ok)]
    [InlineData(84.9, Severity.Ok)]
    [InlineData(85, Severity.Warning)]
    [InlineData(100, Severity.Warning)]
    public void Evaluate_UsesThreshold_AndNeverCritical(double load, Severity expected)
    {
        var result = CpuRules.Evaluate(load, "CPU", []);

        Assert.Equal(expected, result.Severity);
        Assert.Equal(CheckCategory.Cpu, result.Category);
    }

    [Fact]
    public void Evaluate_MentionsTopProcesses_OnlyWhenPresent()
    {
        var withTop = CpuRules.Evaluate(50, null, [new ProcessLoad("chrome", 30), new ProcessLoad("code", 10)]);
        var withoutTop = CpuRules.Evaluate(50, null, []);

        Assert.Equal("Cpu_DetailWithTop", withTop.DetailKey);
        Assert.Equal("chrome, code", withTop.Values[1].Text);
        Assert.Equal("Cpu_Detail", withoutTop.DetailKey);
        Assert.Single(withoutTop.Values);
    }
}

public class MemoryRulesTests
{
    private const long Gb = 1L << 30;

    [Theory]
    [InlineData(16, 8, Severity.Ok)]
    [InlineData(16, 3, Severity.Warning)]     // 81 % занято
    [InlineData(16, 0.5, Severity.Critical)]
    public void Evaluate_ByUsedPercent(double totalGb, double availableGb, Severity expected)
    {
        var result = MemoryRules.Evaluate((long)(totalGb * Gb), (long)(availableGb * Gb));

        Assert.Equal(expected, result.Severity);
        Assert.Equal(expected == Severity.Ok, result.RecommendationKey is null);
    }

    [Fact]
    public void Evaluate_RejectsZeroTotal()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryRules.Evaluate(0, 0));
    }
}

public class DiskSpaceRulesTests
{
    private const long Gb = 1L << 30;

    [Theory]
    [InlineData(500, 200, false, Severity.Ok)]
    [InlineData(500, 70, false, Severity.Warning)]   // 14 %
    [InlineData(500, 20, false, Severity.Critical)]  // 4 %
    [InlineData(100, 18, true, Severity.Warning)]    // 18 %, но меньше 20 ГБ на системном диске
    [InlineData(100, 18, false, Severity.Ok)]        // тот же объём на несистемном диске — норма
    [InlineData(2000, 4, true, Severity.Critical)]   // меньше 5 ГБ на системном диске
    public void Evaluate_UsesPercentAndSystemDriveMinimums(long totalGb, long freeGb, bool isSystem, Severity expected)
    {
        var result = DiskSpaceRules.Evaluate("C:", totalGb * Gb, freeGb * Gb, isSystem);

        Assert.Equal(expected, result.Severity);
        Assert.Equal("C:", result.Subject);
    }

    [Fact]
    public void Evaluate_UnknownSize_IsInformational()
    {
        Assert.Equal(Severity.Info, DiskSpaceRules.Evaluate("X:", 0, 0, false).Severity);
    }
}

public class DriveHealthRulesTests
{
    private static PhysicalDriveInfo Drive(DriveHealthStatus health, bool predictsFailure = false, double? temp = null, double? wear = null) =>
        new("Disk", DriveMediaType.Ssd, "NVMe", 1L << 40, health, predictsFailure, temp, wear);

    [Theory]
    [InlineData(DriveHealthStatus.Healthy, Severity.Ok)]
    [InlineData(DriveHealthStatus.Warning, Severity.Warning)]
    [InlineData(DriveHealthStatus.Unhealthy, Severity.Critical)]
    [InlineData(DriveHealthStatus.Unknown, Severity.Info)]
    public void Evaluate_MapsWindowsHealthStatus(DriveHealthStatus health, Severity expected)
    {
        var results = DriveHealthRules.Evaluate(Drive(health));

        Assert.Single(results);
        Assert.Equal(expected, results[0].Severity);
    }

    [Fact]
    public void PredictedFailure_IsCritical_EvenIfReportedHealthy()
    {
        Assert.Equal(Severity.Critical, DriveHealthRules.Evaluate(Drive(DriveHealthStatus.Healthy, predictsFailure: true))[0].Severity);
    }

    [Fact]
    public void HighWearAndTemperature_AddSeparateResults()
    {
        var results = DriveHealthRules.Evaluate(Drive(DriveHealthStatus.Healthy, temp: 75, wear: 96));

        Assert.Equal(3, results.Count);
        Assert.Contains(results, r => r.TitleKey == "DriveWear_Title" && r.Severity == Severity.Critical);
        Assert.Contains(results, r => r.TitleKey == "DriveTemperature_Title" && r.Severity == Severity.Warning);
    }

    [Fact]
    public void NormalWearAndTemperature_AddNothing()
    {
        Assert.Single(DriveHealthRules.Evaluate(Drive(DriveHealthStatus.Healthy, temp: 40, wear: 5)));
    }
}

public class EventLogRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static EventLogEntry Sys(string provider, int id, int daysAgo = 1) =>
        new(EventLogRules.SystemLog, provider, id, Now.AddDays(-daysAgo));

    private static EventLogEntry App(string app, int daysAgo = 1) =>
        new(EventLogRules.ApplicationLog, "Application Error", 1000, Now.AddDays(-daysAgo), app);

    [Fact]
    public void NoEvents_IsOk()
    {
        var results = EventLogRules.Evaluate([], Now);

        Assert.Single(results);
        Assert.Equal(Severity.Ok, results[0].Severity);
    }

    [Fact]
    public void BlueScreen_IsCritical_WithCountAndLastTime()
    {
        var results = EventLogRules.Evaluate(
            [Sys("Microsoft-Windows-WER-SystemErrorReporting", 1001, 3), Sys("Microsoft-Windows-WER-SystemErrorReporting", 1001, 1)], Now);

        var bsod = Assert.Single(results, r => r.TitleKey == "Events_BlueScreen_Title");
        Assert.Equal(Severity.Critical, bsod.Severity);
        Assert.Equal(2, bsod.Values[0].Number);
        Assert.Equal(CheckValue.Time(Now.AddDays(-1)), bsod.Values[1]);
        Assert.DoesNotContain(results, r => r.TitleKey == "Events_Ok_Title");
    }

    [Fact]
    public void KnownSystemEvents_AreClassified()
    {
        var results = EventLogRules.Evaluate(
        [
            Sys("Microsoft-Windows-Kernel-Power", 41),
            Sys("disk", 7),
            Sys("Microsoft-Windows-WHEA-Logger", 17),
        ], Now);

        Assert.Contains(results, r => r.TitleKey == "Events_UnexpectedShutdown_Title" && r.Severity == Severity.Warning);
        Assert.Contains(results, r => r.TitleKey == "Events_DiskErrors_Title" && r.Severity == Severity.Critical);
        Assert.Contains(results, r => r.TitleKey == "Events_HardwareErrors_Title" && r.Severity == Severity.Warning);
    }

    [Fact]
    public void NoisyErrors_AreInformationalOnly()
    {
        var results = EventLogRules.Evaluate([Sys("DCOM", 10016), Sys("DCOM", 10016), Sys("Service Control Manager", 7000)], Now);

        Assert.Contains(results, r => r.TitleKey == "Events_Ok_Title");
        var other = Assert.Single(results, r => r.TitleKey == "Events_Other_Title");
        Assert.Equal(Severity.Info, other.Severity);
        Assert.Equal("DCOM (2), Service Control Manager (1)", other.Values[2].Text);
    }

    [Fact]
    public void AppCrashes_DoNotHideSystemOk_AndBecomeWarningWhenFrequent()
    {
        var few = EventLogRules.Evaluate([App("game.exe")], Now);
        var many = EventLogRules.Evaluate([.. Enumerable.Range(0, EventLogRules.AppCrashWarningCount).Select(_ => App("game.exe"))], Now);

        Assert.Contains(few, r => r.TitleKey == "Events_Ok_Title");
        Assert.Equal(Severity.Info, few.Single(r => r.TitleKey == "Events_AppCrashes_Title").Severity);
        Assert.Contains(many, r => r.TitleKey == "Events_Ok_Title");
        Assert.Equal(Severity.Warning, many.Single(r => r.TitleKey == "Events_AppCrashes_Title").Severity);
    }

    [Fact]
    public void EventsOutsideWindow_AreIgnored()
    {
        var results = EventLogRules.Evaluate([Sys("Microsoft-Windows-Kernel-Power", 41, EventLogRules.WindowDays + 1)], Now);

        Assert.Single(results);
        Assert.Equal(Severity.Ok, results[0].Severity);
    }
}

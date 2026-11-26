using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.App.Tests.Diagnostics;

[Collection(LocalizerTestGroup.Name)]
public class CheckResultFormatterTests
{
    private const long Gb = 1L << 30;

    [Fact]
    public void Format_FillsPlaceholders_InRussian()
    {
        var formatter = new CheckResultFormatter(Localizer.Instance);
        var result = DiskSpaceRules.Evaluate("C:", 100 * Gb, 3 * Gb, isSystemDrive: true);

        var item = formatter.Format(result);

        Assert.Equal("Диск почти заполнен", item.Title);
        Assert.Equal("Свободно 3 ГБ из 100 ГБ (3 %).", item.Detail.Replace(' ', ' '));
        Assert.Equal("C:", item.Subject);
        Assert.True(item.HasRecommendation);
        Assert.Equal("Критично", item.SeverityLabel);
    }

    [Fact]
    public void Format_SwitchesLanguage_ForSameStoredResult()
    {
        var localizer = Localizer.Instance;
        var formatter = new CheckResultFormatter(localizer);
        var result = MemoryRules.Evaluate(16 * Gb, 2 * Gb);
        try
        {
            localizer.SetLanguage("en-US");
            Assert.Equal("High memory usage", formatter.Format(result).Title);
            Assert.Equal("14 GB of 16 GB in use (88%).", formatter.Format(result).Detail);

            localizer.SetLanguage("fr-FR");
            Assert.Equal("Utilisation élevée de la mémoire", formatter.Format(result).Title);
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Fact]
    public void Format_TranslatesKeyValues()
    {
        var formatter = new CheckResultFormatter(Localizer.Instance);
        var result = DriveHealthRules.Evaluate(new PhysicalDriveInfo("KIOXIA", DriveMediaType.Unknown, "NVMe", 1L << 40, DriveHealthStatus.Healthy, false))[0];

        Assert.StartsWith("неизвестный тип, NVMe, 1 ТБ.", formatter.Format(result).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Group_OrdersByCategory_AndWorstFirst()
    {
        var formatter = new CheckResultFormatter(Localizer.Instance);
        CheckResult[] results =
        [
            DiskSpaceRules.Evaluate("D:", 100 * Gb, 50 * Gb, false),
            DiskSpaceRules.Evaluate("C:", 100 * Gb, 2 * Gb, true),
            CpuRules.Evaluate(10, null, []),
        ];

        var groups = formatter.Group(results);

        Assert.Equal([CheckCategory.Cpu, CheckCategory.Storage], groups.Select(g => g.Category));
        Assert.Equal(Severity.Critical, groups[1].WorstSeverity);
        Assert.Equal("C:", groups[1].Items[0].Subject);
    }

    [Fact]
    public void Group_PutsInformationalNotesLast()
    {
        var formatter = new CheckResultFormatter(Localizer.Instance);
        CheckResult[] results =
        [
            DriveHealthRules.CountersRequireElevation(),
            .. DriveHealthRules.Evaluate(new PhysicalDriveInfo("SSD", DriveMediaType.Ssd, "NVMe", Gb, DriveHealthStatus.Healthy, false)),
        ];

        var items = formatter.Group(results).Single().Items;

        Assert.Equal([Severity.Ok, Severity.Info], items.Select(i => i.Severity));
    }

    [Fact]
    public void AllResultKeys_ProducedByRules_ExistInResources()
    {
        var formatter = new CheckResultFormatter(Localizer.Instance);
        var now = DateTimeOffset.UtcNow;
        var all = new List<CheckResult>
        {
            CpuRules.Evaluate(10, null, []), CpuRules.Evaluate(95, null, []),
            MemoryRules.Evaluate(100, 50), MemoryRules.Evaluate(100, 15), MemoryRules.Evaluate(100, 1),
            DiskSpaceRules.Evaluate("C:", 100 * Gb, 50 * Gb, false), DiskSpaceRules.Evaluate("C:", 100 * Gb, 10 * Gb, false),
            DiskSpaceRules.Evaluate("C:", 100 * Gb, 1 * Gb, false), DiskSpaceRules.Unavailable("C:"),
            DriveHealthRules.Unavailable(), DriveHealthRules.CountersRequireElevation(),
            EventLogRules.Unavailable(EventLogRules.SystemLog), EventLogRules.Unavailable(EventLogRules.ApplicationLog),
            CheckResult.Failed("x", CheckCategory.DriveHealth),
        };
        foreach (var health in Enum.GetValues<DriveHealthStatus>())
        {
            foreach (var media in Enum.GetValues<DriveMediaType>())
            {
                all.AddRange(DriveHealthRules.Evaluate(new PhysicalDriveInfo("D", media, "NVMe", Gb, health, false, 90, 99)));
            }
        }

        all.AddRange(EventLogRules.Evaluate(
        [
            new(EventLogRules.SystemLog, "Microsoft-Windows-WER-SystemErrorReporting", 1001, now),
            new(EventLogRules.SystemLog, "Microsoft-Windows-Kernel-Power", 41, now),
            new(EventLogRules.SystemLog, "disk", 7, now),
            new(EventLogRules.SystemLog, "Microsoft-Windows-WHEA-Logger", 1, now),
            new(EventLogRules.SystemLog, "Other", 1, now),
            new(EventLogRules.ApplicationLog, "Application Error", 1000, now, "app.exe"),
        ], now));
        all.AddRange(EventLogRules.Evaluate([], now));

        foreach (var item in all.Select(formatter.Format))
        {
            Assert.DoesNotContain("[", item.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("[", item.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("{", item.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("[", item.Recommendation ?? string.Empty, StringComparison.Ordinal);
        }
    }
}

using System.Text.RegularExpressions;
using System.Xml.Linq;
using PcDoctor.App.Localization;

namespace PcDoctor.App.Tests.Localization;

[Collection(LocalizerTestGroup.Name)]
public partial class LocalizationTests
{
    private static readonly string ResourcesDirectory = Path.Combine(RepositoryFiles.AppProjectDirectory, "Resources");

    private static readonly string[] RefreshKeys = ["Dashboard_Refresh", "Startup_Refresh", "History_Refresh", "ActionLog_Refresh"];

    public static TheoryData<string> TranslationFiles => new() { "Strings.en.resx", "Strings.fr.resx" };

    [Theory]
    [MemberData(nameof(TranslationFiles))]
    public void Translation_HasExactlyTheSameKeys_AsRussian(string file)
    {
        var russian = ReadResx("Strings.resx");
        var translation = ReadResx(file);

        Assert.Empty(russian.Keys.Except(translation.Keys));
        Assert.Empty(translation.Keys.Except(russian.Keys));
    }

    [Theory]
    [MemberData(nameof(TranslationFiles))]
    public void Translation_KeepsFormatPlaceholders(string file)
    {
        var russian = ReadResx("Strings.resx");
        var translation = ReadResx(file);

        foreach (var (key, value) in russian)
        {
            Assert.True(
                Placeholders(value).SetEquals(Placeholders(translation[key])),
                $"{file}: placeholders differ for key '{key}'");
        }
    }

    [Fact]
    public void AllValues_AreNotEmpty()
    {
        foreach (var file in new[] { "Strings.resx", "Strings.en.resx", "Strings.fr.resx" })
        {
            foreach (var (key, value) in ReadResx(file))
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"{file}: empty value for '{key}'");
            }
        }
    }

    [Fact]
    public void AllKeysUsedInXaml_ExistInResources()
    {
        var keys = ReadResx("Strings.resx").Keys.ToHashSet();
        var used = Directory
            .EnumerateFiles(RepositoryFiles.AppProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .SelectMany(f => LocKeyRegex().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)));

        foreach (var (file, key) in used)
        {
            Assert.True(keys.Contains(key), $"{file}: unknown localization key '{key}'");
        }
    }

    [Fact]
    public void AllKeysUsedInCode_ExistInResources()
    {
        var keys = ReadResx("Strings.resx").Keys.ToHashSet();
        var used = Directory
            .EnumerateFiles(RepositoryFiles.AppProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => CodeKeyRegex().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)))
            .ToList();

        Assert.NotEmpty(used);
        foreach (var (file, key) in used)
        {
            Assert.True(keys.Contains(key), $"{file}: unknown localization key '{key}'");
        }

        // Ключи, собираемые динамически
        foreach (var theme in Enum.GetNames<PcDoctor.App.Services.AppTheme>())
        {
            Assert.Contains($"Settings_Theme_{theme}", keys);
        }

        foreach (var category in Enum.GetNames<PcDoctor.Core.Cleanup.CleanupCategory>())
        {
            Assert.Contains($"CleanupCategory_{category}", keys);
            Assert.Contains($"CleanupCategory_{category}_Description", keys);
        }

        foreach (var reason in Enum.GetNames<PcDoctor.Core.Cleanup.SkipReason>())
        {
            Assert.Contains($"Skip_{reason}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Core.Startup.StartupSource>())
        {
            Assert.Contains($"StartupSource_{name}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Core.Startup.StartupWarning>())
        {
            Assert.Contains($"StartupWarning_{name}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Core.Startup.StartupProtection>())
        {
            Assert.Contains($"StartupProtection_{name}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Core.Startup.StartupChangeStatus>())
        {
            Assert.Contains($"StartupChangeStatus_{name}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Core.Reports.ReportExportStatus>())
        {
            Assert.Contains($"ReportExportStatus_{name}", keys);
        }

        // Журнал действий: категории, действия, результаты, причины и статусы экспорта.
        foreach (var category in PcDoctor.App.ActionLog.ActionLogTextFormatter.KnownCategories)
        {
            Assert.Contains($"ActionLogCategory_{category}", keys);
            foreach (var action in PcDoctor.App.ActionLog.ActionLogTextFormatter.KnownActions[category])
            {
                Assert.Contains($"ActionLogAction_{category}_{action}", keys);
            }
        }

        foreach (var outcome in PcDoctor.App.ActionLog.ActionLogTextFormatter.KnownOutcomes)
        {
            Assert.Contains($"ActionLogOutcome_{outcome}", keys);
        }

        foreach (var reason in PcDoctor.App.ActionLog.ActionLogTextFormatter.KnownReasons)
        {
            Assert.Contains($"ActionLogReason_{reason}", keys);
        }

        foreach (var name in Enum.GetNames<PcDoctor.Application.ActionLog.ActionLogExportStatus>())
        {
            Assert.Contains($"ActionLogExportStatus_{name}", keys);
        }
    }

    [Fact]
    public void ActionLogReasons_CoverEveryFailureTheServicesRecord()
    {
        // Причины пишут экспорт PDF (статусы ReportExportStatus) и экспорт CSV/очистка журнала.
        var recorded = Enum.GetNames<PcDoctor.Core.Reports.ReportExportStatus>()
            .Concat(Enum.GetNames<PcDoctor.Application.ActionLog.ActionLogExportStatus>())
            .Except(["Success", "OverwriteNotConfirmed", "Cancelled"])
            .Append("Error");

        Assert.Empty(recorded.Except(PcDoctor.App.ActionLog.ActionLogTextFormatter.KnownReasons));
    }

    [Theory]
    [InlineData("ru-RU", "Главная")]
    [InlineData("en-US", "Home")]
    [InlineData("fr-FR", "Accueil")]
    public void Localizer_ReturnsCompiledTranslation(string language, string expected)
    {
        var localizer = Localizer.Instance;
        try
        {
            localizer.SetLanguage(language);
            Assert.Equal(expected, localizer["Nav_Dashboard"]);
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Theory]
    [InlineData("ru-RU", "Обновить сведения", "Обновить список", "Обновить список", "Обновить журнал")]
    [InlineData("en-US", "Refresh info", "Refresh list", "Refresh list", "Refresh log")]
    [InlineData("fr-FR", "Actualiser les infos", "Actualiser la liste", "Actualiser la liste", "Actualiser le journal")]
    public void RefreshButtons_SayWhatTheyReload(string language, string dashboard, string startup, string history, string actionLog)
    {
        var localizer = Localizer.Instance;
        try
        {
            localizer.SetLanguage(language);
            Assert.Equal(
                [dashboard, startup, history, actionLog],
                RefreshKeys.Select(k => localizer[k]));
            foreach (var key in RefreshKeys.Select(k => k + "_Hint"))
            {
                Assert.False(localizer[key].StartsWith('['), $"{language}: missing {key}");
            }
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Fact]
    public void RefreshButtons_HaveTooltips()
    {
        foreach (var page in RefreshKeys.Select(k => k[..k.IndexOf('_', StringComparison.Ordinal)]))
        {
            var xaml = File.ReadAllText(Path.Combine(RepositoryFiles.AppProjectDirectory, "Views", $"{page}View.xaml"));
            Assert.Contains($"Content=\"{{l:Loc {page}_Refresh}}\" ToolTip=\"{{l:Loc {page}_Refresh_Hint}}\"", xaml, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("ru-RU", 1536L * 1024 * 1024, "1,5 ГБ")]
    [InlineData("en-US", 1536L * 1024 * 1024, "1.5 GB")]
    [InlineData("fr-FR", 512L * 1024 * 1024 * 1024, "512 Go")]
    public void FormatBytes_UsesLocalizedUnits(string language, long bytes, string expected)
    {
        var localizer = Localizer.Instance;
        try
        {
            localizer.SetLanguage(language);
            Assert.Equal(expected, localizer.FormatBytes(bytes));
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    private static Dictionary<string, string> ReadResx(string file) =>
        XDocument.Load(Path.Combine(ResourcesDirectory, file))
            .Root!
            .Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static HashSet<string> Placeholders(string value) =>
        [.. PlaceholderRegex().Matches(value).Select(m => m.Value)];

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\{l:Loc\s+([A-Za-z0-9_]+)\}")]
    private static partial Regex LocKeyRegex();

    // loc["Key"], _localizer["Key"], Localizer.Instance["Key"], loc.Format("Key", ...), а также ключи
    // внутри switch-выражений индексатора: "Score_Good" и т.п. — по префиксам разделов.
    [GeneratedRegex(@"(?:\[|Format\(|=>\s*|,\s*|\(\s*|\?\s*|:\s*)""((?:App|Nav|Dashboard|Score|Uptime|Unit|Settings|Error|Common|Cleanup|Diagnostics|Startup|StartupResult|History|Report|Duration|Monitoring|ActionLog|ActionLogExportStatus)_[A-Za-z0-9_]+)""")]
    private static partial Regex CodeKeyRegex();
}

namespace PcDoctor.Core.Diagnostics.Rules;

/// <summary>
/// Запись журнала событий Windows (уровень «Критическая» или «Ошибка»).
/// </summary>
/// <param name="Detail">Первый параметр события: для сбоев приложений — имя программы.</param>
public sealed record EventLogEntry(
    string LogName,
    string ProviderName,
    int EventId,
    DateTimeOffset TimeCreatedUtc,
    string? Detail = null);

/// <summary>
/// Анализ ошибок из журналов «Система» и «Приложение» за последние <see cref="WindowDays"/> дней.
/// <para>
/// В журнале Windows почти всегда есть «шумные» ошибки, которые не влияют на работу
/// (например, DCOM 10016). Поэтому оценку снижают только известные значимые события:
/// синие экраны, неожиданные выключения, ошибки дисков и оборудования.
/// Остальные ошибки показываются как информация.
/// </para>
/// </summary>
public static class EventLogRules
{
    public const string CheckId = "events.system";
    public const int WindowDays = 7;
    public const string SystemLog = "System";
    public const string ApplicationLog = "Application";

    /// <summary>Сбоев приложений за период, начиная с которого это предупреждение.</summary>
    public const int AppCrashWarningCount = 20;

    private const int TopCount = 3;

    private static readonly (string Provider, int[] Ids)[] BlueScreenEvents =
    [
        ("Microsoft-Windows-WER-SystemErrorReporting", [1001]),
        ("BugCheck", [1001]),
    ];

    private static readonly (string Provider, int[] Ids)[] UnexpectedShutdownEvents =
    [
        ("Microsoft-Windows-Kernel-Power", [41]),
    ];

    private static readonly (string Provider, int[] Ids)[] DiskErrorEvents =
    [
        ("disk", [7, 11, 51]),
        ("Ntfs", [55, 137]),
        ("Microsoft-Windows-Ntfs", [55, 137]),
    ];

    private static readonly (string Provider, int[] Ids)[] AppCrashEvents =
    [
        ("Application Error", [1000]),
        ("Application Hang", [1002]),
    ];

    private const string HardwareErrorProvider = "Microsoft-Windows-WHEA-Logger";

    public static IReadOnlyList<CheckResult> Evaluate(IReadOnlyList<EventLogEntry> entries, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var since = nowUtc.AddDays(-WindowDays);
        var recent = entries.Where(e => e.TimeCreatedUtc >= since).ToList();
        var system = recent.Where(e => e.LogName == SystemLog).ToList();
        var apps = recent.Where(e => e.LogName == ApplicationLog).ToList();

        var results = new List<CheckResult>();
        var systemIssues = new List<CheckResult>();

        var blueScreens = system.Where(e => Matches(e, BlueScreenEvents)).ToList();
        var shutdowns = system.Where(e => Matches(e, UnexpectedShutdownEvents)).ToList();
        var diskErrors = system.Where(e => Matches(e, DiskErrorEvents)).ToList();
        var hardware = system.Where(e => string.Equals(e.ProviderName, HardwareErrorProvider, StringComparison.OrdinalIgnoreCase)).ToList();

        AddGroup(systemIssues, blueScreens, Severity.Critical, "Events_BlueScreen");
        AddGroup(systemIssues, diskErrors, Severity.Critical, "Events_DiskErrors");
        AddGroup(systemIssues, hardware, Severity.Warning, "Events_HardwareErrors");
        AddGroup(systemIssues, shutdowns, Severity.Warning, "Events_UnexpectedShutdown");

        // «Серьёзных системных ошибок нет» зависит только от значимых системных событий,
        // а не от сбоев отдельных программ.
        if (systemIssues.Count == 0)
        {
            results.Add(new CheckResult(CheckId, CheckCategory.EventLog, Severity.Ok,
                "Events_Ok_Title", "Events_Ok_Detail", null,
                [CheckValue.Count(WindowDays)]));
        }

        results.AddRange(systemIssues);

        var crashes = apps.Where(e => Matches(e, AppCrashEvents)).ToList();
        if (crashes.Count > 0)
        {
            results.Add(new CheckResult(CheckId, CheckCategory.EventLog,
                crashes.Count >= AppCrashWarningCount ? Severity.Warning : Severity.Info,
                "Events_AppCrashes_Title", "Events_AppCrashes_Detail", "Events_AppCrashes_Recommendation",
                [CheckValue.Count(WindowDays), CheckValue.Count(crashes.Count), TopNames(crashes.Select(c => c.Detail))]));
        }

        var known = blueScreens.Concat(shutdowns).Concat(diskErrors).Concat(hardware).ToHashSet();
        var other = system.Where(e => !known.Contains(e)).ToList();

        if (other.Count > 0)
        {
            results.Add(new CheckResult(CheckId, CheckCategory.EventLog, Severity.Info,
                "Events_Other_Title", "Events_Other_Detail", "Events_Other_Recommendation",
                [CheckValue.Count(WindowDays), CheckValue.Count(other.Count), TopNames(other.Select(e => e.ProviderName))]));
        }

        return results;
    }

    /// <summary>Журнал прочитать не удалось (нет доступа или служба журнала недоступна).</summary>
    public static CheckResult Unavailable(string logName) =>
        new(CheckId, CheckCategory.EventLog, Severity.Info,
            "Events_Unavailable_Title", "Events_Unavailable_Detail", null,
            [CheckValue.Key($"LogName_{logName}")]);

    private static void AddGroup(List<CheckResult> results, List<EventLogEntry> group, Severity severity, string prefix)
    {
        if (group.Count == 0)
        {
            return;
        }

        var last = group.Max(e => e.TimeCreatedUtc);
        results.Add(new CheckResult(CheckId, CheckCategory.EventLog, severity,
            $"{prefix}_Title", $"{prefix}_Detail", $"{prefix}_Recommendation",
            [CheckValue.Count(group.Count), CheckValue.Time(last)]));
    }

    private static bool Matches(EventLogEntry entry, (string Provider, int[] Ids)[] patterns) =>
        patterns.Any(p =>
            string.Equals(p.Provider, entry.ProviderName, StringComparison.OrdinalIgnoreCase)
            && p.Ids.Contains(entry.EventId));

    private static CheckValue TopNames(IEnumerable<string?> names)
    {
        var top = names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(TopCount)
            .Select(g => $"{g.Key} ({g.Count()})")
            .ToList();

        return top.Count == 0 ? CheckValue.Key("Common_NoData") : CheckValue.Plain(string.Join(", ", top));
    }
}

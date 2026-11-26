using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Reports;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.App.ViewModels;

/// <summary>Запись истории в списке: дата, оценка, состояние, количество проблем, длительность.</summary>
public sealed class HistoryItemViewModel
{
    public HistoryItemViewModel(StoredDiagnosticRun run, Localizer localizer, CheckResultFormatter formatter)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(formatter);
        Run = run;
        var report = run.Report;

        DateText = formatter.FormatTime(report.CompletedUtc);
        CompletedTicks = report.CompletedUtc.UtcTicks;
        Score = report.Score.Value;
        ScoreText = Score.ToString(localizer.Culture);
        Severity = report.Score.Severity;
        StatusText = localizer[ReportContentBuilder.StatusKey(Severity)];
        IssuesText = report.IssueCount == 0 ? localizer["History_IssuesNone"] : localizer.Format("History_Issues", report.IssueCount);
        SummaryText = localizer.Format("Diagnostics_Summary", report.CriticalCount, report.WarningCount, report.OkCount);
        DurationText = localizer.Format("History_Duration", ReportContentBuilder.FormatDuration(report.Duration, localizer));
        HasReport = run.ReportPath is { } path && File.Exists(path);

        // Поиск: дата и названия обнаруженных проблем на текущем языке.
        _searchText = string.Join(' ', [DateText, StatusText, .. report.Issues.Select(i => localizer[i.TitleKey])]);
    }

    private readonly string _searchText;

    public StoredDiagnosticRun Run { get; }

    public long Id => Run.Id;

    public string DateText { get; }

    public long CompletedTicks { get; }

    public int Score { get; }

    public string ScoreText { get; }

    public Severity Severity { get; }

    public string StatusText { get; }

    public string IssuesText { get; }

    public string SummaryText { get; }

    public string DurationText { get; }

    /// <summary>Ранее созданный PDF существует на диске.</summary>
    public bool HasReport { get; }

    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query) || _searchText.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase);
}

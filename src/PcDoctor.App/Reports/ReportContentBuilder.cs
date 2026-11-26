using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Reports;

namespace PcDoctor.App.Reports;

/// <summary>
/// Содержимое PDF-отчёта на языке интерфейса — только из сохранённых данных проверки
/// (оценка, время и результаты на момент проверки). Текущее состояние компьютера не читается.
/// Отчёт содержит только результаты проверок — никаких паролей, токенов и настроек.
/// </summary>
public sealed class ReportContentBuilder(Localizer localizer, CheckResultFormatter formatter) : IReportContentBuilder
{
    public ReportDocument Build(StoredDiagnosticRun run, DateTimeOffset generatedUtc)
    {
        ArgumentNullException.ThrowIfNull(run);
        var loc = localizer;
        var report = run.Report;
        var checkedAt = formatter.FormatTime(report.CompletedUtc);
        var generated = formatter.FormatTime(generatedUtc);

        string Label(string key) => loc.Format("Report_Label", loc[key]);

        IReadOnlyList<ReportField> summary =
        [
            new(Label("Report_Field_CheckedAt"), checkedAt),
            new(Label("Report_Field_Duration"), FormatDuration(report.Duration, loc)),
            new(Label("Report_Field_Results"), loc.Format("Diagnostics_Summary", report.CriticalCount, report.WarningCount, report.OkCount)),
            new(Label("Report_Field_Generated"), generated),
        ];

        var sections = new List<ReportSection>();
        string[] resultColumns = [loc["Report_Col_Status"], loc["Report_Col_Check"], loc["Report_Col_Details"]];
        foreach (var group in formatter.Group(report.Results))
        {
            sections.Add(new ReportSection(group.Title, resultColumns,
                [.. group.Items.Select(i => new ReportRow(i.Severity, [i.SeverityLabel, TitleWithSubject(i), i.Detail]))]));
        }

        var issues = report.Issues.Select(formatter.Format).ToList();
        sections.Add(new ReportSection(
            loc["Report_Issues_Title"],
            [loc["Report_Col_Status"], loc["Report_Col_Problem"], loc["Report_Col_Recommendation"]],
            [.. issues.Select(i => new ReportRow(i.Severity, [i.SeverityLabel, $"{TitleWithSubject(i)}\n{i.Detail}", i.Recommendation ?? string.Empty]))],
            issues.Count == 0 ? loc["Report_Issues_None"] : null));

        return new ReportDocument(
            ApplicationName: loc["App_Title"],
            Title: loc["Report_Title"],
            Subtitle: loc.Format("Report_Subtitle", checkedAt),
            Score: report.Score.Value,
            ScoreStatus: loc[StatusKey(report.Score.Severity)],
            ScoreSeverity: report.Score.Severity,
            Summary: summary,
            Note: loc["Report_Note"],
            Sections: sections,
            FooterText: loc.Format("Report_Footer", generated),
            PageLabelFormat: loc["Report_Page"],
            CultureName: loc.Culture.Name);
    }

    public static string StatusKey(Severity severity) => severity switch
    {
        Severity.Ok or Severity.Info => "Score_Good",
        Severity.Warning => "Score_Attention",
        _ => "Score_Critical",
    };

    public static string FormatDuration(TimeSpan duration, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return duration.TotalSeconds < 60
            ? localizer.Format("Duration_Seconds", duration.TotalSeconds.ToString("0.0", localizer.Culture))
            : localizer.Format("Duration_Minutes", (int)duration.TotalMinutes, duration.Seconds);
    }

    private static string TitleWithSubject(ResultItem item) =>
        item.HasSubject ? $"{item.Title}\n{item.Subject}" : item.Title;
}

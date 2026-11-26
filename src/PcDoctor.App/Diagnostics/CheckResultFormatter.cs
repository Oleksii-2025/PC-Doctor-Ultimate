using System.Globalization;
using PcDoctor.App.Localization;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.App.Diagnostics;

/// <summary>Результат проверки, готовый к отображению на текущем языке.</summary>
public sealed record ResultItem(
    Severity Severity,
    string SeverityLabel,
    string Title,
    string? Subject,
    string Detail,
    string? Recommendation)
{
    public bool HasSubject => !string.IsNullOrWhiteSpace(Subject);

    public bool HasRecommendation => !string.IsNullOrWhiteSpace(Recommendation);
}

/// <summary>Группа результатов одной категории.</summary>
public sealed record ResultGroup(CheckCategory Category, string Title, string Glyph, Severity WorstSeverity, IReadOnlyList<ResultItem> Items);

/// <summary>
/// Превращает нейтральные результаты проверок (ключи + значения) в текст на языке интерфейса.
/// </summary>
public sealed class CheckResultFormatter(Localizer localizer)
{
    public static string GlyphFor(CheckCategory category) => category switch
    {
        CheckCategory.Cpu => "",
        CheckCategory.Memory => "",
        CheckCategory.Storage => "",
        CheckCategory.DriveHealth => "",
        CheckCategory.EventLog => "",
        _ => "",
    };

    public ResultItem Format(CheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new ResultItem(
            result.Severity,
            localizer[$"Severity_{result.Severity}"],
            localizer[result.TitleKey],
            result.Subject,
            FormatText(result.DetailKey, result.Values),
            result.RecommendationKey is null ? null : FormatText(result.RecommendationKey, result.Values));
    }

    /// <summary>
    /// Группы по категориям; внутри — критичные, предупреждения, «в норме»,
    /// а информационные примечания (например, «нет доступа к температуре») — в конце.
    /// </summary>
    public IReadOnlyList<ResultGroup> Group(IEnumerable<CheckResult> results) =>
        [.. results
            .GroupBy(r => r.Category)
            .OrderBy(g => g.Key)
            .Select(g => new ResultGroup(
                g.Key,
                localizer[$"Category_{g.Key}"],
                GlyphFor(g.Key),
                g.Max(r => r.Severity),
                [.. g.OrderBy(r => DisplayRank(r.Severity)).Select(Format)]))];

    private static int DisplayRank(Severity severity) => severity switch
    {
        Severity.Critical => 0,
        Severity.Warning => 1,
        Severity.Ok => 2,
        _ => 3,
    };

    public string FormatTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("g", localizer.Culture);

    private string FormatText(string key, IReadOnlyList<CheckValue> values)
    {
        var template = localizer[key];
        try
        {
            return string.Format(localizer.Culture, template, [.. values.Select(FormatValue)]);
        }
        catch (FormatException)
        {
            return template; // Несовпадение плейсхолдеров не должно ломать отображение.
        }
    }

    private object FormatValue(CheckValue value) => value.Kind switch
    {
        CheckValueKind.Percent => (value.Number / 100).ToString("P0", localizer.Culture),
        CheckValueKind.Bytes => localizer.FormatBytes((long)value.Number),
        CheckValueKind.Count => ((long)value.Number).ToString("N0", localizer.Culture),
        CheckValueKind.Celsius => $"{value.Number.ToString("0", localizer.Culture)} °C",
        CheckValueKind.TextKey => localizer[value.Text ?? string.Empty],
        CheckValueKind.Time when DateTimeOffset.TryParse(value.Text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            => FormatTime(time),
        _ => value.Text ?? string.Empty,
    };
}

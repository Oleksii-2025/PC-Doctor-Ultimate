using System.Globalization;
using PcDoctor.App.Localization;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.ActionLog;

namespace PcDoctor.App.ActionLog;

/// <summary>
/// CSV на языке интерфейса: те же подписи и значения, что на странице. Разделитель выбирается
/// по культуре интерфейса; экранирование, защита от формул и маскировка — в <see cref="ActionLogCsvWriter"/>.
/// </summary>
public sealed class LocalizedActionLogCsvFormat : IActionLogCsvFormat
{
    private readonly ActionLogTextFormatter _formatter;

    public LocalizedActionLogCsvFormat(Localizer localizer, ActionLogTextFormatter formatter)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        _formatter = formatter;
        Culture = localizer.Culture;
        Headers =
        [
            localizer["ActionLog_Col_Number"],
            localizer["ActionLog_Col_Time"],
            localizer["ActionLog_Col_Category"],
            localizer["ActionLog_Col_Action"],
            localizer["ActionLog_Col_Target"],
            localizer["ActionLog_Col_Outcome"],
            localizer["ActionLog_Col_Details"],
        ];
    }

    public CultureInfo Culture { get; }

    public IReadOnlyList<string> Headers { get; }

    public IReadOnlyList<string?> FormatRow(ActionLogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return
        [
            record.Id.ToString(CultureInfo.InvariantCulture),
            _formatter.Time(record.TimestampUtc),
            _formatter.Category(record.Category),
            _formatter.Action(record.Category, record.Action),
            _formatter.Target(record),
            _formatter.Outcome(record.Outcome),
            _formatter.DetailsSummary(record),
        ];
    }
}

using System.Globalization;
using PcDoctor.App.ActionLog;
using PcDoctor.Core.ActionLog;

namespace PcDoctor.App.ViewModels;

/// <summary>Строка журнала действий на странице: тексты на текущем языке, исходная запись — для экспорта.</summary>
public sealed class ActionLogItemViewModel
{
    private readonly string _searchText;

    public ActionLogItemViewModel(ActionLogRecord record, ActionLogTextFormatter formatter)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(formatter);
        Record = record;
        TimeText = formatter.Time(record.TimestampUtc);
        CategoryText = formatter.Category(record.Category);
        ActionText = formatter.Action(record.Category, record.Action);
        TargetText = formatter.Target(record);
        OutcomeText = formatter.Outcome(record.Outcome);
        DetailFields = formatter.Details(record);
        DetailsText = formatter.DetailsSummary(record);

        // Поиск — по тому, что видит пользователь, и по исходным кодам.
        _searchText = string.Join('\n',
            TimeText, CategoryText, ActionText, TargetText, OutcomeText, DetailsText,
            record.Category, record.Action, record.Outcome, record.Id.ToString(CultureInfo.InvariantCulture));
    }

    public ActionLogRecord Record { get; }

    public long Id => Record.Id;

    /// <summary>Время для сортировки; записи без времени — в конце при сортировке «сначала новые».</summary>
    public long TimeTicks => Record.TimestampUtc?.UtcTicks ?? 0;

    public string Outcome => Record.Outcome;

    /// <summary>Порядок при сортировке по результату: сначала ошибки, затем отменённые, затем успешные.</summary>
    public int OutcomeRank => Record.Outcome switch
    {
        ActionLogOutcomes.Failed => 0,
        ActionLogOutcomes.Cancelled => 1,
        ActionLogOutcomes.Completed => 2,
        _ => 3,
    };

    public bool IsFailed => Record.Outcome == ActionLogOutcomes.Failed;

    public bool IsCancelled => Record.Outcome == ActionLogOutcomes.Cancelled;

    public string TimeText { get; }

    public string CategoryText { get; }

    public string ActionText { get; }

    public string TargetText { get; }

    public string OutcomeText { get; }

    public string DetailsText { get; }

    public IReadOnlyList<ActionLogField> DetailFields { get; }

    public bool Matches(string? search, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return string.IsNullOrWhiteSpace(search)
            || culture.CompareInfo.IndexOf(_searchText, search.Trim(), CompareOptions.IgnoreCase) >= 0;
    }
}

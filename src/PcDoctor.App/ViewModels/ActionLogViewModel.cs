using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.ActionLog;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.ActionLog;

namespace PcDoctor.App.ViewModels;

public enum ActionLogPeriod
{
    All,
    Today,
    Last7Days,
    Last30Days,
}

public enum ActionLogSort
{
    Newest,
    Oldest,
    Category,
    Outcome,
}

/// <summary>
/// Раздел «Журнал действий»: изменяющие действия приложения (очистка, автозагрузка, удаление
/// проверок, отчёты, сам журнал). Это не история проверок — проверки здесь не показываются.
/// Фильтры по категории, результату и периоду применяются в базе; поиск и сортировка — по
/// загруженным записям на языке интерфейса. Экспорт CSV выгружает ровно то, что видно на странице.
/// </summary>
public sealed partial class ActionLogViewModel : ObservableObject, INavigationAware
{
    private const string AllValue = "";

    private readonly IActionLogService _service;
    private readonly Localizer _localizer;
    private readonly ActionLogTextFormatter _formatter;
    private readonly IFileDialogService _dialogs;
    private readonly TimeProvider _time;
    private readonly ILogger<ActionLogViewModel> _logger;
    private ActionLogPage _page = new([], 0);
    private bool _loaded;
    private bool _opened;
    private bool _suppressReload;
    private int _loadVersion;

    public ActionLogViewModel(
        IActionLogService service,
        Localizer localizer,
        ActionLogTextFormatter formatter,
        IFileDialogService dialogs,
        TimeProvider time,
        ILogger<ActionLogViewModel> logger)
    {
        _service = service;
        _localizer = localizer;
        _formatter = formatter;
        _dialogs = dialogs;
        _time = time;
        _logger = logger;

        View = (ListCollectionView)CollectionViewSource.GetDefaultView(Items);
        View.Filter = item => item is ActionLogItemViewModel entry && entry.Matches(SearchText, _localizer.Culture);
        _suppressReload = true;
        BuildOptions();
        SelectedCategory = Categories[0];
        SelectedOutcome = Outcomes[0];
        SelectedPeriod = Periods[0];
        SelectedSort = Sorts[0];
        _suppressReload = false;
        ApplySort();

        localizer.CultureChanged += (_, _) =>
        {
            // Список привязан к потоку интерфейса — обновляем его только там.
            if (!View.Dispatcher.CheckAccess())
            {
                View.Dispatcher.BeginInvoke(ApplyCulture);
                return;
            }

            ApplyCulture();
        };
    }

    public ObservableCollection<ActionLogItemViewModel> Items { get; } = [];

    public ListCollectionView View { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<string>> Categories { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<string>> Outcomes { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<ActionLogPeriod>> Periods { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<ActionLogSort>> Sorts { get; private set; } = [];

    [ObservableProperty]
    public partial ListOption<string> SelectedCategory { get; set; }

    [ObservableProperty]
    public partial ListOption<string> SelectedOutcome { get; set; }

    [ObservableProperty]
    public partial ListOption<ActionLogPeriod> SelectedPeriod { get; set; }

    [ObservableProperty]
    public partial ListOption<ActionLogSort> SelectedSort { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(ExportCommand), nameof(RequestClearCommand), nameof(ConfirmClearCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Сколько записей видно после поиска.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial int VisibleCount { get; private set; }

    [ObservableProperty]
    public partial string CountText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyText))]
    public partial string EmptyText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTruncation))]
    public partial string TruncationText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string MessageText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool MessageIsSuccess { get; private set; }

    /// <summary>Запись, подробности которой открыты.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ActionLogItemViewModel? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingClear))]
    public partial string ClearText { get; private set; } = string.Empty;

    public bool IsConfirmingClear => ClearText.Length > 0;

    public bool HasSelection => Selected is not null;

    public bool HasMessage => MessageText.Length > 0;

    public bool HasEmptyText => EmptyText.Length > 0;

    public bool HasTruncation => TruncationText.Length > 0;

    /// <summary>Под фильтры подходит больше записей, чем загружено (предел — <see cref="ActionLogQuery.MaxLimit"/>).</summary>
    public bool IsTruncated => _page.IsTruncated;

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnSelectedCategoryChanged(ListOption<string> value) => ReloadOnFilterChange();

    partial void OnSelectedOutcomeChanged(ListOption<string> value) => ReloadOnFilterChange();

    partial void OnSelectedPeriodChanged(ListOption<ActionLogPeriod> value) => ReloadOnFilterChange();

    partial void OnSelectedSortChanged(ListOption<ActionLogSort> value) => ApplySort();

    /// <summary>Журнал перечитывается при каждом открытии страницы — новые действия видны сразу.</summary>
    public Task OnNavigatedToAsync()
    {
        _opened = true;
        return LoadAsync();
    }

    /// <summary>Запрос к базе по текущим фильтрам (поиск и сортировка применяются на странице).</summary>
    public ActionLogQuery BuildQuery() => new()
    {
        Category = SelectedCategory?.Value is { Length: > 0 } category ? category : null,
        Outcome = SelectedOutcome?.Value is { Length: > 0 } outcome ? outcome : null,
        FromUtc = PeriodStartUtc(SelectedPeriod?.Value ?? ActionLogPeriod.All),
        NewestFirst = true,
        Limit = ActionLogQuery.MaxLimit,
    };

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private void ResetFilters()
    {
        _suppressReload = true;
        SelectedCategory = Categories[0];
        SelectedOutcome = Outcomes[0];
        SelectedPeriod = Periods[0];
        _suppressReload = false;
        SearchText = string.Empty;
        _ = LoadAsync();
    }

    [RelayCommand]
    private void CloseDetail() => Selected = null;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        // Ровно то, что видно на странице: фильтры, поиск и порядок сортировки.
        var records = View.Cast<ActionLogItemViewModel>().Select(i => i.Record).ToList();
        if (records.Count == 0)
        {
            return;
        }

        var local = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone);
        var choice = _dialogs.AskSaveCsv(string.Create(CultureInfo.InvariantCulture, $"PC-Doctor-ActionLog-{local:yyyy-MM-dd_HHmm}.csv"));
        if (choice is null)
        {
            return;
        }

        var truncated = _page.IsTruncated;
        var total = _page.TotalMatching;
        IsBusy = true;
        try
        {
            var format = new LocalizedActionLogCsvFormat(_localizer, _formatter);
            var result = await _service.ExportCsvAsync(records, choice.Path, choice.OverwriteConfirmed, format).ConfigureAwait(true);
            if (result.Status == ActionLogExportStatus.Success)
            {
                var text = _localizer.Format("ActionLogExportStatus_Success", result.ExportedCount.ToString("N0", _localizer.Culture), result.Path);
                if (truncated)
                {
                    // Выгрузка ограничена пределом загрузки — пользователь обязательно должен это увидеть.
                    text += Environment.NewLine + _localizer.Format("ActionLog_Export_Truncated",
                        total.ToString("N0", _localizer.Culture), ActionLogQuery.MaxLimit.ToString("N0", _localizer.Culture));
                }

                ShowMessage(text, success: !truncated);
            }
            else
            {
                ShowMessage(_localizer[$"ActionLogExportStatus_{result.Status}"], success: false);
            }
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал приложения.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["ActionLogExportStatus_Failed"], success: false);
        }
        finally
        {
            IsBusy = false;
        }

        // Экспорт сам отмечается в журнале — показываем новую запись.
        await LoadAsync(keepMessage: true).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private async Task RequestClearAsync()
    {
        IsBusy = true;
        try
        {
            // Очищается весь журнал, а не только отфильтрованные записи — показываем полное число.
            var total = (await _service.QueryAsync(new ActionLogQuery { Limit = 1 }).ConfigureAwait(true)).TotalMatching;
            if (total == 0)
            {
                ShowMessage(_localizer["ActionLog_Clear_AlreadyEmpty"], success: true);
                return;
            }

            MessageText = string.Empty;
            ClearText = _localizer.Format("ActionLog_Clear_Text", total.ToString("N0", _localizer.Culture));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["ActionLog_LoadFailed"], success: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelClear() => ClearText = string.Empty;

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private async Task ConfirmClearAsync()
    {
        if (!IsConfirmingClear)
        {
            return;
        }

        ClearText = string.Empty;
        IsBusy = true;
        try
        {
            // Очистка выполняется только здесь — после явного подтверждения в диалоге.
            var result = await _service.ClearAsync(confirmedByUser: true).ConfigureAwait(true);
            switch (result.Status)
            {
                case ActionLogClearStatus.Success:
                    ShowMessage(_localizer.Format("ActionLog_Cleared", result.DeletedCount.ToString("N0", _localizer.Culture)), success: true);
                    break;
                case ActionLogClearStatus.Cancelled:
                    ShowMessage(_localizer["ActionLog_Clear_Cancelled"], success: false);
                    break;
                default:
                    ShowMessage(_localizer["ActionLog_Clear_Failed"], success: false);
                    break;
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["ActionLog_Clear_Failed"], success: false);
        }
        finally
        {
            IsBusy = false;
        }

        Selected = null;
        await LoadAsync(keepMessage: true).ConfigureAwait(true);
    }

    private bool CanUseCommands() => !IsBusy;

    private bool CanExport() => !IsBusy && VisibleCount > 0;

    private void ReloadOnFilterChange()
    {
        // После открытия страницы — даже если прошлая загрузка не удалась (например, база была занята).
        if (!_suppressReload && _opened)
        {
            _ = LoadAsync();
        }
    }

    private async Task LoadAsync(bool keepMessage = false)
    {
        var version = ++_loadVersion;
        if (!keepMessage)
        {
            MessageText = string.Empty;
        }

        IsBusy = true;
        try
        {
            var page = await _service.QueryAsync(BuildQuery()).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return; // фильтры сменились, пока шёл запрос — действует более новый запрос
            }

            _page = page;
            _loaded = true;
            Rebuild();
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал приложения.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            if (version == _loadVersion)
            {
                ShowMessage(_localizer["ActionLog_LoadFailed"], success: false);
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsBusy = false;
            }
        }
    }

    private void Rebuild()
    {
        var selectedId = Selected?.Id;
        Items.Clear();
        foreach (var record in _page.Records)
        {
            Items.Add(new ActionLogItemViewModel(record, _formatter));
        }

        Selected = selectedId is { } id ? Items.FirstOrDefault(i => i.Id == id) : null;
        TruncationText = _page.IsTruncated
            ? _localizer.Format("ActionLog_Truncated", _page.TotalMatching.ToString("N0", _localizer.Culture), ActionLogQuery.MaxLimit.ToString("N0", _localizer.Culture))
            : string.Empty;
        OnPropertyChanged(nameof(IsTruncated));
        ApplySort();
    }

    private void ApplySort()
    {
        if (SelectedSort is null)
        {
            return;
        }

        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            switch (SelectedSort.Value)
            {
                case ActionLogSort.Oldest:
                    View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.TimeTicks), ListSortDirection.Ascending));
                    View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.Id), ListSortDirection.Ascending));
                    break;
                case ActionLogSort.Category:
                    View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.CategoryText), ListSortDirection.Ascending));
                    break;
                case ActionLogSort.Outcome:
                    View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.OutcomeRank), ListSortDirection.Ascending));
                    break;
            }

            if (SelectedSort.Value != ActionLogSort.Oldest)
            {
                View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.TimeTicks), ListSortDirection.Descending));
                View.SortDescriptions.Add(new SortDescription(nameof(ActionLogItemViewModel.Id), ListSortDirection.Descending));
            }
        }

        UpdateCounts();
    }

    private void RefreshView()
    {
        View.Refresh();
        if (Selected is { } selected && !View.Contains(selected))
        {
            Selected = null;
        }

        UpdateCounts();
    }

    private void UpdateCounts()
    {
        VisibleCount = View.Count;
        CountText = VisibleCount == Items.Count
            ? _localizer.Format("ActionLog_Count", Items.Count.ToString("N0", _localizer.Culture))
            : _localizer.Format("ActionLog_CountFiltered", VisibleCount.ToString("N0", _localizer.Culture), Items.Count.ToString("N0", _localizer.Culture));
        EmptyText = !_loaded ? string.Empty
            : Items.Count == 0 && IsUnfiltered() ? _localizer["ActionLog_Empty"]
            : VisibleCount == 0 ? _localizer["ActionLog_NoMatches"]
            : string.Empty;
    }

    private bool IsUnfiltered() =>
        SelectedCategory?.Value == AllValue && SelectedOutcome?.Value == AllValue
        && SelectedPeriod?.Value == ActionLogPeriod.All && string.IsNullOrWhiteSpace(SearchText);

    private DateTimeOffset? PeriodStartUtc(ActionLogPeriod period)
    {
        var now = _time.GetUtcNow();
        switch (period)
        {
            case ActionLogPeriod.Today:
                var zone = _time.LocalTimeZone;
                var midnight = TimeZoneInfo.ConvertTime(now, zone).Date;
                return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
            case ActionLogPeriod.Last7Days:
                return now.AddDays(-7);
            case ActionLogPeriod.Last30Days:
                return now.AddDays(-30);
            default:
                return null;
        }
    }

    private void ShowMessage(string text, bool success)
    {
        MessageIsSuccess = success;
        MessageText = text;
    }

    private void ApplyCulture()
    {
        var category = SelectedCategory?.Value;
        var outcome = SelectedOutcome?.Value;
        var period = SelectedPeriod?.Value;
        var sort = SelectedSort?.Value;
        _suppressReload = true;
        BuildOptions();
        SelectedCategory = Categories.FirstOrDefault(o => o.Value == category) ?? Categories[0];
        SelectedOutcome = Outcomes.FirstOrDefault(o => o.Value == outcome) ?? Outcomes[0];
        SelectedPeriod = Periods.FirstOrDefault(o => o.Value == period) ?? Periods[0];
        SelectedSort = Sorts.FirstOrDefault(o => o.Value == sort) ?? Sorts[0];
        _suppressReload = false;

        // Сообщения прошлых действий были на прежнем языке — убираем их.
        MessageText = string.Empty;
        if (IsConfirmingClear)
        {
            ClearText = string.Empty;
        }

        Rebuild();
    }

    private void BuildOptions()
    {
        Categories =
        [
            new(AllValue, _localizer["ActionLog_Filter_AllCategories"]),
            .. ActionLogTextFormatter.KnownCategories.Select(c => new ListOption<string>(c, _formatter.Category(c))),
        ];
        Outcomes =
        [
            new(AllValue, _localizer["ActionLog_Filter_AllOutcomes"]),
            .. ActionLogTextFormatter.KnownOutcomes.Select(o => new ListOption<string>(o, _formatter.Outcome(o))),
        ];
        Periods =
        [
            new(ActionLogPeriod.All, _localizer["ActionLog_Period_All"]),
            new(ActionLogPeriod.Today, _localizer["ActionLog_Period_Today"]),
            new(ActionLogPeriod.Last7Days, _localizer["ActionLog_Period_Last7Days"]),
            new(ActionLogPeriod.Last30Days, _localizer["ActionLog_Period_Last30Days"]),
        ];
        Sorts =
        [
            new(ActionLogSort.Newest, _localizer["ActionLog_Sort_Newest"]),
            new(ActionLogSort.Oldest, _localizer["ActionLog_Sort_Oldest"]),
            new(ActionLogSort.Category, _localizer["ActionLog_Sort_Category"]),
            new(ActionLogSort.Outcome, _localizer["ActionLog_Sort_Outcome"]),
        ];
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Action log page operation failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

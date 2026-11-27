using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.History;
using PcDoctor.Application.Reports;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.App.ViewModels;

public enum HistoryFilter
{
    All,
    Good,
    Attention,
    Critical,
}

public enum HistorySort
{
    Newest,
    Oldest,
    Worst,
    Best,
}

/// <summary>
/// Раздел «История»: сохранённые проверки (без пересчёта), подробности, PDF-отчёты,
/// удаление отдельной записи только после подтверждения.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, INavigationAware
{
    private readonly IHistoryService _history;
    private readonly IReportExportService _export;
    private readonly Localizer _localizer;
    private readonly CheckResultFormatter _formatter;
    private readonly IFileDialogService _dialogs;
    private readonly IFileLauncher _launcher;
    private readonly ILogger<HistoryViewModel> _logger;
    private bool _loaded;

    public HistoryViewModel(
        IHistoryService history,
        IReportExportService export,
        IDiagnosticsService diagnostics,
        Localizer localizer,
        CheckResultFormatter formatter,
        IFileDialogService dialogs,
        IFileLauncher launcher,
        IUiDispatcher ui,
        ILogger<HistoryViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(ui);
        _history = history;
        _export = export;
        _localizer = localizer;
        _formatter = formatter;
        _dialogs = dialogs;
        _launcher = launcher;
        _logger = logger;

        View = (ListCollectionView)CollectionViewSource.GetDefaultView(Items);
        View.Filter = item => item is HistoryItemViewModel h && PassesFilter(h);
        BuildOptions();
        SelectedFilter = Filters[0];
        SelectedSort = Sorts[0];

        // Новая проверка появляется в истории сразу.
        diagnostics.RunCompleted += (_, report) =>
        {
            if (report is not null && _loaded)
            {
                ui.Post(() => _ = LoadAsync());
            }
        };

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

        void ApplyCulture()
        {
            var filter = SelectedFilter.Value;
            var sort = SelectedSort.Value;
            BuildOptions();
            SelectedFilter = Filters.First(f => f.Value == filter);
            SelectedSort = Sorts.First(s => s.Value == sort);
            Rebuild(Items.Select(i => i.Run).ToList());
            if (Selected is { } selected)
            {
                ShowDetail(Items.FirstOrDefault(i => i.Id == selected.Id) ?? selected);
            }
        }
    }

    public ObservableCollection<HistoryItemViewModel> Items { get; } = [];

    public ListCollectionView View { get; }

    public ObservableCollection<ResultGroup> DetailGroups { get; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<HistoryFilter>> Filters { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<HistorySort>> Sorts { get; private set; } = [];

    [ObservableProperty]
    public partial ListOption<HistoryFilter> SelectedFilter { get; set; }

    [ObservableProperty]
    public partial ListOption<HistorySort> SelectedSort { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(CreatePdfCommand), nameof(ConfirmDeleteCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string CountText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MessageText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool MessageIsSuccess { get; private set; }

    /// <summary>Открытая проверка; <c>null</c> — показан список.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen), nameof(IsListVisible))]
    public partial HistoryItemViewModel? Selected { get; private set; }

    public bool IsDetailOpen => Selected is not null;

    public bool IsListVisible => Selected is null;

    [ObservableProperty]
    public partial string DetailTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailReportPath { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasDetailReport { get; private set; }

    /// <summary>Запись, ожидающая подтверждения удаления.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingDelete))]
    public partial HistoryItemViewModel? PendingDelete { get; private set; }

    public bool IsConfirmingDelete => PendingDelete is not null;

    [ObservableProperty]
    public partial string DeleteText { get; private set; } = string.Empty;

    public bool HasMessage => MessageText.Length > 0;

    public bool HasEmptyText => EmptyText.Length > 0;

    partial void OnMessageTextChanged(string value) => OnPropertyChanged(nameof(HasMessage));

    partial void OnEmptyTextChanged(string value) => OnPropertyChanged(nameof(HasEmptyText));

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnSelectedFilterChanged(ListOption<HistoryFilter> value) => RefreshView();

    partial void OnSelectedSortChanged(ListOption<HistorySort> value) => ApplySort();

    public async Task OnNavigatedToAsync()
    {
        if (!_loaded)
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Кнопка «Обновить список»: сообщение о прошлой операции устарело — убираем его и перечитываем данные.</summary>
    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private Task RefreshAsync()
    {
        MessageText = string.Empty;
        return LoadAsync();
    }

    /// <summary>Перечитывание данных; вызывается и после операций — их сообщение о результате сохраняется.</summary>
    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var runs = await _history.ListAsync().ConfigureAwait(true);
            _loaded = true;
            Rebuild(runs);
            if (Selected is { } selected)
            {
                var updated = Items.FirstOrDefault(i => i.Id == selected.Id);
                if (updated is null)
                {
                    Back();
                }
                else
                {
                    ShowDetail(updated);
                }
            }
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["History_Error"], success: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Open(HistoryItemViewModel? item)
    {
        if (item is not null)
        {
            MessageText = string.Empty;
            ShowDetail(item);
        }
    }

    [RelayCommand]
    private void Back()
    {
        Selected = null;
        DetailGroups.Clear();
    }

    [RelayCommand]
    private void RequestDelete(HistoryItemViewModel? item)
    {
        var target = item ?? Selected;
        if (target is null)
        {
            return;
        }

        DeleteText = _localizer.Format("History_Delete_Text", target.DateText, target.ScoreText);
        PendingDelete = target;
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private async Task ConfirmDeleteAsync()
    {
        if (PendingDelete is not { } target)
        {
            return;
        }

        PendingDelete = null;
        IsBusy = true;
        try
        {
            // Удаление выполняется только здесь — после явного подтверждения в диалоге.
            var deleted = await _history.DeleteAsync(target.Id, confirmedByUser: true).ConfigureAwait(true);
            ShowMessage(_localizer[deleted ? "History_Deleted" : "History_Delete_NotFound"], success: deleted);
            if (Selected?.Id == target.Id)
            {
                Back();
            }
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["History_Error"], success: false);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private async Task CreatePdfAsync()
    {
        if (Selected is not { } item)
        {
            return;
        }

        var local = item.Run.Report.CompletedUtc.ToLocalTime();
        var choice = _dialogs.AskSavePdf(string.Create(CultureInfo.InvariantCulture, $"PC-Doctor-Report-{local:yyyy-MM-dd_HHmm}.pdf"));
        if (choice is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _export.ExportAsync(item.Id, choice.Path, choice.OverwriteConfirmed).ConfigureAwait(true);
            ShowMessage(
                result.Succeeded
                    ? _localizer.Format("Report_Saved", result.Path)
                    : _localizer[$"ReportExportStatus_{result.Status}"],
                result.Succeeded);
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал; история не затронута.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["ReportExportStatus_Failed"], success: false);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void OpenPdf()
    {
        if (Selected?.Run.ReportPath is not { } path || !_launcher.Open(path))
        {
            ShowMessage(_localizer["Report_OpenFailed"], success: false);
        }
    }

    private bool CanUseCommands() => !IsBusy;

    private void ShowDetail(HistoryItemViewModel item)
    {
        Selected = item;
        DetailTitle = _localizer.Format("History_Detail_Title", item.DateText);
        DetailReportPath = item.HasReport ? _localizer.Format("History_ReportPath", item.Run.ReportPath) : string.Empty;
        HasDetailReport = item.HasReport;

        // Результаты — ровно те, что были сохранены при проверке.
        DetailGroups.Clear();
        foreach (var group in _formatter.Group(item.Run.Report.Results))
        {
            DetailGroups.Add(group);
        }
    }

    private void ShowMessage(string text, bool success)
    {
        MessageIsSuccess = success;
        MessageText = text;
    }

    private void Rebuild(IReadOnlyList<PcDoctor.Core.Abstractions.StoredDiagnosticRun> runs)
    {
        Items.Clear();
        foreach (var run in runs)
        {
            Items.Add(new HistoryItemViewModel(run, _localizer, _formatter));
        }

        CountText = _localizer.Format("History_Count", Items.Count);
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
            var (property, direction) = SelectedSort.Value switch
            {
                HistorySort.Oldest => (nameof(HistoryItemViewModel.CompletedTicks), ListSortDirection.Ascending),
                HistorySort.Worst => (nameof(HistoryItemViewModel.Score), ListSortDirection.Ascending),
                HistorySort.Best => (nameof(HistoryItemViewModel.Score), ListSortDirection.Descending),
                _ => (nameof(HistoryItemViewModel.CompletedTicks), ListSortDirection.Descending),
            };
            View.SortDescriptions.Add(new SortDescription(property, direction));
            if (property != nameof(HistoryItemViewModel.CompletedTicks))
            {
                View.SortDescriptions.Add(new SortDescription(nameof(HistoryItemViewModel.CompletedTicks), ListSortDirection.Descending));
            }
        }

        UpdateEmptyText();
    }

    private void RefreshView()
    {
        View.Refresh();
        UpdateEmptyText();
    }

    private void UpdateEmptyText() =>
        EmptyText = !_loaded ? string.Empty
            : Items.Count == 0 ? _localizer["History_Empty"]
            : View.IsEmpty ? _localizer["History_NoMatches"]
            : string.Empty;

    private bool PassesFilter(HistoryItemViewModel item)
    {
        var bySeverity = SelectedFilter?.Value switch
        {
            HistoryFilter.Good => item.Severity is Severity.Ok or Severity.Info,
            HistoryFilter.Attention => item.Severity == Severity.Warning,
            HistoryFilter.Critical => item.Severity == Severity.Critical,
            _ => true,
        };
        return bySeverity && item.Matches(SearchText);
    }

    private void BuildOptions()
    {
        Filters =
        [
            new(HistoryFilter.All, _localizer["History_Filter_All"]),
            new(HistoryFilter.Good, _localizer["History_Filter_Good"]),
            new(HistoryFilter.Attention, _localizer["History_Filter_Attention"]),
            new(HistoryFilter.Critical, _localizer["History_Filter_Critical"]),
        ];
        Sorts =
        [
            new(HistorySort.Newest, _localizer["History_Sort_Newest"]),
            new(HistorySort.Oldest, _localizer["History_Sort_Oldest"]),
            new(HistorySort.Worst, _localizer["History_Sort_Worst"]),
            new(HistorySort.Best, _localizer["History_Sort_Best"]),
        ];
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "History operation failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

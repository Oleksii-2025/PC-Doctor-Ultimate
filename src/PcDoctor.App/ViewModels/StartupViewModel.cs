using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Startup;

namespace PcDoctor.App.ViewModels;

public enum StartupFilter
{
    All,
    Enabled,
    Disabled,
}

public enum StartupSort
{
    Name,
    Source,
}

/// <summary>Пункт выпадающего списка с локализованным названием.</summary>
public sealed record ListOption<T>(T Value, string Title)
{
    public override string ToString() => Title;
}

/// <summary>
/// Раздел «Автозагрузка»: список записей с поиском, фильтром и сортировкой,
/// включение и отключение по одной записи — только после подтверждения.
/// </summary>
public sealed partial class StartupViewModel : ObservableObject, INavigationAware
{
    private readonly IStartupService _service;
    private readonly Localizer _localizer;
    private readonly ILogger<StartupViewModel> _logger;
    private StartupScanResult? _scan;

    public StartupViewModel(IStartupService service, Localizer localizer, ILogger<StartupViewModel> logger)
    {
        _service = service;
        _localizer = localizer;
        _logger = logger;

        View = (ListCollectionView)CollectionViewSource.GetDefaultView(Entries);
        View.Filter = item => item is StartupEntryViewModel e && PassesFilter(e);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StartupEntryViewModel.GroupTitle)));
        BuildOptions();
        SelectedFilter = Filters[0];
        SelectedSort = Sorts[0];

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
            Rebuild();
        }
    }

    public ObservableCollection<StartupEntryViewModel> Entries { get; } = [];

    /// <summary>Представление с фильтром, сортировкой и группировкой по состоянию.</summary>
    public ListCollectionView View { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<StartupFilter>> Filters { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ListOption<StartupSort>> Sorts { get; private set; } = [];

    [ObservableProperty]
    public partial ListOption<StartupFilter> SelectedFilter { get; set; }

    [ObservableProperty]
    public partial ListOption<StartupSort> SelectedSort { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(RequestChangeCommand), nameof(ConfirmChangeCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string UnavailableText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = string.Empty;

    /// <summary>Сообщение о результате последнего действия.</summary>
    [ObservableProperty]
    public partial string MessageText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool MessageIsSuccess { get; private set; }

    /// <summary>Запись, ожидающая подтверждения.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirming))]
    public partial StartupEntryViewModel? PendingEntry { get; private set; }

    public bool IsConfirming => PendingEntry is not null;

    [ObservableProperty]
    public partial string ConfirmTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool ConfirmIsMachineWide { get; private set; }

    public bool HasUnavailable => UnavailableText.Length > 0;

    public bool HasMessage => MessageText.Length > 0;

    public bool HasEmptyText => EmptyText.Length > 0;

    partial void OnUnavailableTextChanged(string value) => OnPropertyChanged(nameof(HasUnavailable));

    partial void OnMessageTextChanged(string value) => OnPropertyChanged(nameof(HasMessage));

    partial void OnEmptyTextChanged(string value) => OnPropertyChanged(nameof(HasEmptyText));

    partial void OnSearchTextChanged(string value) => RefreshView();

    partial void OnSelectedFilterChanged(ListOption<StartupFilter> value) => RefreshView();

    partial void OnSelectedSortChanged(ListOption<StartupSort> value) => ApplySort();

    public async Task OnNavigatedToAsync()
    {
        if (_scan is null)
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
        EmptyText = _localizer["Startup_Scanning"];
        try
        {
            _scan = await _service.ScanAsync().ConfigureAwait(true);
            Rebuild();
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["Startup_Error"], success: false);
            EmptyText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Открывает подтверждение для одной записи. Массовых действий нет.</summary>
    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private void RequestChange(StartupEntryViewModel? entry)
    {
        if (entry is null || !entry.CanAct)
        {
            return;
        }

        ConfirmTitle = _localizer.Format(entry.IsEnableAction ? "Startup_Confirm_EnableTitle" : "Startup_Confirm_DisableTitle", entry.Title);
        ConfirmText = _localizer[entry.IsEnableAction ? "Startup_Confirm_EnableText" : "Startup_Confirm_DisableText"];
        ConfirmIsMachineWide = StartupSources.IsMachineWide(entry.Entry.Source);
        PendingEntry = entry;
    }

    [RelayCommand]
    private void CancelChange() => PendingEntry = null;

    [RelayCommand(CanExecute = nameof(CanUseCommands))]
    private async Task ConfirmChangeAsync()
    {
        if (PendingEntry is not { } pending)
        {
            return;
        }

        PendingEntry = null;
        IsBusy = true;
        try
        {
            var result = await _service.SetEnabledAsync(pending.Entry, pending.IsEnableAction).ConfigureAwait(true);
            ShowMessage(
                result.Succeeded
                    ? _localizer.Format(pending.IsEnableAction ? "StartupResult_Enabled" : "StartupResult_Disabled", pending.Title)
                    : _localizer[$"StartupChangeStatus_{result.Status}"],
                result.Succeeded);
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex);
            ShowMessage(_localizer["StartupChangeStatus_Failed"], success: false);
        }
        finally
        {
            IsBusy = false;
        }

        // После любого исхода — актуальный список.
        await LoadAsync().ConfigureAwait(true);
    }

    private bool CanUseCommands() => !IsBusy;

    private void ShowMessage(string text, bool success)
    {
        MessageIsSuccess = success;
        MessageText = text;
    }

    private void Rebuild()
    {
        Entries.Clear();
        if (_scan is null)
        {
            return;
        }

        foreach (var entry in _scan.Entries)
        {
            Entries.Add(new StartupEntryViewModel(entry, _localizer));
        }

        SummaryText = _localizer.Format("Startup_Summary",
            Entries.Count(e => e.GroupOrder == 1), Entries.Count(e => e.GroupOrder == 2), Entries.Count(e => e.GroupOrder == 3));
        UnavailableText = _scan.UnavailableSources.Count == 0
            ? string.Empty
            : _localizer.Format("Startup_Unavailable", string.Join(", ", _scan.UnavailableSources.Select(s => _localizer[$"StartupSource_{s}"])));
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
            View.SortDescriptions.Add(new SortDescription(nameof(StartupEntryViewModel.GroupOrder), ListSortDirection.Ascending));
            if (SelectedSort.Value == StartupSort.Source)
            {
                View.SortDescriptions.Add(new SortDescription(nameof(StartupEntryViewModel.SourceText), ListSortDirection.Ascending));
            }

            View.SortDescriptions.Add(new SortDescription(nameof(StartupEntryViewModel.Title), ListSortDirection.Ascending));
        }

        UpdateEmptyText();
    }

    private void RefreshView()
    {
        View.Refresh();
        UpdateEmptyText();
    }

    private void UpdateEmptyText()
    {
        if (IsBusy && _scan is null)
        {
            return;
        }

        EmptyText = Entries.Count == 0
            ? _localizer["Startup_Empty"]
            : View.IsEmpty ? _localizer["Startup_NoMatches"] : string.Empty;
    }

    private bool PassesFilter(StartupEntryViewModel entry)
    {
        var byState = SelectedFilter?.Value switch
        {
            StartupFilter.Enabled => entry.GroupOrder == 1,
            StartupFilter.Disabled => entry.GroupOrder == 2,
            _ => true,
        };
        return byState && entry.Matches(SearchText.Trim());
    }

    private void BuildOptions()
    {
        Filters =
        [
            new(StartupFilter.All, _localizer["Startup_Filter_All"]),
            new(StartupFilter.Enabled, _localizer["Startup_Filter_Enabled"]),
            new(StartupFilter.Disabled, _localizer["Startup_Filter_Disabled"]),
        ];
        Sorts =
        [
            new(StartupSort.Name, _localizer["Startup_Sort_Name"]),
            new(StartupSort.Source, _localizer["Startup_Sort_Source"]),
        ];
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Startup operation failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

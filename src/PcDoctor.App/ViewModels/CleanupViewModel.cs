using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.Cleanup;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.App.ViewModels;

/// <summary>Шаг сценария очистки.</summary>
public enum CleanupStage
{
    NotAnalyzed,
    Analyzing,
    Ready,
    Confirming,
    Executing,
    Completed,
}

/// <summary>
/// Раздел «Очистка»: анализ → предварительный просмотр → подтверждение → выполнение → отчёт.
/// </summary>
public sealed partial class CleanupViewModel : ObservableObject, INavigationAware
{
    private readonly ICleanupService _service;
    private readonly IRecycleBin _recycleBin;
    private readonly Localizer _localizer;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<CleanupViewModel> _logger;
    private CleanupPlan? _plan;
    private CleanupResult? _result;
    private CancellationTokenSource? _executionCancellation;

    /// <summary>
    /// Неизменяемый снимок того, что пользователь видит в окне подтверждения: план, категории и способ удаления.
    /// Создаётся в <see cref="RequestCleanup"/>; окно подтверждения и выполнение строятся только из него.
    /// </summary>
    private CleanupRequest? _pendingRequest;

    /// <summary>Идёт перестройка карточек категорий (например, при смене языка) — это не изменение выбора.</summary>
    private bool _rebuildingCategories;

    public CleanupViewModel(
        ICleanupService service,
        IRecycleBin recycleBin,
        Localizer localizer,
        IUiDispatcher ui,
        ILogger<CleanupViewModel> logger)
    {
        _service = service;
        _recycleBin = recycleBin;
        _localizer = localizer;
        _ui = ui;
        _logger = logger;

        service.PlanChanged += (_, _) => ui.Post(OnPlanChanged);
        localizer.CultureChanged += (_, _) =>
        {
            RebuildCategories(keepSelection: true);
            UpdateTexts();
            RefreshRecycleBin();
        };
        UpdateTexts();
    }

    public ObservableCollection<CleanupCategoryViewModel> Categories { get; } = [];

    public ObservableCollection<string> ConfirmationLines { get; } = [];

    public ObservableCollection<CleanupFileRow> SkippedFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotAnalyzed), nameof(IsAnalyzing), nameof(HasPlan), nameof(IsConfirming), nameof(IsExecuting), nameof(IsCompleted), nameof(IsPageEnabled))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(RequestCleanupCommand), nameof(ConfirmCommand))]
    public partial CleanupStage Stage { get; private set; }

    /// <summary>
    /// Страница под окном подтверждения недоступна (в том числе с клавиатуры): пока оно открыто,
    /// нельзя изменить ни выбор категорий, ни способ удаления.
    /// </summary>
    public bool IsPageEnabled => Stage != CleanupStage.Confirming;

    public bool IsNotAnalyzed => Stage == CleanupStage.NotAnalyzed;

    public bool IsAnalyzing => Stage == CleanupStage.Analyzing;

    /// <summary>Показывать список категорий (просмотр и подтверждение).</summary>
    public bool HasPlan => Stage is CleanupStage.Ready or CleanupStage.Confirming;

    public bool IsConfirming => Stage == CleanupStage.Confirming;

    public bool IsExecuting => Stage == CleanupStage.Executing;

    public bool IsCompleted => Stage == CleanupStage.Completed;

    [ObservableProperty]
    public partial string AnalyzeButtonText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    [ObservableProperty]
    public partial string SelectionText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RequestCleanupCommand))]
    public partial int SelectedFileCount { get; private set; }

    /// <summary>Пользователь выбрал безвозвратное удаление вместо Корзины.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool PermanentRequested { get; set; }

    /// <summary>Отдельное согласие на безвозвратное удаление — сбрасывается каждый раз.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool PermanentAcknowledged { get; set; }

    public string ActionButtonText => _localizer[PermanentRequested ? "Cleanup_DeletePermanently" : "Cleanup_MoveToRecycleBin"];

    [ObservableProperty]
    public partial string ConfirmationText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmationTotal { get; private set; } = string.Empty;

    /// <summary>Подпись кнопки в окне подтверждения — по способу удаления из снимка, а не по текущему флажку.</summary>
    [ObservableProperty]
    public partial string ConfirmButtonText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultSkippedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RecycleBinText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorText { get; private set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    public Task OnNavigatedToAsync()
    {
        RefreshRecycleBin();
        if (Stage is CleanupStage.NotAnalyzed or CleanupStage.Ready)
        {
            OnPlanChanged();
        }

        if (_service.IsBusy && Stage == CleanupStage.NotAnalyzed)
        {
            Stage = CleanupStage.Analyzing;
            ProgressText = _localizer["Dashboard_Cleanup_Analyzing"];
        }

        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        ErrorText = string.Empty;
        Stage = CleanupStage.Analyzing;
        var progress = new Progress<CleanupCategory>(c =>
            ProgressText = _localizer.Format("Cleanup_Analyzing", _localizer[$"CleanupCategory_{c}"]));
        try
        {
            _plan = await _service.ScanAsync(progress).ConfigureAwait(true);
            RebuildCategories(keepSelection: false);
            Stage = CleanupStage.Ready;
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogOperationFailed(_logger, ex);
            ErrorText = _localizer["Cleanup_Error"];
            Stage = _plan is null ? CleanupStage.NotAnalyzed : CleanupStage.Ready;
        }
        finally
        {
            RefreshRecycleBin();
        }
    }

    private bool CanAnalyze() => Stage is CleanupStage.NotAnalyzed or CleanupStage.Ready;

    [RelayCommand(CanExecute = nameof(CanRequestCleanup))]
    private void RequestCleanup()
    {
        var selected = Categories.Where(c => c.IsSelected && c.IsSelectable).Select(c => c.Scan.Category).ToHashSet();
        if (_plan is null || selected.Count == 0)
        {
            return;
        }

        // Снимок фиксирует ровно то, что будет показано в подтверждении и выполнено после него.
        _pendingRequest = new CleanupRequest(
            _plan,
            selected,
            PermanentRequested ? DeletionMethod.Permanent : DeletionMethod.RecycleBin);
        PermanentAcknowledged = false;
        UpdateConfirmationTexts();
        Stage = CleanupStage.Confirming;
    }

    private bool CanRequestCleanup() => Stage == CleanupStage.Ready && SelectedFileCount > 0;

    [RelayCommand]
    private void CancelConfirmation() => CloseConfirmation();

    /// <summary>Закрывает подтверждение без выполнения: снимок и согласие сбрасываются, выбор остаётся.</summary>
    private void CloseConfirmation()
    {
        _pendingRequest = null;
        PermanentAcknowledged = false;
        if (Stage == CleanupStage.Confirming)
        {
            Stage = CleanupStage.Ready;
        }

        ConfirmCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Способ удаления изменился, пока открыто подтверждение: оно больше не соответствует действию —
    /// закрываем его, пользователь открывает подтверждение заново.
    /// </summary>
    partial void OnPermanentRequestedChanged(bool value)
    {
        if (Stage == CleanupStage.Confirming)
        {
            CloseConfirmation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        // Те же условия, что и для доступности кнопки: команду можно вызвать и в обход CanExecute.
        if (!CanConfirm() || _pendingRequest is not { } pending)
        {
            return;
        }

        // Выполняется ровно подтверждённый снимок, и только один раз.
        _pendingRequest = null;
        var request = pending with
        {
            PermanentDeletionConfirmed = pending.Method == DeletionMethod.Permanent && PermanentAcknowledged,
        };
        var fileCount = SelectedScans(pending).Sum(c => c.Items.Count);

        PermanentAcknowledged = false;
        ErrorText = string.Empty;
        ProgressValue = 0;
        ProgressText = _localizer.Format("Cleanup_Running", 0.ToString("N0", _localizer.Culture), fileCount.ToString("N0", _localizer.Culture));
        Stage = CleanupStage.Executing;

        using var cancellation = new CancellationTokenSource();
        _executionCancellation = cancellation;
        var progress = new Progress<CleanupProgress>(p =>
        {
            ProgressValue = p.Total == 0 ? 100 : p.Processed * 100.0 / p.Total;
            ProgressText = _localizer.Format("Cleanup_Running", p.Processed.ToString("N0", _localizer.Culture), p.Total.ToString("N0", _localizer.Culture));
        });

        try
        {
            _result = await _service.ExecuteAsync(request, progress, cancellation.Token).ConfigureAwait(true);
            ShowResult();
            Stage = CleanupStage.Completed;
            StartBackgroundRescan();
        }
        catch (CleanupPlanExpiredException)
        {
            ErrorText = _localizer["Cleanup_Expired"];
            _plan = null;
            Categories.Clear();
            Stage = CleanupStage.NotAnalyzed;
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogOperationFailed(_logger, ex);
            ErrorText = _localizer["Cleanup_Error"];
            _plan = null;
            Categories.Clear();
            Stage = CleanupStage.NotAnalyzed;
        }
        finally
        {
            _executionCancellation = null;
            RefreshRecycleBin();
        }
    }

    /// <summary>
    /// Кнопка активна только для открытого подтверждения со снимком; безвозвратное удаление — только после
    /// отдельного согласия. Способ удаления берётся из снимка, а не из флажка на странице.
    /// </summary>
    private bool CanConfirm() =>
        Stage == CleanupStage.Confirming
        && _pendingRequest is { } pending
        && (pending.Method != DeletionMethod.Permanent || PermanentAcknowledged);

    [RelayCommand]
    private void Stop() => _executionCancellation?.Cancel();

    /// <summary>Закрыть отчёт и показать актуальный анализ.</summary>
    [RelayCommand]
    private void Done()
    {
        _pendingRequest = null;
        _result = null;
        SkippedFiles.Clear();
        Stage = CleanupStage.NotAnalyzed;
        OnPlanChanged();
        if (_service.IsBusy)
        {
            Stage = CleanupStage.Analyzing;
            ProgressText = _localizer["Dashboard_Cleanup_Analyzing"];
        }
    }

    [RelayCommand]
    private void OpenRecycleBin() => _recycleBin.Open();

    /// <summary>Новый план от сервиса (например, анализ, запущенный главным экраном).</summary>
    private void OnPlanChanged()
    {
        if (Stage is CleanupStage.Confirming or CleanupStage.Executing or CleanupStage.Completed)
        {
            return; // Не подменяем план, который пользователь сейчас подтверждает или выполняет.
        }

        var latest = _service.LastPlan;
        if (latest is null || latest.Id == _plan?.Id)
        {
            return;
        }

        _plan = latest;
        RebuildCategories(keepSelection: false);
        Stage = CleanupStage.Ready;
    }

    private void StartBackgroundRescan()
    {
        // Обновляем данные для главного экрана; отчёт об очистке остаётся на экране.
        _ = RescanAsync();

        async Task RescanAsync()
        {
            try
            {
                await _service.ScanAsync().ConfigureAwait(true);
            }
#pragma warning disable CA1031 // Фоновый анализ: ошибку только пишем в журнал.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogOperationFailed(_logger, ex);
            }
        }
    }

    private void RebuildCategories(bool keepSelection)
    {
        if (_plan is null)
        {
            return;
        }

        var previous = Categories.ToDictionary(c => c.Scan.Category, c => c.IsSelected);
        _rebuildingCategories = true;
        try
        {
            Categories.Clear();
            foreach (var scan in _plan.Categories)
            {
                var selected = keepSelection && previous.TryGetValue(scan.Category, out var was) ? was : scan.SelectedByDefault;
                Categories.Add(new CleanupCategoryViewModel(scan, selected, _localizer, UpdateSelection));
            }
        }
        finally
        {
            _rebuildingCategories = false;
        }

        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = Categories.Where(c => c.IsSelected).ToList();
        SelectedFileCount = selected.Sum(c => c.Scan.Items.Count);
        SelectionText = _localizer.Format("Cleanup_Selected",
            selected.Count,
            SelectedFileCount.ToString("N0", _localizer.Culture),
            _localizer.FormatBytes(selected.Sum(c => c.Scan.TotalBytes)));

        // Выбор изменился, пока открыто подтверждение: оно больше не соответствует тому, что выбрано, — закрываем.
        if (!_rebuildingCategories
            && Stage == CleanupStage.Confirming
            && _pendingRequest is { } pending
            && !pending.Categories.SetEquals(selected.Select(c => c.Scan.Category)))
        {
            CloseConfirmation();
        }
    }

    /// <summary>Категории плана из снимка — в порядке плана.</summary>
    private static IEnumerable<CategoryScan> SelectedScans(CleanupRequest request) =>
        request.Plan.Categories.Where(c => request.Categories.Contains(c.Category));

    /// <summary>Тексты окна подтверждения строятся только из снимка (и пересчитываются при смене языка).</summary>
    private void UpdateConfirmationTexts()
    {
        ConfirmationLines.Clear();
        if (_pendingRequest is not { } pending)
        {
            return;
        }

        var loc = _localizer;
        var scans = SelectedScans(pending).ToList();
        foreach (var scan in scans)
        {
            ConfirmationLines.Add($"{loc[$"CleanupCategory_{scan.Category}"]} — {loc.FormatBytes(scan.TotalBytes)}");
        }

        ConfirmationTotal = loc.Format("Cleanup_Confirm_Total",
            scans.Sum(c => c.Items.Count).ToString("N0", loc.Culture),
            loc.FormatBytes(scans.Sum(c => c.TotalBytes)));

        var permanent = pending.Method == DeletionMethod.Permanent;
        ConfirmationText = loc[permanent ? "Cleanup_Confirm_PermanentText" : "Cleanup_Confirm_RecycleText"];
        ConfirmButtonText = loc[permanent ? "Cleanup_DeletePermanently" : "Cleanup_MoveToRecycleBin"];
    }

    private void ShowResult()
    {
        if (_result is null)
        {
            return;
        }

        var loc = _localizer;
        var r = _result;
        ResultTitle = loc[r.Cancelled ? "Cleanup_Result_CancelledTitle" : "Cleanup_Result_Title"];
        ResultText = loc.Format(
            r.Method == DeletionMethod.RecycleBin ? "Cleanup_Result_Recycled" : "Cleanup_Result_Deleted",
            r.RemovedCount.ToString("N0", loc.Culture),
            loc.FormatBytes(r.RemovedBytes));

        ResultSkippedText = r.Skipped.Count == 0
            ? loc["Cleanup_Result_NoneSkipped"]
            : loc.Format("Cleanup_Result_Skipped",
                r.Skipped.Count.ToString("N0", loc.Culture),
                string.Join(", ", r.Skipped
                    .GroupBy(s => s.Reason)
                    .OrderByDescending(g => g.Count())
                    .Select(g => $"{loc[$"Skip_{g.Key}"]} — {g.Count().ToString("N0", loc.Culture)}")));

        SkippedFiles.Clear();
        foreach (var item in r.Skipped.OrderByDescending(s => s.Size).Take(CleanupCategoryViewModel.MaxPreviewFiles))
        {
            SkippedFiles.Add(new CleanupFileRow(
                Path.GetFileName(item.Path),
                Path.GetDirectoryName(item.Path) ?? string.Empty,
                loc.FormatBytes(item.Size),
                loc[$"Skip_{item.Reason}"]));
        }
    }

    private void UpdateTexts()
    {
        AnalyzeButtonText = _localizer[_plan is null ? "Cleanup_Analyze" : "Cleanup_AnalyzeAgain"];
        OnPropertyChanged(nameof(ActionButtonText));
        if (Stage == CleanupStage.Confirming)
        {
            UpdateConfirmationTexts();
        }

        if (Stage == CleanupStage.Completed)
        {
            ShowResult();
        }
    }

    partial void OnStageChanged(CleanupStage value) => UpdateTexts();

    private void RefreshRecycleBin()
    {
        var info = _recycleBin.Query();
        RecycleBinText = info is null
            ? _localizer["Cleanup_RecycleBin_Unknown"]
            : _localizer.Format("Cleanup_RecycleBin_Text", _localizer.FormatBytes(info.SizeBytes), info.ItemCount.ToString("N0", _localizer.Culture));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Cleanup operation failed")]
    private static partial void LogOperationFailed(ILogger logger, Exception exception);
}

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.App.Localization;
using PcDoctor.App.Tests.Monitoring;
using PcDoctor.App.ViewModels;
using PcDoctor.Application.Cleanup;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.App.Tests.Cleanup;

/// <summary>Сервис очистки под управлением теста: запоминает запросы и ничего не удаляет.</summary>
internal sealed class FakeCleanupService : ICleanupService
{
    public CleanupPlan? NextPlan { get; set; }

    public CleanupPlan? LastPlan { get; set; }

    public bool IsBusy { get; set; }

    public int ScanCalls { get; private set; }

    public List<CleanupRequest> Requests { get; } = [];

    public CancellationToken LastToken { get; private set; }

    /// <summary>Что вернёт выполнение: по умолчанию — успешный результат по запросу.</summary>
    public Func<CleanupRequest, CancellationToken, Task<CleanupResult>>? Execute { get; set; }

    public event EventHandler? PlanChanged;

    public Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress = null, CancellationToken cancellationToken = default)
    {
        ScanCalls++;
        LastPlan = NextPlan ?? throw new InvalidOperationException("No plan configured");
        PlanChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(LastPlan);
    }

    public Task<CleanupResult> ExecuteAsync(CleanupRequest request, IProgress<CleanupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        LastToken = cancellationToken;
        return Execute?.Invoke(request, cancellationToken) ?? Task.FromResult(Result(request, cancelled: false));
    }

    public void RaisePlanChanged() => PlanChanged?.Invoke(this, EventArgs.Empty);

    public static CleanupResult Result(CleanupRequest request, bool cancelled) =>
        new(request.Method, 1, 1024, [], cancelled, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}

internal sealed class FakeRecycleBin : IRecycleBin
{
    public int OpenCalls { get; private set; }

    public RecycleBinInfo? Query() => new(0, 0);

    public void Open() => OpenCalls++;
}

/// <summary>
/// Раздел «Очистка»: подтверждение показывает и выполняет один и тот же неизменяемый запрос,
/// безвозвратное удаление требует отдельного согласия, а изменения во время подтверждения его закрывают.
/// Настоящие файлы и база данных не используются.
/// </summary>
[Collection(LocalizerTestGroup.Name)]
public sealed class CleanupViewModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeCleanupService _service = new();
    private readonly FakeRecycleBin _recycleBin = new();
    private readonly Localizer _loc = Localizer.Instance;
    private readonly CleanupViewModel _vm;

    public CleanupViewModelTests()
    {
        _loc.SetLanguage(Localizer.DefaultLanguage);
        _service.NextPlan = Plan();
        _vm = new CleanupViewModel(_service, _recycleBin, _loc, new ImmediateUiDispatcher(), NullLogger<CleanupViewModel>.Instance);
    }

    public void Dispose() => _loc.SetLanguage(Localizer.DefaultLanguage);

    // UserTemp (2 файла) и ShaderCache (1 файл) выбраны по умолчанию; EdgeCache (1 файл) — нет; CrashDumps не найдены.
    private static CleanupPlan Plan() => new(Guid.NewGuid(), Now,
    [
        Scan(CleanupCategory.UserTemp, selectedByDefault: true, 1000, 2000),
        Scan(CleanupCategory.ShaderCache, selectedByDefault: true, 4000),
        Scan(CleanupCategory.EdgeCache, selectedByDefault: false, 8000),
        new CategoryScan(CleanupCategory.CrashDumps, CategoryStatus.NotFound, [], [], SelectedByDefault: false),
    ]);

    private static CategoryScan Scan(CleanupCategory category, bool selectedByDefault, params long[] sizes)
    {
        var root = $@"C:\Fake\{category}";
        var items = sizes.Select((size, i) =>
            new CleanupItem($@"{root}\file{i}.tmp", root, new FileIdentity(1, (ulong)i + 1, size, 1, 1, 1))).ToList();
        return new CategoryScan(category, CategoryStatus.Available, [root], items, selectedByDefault);
    }

    private CleanupCategoryViewModel Category(CleanupCategory category) => _vm.Categories.Single(c => c.Scan.Category == category);

    private async Task AnalyzeAsync()
    {
        await _vm.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(CleanupStage.Ready, _vm.Stage);
    }

    private async Task OpenConfirmationAsync(bool permanent = false)
    {
        await AnalyzeAsync();
        _vm.PermanentRequested = permanent;
        Assert.True(_vm.RequestCleanupCommand.CanExecute(null));
        _vm.RequestCleanupCommand.Execute(null);
        Assert.Equal(CleanupStage.Confirming, _vm.Stage);
    }

    private string Line(CleanupCategory category, long bytes) => $"{_loc[$"CleanupCategory_{category}"]} — {_loc.FormatBytes(bytes)}";

    // ---------------- C: подтверждение и запрос ----------------

    [Fact]
    public async Task C1_Confirmation_ShowsExactlySelectedCategories_AndTotals()
    {
        await OpenConfirmationAsync();

        Assert.Equal([Line(CleanupCategory.UserTemp, 3000), Line(CleanupCategory.ShaderCache, 4000)], _vm.ConfirmationLines);
        Assert.Equal(_loc.Format("Cleanup_Confirm_Total", "3", _loc.FormatBytes(7000)), _vm.ConfirmationTotal);
        Assert.Equal(_loc["Cleanup_Confirm_RecycleText"], _vm.ConfirmationText);
        Assert.Equal(_loc["Cleanup_MoveToRecycleBin"], _vm.ConfirmButtonText);
        Assert.True(_vm.IsConfirming);
        Assert.False(_vm.IsPageEnabled);
        Assert.False(_vm.PermanentAcknowledged);
        Assert.True(_vm.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task C2_RequestCleanup_IsUnavailable_WithoutAnalysisOrSelectedFiles()
    {
        Assert.False(_vm.RequestCleanupCommand.CanExecute(null));

        await AnalyzeAsync();
        Category(CleanupCategory.UserTemp).IsSelected = false;
        Category(CleanupCategory.ShaderCache).IsSelected = false;

        Assert.Equal(0, _vm.SelectedFileCount);
        Assert.False(_vm.RequestCleanupCommand.CanExecute(null));
        _vm.RequestCleanupCommand.Execute(null);
        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task C3_ConfirmRecycleBin_SendsExactlyTheShownRequest()
    {
        await OpenConfirmationAsync();
        var plan = _service.LastPlan!;

        await _vm.ConfirmCommand.ExecuteAsync(null);

        var request = Assert.Single(_service.Requests);
        Assert.Same(plan, request.Plan);
        Assert.Equal(DeletionMethod.RecycleBin, request.Method);
        Assert.False(request.PermanentDeletionConfirmed);
        Assert.True(request.Categories.SetEquals([CleanupCategory.UserTemp, CleanupCategory.ShaderCache]));
        Assert.Equal(CleanupStage.Completed, _vm.Stage);
        Assert.Equal(_loc["Cleanup_Result_Title"], _vm.ResultTitle);
        Assert.True(_vm.IsPageEnabled);
    }

    [Fact]
    public async Task C4_SelectionChangedDuringConfirmation_ClosesIt_AndNothingUnconfirmedIsSent()
    {
        await OpenConfirmationAsync();

        // Например, флажок категории переключён с клавиатуры под окном подтверждения.
        Category(CleanupCategory.EdgeCache).IsSelected = true;

        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(_service.Requests);

        // Новое подтверждение показывает и выполняет новый выбор целиком.
        _vm.RequestCleanupCommand.Execute(null);
        Assert.Contains(Line(CleanupCategory.EdgeCache, 8000), _vm.ConfirmationLines);
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(_service.Requests).Categories.SetEquals(
            [CleanupCategory.UserTemp, CleanupCategory.ShaderCache, CleanupCategory.EdgeCache]));
    }

    [Fact]
    public async Task C5_WithoutConfirmation_NothingIsExecuted()
    {
        await AnalyzeAsync();
        _vm.RequestCleanupCommand.Execute(null);
        _vm.PermanentAcknowledged = true;
        Category(CleanupCategory.UserTemp).IsSelected = false;
        _vm.CancelConfirmationCommand.Execute(null);

        Assert.Empty(_service.Requests);
        Assert.Equal(CleanupStage.Ready, _vm.Stage);
    }

    [Fact]
    public async Task C6_ConfirmedRequest_IsExecutedOnlyOnce()
    {
        await OpenConfirmationAsync();
        var gate = new TaskCompletionSource<CleanupResult>();
        _service.Execute = (_, _) => gate.Task;

        var first = _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
        await _vm.ConfirmCommand.ExecuteAsync(null); // повторное нажатие во время выполнения
        gate.SetResult(FakeCleanupService.Result(_service.Requests[0], cancelled: false));
        await first;
        await _vm.ConfirmCommand.ExecuteAsync(null); // и после завершения

        Assert.Single(_service.Requests);
    }

    // ---------------- X: отмена и остановка ----------------

    [Fact]
    public async Task X1_CancelConfirmation_ReturnsToReview_KeepsSelection_AndDropsTheSnapshot()
    {
        await OpenConfirmationAsync();

        _vm.CancelConfirmationCommand.Execute(null);

        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.True(_vm.IsPageEnabled);
        Assert.True(Category(CleanupCategory.UserTemp).IsSelected);
        Assert.True(Category(CleanupCategory.ShaderCache).IsSelected);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public async Task X2_Stop_CancelsTheRunningCleanup_AndShowsPartialResult()
    {
        await OpenConfirmationAsync();
        var gate = new TaskCompletionSource<CleanupResult>();
        _service.Execute = (_, _) => gate.Task;

        var running = _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(CleanupStage.Executing, _vm.Stage);
        Assert.False(_service.LastToken.IsCancellationRequested);

        _vm.StopCommand.Execute(null);
        Assert.True(_service.LastToken.IsCancellationRequested);

        gate.SetResult(FakeCleanupService.Result(_service.Requests[0], cancelled: true));
        await running;
        Assert.Equal(CleanupStage.Completed, _vm.Stage);
        Assert.Equal(_loc["Cleanup_Result_CancelledTitle"], _vm.ResultTitle);
    }

    [Fact]
    public void X3_ConfirmationDialog_IsKeyboardSafe()
    {
        var views = Path.Combine(RepositoryFiles.AppProjectDirectory, "Views");
        var overlay = File.ReadAllText(Path.Combine(views, "CleanupConfirmationOverlay.xaml"));
        var overlayCode = File.ReadAllText(Path.Combine(views, "CleanupConfirmationOverlay.xaml.cs"));
        var page = File.ReadAllText(Path.Combine(views, "CleanupView.xaml"));

        // Enter и Esc — «Отмена»; при открытии фокус на ней.
        Assert.Contains("x:Name=\"CancelButton\"", overlay, StringComparison.Ordinal);
        Assert.Matches(@"x:Name=""CancelButton""[^>]*IsDefault=""True"" IsCancel=""True""[^>]*CancelConfirmationCommand", overlay);
        Assert.Contains("Keyboard.Focus(CancelButton)", overlayCode, StringComparison.Ordinal);

        // Tab и стрелки не выходят из окна; страница под ним недоступна.
        Assert.Contains("KeyboardNavigation.TabNavigation=\"Cycle\"", overlay, StringComparison.Ordinal);
        Assert.Contains("KeyboardNavigation.DirectionalNavigation=\"Cycle\"", overlay, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding IsPageEnabled}\"", page, StringComparison.Ordinal);

        // Кнопка действия подписана по снимку, а не по флажку на странице.
        Assert.Contains("Content=\"{Binding ConfirmButtonText}\"", overlay, StringComparison.Ordinal);
        Assert.DoesNotContain("ActionButtonText", overlay, StringComparison.Ordinal);
    }

    [Fact]
    public void V1_UnavailableCategoryCheckBox_IsDimmed_AndExplainsWhyEvenWhenDisabled()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryFiles.AppProjectDirectory, "Views", "CleanupView.xaml"));

        // Флажок категории: доступность — по IsSelectable; подсказка — причина недоступности, показывается и у отключённого флажка,
        // и только когда причина есть (иначе у доступной категории всплывал бы пустой прямоугольник).
        var checkBox = Regex.Match(page, @"<CheckBox[^>]*IsChecked=""\{Binding IsSelected\}""[^>]*/>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(checkBox);
        Assert.Contains("IsEnabled=\"{Binding IsSelectable}\"", checkBox, StringComparison.Ordinal);
        Assert.Contains("ToolTip=\"{Binding StatusNote}\"", checkBox, StringComparison.Ordinal);
        Assert.Contains("ToolTipService.ShowOnDisabled=\"True\"", checkBox, StringComparison.Ordinal);
        Assert.Contains("ToolTipService.IsEnabled=\"{Binding HasStatusNote}\"", checkBox, StringComparison.Ordinal);

        // Недоступная категория заметно бледнее; стиль самого CheckBox (Fluent-тема) не переопределяется.
        Assert.Matches(
            @"<DataTrigger Binding=""\{Binding IsSelectable\}"" Value=""False"">\s*<Setter Property=""Opacity"" Value=""0\.4"" />",
            page);
        Assert.DoesNotContain("TargetType=\"CheckBox\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V2_CategoryAvailability_AndReason_ComeFromTheScan()
    {
        await AnalyzeAsync();

        // Доступная категория с файлами: флажок активен, пояснения нет — подсказка не показывается.
        var available = Category(CleanupCategory.UserTemp);
        Assert.True(available.IsSelectable);
        Assert.False(available.HasStatusNote);

        // Не найденная категория: флажок неактивен и не отмечен, причина есть — она и будет подсказкой.
        var missing = Category(CleanupCategory.CrashDumps);
        Assert.False(missing.IsSelectable);
        Assert.False(missing.IsSelected);
        Assert.True(missing.HasStatusNote);
        Assert.Equal(_loc["Cleanup_Status_NotFound"], missing.StatusNote);
    }

    // ---------------- E: устаревший и изменившийся план ----------------

    [Fact]
    public async Task E1_ExpiredPlan_RequiresNewAnalysis()
    {
        await OpenConfirmationAsync();
        _service.Execute = (_, _) => Task.FromException<CleanupResult>(new CleanupPlanExpiredException());

        await _vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(CleanupStage.NotAnalyzed, _vm.Stage);
        Assert.Equal(_loc["Cleanup_Expired"], _vm.ErrorText);
        Assert.Empty(_vm.Categories);
        Assert.False(_vm.RequestCleanupCommand.CanExecute(null));
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
        Assert.True(_vm.AnalyzeCommand.CanExecute(null));
    }

    [Fact]
    public async Task E2_NewPlanDuringConfirmation_DoesNotReplaceTheConfirmedOne()
    {
        await OpenConfirmationAsync();
        var confirmed = _service.LastPlan!;

        // Анализ, запущенный с главного экрана, принёс новый план.
        _service.LastPlan = Plan();
        _service.RaisePlanChanged();

        Assert.Equal(CleanupStage.Confirming, _vm.Stage);
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Same(confirmed, Assert.Single(_service.Requests).Plan);
    }

    [Fact]
    public async Task E3_NewPlanWhileReviewing_ReplacesTheList_WithDefaultSelection()
    {
        await AnalyzeAsync();
        Category(CleanupCategory.EdgeCache).IsSelected = true;

        var fresh = Plan();
        _service.LastPlan = fresh;
        _service.RaisePlanChanged();

        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.False(Category(CleanupCategory.EdgeCache).IsSelected);
        _vm.RequestCleanupCommand.Execute(null);
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Same(fresh, Assert.Single(_service.Requests).Plan);
    }

    [Fact]
    public async Task E4_ServiceBusyWithAnotherAnalysis_ShowsError_AndRequiresNewAnalysis()
    {
        // Текущее поведение: сервис отклоняет выполнение во время анализа — план сбрасывается, нужен новый анализ.
        await OpenConfirmationAsync();
        _service.Execute = (_, _) => Task.FromException<CleanupResult>(new InvalidOperationException("Another cleanup operation is in progress."));

        await _vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(CleanupStage.NotAnalyzed, _vm.Stage);
        Assert.Equal(_loc["Cleanup_Error"], _vm.ErrorText);
        Assert.Empty(_vm.Categories);
        Assert.Single(_service.Requests);
    }

    // ---------------- P: безвозвратное удаление ----------------

    [Fact]
    public async Task P1_Permanent_RequiresSeparateAcknowledgement()
    {
        await OpenConfirmationAsync(permanent: true);

        Assert.Equal(_loc["Cleanup_Confirm_PermanentText"], _vm.ConfirmationText);
        Assert.Equal(_loc["Cleanup_DeletePermanently"], _vm.ConfirmButtonText);
        Assert.False(_vm.PermanentAcknowledged);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));

        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public async Task P2_PermanentWithAcknowledgement_SendsConfirmedPermanentRequest_AndResetsIt()
    {
        await OpenConfirmationAsync(permanent: true);

        _vm.PermanentAcknowledged = true;
        Assert.True(_vm.ConfirmCommand.CanExecute(null));
        await _vm.ConfirmCommand.ExecuteAsync(null);

        var request = Assert.Single(_service.Requests);
        Assert.Equal(DeletionMethod.Permanent, request.Method);
        Assert.True(request.PermanentDeletionConfirmed);
        Assert.False(_vm.PermanentAcknowledged);
        Assert.Equal(_loc["Cleanup_Result_Title"], _vm.ResultTitle);
    }

    [Fact]
    public async Task P3_Acknowledgement_IsResetOnCancel_AndOnEveryNewConfirmation()
    {
        await OpenConfirmationAsync(permanent: true);
        _vm.PermanentAcknowledged = true;

        _vm.CancelConfirmationCommand.Execute(null);
        Assert.False(_vm.PermanentAcknowledged);

        _vm.RequestCleanupCommand.Execute(null);
        Assert.False(_vm.PermanentAcknowledged);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task P4_SwitchingToPermanentDuringConfirmation_ClosesIt_AndUpdatesTheButtonState()
    {
        await OpenConfirmationAsync(permanent: false);
        Assert.True(_vm.ConfirmCommand.CanExecute(null));
        var notifications = 0;
        _vm.ConfirmCommand.CanExecuteChanged += (_, _) => notifications++;

        _vm.PermanentRequested = true;

        Assert.True(notifications > 0, "ConfirmCommand.CanExecuteChanged must be raised.");
        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(_service.Requests);

        // Новое подтверждение — уже для безвозвратного удаления и с отдельным согласием.
        _vm.RequestCleanupCommand.Execute(null);
        Assert.Equal(_loc["Cleanup_Confirm_PermanentText"], _vm.ConfirmationText);
        Assert.False(_vm.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task P4b_SwitchingBackToRecycleBin_AfterAcknowledgement_ClosesConfirmation()
    {
        await OpenConfirmationAsync(permanent: true);
        _vm.PermanentAcknowledged = true;

        _vm.PermanentRequested = false;

        Assert.Equal(CleanupStage.Ready, _vm.Stage);
        Assert.False(_vm.PermanentAcknowledged);
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public async Task P5_ButtonTexts_FollowTheMethod()
    {
        await AnalyzeAsync();
        Assert.Equal(_loc["Cleanup_MoveToRecycleBin"], _vm.ActionButtonText);

        _vm.PermanentRequested = true;
        Assert.Equal(_loc["Cleanup_DeletePermanently"], _vm.ActionButtonText);

        _vm.RequestCleanupCommand.Execute(null);
        Assert.Equal(_loc["Cleanup_DeletePermanently"], _vm.ConfirmButtonText);
    }

    // ---------------- Язык ----------------

    [Fact]
    public async Task LanguageChangeDuringConfirmation_UpdatesTexts_WithoutChangingTheRequest()
    {
        await OpenConfirmationAsync();

        _loc.SetLanguage("en-US");

        Assert.Equal(CleanupStage.Confirming, _vm.Stage);
        Assert.Equal([Line(CleanupCategory.UserTemp, 3000), Line(CleanupCategory.ShaderCache, 4000)], _vm.ConfirmationLines);
        Assert.Equal(_loc["Cleanup_MoveToRecycleBin"], _vm.ConfirmButtonText);
        await _vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(_service.Requests).Categories.SetEquals([CleanupCategory.UserTemp, CleanupCategory.ShaderCache]));
    }
}

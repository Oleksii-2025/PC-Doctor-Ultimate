using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.Cleanup;
using PcDoctor.Application.Dashboard;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.SystemInfo;

namespace PcDoctor.App.ViewModels;

/// <summary>Плитка показателя на главном экране.</summary>
/// <param name="Progress">Заполненность 0–100 для индикатора; <c>null</c> — индикатор не показывается.</param>
public sealed record MetricTile(string Glyph, string Title, string Value, string Caption, double? Progress)
{
    public bool HasProgress => Progress is not null;
}

/// <summary>Строка «название — значение» в карточке сведений о системе.</summary>
public sealed record InfoRow(string Label, string Value);

/// <summary>
/// Главный экран: оценка состояния, главные проблемы, ключевые показатели и сведения о системе.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject, INavigationAware
{
    private const int MaxIssuesOnDashboard = 4;

    private readonly IDashboardService _dashboardService;
    private readonly Localizer _localizer;
    private readonly INavigator _navigator;
    private readonly ILogger<DashboardViewModel> _logger;
    private SystemOverview? _overview;

    public DashboardViewModel(
        IDashboardService dashboardService,
        DiagnosticsSessionViewModel session,
        ICleanupService cleanupService,
        Localizer localizer,
        INavigator navigator,
        IUiDispatcher ui,
        ILogger<DashboardViewModel> logger)
    {
        _dashboardService = dashboardService;
        _cleanupService = cleanupService;
        _localizer = localizer;
        _navigator = navigator;
        _logger = logger;
        Session = session;

        session.PropertyChanged += OnSessionChanged;
        cleanupService.PlanChanged += (_, _) => ui.Post(ApplyCleanup);
        localizer.CultureChanged += (_, _) =>
        {
            ApplyOverview();
            ApplyReport();
            ApplyCleanup();
        };
        ApplyReport();
        ApplyCleanup();
    }

    private readonly ICleanupService _cleanupService;

    /// <summary>Идёт анализ временных файлов.</summary>
    [ObservableProperty]
    public partial bool IsCleanupAnalyzing { get; private set; }

    /// <summary>Показывать текст карточки «Очистка» (всегда, кроме времени анализа).</summary>
    [ObservableProperty]
    public partial bool ShowCleanupText { get; private set; }

    /// <summary>«Можно переместить в Корзину: N ГБ» или «Нечего очищать».</summary>
    [ObservableProperty]
    public partial string CleanupText { get; private set; } = string.Empty;

    [RelayCommand]
    private void OpenCleanup() => _navigator.NavigateTo<CleanupViewModel>();

    private void ApplyCleanup()
    {
        var plan = _cleanupService.LastPlan;
        IsCleanupAnalyzing = plan is null && _cleanupService.IsBusy;
        ShowCleanupText = !IsCleanupAnalyzing;

        // Анализа ещё не было (или он завершился ошибкой) — карточка не остаётся без заголовка.
        CleanupText = plan is null
            ? _localizer["Dashboard_Cleanup_NotAnalyzed"]
            : plan.DefaultSelectionBytes > 0
                ? _localizer.Format("Dashboard_Cleanup_Available", _localizer.FormatBytes(plan.DefaultSelectionBytes))
                : _localizer["Dashboard_Cleanup_Nothing"];
    }

    /// <summary>Фоновый анализ временных файлов для карточки «Очистка» — только чтение.</summary>
    private async Task EnsureCleanupScannedAsync()
    {
        if (_cleanupService.LastPlan is not null || _cleanupService.IsBusy)
        {
            return;
        }

        IsCleanupAnalyzing = true;
        try
        {
            await _cleanupService.ScanAsync().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Фоновый анализ: ошибку только пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRefreshFailed(_logger, ex);
        }
        finally
        {
            ApplyCleanup();
        }
    }

    public DiagnosticsSessionViewModel Session { get; }

    public ObservableCollection<MetricTile> Metrics { get; } = [];

    public ObservableCollection<InfoRow> SystemInfo { get; } = [];

    public ObservableCollection<ResultItem> TopIssues { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    [ObservableProperty]
    public partial bool HasScore { get; private set; }

    [ObservableProperty]
    public partial bool HasIssues { get; private set; }

    /// <summary>Оценка 0–100 для индикатора; 0, если проверки не было.</summary>
    [ObservableProperty]
    public partial double ScoreValue { get; private set; }

    [ObservableProperty]
    public partial string ScoreText { get; private set; } = "—";

    [ObservableProperty]
    public partial string ScoreStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial Severity? ScoreSeverity { get; private set; }

    public async Task OnNavigatedToAsync()
    {
        if (_overview is null)
        {
            await RefreshAsync().ConfigureAwait(true);
        }

        _ = EnsureCleanupScannedAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        HasError = false;
        try
        {
            var snapshot = await _dashboardService.GetSnapshotAsync().ConfigureAwait(true);
            _overview = snapshot.Overview;
            ApplyOverview();
            await Session.LoadAsync().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Ошибку показываем пользователю и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            HasError = true;
            LogRefreshFailed(_logger, ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ShowDetails() => _navigator.NavigateTo<DiagnosticsViewModel>();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiagnosticsSessionViewModel.Report))
        {
            ApplyReport();
        }
    }

    private void ApplyReport()
    {
        var loc = _localizer;
        TopIssues.Clear();

        if (Session.Report is { } report)
        {
            var score = report.Score;
            HasScore = true;
            ScoreValue = score.Value;
            ScoreText = score.Value.ToString(loc.Culture);
            ScoreSeverity = score.Severity;
            ScoreStatus = loc[score.Severity switch
            {
                Severity.Ok or Severity.Info => "Score_Good",
                Severity.Warning => "Score_Attention",
                _ => "Score_Critical",
            }];

            foreach (var issue in report.Issues.Take(MaxIssuesOnDashboard))
            {
                TopIssues.Add(Session.Formatter.Format(issue));
            }
        }
        else
        {
            HasScore = false;
            ScoreValue = 0;
            ScoreText = "—";
            ScoreSeverity = null;
            ScoreStatus = loc["Dashboard_Score_NotChecked"];
        }

        HasIssues = TopIssues.Count > 0;
    }

    private void ApplyOverview()
    {
        if (_overview is null)
        {
            return;
        }

        var loc = _localizer;
        var overview = _overview;

        Metrics.Clear();
        Metrics.Add(new MetricTile(
            "",
            loc["Dashboard_Metric_Cpu"],
            loc.Format("Dashboard_Cpu_Value", overview.LogicalProcessorCount),
            loc["Dashboard_Live_Pending"],
            Progress: null));
        Metrics.Add(new MetricTile(
            "",
            loc["Dashboard_Metric_Memory"],
            loc.FormatBytes(overview.TotalMemoryBytes),
            loc["Dashboard_Memory_Caption"],
            Progress: null));

        if (overview.SystemDrive is { } drive)
        {
            Metrics.Add(new MetricTile(
                "",
                $"{loc["Dashboard_Metric_SystemDrive"]} {drive.Name.TrimEnd('\\')}",
                (drive.UsedPercent / 100).ToString("P0", loc.Culture),
                loc.Format("Dashboard_Drive_Caption", loc.FormatBytes(drive.FreeBytes), loc.FormatBytes(drive.TotalBytes)),
                drive.UsedPercent));
        }

        var up = overview.Uptime;
        Metrics.Add(new MetricTile(
            "",
            loc["Dashboard_Metric_Uptime"],
            up.TotalDays >= 1
                ? loc.Format("Uptime_DaysHours", (int)up.TotalDays, up.Hours)
                : loc.Format("Uptime_HoursMinutes", up.Hours, up.Minutes),
            loc["Dashboard_Uptime_Caption"],
            Progress: null));

        SystemInfo.Clear();
        SystemInfo.Add(new InfoRow(loc["Dashboard_System_Computer"], overview.MachineName));
        SystemInfo.Add(new InfoRow(loc["Dashboard_System_Os"], overview.OsDescription));
        SystemInfo.Add(new InfoRow(loc["Dashboard_System_Build"], overview.OsVersion));
        SystemInfo.Add(new InfoRow(loc["Dashboard_System_Architecture"], overview.Is64BitOs ? "x64" : "x86"));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to load dashboard data")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);
}

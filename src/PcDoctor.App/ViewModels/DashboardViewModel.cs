using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.Application.Dashboard;
using PcDoctor.Core.Diagnostics;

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
/// Главный экран: оценка состояния, ключевые показатели и сведения о системе.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject, INavigationAware
{
    private readonly IDashboardService _dashboardService;
    private readonly Localizer _localizer;
    private readonly ILogger<DashboardViewModel> _logger;
    private DashboardSnapshot? _snapshot;

    public DashboardViewModel(IDashboardService dashboardService, Localizer localizer, ILogger<DashboardViewModel> logger)
    {
        _dashboardService = dashboardService;
        _localizer = localizer;
        _logger = logger;
        localizer.CultureChanged += (_, _) => ApplySnapshot();
    }

    public ObservableCollection<MetricTile> Metrics { get; } = [];

    public ObservableCollection<InfoRow> SystemInfo { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    [ObservableProperty]
    public partial bool HasScore { get; private set; }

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
        if (_snapshot is null)
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        HasError = false;
        try
        {
            _snapshot = await _dashboardService.GetSnapshotAsync().ConfigureAwait(true);
            ApplySnapshot();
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

    /// <summary>Запуск диагностики появится на этапе 2.</summary>
    [RelayCommand(CanExecute = nameof(CanRunCheck))]
    private static void RunCheck()
    {
    }

    private static bool CanRunCheck() => false;

    private void ApplySnapshot()
    {
        if (_snapshot is null)
        {
            return;
        }

        var loc = _localizer;
        var overview = _snapshot.Overview;

        if (_snapshot.HealthScore is { } score)
        {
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
        }
        else
        {
            HasScore = false;
            ScoreValue = 0;
            ScoreText = "—";
            ScoreSeverity = null;
            ScoreStatus = loc["Dashboard_Score_NotChecked"];
        }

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
                $"{drive.UsedPercent.ToString("0", loc.Culture)} %",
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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Общее состояние диагностики для главного экрана и раздела «Диагностика»:
/// запуск, прогресс, последний отчёт, дата последней проверки.
/// </summary>
public sealed partial class DiagnosticsSessionViewModel : ObservableObject
{
    private readonly IDiagnosticsService _service;
    private readonly Localizer _localizer;
    private readonly CheckResultFormatter _formatter;
    private readonly ILogger<DiagnosticsSessionViewModel> _logger;

    public DiagnosticsSessionViewModel(
        IDiagnosticsService service,
        Localizer localizer,
        CheckResultFormatter formatter,
        IUiDispatcher ui,
        ILogger<DiagnosticsSessionViewModel> logger)
    {
        _service = service;
        _localizer = localizer;
        _formatter = formatter;
        _logger = logger;

        service.RunStarted += (_, _) => ui.Post(() =>
        {
            IsRunning = true;
            HasError = false;
            ProgressValue = 0;
            ProgressText = localizer["Diagnostics_Running"];
        });

        service.ProgressChanged += (_, p) => ui.Post(() =>
        {
            ProgressValue = p.Total == 0 ? 0 : p.Completed * 100.0 / p.Total;
            if (p.Completed < p.Total)
            {
                ProgressText = localizer.Format("Diagnostics_Progress",
                    localizer[$"Category_{p.Current}"], p.Completed + 1, p.Total);
            }
        });

        service.RunCompleted += (_, report) => ui.Post(() =>
        {
            IsRunning = false;
            if (report is not null)
            {
                Report = report;
            }
            else
            {
                HasError = true;
            }
        });

        // Последняя проверка удалена из истории — главный экран показывает предыдущую (или «проверки не было»).
        service.LatestReportChanged += (_, report) => ui.Post(() => Report = report);

        localizer.CultureChanged += (_, _) => UpdateTexts();
        Report = service.LatestReport;
        UpdateTexts();
    }

    /// <summary>Последний отчёт; <c>null</c> — проверок ещё не было.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial DiagnosticReport? Report { get; private set; }

    public bool HasReport => Report is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string LastCheckText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    /// <summary>Подпись кнопки: «Запустить проверку» или «Проверить снова».</summary>
    [ObservableProperty]
    public partial string RunButtonText { get; private set; } = string.Empty;

    public CheckResultFormatter Formatter => _formatter;

    /// <summary>Подгружает последний сохранённый отчёт, если в памяти его ещё нет.</summary>
    public async Task LoadAsync()
    {
        if (Report is null)
        {
            Report = await _service.LoadLatestAsync().ConfigureAwait(true);
        }
    }

    partial void OnReportChanged(DiagnosticReport? value) => UpdateTexts();

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        try
        {
            await _service.RunAsync().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Ошибку показываем в интерфейсе и пишем в журнал.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRunFailed(_logger, ex);
            IsRunning = false;
            HasError = true;
        }
    }

    private bool CanRun() => !IsRunning;

    private void UpdateTexts()
    {
        var loc = _localizer;
        RunButtonText = loc[Report is null ? "Diagnostics_Run" : "Diagnostics_RunAgain"];
        if (Report is null)
        {
            LastCheckText = loc["Diagnostics_NeverRun"];
            SummaryText = loc["Diagnostics_Empty_Hint"];
        }
        else
        {
            LastCheckText = loc.Format("Diagnostics_LastCheck", _formatter.FormatTime(Report.CompletedUtc));
            SummaryText = loc.Format("Diagnostics_Summary", Report.CriticalCount, Report.WarningCount, Report.OkCount);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Diagnostics run failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}

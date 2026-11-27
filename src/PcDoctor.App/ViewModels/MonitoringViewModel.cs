using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Application.Monitoring;
using PcDoctor.Core.Monitoring;

namespace PcDoctor.App.ViewModels;

/// <summary>Вариант интервала опроса с локализованным названием («1 с»).</summary>
public sealed class IntervalOption : ObservableObject
{
    private readonly Localizer _localizer;

    public IntervalOption(TimeSpan interval, Localizer localizer)
    {
        Interval = interval;
        _localizer = localizer;
    }

    public TimeSpan Interval { get; }

    public string Title => _localizer.Format("Monitoring_Interval_Seconds", (int)Interval.TotalSeconds);

    public void Refresh() => OnPropertyChanged(nameof(Title));

    public override string ToString() => Title;
}

/// <summary>Строка раздела «Диски».</summary>
public sealed record DiskItemViewModel(string Title, string Detail, double UsedPercent, string PercentText, bool IsAvailable, bool IsRemovable, string KindText);

/// <summary>
/// Страница «Мониторинг». Сбор данных идёт только пока пользователь на странице и нажал «Запустить»:
/// уход со страницы останавливает его, а последние значения и графики сохраняются до следующего запуска.
/// </summary>
public sealed partial class MonitoringViewModel : ObservableObject, INavigationAware, INavigationLeaveAware
{
    /// <summary>Точек на графике: 2 мин при 1 с, 4 мин при 2 с, 10 мин при 5 с.</summary>
    public const int ChartCapacity = 120;

    private readonly IMonitoringService _service;
    private readonly Localizer _localizer;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;

    private readonly SampleHistory<double?> _cpuHistory = new(ChartCapacity);
    private readonly SampleHistory<double?> _memoryHistory = new(ChartCapacity);

    private long _session;
    private TimeSpan _sessionInterval = MonitoringIntervals.Default;
    private DateTimeOffset _sessionStartedUtc;
    private DateTimeOffset _lastSampleUtc;
    private double? _cpu;
    private bool _cpuFailed;
    private MemorySnapshot? _memory;
    private bool _memoryFailed;
    private IReadOnlyList<DiskUsage> _disks = [];

    public MonitoringViewModel(IMonitoringService service, Localizer localizer, IUiDispatcher dispatcher, TimeProvider timeProvider)
    {
        _service = service;
        _localizer = localizer;
        _dispatcher = dispatcher;
        _timeProvider = timeProvider;

        Intervals = [.. MonitoringIntervals.All.Select(i => new IntervalOption(i, localizer))];
        SelectedInterval = Intervals[0];

        service.SampleCollected += (_, sample) => _dispatcher.Post(() => Apply(sample));
        localizer.CultureChanged += (_, _) => _dispatcher.Post(OnCultureChanged);
        UpdateTexts();
    }

    public IReadOnlyList<IntervalOption> Intervals { get; }

    public ObservableCollection<DiskItemViewModel> Disks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeInterval))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    public partial bool IsRunning { get; private set; }

    /// <summary>Были ли данные хотя бы одного сеанса (иначе — пустое состояние страницы).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasData { get; private set; }

    public bool IsEmpty => !HasData;

    /// <summary>Интервал меняется только при остановленном мониторинге — на графике не смешиваются точки с разным шагом.</summary>
    public bool CanChangeInterval => !IsRunning;

    [ObservableProperty]
    public partial IntervalOption SelectedInterval { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DurationText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CpuValueText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CpuDetailText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CpuHasError { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<double?> CpuPoints { get; private set; } = [];

    [ObservableProperty]
    public partial string MemoryValueText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MemoryDetailText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MemoryAvailableText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool MemoryHasError { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<double?> MemoryPoints { get; private set; } = [];

    [ObservableProperty]
    public partial bool DisksHasError { get; private set; }

    [ObservableProperty]
    public partial string DisksStateText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string AxisStartLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string AxisMiddleLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string AxisEndLabel { get; private set; } = string.Empty;

    public Task OnNavigatedToAsync()
    {
        // Цикл мог завершиться без нас (например, при закрытии сервиса) — показываем фактическое состояние.
        if (IsRunning && (!_service.IsRunning || _service.SessionId != _session))
        {
            IsRunning = false;
        }

        UpdateTexts();
        return Task.CompletedTask;
    }

    /// <summary>Уход со страницы: сбор данных останавливается, последние значения и графики сохраняются.</summary>
    public void OnNavigatedFrom() => Stop();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (IsRunning)
        {
            return;
        }

        // Новый сеанс — новые графики: прежние точки могли быть сняты с другим интервалом.
        _cpuHistory.Clear();
        _memoryHistory.Clear();
        _cpu = null;
        _cpuFailed = false;
        _memory = null;
        _memoryFailed = false;
        _disks = [];
        DisksHasError = false;
        Disks.Clear();
        CpuPoints = [];
        MemoryPoints = [];

        _sessionInterval = SelectedInterval.Interval;
        _sessionStartedUtc = _timeProvider.GetUtcNow();
        _lastSampleUtc = _sessionStartedUtc;
        _session = _service.Start(_sessionInterval);
        IsRunning = true;
        HasData = true;
        UpdateTexts();
    }

    private bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        if (!IsRunning)
        {
            return;
        }

        // Только сигнал остановки — поток интерфейса не ждёт завершения фонового цикла.
        _service.RequestStop();
        IsRunning = false;
        UpdateTexts();
    }

    partial void OnSelectedIntervalChanged(IntervalOption value)
    {
        if (!HasData)
        {
            UpdateAxisLabels();
        }
    }

    /// <summary>Применяет замер в потоке интерфейса. Замеры прежних сеансов и пришедшие после остановки игнорируются.</summary>
    internal void Apply(MonitoringSample sample)
    {
        if (!IsRunning || sample.SessionId != _session)
        {
            return;
        }

        _lastSampleUtc = sample.TimestampUtc;

        _cpuFailed = sample.CpuFailed;
        if (sample.CpuPercent is { } cpu)
        {
            _cpu = cpu;
        }
        else if (sample.CpuFailed)
        {
            _cpu = null;
        }

        // Первый замер сеанса содержит только базовое показание CPU — точку графика не добавляем.
        if (sample.CpuPercent is not null || sample.CpuFailed || _cpuHistory.Count > 0 || _memoryHistory.Count > 0)
        {
            _cpuHistory.Add(sample.CpuPercent);
        }

        _memoryFailed = sample.MemoryFailed;
        _memory = sample.Memory ?? (sample.MemoryFailed ? null : _memory);
        _memoryHistory.Add(sample.Memory?.UsedPercent);

        if (sample.DisksFailed)
        {
            DisksHasError = true;
        }
        else if (sample.Disks is { } disks)
        {
            DisksHasError = false;
            _disks = disks;
            RebuildDisks();
        }

        CpuPoints = _cpuHistory.ToArray();
        MemoryPoints = _memoryHistory.ToArray();
        UpdateTexts();
    }

    private void OnCultureChanged()
    {
        foreach (var option in Intervals)
        {
            option.Refresh();
        }

        RebuildDisks();
        UpdateTexts();
    }

    private void RebuildDisks()
    {
        Disks.Clear();
        foreach (var disk in _disks)
        {
            Disks.Add(FormatDisk(disk));
        }
    }

    internal DiskItemViewModel FormatDisk(DiskUsage disk)
    {
        var title = disk.Label is null ? disk.Name : $"{disk.Name} ({disk.Label})";
        var kind = disk.Kind == DiskKind.Removable ? _localizer["Monitoring_Disk_Removable"] : string.Empty;
        if (!disk.IsAvailable)
        {
            return new DiskItemViewModel(title, _localizer["Monitoring_Disk_Unavailable"], 0, "—", false, disk.Kind == DiskKind.Removable, kind);
        }

        var detail = _localizer.Format(
            "Monitoring_Disk_Usage",
            _localizer.FormatBytes(disk.UsedBytes),
            _localizer.FormatBytes(disk.FreeBytes),
            _localizer.FormatBytes(disk.TotalBytes));
        return new DiskItemViewModel(title, detail, disk.UsedPercent, FormatPercent(disk.UsedPercent), true, disk.Kind == DiskKind.Removable, kind);
    }

    private void UpdateTexts()
    {
        StatusText = _localizer[IsRunning ? "Monitoring_Status_Running" : HasData ? "Monitoring_Status_Stopped" : "Monitoring_Status_NotStarted"];

        var duration = HasData ? _lastSampleUtc - _sessionStartedUtc : TimeSpan.Zero;
        DurationText = _localizer.Format("Monitoring_Duration", FormatDuration(duration));

        // Процессор
        CpuHasError = _cpuFailed;
        CpuValueText = _cpu is { } cpu ? FormatPercent(cpu) : "—";
        CpuDetailText = _cpuFailed
            ? _localizer["Monitoring_Error_Cpu"]
            : _cpu is null
                ? IsRunning ? _localizer["Monitoring_Measuring"] : string.Empty
                : _localizer.Format("Monitoring_UpdatedEvery", (int)_sessionInterval.TotalSeconds);

        // Память
        MemoryHasError = _memoryFailed;
        if (_memoryFailed)
        {
            MemoryValueText = "—";
            MemoryDetailText = _localizer["Monitoring_Error_Memory"];
            MemoryAvailableText = string.Empty;
        }
        else if (_memory is { } memory)
        {
            MemoryValueText = FormatPercent(memory.UsedPercent);
            MemoryDetailText = _localizer.Format("Monitoring_Memory_Used", _localizer.FormatBytes(memory.UsedBytes), _localizer.FormatBytes(memory.TotalBytes));
            MemoryAvailableText = _localizer.Format("Monitoring_Memory_Available", _localizer.FormatBytes(memory.AvailableBytes));
        }
        else
        {
            MemoryValueText = "—";
            MemoryDetailText = IsRunning ? _localizer["Monitoring_Measuring"] : string.Empty;
            MemoryAvailableText = string.Empty;
        }

        // Диски
        DisksStateText = DisksHasError
            ? _localizer["Monitoring_Error_Disks"]
            : _disks.Count == 0 && HasData && !IsRunning
                ? _localizer["Monitoring_Disks_Empty"]
                : _disks.Count == 0 && IsRunning ? _localizer["Monitoring_Measuring"] : string.Empty;

        UpdateAxisLabels();
    }

    /// <summary>Подписи оси времени соответствуют интервалу показанных данных: 120 точек × интервал.</summary>
    private void UpdateAxisLabels()
    {
        var interval = HasData ? _sessionInterval : SelectedInterval.Interval;
        var (start, middle) = AxisSpan(interval, ChartCapacity);
        AxisStartLabel = FormatAgo(start);
        AxisMiddleLabel = FormatAgo(middle);
        AxisEndLabel = _localizer["Monitoring_Axis_Now"];
    }

    /// <summary>Ширина окна графика и его середина, например 2 мин и 1 мин для 120 точек по 1 с.</summary>
    internal static (TimeSpan Start, TimeSpan Middle) AxisSpan(TimeSpan interval, int capacity)
    {
        var window = interval * capacity;
        return (window, window / 2);
    }

    private string FormatAgo(TimeSpan span) =>
        span.TotalSeconds % 60 == 0
            ? _localizer.Format("Monitoring_Axis_MinutesAgo", (int)span.TotalMinutes)
            : _localizer.Format("Monitoring_Axis_SecondsAgo", (int)span.TotalSeconds);

    private string FormatPercent(double percent) => (percent / 100).ToString("P0", _localizer.Culture);

    private static string FormatDuration(TimeSpan duration) =>
        duration < TimeSpan.Zero ? "00:00:00" : $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
}

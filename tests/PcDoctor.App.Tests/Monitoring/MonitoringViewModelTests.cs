using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcDoctor.App.ActionLog;
using PcDoctor.App.Localization;
using PcDoctor.App.Tests.ActionLog;
using PcDoctor.App.Services;
using PcDoctor.App.ViewModels;
using PcDoctor.Application.Monitoring;
using PcDoctor.Core.Monitoring;

namespace PcDoctor.App.Tests.Monitoring;

/// <summary>Сервис мониторинга под управлением теста: запоминает вызовы и выдаёт замеры по команде.</summary>
internal sealed class FakeMonitoringService : IMonitoringService
{
    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public List<TimeSpan> Intervals { get; } = [];

    public bool IsRunning { get; private set; }

    public long SessionId { get; private set; }

    public event EventHandler<MonitoringSample>? SampleCollected;

    public long Start(TimeSpan interval)
    {
        StartCalls++;
        Intervals.Add(MonitoringIntervals.Validate(interval));
        if (!IsRunning)
        {
            SessionId++;
            IsRunning = true;
        }

        return SessionId;
    }

    public void RequestStop()
    {
        StopCalls++;
        IsRunning = false;
    }

    public Task StopAsync()
    {
        RequestStop();
        return Task.CompletedTask;
    }

    /// <summary>Публикует замер, даже если сервис уже остановлен — так проверяется защита страницы от «опоздавших» замеров.</summary>
    public void Raise(MonitoringSample sample) => SampleCollected?.Invoke(this, sample);

    public void Dispose()
    {
    }
}

internal sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

[Collection(LocalizerTestGroup.Name)]
public sealed class MonitoringViewModelTests : IDisposable
{
    private const long Gb = 1L << 30;
    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeMonitoringService _service = new();
    private readonly FakeTimeProvider _time = new(T0);
    private readonly MonitoringViewModel _vm;

    public MonitoringViewModelTests()
    {
        Localizer.Instance.SetLanguage(Localizer.DefaultLanguage);
        _vm = new MonitoringViewModel(_service, Localizer.Instance, new ImmediateUiDispatcher(), _time);
    }

    public void Dispose() => _service.Dispose();

    private MonitoringSample Sample(int secondsFromStart, double? cpu = 30, bool cpuFailed = false, double memoryUsedGb = 12,
        IReadOnlyList<DiskUsage>? disks = null, bool disksFailed = false, bool memoryFailed = false, long? session = null) =>
        new(session ?? _service.SessionId, T0.AddSeconds(secondsFromStart), cpu, cpuFailed,
            memoryFailed ? null : MemorySnapshot.Create(16 * Gb, (long)((16 - memoryUsedGb) * Gb)), memoryFailed,
            disks, disksFailed);

    [Fact]
    public void BeforeStart_ShowsEmptyState_AndAxisForOneSecond()
    {
        Assert.True(_vm.IsEmpty);
        Assert.False(_vm.IsRunning);
        Assert.Equal("Мониторинг не запущен", _vm.StatusText);
        Assert.Equal("−2 мин", _vm.AxisStartLabel);
        Assert.Equal("−1 мин", _vm.AxisMiddleLabel);
        Assert.Equal("сейчас", _vm.AxisEndLabel);
        Assert.Equal(0, _service.StartCalls);
    }

    [Theory]
    [InlineData(1, "−2 мин", "−1 мин")]
    [InlineData(2, "−4 мин", "−2 мин")]
    [InlineData(5, "−10 мин", "−5 мин")]
    public void TimeAxis_MatchesSelectedInterval(int seconds, string start, string middle)
    {
        _vm.SelectedInterval = _vm.Intervals.Single(i => i.Interval == TimeSpan.FromSeconds(seconds));

        Assert.Equal(start, _vm.AxisStartLabel);
        Assert.Equal(middle, _vm.AxisMiddleLabel);

        _vm.StartCommand.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(seconds), _service.Intervals.Single());
        Assert.Equal(start, _vm.AxisStartLabel);
    }

    [Fact]
    public void Start_BeginsSession_AndLocksInterval()
    {
        _vm.StartCommand.Execute(null);

        Assert.Equal(1, _service.StartCalls);
        Assert.True(_vm.IsRunning);
        Assert.True(_vm.HasData);
        Assert.False(_vm.CanChangeInterval);
        Assert.False(_vm.StartCommand.CanExecute(null));
        Assert.True(_vm.StopCommand.CanExecute(null));
        Assert.Equal("Идёт мониторинг", _vm.StatusText);
        Assert.Equal("Измерение…", _vm.CpuDetailText);
    }

    [Fact]
    public void Samples_UpdateValues_ChartsDurationAndDisks()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(0, cpu: null, disks: [DiskUsage.Available("C:", "System", DiskKind.Fixed, 500 * Gb, 100 * Gb)]));

        Assert.Equal("—", _vm.CpuValueText);         // CPU ещё измеряется
        Assert.Empty(_vm.CpuPoints);
        Assert.Equal("75 %", _vm.MemoryValueText);
        Assert.Single(_vm.MemoryPoints);

        _service.Raise(Sample(1, cpu: 23.4));
        _service.Raise(Sample(65, cpu: 41.6));

        Assert.Equal("42 %", _vm.CpuValueText);
        Assert.Equal([23.4, 41.6], _vm.CpuPoints);
        Assert.Equal(3, _vm.MemoryPoints.Count);
        Assert.Equal("Обновление каждые 1 с", _vm.CpuDetailText);
        Assert.Equal("Длительность: 00:01:05", _vm.DurationText);
        Assert.Contains("Занято", _vm.MemoryDetailText, StringComparison.Ordinal);
        Assert.Contains("Доступно", _vm.MemoryAvailableText, StringComparison.Ordinal);

        var disk = Assert.Single(_vm.Disks);
        Assert.Equal("C: (System)", disk.Title);
        Assert.Equal("80 %", disk.PercentText);
        Assert.True(disk.IsAvailable);
    }

    [Fact]
    public void ChartHistory_IsBounded()
    {
        _vm.StartCommand.Execute(null);

        for (var i = 0; i < 1000; i++)
        {
            _service.Raise(Sample(i, cpu: i % 100));
        }

        Assert.Equal(MonitoringViewModel.ChartCapacity, _vm.CpuPoints.Count);
        Assert.Equal(MonitoringViewModel.ChartCapacity, _vm.MemoryPoints.Count);
        Assert.Equal(999 % 100, _vm.CpuPoints[^1]);
    }

    [Fact]
    public void Stop_StopsSampling_AndKeepsLastData()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(0));
        _service.Raise(Sample(1, cpu: 55));
        var points = _vm.CpuPoints;

        _vm.StopCommand.Execute(null);

        Assert.Equal(1, _service.StopCalls);
        Assert.False(_vm.IsRunning);
        Assert.True(_vm.HasData);
        Assert.True(_vm.CanChangeInterval);
        Assert.Equal("55 %", _vm.CpuValueText);
        Assert.Same(points, _vm.CpuPoints);
        Assert.Equal("Мониторинг остановлен — показаны последние данные", _vm.StatusText);
    }

    [Fact]
    public void LateSampleAfterStop_IsIgnored()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(1, cpu: 10));
        _vm.StopCommand.Execute(null);

        _service.Raise(Sample(2, cpu: 99)); // замер, «застрявший» в пути во время остановки

        Assert.Equal("10 %", _vm.CpuValueText);
        Assert.Single(_vm.CpuPoints);
    }

    [Fact]
    public void SampleFromPreviousSession_IsIgnored()
    {
        _vm.StartCommand.Execute(null);
        var oldSession = _service.SessionId;
        _vm.StopCommand.Execute(null);
        _vm.StartCommand.Execute(null);

        _service.Raise(Sample(5, cpu: 77, session: oldSession));

        Assert.Empty(_vm.CpuPoints);
        Assert.Equal("—", _vm.CpuValueText);
    }

    [Fact]
    public async Task LeavingPage_Stops_AndReturning_KeepsData_WithoutStartingAgain()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(0, cpu: null)); // первый замер сеанса: CPU ещё измеряется
        _service.Raise(Sample(1, cpu: 33));

        _vm.OnNavigatedFrom();
        Assert.Equal(1, _service.StopCalls);
        Assert.False(_vm.IsRunning);

        await _vm.OnNavigatedToAsync();
        Assert.Equal(1, _service.StartCalls); // возвращение не запускает новый цикл
        Assert.Equal("33 %", _vm.CpuValueText);
        Assert.Single(_vm.CpuPoints);

        _vm.OnNavigatedFrom(); // повторный уход — без лишних вызовов
        Assert.Equal(1, _service.StopCalls);

        _vm.StartCommand.Execute(null); // пользователь запускает снова
        Assert.Equal(2, _service.StartCalls);
        Assert.Empty(_vm.CpuPoints); // новый сеанс — новые графики
    }

    [Fact]
    public void AfterStop_ChangingInterval_KeepsAxisOfShownData_UntilNewStart()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(1));
        _vm.StopCommand.Execute(null);

        _vm.SelectedInterval = _vm.Intervals.Single(i => i.Interval == TimeSpan.FromSeconds(5));
        Assert.Equal("−2 мин", _vm.AxisStartLabel); // на графике всё ещё данные с шагом 1 с

        _vm.StartCommand.Execute(null);
        Assert.Equal("−10 мин", _vm.AxisStartLabel);
    }

    [Fact]
    public void MetricErrors_AreShownInTheirCards_AndClearOnRecovery()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(1, cpu: null, cpuFailed: true, memoryFailed: true, disksFailed: true));

        Assert.True(_vm.CpuHasError);
        Assert.Equal("Не удалось получить загрузку процессора. Попытка повторяется автоматически.", _vm.CpuDetailText);
        Assert.True(_vm.MemoryHasError);
        Assert.Equal("—", _vm.MemoryValueText);
        Assert.True(_vm.DisksHasError);
        Assert.StartsWith("Не удалось получить список дисков", _vm.DisksStateText, StringComparison.Ordinal);

        _service.Raise(Sample(2, cpu: 12, disks: []));
        Assert.False(_vm.CpuHasError);
        Assert.False(_vm.MemoryHasError);
        Assert.False(_vm.DisksHasError);
        Assert.Equal("12 %", _vm.CpuValueText);
    }

    [Fact]
    public void UnavailableAndRemovableDisks_AreShownSafely()
    {
        _vm.StartCommand.Execute(null);
        _service.Raise(Sample(0, disks:
        [
            DiskUsage.Available("C:", null, DiskKind.Fixed, 100 * Gb, 50 * Gb),
            DiskUsage.Unavailable("E:", DiskKind.Removable),
        ]));

        Assert.Equal(2, _vm.Disks.Count);
        var removed = _vm.Disks[1];
        Assert.False(removed.IsAvailable);
        Assert.Equal("—", removed.PercentText);
        Assert.Equal("Съёмный", removed.KindText);
        Assert.StartsWith("Недоступен", removed.Detail, StringComparison.Ordinal);

        _service.Raise(Sample(5, disks: [DiskUsage.Available("C:", null, DiskKind.Fixed, 100 * Gb, 50 * Gb)]));
        Assert.Single(_vm.Disks); // диск исчез — строка убрана
    }

    [Fact]
    public void TextsFollowLanguage()
    {
        try
        {
            _vm.StartCommand.Execute(null);
            _service.Raise(Sample(1, cpu: 50));

            Localizer.Instance.SetLanguage("en-US");
            Assert.Equal("Monitoring is running", _vm.StatusText);
            Assert.Equal("−2 min", _vm.AxisStartLabel);
            Assert.Equal("now", _vm.AxisEndLabel);
            Assert.Equal("1 s", _vm.Intervals[0].Title);

            Localizer.Instance.SetLanguage("fr-FR");
            Assert.Equal("Surveillance en cours", _vm.StatusText);
            Assert.Equal("maintenant", _vm.AxisEndLabel);
        }
        finally
        {
            Localizer.Instance.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Fact]
    public void Navigation_CallsLeaveHook_AndReusesThePage()
    {
        // Страница журнала действий создаёт ListCollectionView — нужен поток интерфейса.
        UiThread.Run(() =>
        {
            var actionLog = new ActionLogViewModel(new FakeActionLogService(), Localizer.Instance,
                new ActionLogTextFormatter(Localizer.Instance), new FakeCsvDialogs(), TimeProvider.System,
                NullLogger<ActionLogViewModel>.Instance);
            var services = new ServiceCollection();
            services.AddSingleton(_vm);
            services.AddSingleton(actionLog);
            using var provider = services.BuildServiceProvider();
            var main = new MainViewModel(provider, Localizer.Instance, NullLogger<MainViewModel>.Instance);
            var monitoring = main.MenuItems.Single(i => i.PageType == typeof(MonitoringViewModel));
            var log = main.MenuItems.Single(i => i.PageType == typeof(ActionLogViewModel)); // «Журнал действий»

            monitoring.IsSelected = true;
            _vm.StartCommand.Execute(null);
            log.IsSelected = true;           // уход со страницы

            Assert.Same(actionLog, main.CurrentPage);
            Assert.False(_vm.IsRunning);
            Assert.Equal(1, _service.StopCalls);

            monitoring.IsSelected = true;     // возвращение
            Assert.Same(_vm, main.CurrentPage);
            Assert.Equal(1, _service.StartCalls);
            Assert.False(_vm.IsRunning);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Menu_HasSeparateCheckHistoryAndActionLogPages()
    {
        var main = new MainViewModel(new ServiceCollection().BuildServiceProvider(), Localizer.Instance, NullLogger<MainViewModel>.Instance);

        Assert.Equal(
            [typeof(DashboardViewModel), typeof(DiagnosticsViewModel), typeof(MonitoringViewModel), typeof(CleanupViewModel),
             typeof(StartupViewModel), typeof(HistoryViewModel), typeof(ActionLogViewModel)],
            main.MenuItems.Select(i => i.PageType));
        Assert.Equal(["История", "Журнал действий"], main.MenuItems.TakeLast(2).Select(i => i.Title));
    }
}

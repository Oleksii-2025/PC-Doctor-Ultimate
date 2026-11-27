using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using PcDoctor.Application.Monitoring;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Monitoring;

namespace PcDoctor.Core.Tests.Monitoring;

/// <summary>Чтение метрик без обращения к системе: значения задаёт тест, обращения считаются.</summary>
internal sealed class FakeMetricsReader : ISystemMetricsReader
{
    private const long Gb = 1L << 30;
    private int _cpuReads;
    private int _memoryReads;
    private int _diskReads;

    public int CpuReads => Volatile.Read(ref _cpuReads);

    public int MemoryReads => Volatile.Read(ref _memoryReads);

    public int DiskReads => Volatile.Read(ref _diskReads);

    /// <summary>Номер чтения (с 1) → показание. По умолчанию каждое показание даёт 25 % загрузки.</summary>
    public Func<int, CpuTimes> Cpu { get; set; } = n => new CpuTimes(n * 750L, n * 800L, n * 200L);

    public Func<int, MemorySnapshot> Memory { get; set; } = _ => MemorySnapshot.Create(16 * Gb, 4 * Gb);

    public Func<int, IReadOnlyList<DiskUsage>> Disks { get; set; } = _ => [DiskUsage.Available("C:", null, DiskKind.Fixed, 100 * Gb, 40 * Gb)];

    /// <summary>Если задано — чтение памяти с этим номером ждёт, пока тест не откроет ворота.</summary>
    public (int Read, ManualResetEventSlim Gate, ManualResetEventSlim Entered)? BlockMemoryRead { get; set; }

    public CpuTimes ReadCpuTimes() => Cpu(Interlocked.Increment(ref _cpuReads));

    public MemorySnapshot ReadMemory()
    {
        var n = Interlocked.Increment(ref _memoryReads);
        if (BlockMemoryRead is { } block && block.Read == n)
        {
            block.Entered.Set();
            block.Gate.Wait(TimeSpan.FromSeconds(10));
        }

        return Memory(n);
    }

    public IReadOnlyList<DiskUsage> ReadDisks() => Disks(Interlocked.Increment(ref _diskReads));
}

/// <summary>Логгер, запоминающий записи для проверки ограничения журнала.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, formatter(state, exception)));

    public int Count(LogLevel level, string contains) =>
        Entries.Count(e => e.Level == level && e.Message.Contains(contains, StringComparison.Ordinal));
}

public sealed class MonitoringServiceTests : IAsyncDisposable
{
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeMetricsReader _reader = new();
    private readonly RecordingLogger<MonitoringService> _logger = new();
    private readonly Channel<MonitoringSample> _samples = Channel.CreateUnbounded<MonitoringSample>();
    private readonly MonitoringService _service;

    public MonitoringServiceTests()
    {
        _service = new MonitoringService(_reader, _time, _logger);
        _service.SampleCollected += (_, sample) => _samples.Writer.TryWrite(sample);
    }

    public async ValueTask DisposeAsync()
    {
        await _service.StopAsync();
        _service.Dispose();
    }

    private async Task<MonitoringSample> NextAsync()
    {
        using var timeout = new CancellationTokenSource(Wait);
        return await _samples.Reader.ReadAsync(timeout.Token);
    }

    private async Task AssertNoSampleAsync()
    {
        await Task.Delay(Quiet);
        Assert.False(_samples.Reader.TryRead(out var unexpected), $"Unexpected sample at {unexpected?.TimestampUtc}");
    }

    /// <summary>Сдвигает время и ждёт замер этого такта.</summary>
    private async Task<MonitoringSample> TickAsync(TimeSpan by)
    {
        _time.Advance(by);
        return await NextAsync();
    }

    [Fact]
    public async Task FirstSample_IsImmediate_WithMemoryAndDisks_AndCpuStillMeasuring()
    {
        var session = _service.Start(OneSecond);

        var first = await NextAsync();

        Assert.Equal(session, first.SessionId);
        Assert.Null(first.CpuPercent);
        Assert.False(first.CpuFailed);
        Assert.Equal(75, first.Memory!.UsedPercent, precision: 6);
        Assert.Single(first.Disks!);

        var second = await TickAsync(OneSecond);
        Assert.Equal(25, second.CpuPercent!.Value, precision: 6);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task Samples_ArriveOnlyAtTheSelectedInterval(int seconds)
    {
        var interval = TimeSpan.FromSeconds(seconds);
        _service.Start(interval);
        await NextAsync();

        if (seconds > 1)
        {
            _time.Advance(interval - OneSecond);
            await AssertNoSampleAsync();
            _time.Advance(OneSecond);
        }
        else
        {
            _time.Advance(interval);
        }

        var sample = await NextAsync();
        Assert.Equal(_time.GetUtcNow(), sample.TimestampUtc);
    }

    [Fact]
    public async Task InvalidInterval_IsRejected_AndNothingStarts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _service.Start(TimeSpan.FromSeconds(3)));
        Assert.False(_service.IsRunning);
        await AssertNoSampleAsync();
        Assert.Equal(0, _reader.CpuReads);
    }

    [Fact]
    public async Task RequestStop_StopsSampling_WithoutWaiting()
    {
        _service.Start(OneSecond);
        await NextAsync();
        await TickAsync(OneSecond);
        var readsBeforeStop = _reader.CpuReads;

        _service.RequestStop();

        Assert.False(_service.IsRunning);
        _time.Advance(TimeSpan.FromSeconds(30));
        await AssertNoSampleAsync();
        await _service.StopAsync(); // цикл действительно завершился
        Assert.Equal(readsBeforeStop, _reader.CpuReads);
    }

    [Fact]
    public async Task StartWhileRunning_DoesNotCreateASecondLoop()
    {
        var session = _service.Start(OneSecond);
        await NextAsync();

        Assert.Equal(session, _service.Start(OneSecond));
        Assert.Equal(session, _service.Start(TimeSpan.FromSeconds(5)));

        for (var i = 0; i < 3; i++)
        {
            await TickAsync(OneSecond);
        }

        await AssertNoSampleAsync();
        Assert.Equal(4, _reader.CpuReads); // базовое показание + 3 такта — одним циклом
    }

    [Fact]
    public async Task Restart_CreatesNewSession_AndStartsCpuMeasurementAgain()
    {
        var first = _service.Start(OneSecond);
        await NextAsync();
        await _service.StopAsync();

        var second = _service.Start(OneSecond);
        var sample = await NextAsync();

        Assert.NotEqual(first, second);
        Assert.Equal(second, sample.SessionId);
        Assert.Null(sample.CpuPercent); // новый сеанс — новая база для CPU
    }

    [Fact]
    public async Task SampleInFlight_WhenStopped_IsNotPublished()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        _reader.BlockMemoryRead = (2, gate, entered);
        _service.Start(OneSecond);
        await NextAsync();

        // FakeTimeProvider выполняет продолжение таймера в вызывающем потоке — сдвигаем время в фоне,
        // чтобы замер «висел» в другом потоке, как в настоящей программе.
        var tick = Task.Run(() => _time.Advance(OneSecond));
        Assert.True(entered.Wait(Wait)); // замер идёт прямо сейчас
        _service.RequestStop();          // пользователь ушёл со страницы
        gate.Set();                      // замер завершается уже после остановки
        await tick;

        await _service.StopAsync();
        await AssertNoSampleAsync();
    }

    [Fact]
    public async Task SampleInFlight_FromOldSession_IsNotPublishedIntoNewSession()
    {
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        _reader.BlockMemoryRead = (2, gate, entered);
        _service.Start(OneSecond);
        await NextAsync();
        var tick = Task.Run(() => _time.Advance(OneSecond));
        Assert.True(entered.Wait(Wait));

        _service.RequestStop();
        var newSession = _service.Start(OneSecond);
        var sample = await NextAsync(); // первый замер нового сеанса
        gate.Set();                     // старый замер завершается уже во время нового сеанса
        await tick;

        Assert.Equal(newSession, sample.SessionId);
        await AssertNoSampleAsync();
    }

    [Fact]
    public async Task Dispose_StopsLoop_AndStartAfterwardsIsRefused()
    {
        _service.Start(OneSecond);
        await NextAsync();

        _service.Dispose();

        Assert.False(_service.IsRunning);
        _time.Advance(TimeSpan.FromSeconds(10));
        await AssertNoSampleAsync();
        Assert.Throws<ObjectDisposedException>(() => _service.Start(OneSecond));
        _service.Dispose(); // повторный вызов безопасен
    }

    [Fact]
    public async Task FailingMetric_IsReportedInSample_AndLoopContinues()
    {
        _reader.Cpu = n => n is 2 or 3 ? throw new InvalidOperationException("counter unavailable") : new CpuTimes(n * 750L, n * 800L, n * 200L);
        _service.Start(OneSecond);
        await NextAsync();

        var failed = await TickAsync(OneSecond);
        Assert.True(failed.CpuFailed);
        Assert.Null(failed.CpuPercent);
        Assert.NotNull(failed.Memory); // остальные метрики работают

        Assert.True((await TickAsync(OneSecond)).CpuFailed);
        var rebased = await TickAsync(OneSecond); // показание 4 — новая база после сбоя
        Assert.False(rebased.CpuFailed);
        Assert.Null(rebased.CpuPercent);
        Assert.Equal(25, (await TickAsync(OneSecond)).CpuPercent!.Value, precision: 6);
    }

    [Fact]
    public async Task RepeatedError_IsLoggedOnce_RecoveryOnce_AndReminderAfterTenMinutes()
    {
        var failing = true;
        _reader.Memory = _ => Volatile.Read(ref failing) ? throw new IOException("memory status failed") : MemorySnapshot.Create(100, 50);
        _service.Start(OneSecond);
        await NextAsync();

        for (var i = 0; i < 20; i++)
        {
            Assert.True((await TickAsync(OneSecond)).MemoryFailed); // ошибка видна в каждом замере
        }

        Assert.Equal(1, _logger.Count(LogLevel.Warning, "memory"));

        Volatile.Write(ref failing, false);
        await TickAsync(OneSecond);
        await TickAsync(OneSecond);
        Assert.Equal(1, _logger.Count(LogLevel.Information, "memory is available again"));

        Volatile.Write(ref failing, true);
        await TickAsync(OneSecond);
        Assert.Equal(2, _logger.Count(LogLevel.Warning, "memory")); // новая серия ошибок — снова запись

        for (var i = 0; i < 9; i++)
        {
            await TickAsync(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(2, _logger.Count(LogLevel.Warning, "memory"));
        await TickAsync(TimeSpan.FromMinutes(1)); // прошло 10 минут — одно напоминание
        Assert.Equal(3, _logger.Count(LogLevel.Warning, "memory"));
    }

    [Fact]
    public async Task Disks_AreRefreshedEveryFiveSeconds_NotEveryTick()
    {
        _service.Start(OneSecond);
        Assert.NotNull((await NextAsync()).Disks);

        for (var i = 1; i <= 4; i++)
        {
            Assert.Null((await TickAsync(OneSecond)).Disks);
        }

        Assert.NotNull((await TickAsync(OneSecond)).Disks);
        Assert.Equal(2, _reader.DiskReads);
    }

    [Fact]
    public async Task DiskListFailure_IsReported_AndOtherMetricsContinue()
    {
        _reader.Disks = _ => throw new UnauthorizedAccessException("no access");
        _service.Start(OneSecond);

        var first = await NextAsync();

        Assert.True(first.DisksFailed);
        Assert.Null(first.Disks);
        Assert.NotNull(first.Memory);
        Assert.NotNull((await TickAsync(OneSecond)).Memory);
    }

    [Fact]
    public async Task FailingSubscriber_DoesNotStopMonitoring()
    {
        _service.SampleCollected += (_, _) => throw new InvalidOperationException("subscriber bug");
        _service.Start(OneSecond);
        await NextAsync();

        await TickAsync(OneSecond);

        Assert.True(_service.IsRunning);
        Assert.True(_logger.Count(LogLevel.Warning, "subscriber failed") >= 1);
    }
}

using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Monitoring;

namespace PcDoctor.Application.Monitoring;

/// <summary>Мониторинг CPU, памяти и дисков в реальном времени. Данные никуда не сохраняются и не отправляются.</summary>
public interface IMonitoringService : IDisposable
{
    bool IsRunning { get; }

    /// <summary>Номер текущего (или последнего) сеанса. Замеры прежних сеансов имеют другой номер.</summary>
    long SessionId { get; }

    /// <summary>
    /// Новый замер. Вызывается в фоновом потоке. Сразу после запуска приходит первый замер
    /// (память и диски; CPU ещё измеряется), затем — с выбранным интервалом.
    /// </summary>
    event EventHandler<MonitoringSample>? SampleCollected;

    /// <summary>
    /// Запускает сбор данных. Если мониторинг уже идёт, второй цикл не создаётся — возвращается номер текущего сеанса.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Интервал не 1, 2 или 5 секунд.</exception>
    long Start(TimeSpan interval);

    /// <summary>
    /// Останавливает сбор данных: только сигнал отмены, без ожидания — безопасно вызывать из потока интерфейса.
    /// После вызова замеры этого сеанса больше не приходят.
    /// </summary>
    void RequestStop();

    /// <summary>Останавливает и дожидается завершения цикла опроса.</summary>
    Task StopAsync();
}

public sealed partial class MonitoringService(
    ISystemMetricsReader reader,
    TimeProvider timeProvider,
    ILogger<MonitoringService> logger) : IMonitoringService
{
    /// <summary>Диски меняются медленно — их опрашиваем не чаще этого периода.</summary>
    public static readonly TimeSpan DiskRefreshPeriod = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private readonly MetricErrorLog _errors = new(timeProvider);
    private CancellationTokenSource? _cts;
    private Task _loop = Task.CompletedTask;
    private bool _disposed;

    public bool IsRunning { get; private set; }

    public long SessionId { get; private set; }

    public event EventHandler<MonitoringSample>? SampleCollected;

    public long Start(TimeSpan interval)
    {
        MonitoringIntervals.Validate(interval);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsRunning)
            {
                return SessionId;
            }

            var session = ++SessionId;
            var cts = new CancellationTokenSource();
            _cts = cts;
            IsRunning = true;
            _loop = Task.Run(() => RunAsync(session, interval, cts), CancellationToken.None);
            LogStarted(logger, session, interval.TotalSeconds);
            return session;
        }
    }

    public void RequestStop()
    {
        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            // Только сигнал: цикл завершится сам, CancellationTokenSource освободит он же.
            _cts?.Cancel();
            _cts = null;
            LogStopped(logger, SessionId);
        }
    }

    public async Task StopAsync()
    {
        Task loop;
        lock (_gate)
        {
            loop = _loop;
        }

        RequestStop();
        await loop.ConfigureAwait(false);
    }

    public void Dispose()
    {
        Task loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            loop = _loop;
        }

        RequestStop();

        // Цикл работает в пуле потоков и не нуждается в потоке интерфейса — ожидание не может привести к взаимоблокировке.
        if (!loop.Wait(DisposeTimeout))
        {
            LogDisposeTimeout(logger);
        }
    }

    private async Task RunAsync(long session, TimeSpan interval, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            CpuTimes? previousCpu = null;
            DateTimeOffset? lastDiskRead = null;

            // Таймер отсчитывает интервалы от момента запуска — создаём его до первого замера.
            using var timer = new PeriodicTimer(interval, timeProvider);

            // Первый замер сразу: память и диски; для CPU — только базовое показание.
            Publish(session, Collect(session, ref previousCpu, ref lastDiskRead));

            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Publish(session, Collect(session, ref previousCpu, ref lastDiskRead));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Нормальная остановка.
        }
#pragma warning disable CA1031 // Сбой цикла не должен ронять приложение: записываем и останавливаемся.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogLoopFailed(logger, ex);
            lock (_gate)
            {
                if (SessionId == session)
                {
                    IsRunning = false;
                    _cts = null;
                }
            }
        }
        finally
        {
            cts.Dispose();
        }
    }

    private MonitoringSample Collect(long session, ref CpuTimes? previousCpu, ref DateTimeOffset? lastDiskRead)
    {
        var now = timeProvider.GetUtcNow();

        double? cpu = null;
        var cpuFailed = false;
        try
        {
            var current = reader.ReadCpuTimes();
            if (previousCpu is { } previous)
            {
                cpu = CpuUsageCalculator.Calculate(previous, current);
            }

            previousCpu = current;
            Succeeded("cpu");
        }
#pragma warning disable CA1031 // Недоступная метрика отображается как ошибка в карточке, цикл продолжается.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            cpuFailed = true;
            previousCpu = null; // следующее удачное показание станет новой базой
            Failed("cpu", ex);
        }

        MemorySnapshot? memory = null;
        var memoryFailed = false;
        try
        {
            memory = reader.ReadMemory();
            Succeeded("memory");
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            memoryFailed = true;
            Failed("memory", ex);
        }

        IReadOnlyList<DiskUsage>? disks = null;
        var disksFailed = false;
        if (lastDiskRead is null || now - lastDiskRead.Value >= DiskRefreshPeriod)
        {
            lastDiskRead = now;
            try
            {
                disks = reader.ReadDisks();
                Succeeded("disks");
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                disksFailed = true;
                Failed("disks", ex);
            }
        }

        return new MonitoringSample(session, now, cpu, cpuFailed, memory, memoryFailed, disks, disksFailed);
    }

    private void Publish(long session, MonitoringSample sample)
    {
        lock (_gate)
        {
            // Замер, завершившийся уже после RequestStop или после запуска нового сеанса, не публикуется.
            if (!IsRunning || SessionId != session)
            {
                return;
            }
        }

        try
        {
            SampleCollected?.Invoke(this, sample);
        }
#pragma warning disable CA1031 // Ошибка подписчика не должна останавливать мониторинг.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSubscriberFailed(logger, ex);
        }
    }

    private void Failed(string metric, Exception error)
    {
        if (_errors.OnFailure(metric, error, out var suppressed) == MetricErrorLog.Decision.LogFailure)
        {
            LogMetricFailed(logger, error, metric, suppressed);
        }
    }

    private void Succeeded(string metric)
    {
        if (_errors.OnSuccess(metric) == MetricErrorLog.Decision.LogRecovery)
        {
            LogMetricRecovered(logger, metric);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring session {Session} started, interval {Seconds} s")]
    private static partial void LogStarted(ILogger logger, long session, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring session {Session} stopped")]
    private static partial void LogStopped(ILogger logger, long session);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Monitoring metric {Metric} is unavailable ({Suppressed} repeated errors were not logged since the last entry)")]
    private static partial void LogMetricFailed(ILogger logger, Exception exception, string metric, int suppressed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring metric {Metric} is available again")]
    private static partial void LogMetricRecovered(ILogger logger, string metric);

    [LoggerMessage(Level = LogLevel.Error, Message = "Monitoring loop failed and was stopped")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Monitoring sample subscriber failed")]
    private static partial void LogSubscriberFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Monitoring loop did not stop within the timeout on dispose")]
    private static partial void LogDisposeTimeout(ILogger logger);
}

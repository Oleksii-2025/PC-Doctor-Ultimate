using PcDoctor.Core.Monitoring;

namespace PcDoctor.Core.Tests.Monitoring;

public class CpuUsageCalculatorTests
{
    [Fact]
    public void UsesDifferenceBetweenReadings_NotCumulativeTime()
    {
        // С момента загрузки накоплено много времени; учитывается только приращение за интервал.
        var previous = new CpuTimes(Idle: 9_000_000, Kernel: 12_000_000, User: 3_000_000);
        // За интервал: простой +750, ядро +800 (включая простой), пользователь +200 → всего 1000, занято 250.
        var current = new CpuTimes(Idle: 9_000_750, Kernel: 12_000_800, User: 3_000_200);

        Assert.Equal(25, CpuUsageCalculator.Calculate(previous, current)!.Value, precision: 6);
    }

    [Fact]
    public void FullyIdle_IsZero_AndFullyBusy_IsHundred()
    {
        var start = new CpuTimes(100, 100, 100);

        Assert.Equal(0, CpuUsageCalculator.Calculate(start, new CpuTimes(200, 200, 100)));
        Assert.Equal(100, CpuUsageCalculator.Calculate(start, new CpuTimes(100, 150, 150)));
    }

    [Theory]
    [InlineData(0, 0, 0)]        // время не прошло
    [InlineData(-5, 10, 10)]     // счётчик простоя пошёл назад (сброс)
    [InlineData(5, -10, 20)]     // счётчик ядра пошёл назад
    [InlineData(50, 10, 10)]     // простоя больше, чем всего времени — противоречивые данные
    public void InvalidOrInsufficientReadings_GiveNoValue(long idleDelta, long kernelDelta, long userDelta)
    {
        var previous = new CpuTimes(1000, 1000, 1000);
        var current = new CpuTimes(1000 + idleDelta, 1000 + kernelDelta, 1000 + userDelta);

        Assert.Null(CpuUsageCalculator.Calculate(previous, current));
    }
}

public class MemorySnapshotTests
{
    private const long Gb = 1L << 30;

    [Fact]
    public void UsedAndPercent_AreCalculatedFromPhysicalMemory()
    {
        var memory = MemorySnapshot.Create(16 * Gb, 4 * Gb);

        Assert.Equal(12 * Gb, memory.UsedBytes);
        Assert.Equal(4 * Gb, memory.AvailableBytes);
        Assert.Equal(75, memory.UsedPercent, precision: 6);
    }

    [Fact]
    public void AvailableAboveTotal_IsClampedToTotal()
    {
        var memory = MemorySnapshot.Create(8 * Gb, 9 * Gb);

        Assert.Equal(0, memory.UsedBytes);
        Assert.Equal(0, memory.UsedPercent);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    [InlineData(100, -1)]
    public void InvalidValues_AreRejected(long total, long available)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemorySnapshot.Create(total, available));
    }
}

public class DiskUsageTests
{
    private const long Gb = 1L << 30;

    [Fact]
    public void AvailableDisk_HasUsedFreeAndPercent()
    {
        var disk = DiskUsage.Available("C:", "System", DiskKind.Fixed, 500 * Gb, 125 * Gb);

        Assert.True(disk.IsAvailable);
        Assert.Equal(375 * Gb, disk.UsedBytes);
        Assert.Equal(75, disk.UsedPercent, precision: 6);
        Assert.Equal("System", disk.Label);
    }

    [Fact]
    public void UnavailableDisk_HasNoSizes()
    {
        var disk = DiskUsage.Unavailable("E:", DiskKind.Removable);

        Assert.False(disk.IsAvailable);
        Assert.Equal(0, disk.TotalBytes);
        Assert.Equal(0, disk.UsedPercent);
    }

    [Fact]
    public void ZeroSizedDisk_IsTreatedAsUnavailable_AndBlankLabelIsDropped()
    {
        Assert.False(DiskUsage.Available("F:", "x", DiskKind.Removable, 0, 0).IsAvailable);
        Assert.Null(DiskUsage.Available("D:", "  ", DiskKind.Fixed, 10, 5).Label);
    }

    [Fact]
    public void FreeAboveTotal_IsClamped()
    {
        var disk = DiskUsage.Available("D:", null, DiskKind.Fixed, 100, 150);

        Assert.Equal(0, disk.UsedBytes);
    }
}

public class MonitoringIntervalsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void OneTwoAndFiveSeconds_AreValid(int seconds)
    {
        var interval = TimeSpan.FromSeconds(seconds);

        Assert.True(MonitoringIntervals.IsValid(interval));
        Assert.Equal(interval, MonitoringIntervals.Validate(interval));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    [InlineData(3000)]
    [InlineData(10000)]
    [InlineData(-1000)]
    public void OtherIntervals_AreRejected(int milliseconds)
    {
        var interval = TimeSpan.FromMilliseconds(milliseconds);

        Assert.False(MonitoringIntervals.IsValid(interval));
        Assert.Throws<ArgumentOutOfRangeException>(() => MonitoringIntervals.Validate(interval));
    }

    [Fact]
    public void DefaultIsOneSecond()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), MonitoringIntervals.Default);
    }
}

public class SampleHistoryTests
{
    [Fact]
    public void KeepsOnlyTheNewestPoints_UpToCapacity()
    {
        var history = new SampleHistory<int>(3);

        for (var i = 1; i <= 10; i++)
        {
            history.Add(i);
        }

        Assert.Equal(3, history.Count);
        Assert.Equal([8, 9, 10], history.ToArray());
    }

    [Fact]
    public void LongSession_DoesNotGrowBeyondCapacity()
    {
        var history = new SampleHistory<double?>(120);

        for (var i = 0; i < 100_000; i++)
        {
            history.Add(i % 3 == 1 ? null : i); // пропуски тоже хранятся
        }

        Assert.Equal(120, history.Count);
        Assert.Equal(120, history.ToArray().Length);
        Assert.Equal(99_999, history.ToArray()[^1]);
    }

    [Fact]
    public void PartialFill_KeepsOrder_AndClearEmpties()
    {
        var history = new SampleHistory<string>(5);
        history.Add("a");
        history.Add("b");

        Assert.Equal(["a", "b"], history.ToArray());

        history.Clear();
        Assert.Equal(0, history.Count);
        Assert.Empty(history.ToArray());
        history.Add("c");
        Assert.Equal(["c"], history.ToArray());
    }

    [Fact]
    public void TooSmallCapacity_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SampleHistory<int>(1));
    }
}

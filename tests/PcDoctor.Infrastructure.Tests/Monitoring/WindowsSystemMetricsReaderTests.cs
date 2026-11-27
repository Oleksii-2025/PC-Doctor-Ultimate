using PcDoctor.Core.Monitoring;
using PcDoctor.Infrastructure.Monitoring;

namespace PcDoctor.Infrastructure.Tests.Monitoring;

/// <summary>
/// Чтение настоящих показателей Windows (только чтение). Проверяются диапазоны и согласованность,
/// а не конкретные значения этого компьютера.
/// </summary>
public class WindowsSystemMetricsReaderTests
{
    private readonly WindowsSystemMetricsReader _reader = new();

    [Fact]
    public async Task CpuTimes_GrowBetweenReadings_AndGiveUsageWithinRange()
    {
        var first = _reader.ReadCpuTimes();
        await Task.Delay(300);
        var second = _reader.ReadCpuTimes();

        Assert.True(second.Kernel >= first.Kernel);
        Assert.True(second.User >= first.User);
        Assert.True(second.Idle >= first.Idle);
        var usage = CpuUsageCalculator.Calculate(first, second);
        Assert.NotNull(usage);
        Assert.InRange(usage.Value, 0, 100);
    }

    [Fact]
    public void Memory_IsPhysicalMemory_WithConsistentValues()
    {
        var memory = _reader.ReadMemory();

        Assert.True(memory.TotalBytes > 512L << 20);
        Assert.InRange(memory.AvailableBytes, 0, memory.TotalBytes);
        Assert.Equal(memory.TotalBytes - memory.AvailableBytes, memory.UsedBytes);
        Assert.InRange(memory.UsedPercent, 0, 100);
    }

    [Fact]
    public void Disks_IncludeTheSystemDrive_WithConsistentValues()
    {
        var disks = _reader.ReadDisks();
        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');

        var system = Assert.Single(disks, d => string.Equals(d.Name, systemDrive, StringComparison.OrdinalIgnoreCase));
        Assert.True(system.IsAvailable);
        Assert.Equal(DiskKind.Fixed, system.Kind);
        Assert.InRange(system.FreeBytes, 0, system.TotalBytes);
        Assert.InRange(system.UsedPercent, 0, 100);
        Assert.Equal(disks.Count, disks.Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(disks, d => Assert.Matches("^[A-Z]:$", d.Name));
    }

    [Fact]
    public void MissingDrive_IsReportedAsUnavailable_InsteadOfThrowing()
    {
        // Буква, которой нет на этом компьютере: так выглядит диск, исчезнувший между обновлениями.
        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var free = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).First(c => !used.Contains(c));

        var result = WindowsSystemMetricsReader.ReadDrive(new DriveInfo($"{free}:\\"), DiskKind.Removable);

        Assert.Null(result);
    }
}

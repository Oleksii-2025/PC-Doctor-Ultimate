using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Monitoring;
using PcDoctor.Infrastructure.Native;

namespace PcDoctor.Infrastructure.Monitoring;

/// <summary>
/// Показатели Windows для мониторинга: GetSystemTimes, GlobalMemoryStatusEx и DriveInfo.
/// Только чтение, права администратора не нужны.
/// </summary>
public sealed class WindowsSystemMetricsReader : ISystemMetricsReader
{
    public CpuTimes ReadCpuTimes()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            throw new System.ComponentModel.Win32Exception();
        }

        return new CpuTimes(idle, kernel, user);
    }

    public MemorySnapshot ReadMemory()
    {
        var status = NativeMethods.GetMemoryStatus();
        return MemorySnapshot.Create(checked((long)status.TotalPhys), checked((long)status.AvailPhys));
    }

    /// <summary>
    /// Локальные и съёмные диски. Сетевые диски не опрашиваются: при обрыве связи запрос может зависнуть.
    /// Съёмный диск без носителя пропускается; диск, который исчез или стал недоступен во время чтения, — «недоступен».
    /// </summary>
    public IReadOnlyList<DiskUsage> ReadDisks()
    {
        var result = new List<DiskUsage>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var kind = drive.DriveType switch
            {
                DriveType.Fixed => DiskKind.Fixed,
                DriveType.Removable => DiskKind.Removable,
                _ => (DiskKind?)null,
            };
            if (kind is null)
            {
                continue;
            }

            result.Add(ReadDrive(drive, kind.Value) ?? DiskUsage.Unavailable(Letter(drive), kind.Value));
        }

        // Пустой съёмный кард-ридер — не ошибка: просто убираем его из списка.
        return [.. result
            .Where(d => d.IsAvailable || d.Kind == DiskKind.Fixed)
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
    }

    internal static DiskUsage? ReadDrive(DriveInfo drive, DiskKind kind)
    {
        try
        {
            if (!drive.IsReady)
            {
                return null;
            }

            return DiskUsage.Available(Letter(drive), SafeLabel(drive), kind, drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Диск исчез или стал недоступен между перечислением и чтением.
            return null;
        }
    }

    private static string Letter(DriveInfo drive) => drive.Name.TrimEnd('\\');

    private static string? SafeLabel(DriveInfo drive)
    {
        try
        {
            return drive.VolumeLabel;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

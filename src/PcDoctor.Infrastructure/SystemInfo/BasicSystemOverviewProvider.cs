using Microsoft.Win32;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.SystemInfo;
using PcDoctor.Infrastructure.Native;

namespace PcDoctor.Infrastructure.SystemInfo;

/// <summary>
/// Базовые сведения о системе из Environment, DriveInfo и реестра (только чтение).
/// Подробная информация об оборудовании через WMI появится на этапе диагностики.
/// </summary>
public sealed class BasicSystemOverviewProvider : ISystemOverviewProvider
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const int FirstWindows11Build = 22000;

    public Task<SystemOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var overview = new SystemOverview(
            MachineName: Environment.MachineName,
            OsDescription: GetOsDisplayName(),
            OsVersion: Environment.OSVersion.Version.ToString(),
            Is64BitOs: Environment.Is64BitOperatingSystem,
            LogicalProcessorCount: Environment.ProcessorCount,
            Uptime: TimeSpan.FromMilliseconds(Environment.TickCount64),
            TotalMemoryBytes: (long)NativeMethods.GetMemoryStatus().TotalPhys,
            SystemDrive: GetSystemDrive());

        return Task.FromResult(overview);
    }

    private static string GetOsDisplayName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey, writable: false);
        var productName = key?.GetValue("ProductName") as string ?? "Windows";
        var displayVersion = key?.GetValue("DisplayVersion") as string;

        // В реестре Windows 11 ProductName по-прежнему содержит «Windows 10» — исправляем по номеру сборки.
        if (Environment.OSVersion.Version.Build >= FirstWindows11Build)
        {
            productName = productName.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(displayVersion) ? productName : $"{productName} {displayVersion}";
    }

    private static DriveSpace? GetSystemDrive()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrEmpty(root))
        {
            return null;
        }

        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady ? new DriveSpace(drive.Name, drive.TotalSize, drive.AvailableFreeSpace) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

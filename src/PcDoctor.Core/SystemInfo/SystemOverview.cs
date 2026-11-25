namespace PcDoctor.Core.SystemInfo;

/// <summary>
/// Базовые сведения о системе, доступные без прав администратора.
/// </summary>
public sealed record SystemOverview(
    string MachineName,
    string OsDescription,
    string OsVersion,
    bool Is64BitOs,
    int LogicalProcessorCount,
    TimeSpan Uptime,
    long TotalMemoryBytes,
    DriveSpace? SystemDrive);

/// <summary>
/// Заполненность диска.
/// </summary>
public sealed record DriveSpace(string Name, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;

    public double UsedPercent => TotalBytes <= 0 ? 0 : UsedBytes * 100.0 / TotalBytes;
}

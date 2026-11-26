namespace PcDoctor.Core.Diagnostics.Rules;

/// <summary>
/// Оценка свободного места на локальном диске.
/// Для системного диска дополнительно учитывается абсолютный объём: Windows нужно
/// место для обновлений, файла подкачки и временных файлов.
/// </summary>
public static class DiskSpaceRules
{
    public const string CheckId = "disk.space";

    public const double WarningFreePercent = 15;
    public const double CriticalFreePercent = 5;
    public const long SystemDriveWarningFreeBytes = 20L * 1024 * 1024 * 1024;
    public const long SystemDriveCriticalFreeBytes = 5L * 1024 * 1024 * 1024;

    public static CheckResult Evaluate(string driveName, long totalBytes, long freeBytes, bool isSystemDrive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driveName);
        if (totalBytes <= 0)
        {
            return Unavailable(driveName);
        }

        var free = Math.Clamp(freeBytes, 0, totalBytes);
        var freePercent = free * 100.0 / totalBytes;

        var critical = freePercent < CriticalFreePercent
            || (isSystemDrive && free < SystemDriveCriticalFreeBytes);
        var warning = freePercent < WarningFreePercent
            || (isSystemDrive && free < SystemDriveWarningFreeBytes);

        var (severity, prefix) = critical ? (Severity.Critical, "DiskSpace_Critical")
            : warning ? (Severity.Warning, "DiskSpace_Low")
            : (Severity.Ok, "DiskSpace_Ok");

        return new CheckResult(CheckId, CheckCategory.Storage, severity,
            $"{prefix}_Title", "DiskSpace_Detail",
            severity == Severity.Ok ? null : $"{prefix}_Recommendation",
            [CheckValue.Bytes(free), CheckValue.Bytes(totalBytes), CheckValue.Percent(freePercent)],
            driveName);
    }

    /// <summary>Диск есть, но прочитать его размер не удалось (нет доступа, не готов).</summary>
    public static CheckResult Unavailable(string driveName) =>
        new(CheckId, CheckCategory.Storage, Severity.Info,
            "DiskSpace_Unavailable_Title", "DiskSpace_Unavailable_Detail", null,
            [CheckValue.Plain(driveName)], driveName);
}

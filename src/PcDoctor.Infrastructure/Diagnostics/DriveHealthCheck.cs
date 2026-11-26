using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Состояние физических накопителей через WMI (пространство root\Microsoft\Windows\Storage).
/// Основные данные (HealthStatus, OperationalStatus) доступны обычному пользователю;
/// температура и износ (MSFT_StorageReliabilityCounter) — обычно только администратору.
/// Только чтение: используются исключительно запросы SELECT.
/// </summary>
public sealed partial class DriveHealthCheck(ILogger<DriveHealthCheck> logger) : IDiagnosticCheck
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    // MSFT_PhysicalDisk.OperationalStatus: 3 Degraded, 5 Predictive Failure, 6 Error, 7 Non-Recoverable Error
    private static readonly ushort[] FailureStatuses = [5, 6, 7];
    private static readonly ushort[] DegradedStatuses = [3];

    public string Id => DriveHealthRules.CheckId;

    public CheckCategory Category => CheckCategory.DriveHealth;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<CheckResult>>(() => Run(cancellationToken), cancellationToken);

    private List<CheckResult> Run(CancellationToken cancellationToken)
    {
        List<(string DeviceId, PhysicalDriveInfo Drive)> drives;
        try
        {
            drives = ReadPhysicalDisks();
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            LogStorageUnavailable(logger, ex);
            return [DriveHealthRules.Unavailable()];
        }

        if (drives.Count == 0)
        {
            return [DriveHealthRules.Unavailable()];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var counters = TryReadReliabilityCounters();

        var results = new List<CheckResult>();
        foreach (var (deviceId, drive) in drives)
        {
            var withCounters = counters is not null && counters.TryGetValue(deviceId, out var c)
                ? drive with { TemperatureCelsius = c.Temperature, WearPercent = c.Wear }
                : drive;
            results.AddRange(DriveHealthRules.Evaluate(withCounters));
        }

        if (counters is null)
        {
            results.Add(DriveHealthRules.CountersRequireElevation());
        }

        return results;
    }

    private static List<(string, PhysicalDriveInfo)> ReadPhysicalDisks()
    {
        using var searcher = new ManagementObjectSearcher(
            StorageScope,
            "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, Size FROM MSFT_PhysicalDisk");
        using var collection = searcher.Get();

        var drives = new List<(string, PhysicalDriveInfo)>();
        foreach (var item in collection.Cast<ManagementObject>())
        {
            using (item)
            {
                var operational = item["OperationalStatus"] as ushort[] ?? [];
                var health = ToHealth(item["HealthStatus"]);
                if (health == DriveHealthStatus.Healthy && operational.Any(DegradedStatuses.Contains))
                {
                    health = DriveHealthStatus.Warning;
                }

                drives.Add((
                    item["DeviceId"]?.ToString() ?? string.Empty,
                    new PhysicalDriveInfo(
                        Name: (item["FriendlyName"] as string)?.Trim() is { Length: > 0 } name ? name : "?",
                        MediaType: ToMediaType(item["MediaType"]),
                        BusType: ToBusType(item["BusType"]),
                        SizeBytes: Convert.ToInt64(item["Size"] ?? 0L, System.Globalization.CultureInfo.InvariantCulture),
                        Health: health,
                        PredictsFailure: operational.Any(FailureStatuses.Contains))));
            }
        }

        return drives;
    }

    /// <summary>Температура и износ. <c>null</c> — нет доступа или не поддерживается.</summary>
    private Dictionary<string, (double? Temperature, double? Wear)>? TryReadReliabilityCounters()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                StorageScope, "SELECT DeviceId, Temperature, Wear FROM MSFT_StorageReliabilityCounter");
            using var collection = searcher.Get();

            var counters = new Dictionary<string, (double?, double?)>();
            foreach (var item in collection.Cast<ManagementObject>())
            {
                using (item)
                {
                    var id = item["DeviceId"]?.ToString();
                    if (id is null)
                    {
                        continue;
                    }

                    // Значение 0 означает «не сообщается накопителем».
                    double? temperature = ToPositiveDouble(item["Temperature"]);
                    double? wear = item["Wear"] is null ? null : Convert.ToDouble(item["Wear"], System.Globalization.CultureInfo.InvariantCulture);
                    counters[id] = (temperature, wear);
                }
            }

            return counters.Count > 0 ? counters : null;
        }
        catch (Exception ex) when (IsAccessProblem(ex))
        {
            LogCountersUnavailable(logger, ex.Message);
            return null;
        }
    }

    private static bool IsAccessProblem(Exception ex) =>
        ex is ManagementException or UnauthorizedAccessException or COMException;

    private static double? ToPositiveDouble(object? value) =>
        value is null ? null
        : Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture) is var d && d > 0 ? d : null;

    private static DriveHealthStatus ToHealth(object? value) => Convert.ToInt32(value ?? 5, System.Globalization.CultureInfo.InvariantCulture) switch
    {
        0 => DriveHealthStatus.Healthy,
        1 => DriveHealthStatus.Warning,
        2 => DriveHealthStatus.Unhealthy,
        _ => DriveHealthStatus.Unknown,
    };

    private static DriveMediaType ToMediaType(object? value) => Convert.ToInt32(value ?? 0, System.Globalization.CultureInfo.InvariantCulture) switch
    {
        3 => DriveMediaType.Hdd,
        4 => DriveMediaType.Ssd,
        5 => DriveMediaType.Scm,
        _ => DriveMediaType.Unknown,
    };

    private static string ToBusType(object? value) => Convert.ToInt32(value ?? 0, System.Globalization.CultureInfo.InvariantCulture) switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        4 => "IEEE 1394",
        6 => "Fibre Channel",
        7 => "USB",
        8 => "RAID",
        9 => "iSCSI",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        13 => "MMC",
        14 or 15 => "Virtual",
        16 => "Storage Spaces",
        17 => "NVMe",
        _ => "—",
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Storage management (MSFT_PhysicalDisk) is unavailable")]
    private static partial void LogStorageUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive reliability counters are unavailable: {Reason}")]
    private static partial void LogCountersUnavailable(ILogger logger, string reason);
}

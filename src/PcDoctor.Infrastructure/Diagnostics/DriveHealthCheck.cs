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
/// <para>
/// Перебор результатов каждого запроса ограничен по времени (<see cref="QueryTimeout"/> на шаг): если WMI не ответила
/// в срок, проверка считается невыполненной (<see cref="CheckResult.Failed"/>), а не «в норме» и не «данные недоступны».
/// Подключение к WMI собственного срока не имеет — его ограничивает тайм-аут проверки в службе диагностики.
/// </para>
/// </summary>
public sealed partial class DriveHealthCheck(ILogger<DriveHealthCheck> logger) : IDiagnosticCheck
{
    /// <summary>Срок одного шага перебора результатов запроса WMI.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15);

    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    // Коды отказа в доступе: E_ACCESSDENIED и WBEM_E_ACCESS_DENIED.
    private const int AccessDeniedHResult = unchecked((int)0x80070005);
    private const int WbemAccessDeniedHResult = unchecked((int)0x80041003);

    // MSFT_PhysicalDisk.OperationalStatus: 3 Degraded, 5 Predictive Failure, 6 Error, 7 Non-Recoverable Error
    private static readonly ushort[] FailureStatuses = [5, 6, 7];
    private static readonly ushort[] DegradedStatuses = [3];

    public string Id => DriveHealthRules.CheckId;

    public CheckCategory Category => CheckCategory.DriveHealth;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<CheckResult>>(() => Run(cancellationToken), cancellationToken);

    private List<CheckResult> Run(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<(string DeviceId, PhysicalDriveInfo Drive)> drives;
        try
        {
            drives = ReadPhysicalDisks(cancellationToken);
        }
        catch (Exception ex) when (IsAccessProblem(ex) || IsTimeout(ex))
        {
            LogStorageUnavailable(logger, ex);
            return [StorageFailureResult(ex)];
        }

        if (drives.Count == 0)
        {
            return [DriveHealthRules.Unavailable()];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (countersStatus, counters) = TryReadReliabilityCounters(cancellationToken);

        var results = new List<CheckResult>();
        foreach (var (deviceId, drive) in drives)
        {
            var withCounters = counters is not null && counters.TryGetValue(deviceId, out var c)
                ? drive with { TemperatureCelsius = c.Temperature, WearPercent = c.Wear }
                : drive;
            results.AddRange(DriveHealthRules.Evaluate(withCounters));
        }

        if (CountersNote(countersStatus) is { } note)
        {
            results.Add(note);
        }

        return results;
    }

    /// <summary>
    /// Основной запрос о накопителях не удался: тайм-аут — проверка не выполнена (данных нет из-за сбоя, а не потому,
    /// что Windows их не предоставляет); иначе — сведения недоступны (информационно, без штрафа).
    /// </summary>
    internal CheckResult StorageFailureResult(Exception exception) =>
        IsTimeout(exception) ? CheckResult.Failed(Id, Category) : DriveHealthRules.Unavailable();

    /// <summary>
    /// Пояснение к температуре и износу:
    /// нет доступа — «нужны права администратора»; тайм-аут — проверка выполнена не полностью;
    /// другой сбой — без пояснения (запись в журнале); данные получены — без пояснения.
    /// </summary>
    internal CheckResult? CountersNote(CountersStatus status) => status switch
    {
        CountersStatus.NoAccess => DriveHealthRules.CountersRequireElevation(),
        CountersStatus.TimedOut => CheckResult.Failed(Id, Category),
        _ => null,
    };

    /// <summary>
    /// Параметры запросов WMI: результаты перебираются по мере поступления (полусинхронно), каждый шаг — не дольше
    /// <see cref="QueryTimeout"/>; перебор однократный.
    /// </summary>
    internal static System.Management.EnumerationOptions CreateQueryOptions() => new()
    {
        Timeout = QueryTimeout,
        ReturnImmediately = true,
        Rewindable = false,
    };

    private static List<(string, PhysicalDriveInfo)> ReadPhysicalDisks(CancellationToken cancellationToken)
    {
        using var searcher = new ManagementObjectSearcher(
            StorageScope,
            "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, Size FROM MSFT_PhysicalDisk",
            CreateQueryOptions());
        using var collection = searcher.Get();

        var drives = new List<(string, PhysicalDriveInfo)>();
        foreach (var item in collection.Cast<ManagementObject>())
        {
            using (item)
            {
                cancellationToken.ThrowIfCancellationRequested();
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

    /// <summary>Чем закончилось чтение температуры и износа.</summary>
    internal enum CountersStatus
    {
        Available,

        /// <summary>Доступ не дан: отказ в доступе или пустой ответ (так WMI отвечает без прав администратора).</summary>
        NoAccess,

        /// <summary>WMI не ответила в срок.</summary>
        TimedOut,

        /// <summary>Другой сбой WMI — не связан с правами и не тайм-аут.</summary>
        Failed,
    }

    /// <summary>Температура и износ.</summary>
    private (CountersStatus Status, Dictionary<string, (double? Temperature, double? Wear)>? Counters) TryReadReliabilityCounters(
        CancellationToken cancellationToken)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                StorageScope, "SELECT DeviceId, Temperature, Wear FROM MSFT_StorageReliabilityCounter", CreateQueryOptions());
            using var collection = searcher.Get();

            var counters = new Dictionary<string, (double?, double?)>();
            foreach (var item in collection.Cast<ManagementObject>())
            {
                using (item)
                {
                    cancellationToken.ThrowIfCancellationRequested();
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

            return counters.Count > 0 ? (CountersStatus.Available, counters) : (CountersStatus.NoAccess, null);
        }
        catch (Exception ex) when (IsAccessProblem(ex) || IsTimeout(ex))
        {
            var status = ClassifyCountersFailure(ex);
            LogCountersUnavailable(logger, status, ex.Message);
            return (status, null);
        }
    }

    /// <summary>Сбой чтения счётчиков: подтверждённый отказ в доступе, тайм-аут или другой сбой.</summary>
    internal static CountersStatus ClassifyCountersFailure(Exception exception) =>
        IsAccessDenied(exception) ? CountersStatus.NoAccess
        : IsTimeout(exception) ? CountersStatus.TimedOut
        : CountersStatus.Failed;

    // Коды тайм-аута: WBEM_E_TIMED_OUT и HRESULT_FROM_WIN32(ERROR_TIMEOUT).
    private const int WbemTimedOutHResult = unchecked((int)0x80043001);
    private const int Win32TimeoutHResult = unchecked((int)0x800705B4);

    /// <summary>WMI не ответила в срок (перебор с <see cref="QueryTimeout"/> или тайм-аут вызова COM).</summary>
    internal static bool IsTimeout(Exception exception) => exception switch
    {
        TimeoutException => true,
        ManagementException management => IsTimeoutStatus(management.ErrorCode),
        COMException { HResult: WbemTimedOutHResult or Win32TimeoutHResult } => true,
        _ => false,
    };

    /// <summary>Код результата WMI означает истечение срока (WBEM_S_TIMEDOUT).</summary>
    internal static bool IsTimeoutStatus(ManagementStatus status) => status == ManagementStatus.Timedout;

    internal static bool IsAccessDenied(Exception exception) => exception switch
    {
        UnauthorizedAccessException => true,
        ManagementException { ErrorCode: ManagementStatus.AccessDenied } => true,
        COMException { HResult: AccessDeniedHResult or WbemAccessDeniedHResult } => true,
        _ => false,
    };

    /// <summary>Ошибки WMI, которые обрабатываются проверкой (тайм-аут из них выделяется отдельно — <see cref="IsTimeout"/>).</summary>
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive reliability counters are unavailable ({Status}): {Reason}")]
    private static partial void LogCountersUnavailable(ILogger logger, CountersStatus status, string reason);
}

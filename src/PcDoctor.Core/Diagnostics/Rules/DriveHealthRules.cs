namespace PcDoctor.Core.Diagnostics.Rules;

/// <summary>Состояние накопителя по данным Windows (MSFT_PhysicalDisk.HealthStatus).</summary>
public enum DriveHealthStatus
{
    Healthy,
    Warning,
    Unhealthy,
    Unknown,
}

public enum DriveMediaType
{
    Unknown,
    Hdd,
    Ssd,
    Scm,
}

/// <summary>
/// Сведения о физическом накопителе. Температура и износ доступны не всегда
/// (часто только с правами администратора) — тогда <c>null</c>.
/// </summary>
public sealed record PhysicalDriveInfo(
    string Name,
    DriveMediaType MediaType,
    string BusType,
    long SizeBytes,
    DriveHealthStatus Health,
    bool PredictsFailure,
    double? TemperatureCelsius = null,
    double? WearPercent = null);

/// <summary>
/// Оценка состояния накопителей.
/// </summary>
public static class DriveHealthRules
{
    public const string CheckId = "drive.health";
    public const double WearWarningPercent = 80;
    public const double WearCriticalPercent = 95;
    public const double TemperatureWarningCelsius = 70;

    public static IReadOnlyList<CheckResult> Evaluate(PhysicalDriveInfo drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        var results = new List<CheckResult>();

        IReadOnlyList<CheckValue> description =
        [
            CheckValue.Key($"MediaType_{drive.MediaType}"),
            CheckValue.Plain(drive.BusType),
            CheckValue.Bytes(drive.SizeBytes),
        ];

        var (severity, prefix) = drive switch
        {
            { PredictsFailure: true } or { Health: DriveHealthStatus.Unhealthy } => (Severity.Critical, "DriveHealth_Critical"),
            { Health: DriveHealthStatus.Warning } => (Severity.Warning, "DriveHealth_Warning"),
            { Health: DriveHealthStatus.Healthy } => (Severity.Ok, "DriveHealth_Ok"),
            _ => (Severity.Info, "DriveHealth_Unknown"),
        };

        results.Add(new CheckResult(CheckId, CheckCategory.DriveHealth, severity,
            $"{prefix}_Title", $"{prefix}_Detail",
            severity is Severity.Warning or Severity.Critical ? $"{prefix}_Recommendation" : null,
            description, drive.Name));

        if (drive.WearPercent is { } wear && wear >= WearWarningPercent)
        {
            results.Add(new CheckResult(CheckId, CheckCategory.DriveHealth,
                wear >= WearCriticalPercent ? Severity.Critical : Severity.Warning,
                "DriveWear_Title", "DriveWear_Detail", "DriveWear_Recommendation",
                [CheckValue.Percent(wear)], drive.Name));
        }

        if (drive.TemperatureCelsius is { } temperature && temperature >= TemperatureWarningCelsius)
        {
            results.Add(new CheckResult(CheckId, CheckCategory.DriveHealth, Severity.Warning,
                "DriveTemperature_Title", "DriveTemperature_Detail", "DriveTemperature_Recommendation",
                [CheckValue.Celsius(temperature)], drive.Name));
        }

        return results;
    }

    /// <summary>Сведения о накопителях получить не удалось (служба хранилища недоступна).</summary>
    public static CheckResult Unavailable() =>
        new(CheckId, CheckCategory.DriveHealth, Severity.Info,
            "DriveHealth_Unavailable_Title", "DriveHealth_Unavailable_Detail", null, []);

    /// <summary>Температура и износ недоступны без прав администратора — основная проверка выполнена.</summary>
    public static CheckResult CountersRequireElevation() =>
        new(CheckId, CheckCategory.DriveHealth, Severity.Info,
            "DriveCounters_NoAccess_Title", "DriveCounters_NoAccess_Detail", null, []);
}

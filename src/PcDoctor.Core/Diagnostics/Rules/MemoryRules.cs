namespace PcDoctor.Core.Diagnostics.Rules;

/// <summary>
/// Оценка использования оперативной памяти.
/// </summary>
public static class MemoryRules
{
    public const string CheckId = "memory.usage";
    public const double WarningThreshold = 80;
    public const double CriticalThreshold = 95;

    public static CheckResult Evaluate(long totalBytes, long availableBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalBytes);
        var available = Math.Clamp(availableBytes, 0, totalBytes);
        var used = totalBytes - available;
        var usedPercent = used * 100.0 / totalBytes;

        IReadOnlyList<CheckValue> values =
            [CheckValue.Bytes(used), CheckValue.Bytes(totalBytes), CheckValue.Percent(usedPercent)];

        var (severity, prefix) = usedPercent switch
        {
            >= CriticalThreshold => (Severity.Critical, "Memory_Critical"),
            >= WarningThreshold => (Severity.Warning, "Memory_High"),
            _ => (Severity.Ok, "Memory_Ok"),
        };

        return new CheckResult(CheckId, CheckCategory.Memory, severity,
            $"{prefix}_Title", "Memory_Detail",
            severity == Severity.Ok ? null : $"{prefix}_Recommendation",
            values);
    }
}

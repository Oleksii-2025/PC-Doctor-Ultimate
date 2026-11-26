namespace PcDoctor.Core.Diagnostics.Rules;

/// <summary>Процесс и его доля загрузки процессора за время замера.</summary>
public sealed record ProcessLoad(string Name, double CpuPercent);

/// <summary>
/// Оценка загрузки процессора. Кратковременные пики нормальны, поэтому даже
/// очень высокая загрузка — предупреждение, а не критическая проблема.
/// </summary>
public static class CpuRules
{
    public const string CheckId = "cpu.load";

    /// <summary>Средняя загрузка за время замера, начиная с которой выдаётся предупреждение.</summary>
    public const double WarningThreshold = 85;

    public static CheckResult Evaluate(double loadPercent, string? processorName, IReadOnlyList<ProcessLoad> topProcesses)
    {
        ArgumentNullException.ThrowIfNull(topProcesses);
        var load = Math.Clamp(loadPercent, 0, 100);

        // Процессы упоминаются, только если какие-то из них заметно нагружали процессор.
        var (detailKey, values) = topProcesses.Count == 0
            ? ("Cpu_Detail", (IReadOnlyList<CheckValue>)[CheckValue.Percent(load)])
            : ("Cpu_DetailWithTop", [CheckValue.Percent(load), CheckValue.Plain(string.Join(", ", topProcesses.Select(p => p.Name)))]);

        return load >= WarningThreshold
            ? new CheckResult(CheckId, CheckCategory.Cpu, Severity.Warning,
                "Cpu_High_Title", detailKey, "Cpu_High_Recommendation", values, processorName)
            : new CheckResult(CheckId, CheckCategory.Cpu, Severity.Ok,
                "Cpu_Ok_Title", detailKey, null, values, processorName);
    }
}

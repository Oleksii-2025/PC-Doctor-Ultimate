namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Итог диагностики: все результаты и общая оценка.
/// </summary>
public sealed record DiagnosticReport(
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    HealthScore Score,
    IReadOnlyList<CheckResult> Results)
{
    public int CriticalCount => Results.Count(r => r.Severity == Severity.Critical);

    public int WarningCount => Results.Count(r => r.Severity == Severity.Warning);

    public int OkCount => Results.Count(r => r.Severity == Severity.Ok);

    /// <summary>Количество проблем: критичные и предупреждения.</summary>
    public int IssueCount => CriticalCount + WarningCount;

    public TimeSpan Duration => CompletedUtc > StartedUtc ? CompletedUtc - StartedUtc : TimeSpan.Zero;

    /// <summary>Проблемы, начиная с самых серьёзных.</summary>
    public IEnumerable<CheckResult> Issues =>
        Results
            .Where(r => r.Severity is Severity.Warning or Severity.Critical)
            .OrderByDescending(r => r.Severity)
            .ThenBy(r => r.Category);
}

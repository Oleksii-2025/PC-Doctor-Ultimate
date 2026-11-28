namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Расчёт общей оценки состояния 0–100.
/// <list type="bullet">
/// <item>Старт со 100 баллов.</item>
/// <item>Предупреждение: −<see cref="WarningPenalty"/>, критическая проблема: −<see cref="CriticalPenalty"/>.</item>
/// <item>Штраф одной категории не больше <see cref="MaxPenaltyPerCategory"/> — десяток мелких
/// записей в журнале не «перевесит» исправное железо.</item>
/// <item>Есть хотя бы одна критическая проблема — оценка не выше <see cref="MaxScoreWithCritical"/>
/// (никогда не «Хорошее состояние»).</item>
/// <item>Хотя бы одна проверка не выполнена (ошибка или тайм-аут) — оценка не выше <see cref="MaxScoreWhenIncomplete"/>:
/// без полных данных нельзя утверждать «хорошее состояние».</item>
/// <item>Информационные результаты (в том числе «данные недоступны» без ошибки) и результаты «в норме» оценку не меняют.</item>
/// </list>
/// </summary>
public static class HealthScoreCalculator
{
    public const int WarningPenalty = 8;
    public const int CriticalPenalty = 20;
    public const int MaxPenaltyPerCategory = 30;
    public const int MaxScoreWithCritical = 69;

    /// <summary>Наибольшая оценка, если какая-то проверка не выполнена: ниже границы «хорошего состояния».</summary>
    public const int MaxScoreWhenIncomplete = HealthScore.GoodThreshold - 1;

    public static HealthScore Calculate(IEnumerable<CheckResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var list = results as IReadOnlyCollection<CheckResult> ?? [.. results];

        var penalty = list
            .GroupBy(r => r.Category)
            .Sum(g => Math.Min(MaxPenaltyPerCategory, g.Sum(PenaltyFor)));

        var score = Math.Max(HealthScore.Min, HealthScore.Max - penalty);
        if (list.Any(r => r.Severity == Severity.Critical))
        {
            score = Math.Min(score, MaxScoreWithCritical);
        }

        if (list.Any(CheckResult.IsFailed))
        {
            score = Math.Min(score, MaxScoreWhenIncomplete);
        }

        return new HealthScore(score);
    }

    private static int PenaltyFor(CheckResult result) => result.Severity switch
    {
        Severity.Warning => WarningPenalty,
        Severity.Critical => CriticalPenalty,
        _ => 0,
    };
}

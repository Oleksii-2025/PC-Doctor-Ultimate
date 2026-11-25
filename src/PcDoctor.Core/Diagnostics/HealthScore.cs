namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Итоговая оценка состояния компьютера по шкале 0–100.
/// </summary>
public readonly record struct HealthScore
{
    public const int Min = 0;
    public const int Max = 100;

    /// <summary>Нижняя граница «хорошего» состояния.</summary>
    public const int GoodThreshold = 80;

    /// <summary>Нижняя граница состояния «требует внимания».</summary>
    public const int AttentionThreshold = 50;

    public HealthScore(int value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, Min);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Max);
        Value = value;
    }

    public int Value { get; }

    /// <summary>
    /// Уровень серьёзности, соответствующий оценке:
    /// 80–100 — <see cref="Severity.Ok"/>, 50–79 — <see cref="Severity.Warning"/>, 0–49 — <see cref="Severity.Critical"/>.
    /// </summary>
    public Severity Severity => Value switch
    {
        >= GoodThreshold => Severity.Ok,
        >= AttentionThreshold => Severity.Warning,
        _ => Severity.Critical,
    };
}

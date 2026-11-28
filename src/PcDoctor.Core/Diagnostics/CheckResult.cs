namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Результат одной проверки. Тексты задаются ключами локализации; значения для
/// плейсхолдеров {0}, {1}… — в <see cref="Values"/> (общие для описания и рекомендации).
/// </summary>
/// <param name="CheckId">Идентификатор проверки, например <c>disk.space</c>.</param>
/// <param name="Subject">Объект проверки (диск «C:\», модель накопителя); <c>null</c> — система в целом.</param>
public sealed record CheckResult(
    string CheckId,
    CheckCategory Category,
    Severity Severity,
    string TitleKey,
    string DetailKey,
    string? RecommendationKey,
    IReadOnlyList<CheckValue> Values,
    string? Subject = null)
{
    /// <summary>Ключ заголовка результата «Проверка не выполнена».</summary>
    public const string FailedTitleKey = "Check_Failed_Title";

    /// <summary>
    /// Проверка не выполнена (ошибка или тайм-аут): данных о разделе нет, поэтому это предупреждение —
    /// оно показывается среди того, что требует внимания, и не позволяет итоговой оценке выглядеть как «хорошее состояние»
    /// (см. <see cref="HealthScoreCalculator.MaxScoreWhenIncomplete"/>).
    /// </summary>
    public static CheckResult Failed(string checkId, CheckCategory category) =>
        new(checkId, category, Severity.Warning, FailedTitleKey, "Check_Failed_Detail", null,
            [CheckValue.Key($"Category_{category}")]);

    /// <summary>Результат означает, что проверка не выполнена (а не что раздел в каком-либо состоянии).</summary>
    public static bool IsFailed(CheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.TitleKey == FailedTitleKey;
    }
}

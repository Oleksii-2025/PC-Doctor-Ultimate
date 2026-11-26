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
    /// <summary>Проверка завершилась ошибкой — результат информационный и не влияет на оценку.</summary>
    public static CheckResult Failed(string checkId, CheckCategory category) =>
        new(checkId, category, Severity.Info, "Check_Failed_Title", "Check_Failed_Detail", null,
            [CheckValue.Key($"Category_{category}")]);
}

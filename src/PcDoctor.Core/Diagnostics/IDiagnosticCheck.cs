namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Диагностическая проверка. Реализации обязаны работать ТОЛЬКО на чтение:
/// не менять настройки Windows, не удалять и не записывать пользовательские файлы.
/// Нехватка прав на отдельные данные — не ошибка: проверка возвращает результат
/// уровня <see cref="Severity.Info"/> с объяснением.
/// </summary>
public interface IDiagnosticCheck
{
    string Id { get; }

    CheckCategory Category { get; }

    Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken);
}

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Создаёт базу данных приложения и применяет недостающие миграции схемы.
/// </summary>
public interface IDatabaseInitializer
{
    /// <returns>Текущая версия схемы после инициализации.</returns>
    Task<int> InitializeAsync(CancellationToken cancellationToken = default);
}

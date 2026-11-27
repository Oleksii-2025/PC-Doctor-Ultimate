namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Создаёт базу данных приложения и применяет недостающие миграции схемы.
/// </summary>
public interface IDatabaseInitializer
{
    /// <summary>
    /// Если при запуске файл базы оказался повреждён, он сохраняется под этим именем
    /// (не удаляется), а приложение создаёт новую базу. <c>null</c> — восстановление не понадобилось.
    /// </summary>
    string? RecoveredBackupPath { get; }

    /// <summary>
    /// Проверенная резервная копия, созданная перед применением миграций при этом запуске.
    /// <c>null</c> — миграции не понадобились (или база создана впервые).
    /// </summary>
    string? MigrationBackupPath { get; }

    /// <returns>Текущая версия схемы после инициализации.</returns>
    /// <exception cref="DatabaseBackupException">Копию не удалось создать или проверить — миграции не применены.</exception>
    /// <exception cref="DatabaseVersionTooNewException">База создана более новой версией программы — она не изменялась.</exception>
    Task<int> InitializeAsync(CancellationToken cancellationToken = default);
}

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

    /// <returns>Текущая версия схемы после инициализации.</returns>
    Task<int> InitializeAsync(CancellationToken cancellationToken = default);
}

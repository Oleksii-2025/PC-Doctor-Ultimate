using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Чтение и очистка журнала действий. Запись по-прежнему выполняется через <see cref="IAuditLog"/> —
/// это одно и то же хранилище (таблица audit_log), без новых таблиц.
/// </summary>
public interface IActionLogStore
{
    /// <exception cref="ArgumentOutOfRangeException">Лимит меньше 1 или больше <see cref="ActionLogQuery.MaxLimit"/>.</exception>
    Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все записи журнала и в той же транзакции добавляет одну запись об очистке.
    /// Если запись об очистке не удалось создать, ничего не удаляется.
    /// Другие таблицы и резервные копии базы не затрагиваются.
    /// </summary>
    /// <param name="createMarker">Запись об очистке по числу удалённых записей.</param>
    /// <returns>Число удалённых записей.</returns>
    Task<int> ClearAsync(Func<int, AuditEntry> createMarker, CancellationToken cancellationToken = default);
}

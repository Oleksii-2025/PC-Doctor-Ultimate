namespace PcDoctor.Core.Cleanup;

public enum ProbeStatus
{
    Ok,
    NotFound,
    AccessDenied,

    /// <summary>Файл открыт другой программой без права удаления.</summary>
    InUse,

    /// <summary>Это символическая ссылка или junction-точка.</summary>
    ReparsePoint,

    /// <summary>По пути находится не файл (например, папка).</summary>
    NotAFile,
}

public sealed record FileProbe(ProbeStatus Status, FileIdentity? Identity = null);

/// <summary>
/// Низкоуровневое чтение сведений о файлах. Реализация не должна переходить по ссылкам.
/// </summary>
public interface IFileSystemInspector
{
    /// <summary>
    /// Сведения о самом файле (не о цели ссылки).
    /// </summary>
    /// <param name="checkDeletable">
    /// Дополнительно проверить, что файл сейчас можно удалить (не открыт другой программой).
    /// </param>
    FileProbe Probe(string path, bool checkDeletable);

    /// <summary>
    /// Есть ли символическая ссылка или junction-точка среди папок от <paramref name="root"/>
    /// (включительно) до папки, содержащей <paramref name="path"/>.
    /// </summary>
    bool PathContainsReparsePoint(string root, string path);
}

/// <summary>Результат удаления одного файла.</summary>
public sealed record RemovalOutcome(CleanupItem Item, SkipReason? Failure)
{
    public bool Removed => Failure is null;
}

/// <summary>
/// Удаляет уже проверенные файлы. Принимает только конкретные файлы —
/// удаление папок целиком не предусмотрено.
/// </summary>
public interface IFileRemover
{
    DeletionMethod Method { get; }

    IReadOnlyList<RemovalOutcome> Remove(IReadOnlyList<CleanupItem> verifiedItems);
}

/// <summary>Анализ: поиск файлов-кандидатов. Только чтение.</summary>
public interface ICleanupScanner
{
    Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress, CancellationToken cancellationToken);
}

public sealed record RecycleBinInfo(long SizeBytes, long ItemCount);

/// <summary>Корзина: только сведения и открытие. Очистка Корзины не предусмотрена.</summary>
public interface IRecycleBin
{
    RecycleBinInfo? Query();

    void Open();
}

/// <summary>Запись в журнал действий (таблица audit_log).</summary>
public sealed record AuditEntry(string Category, string Action, string? Target, string Outcome, string? Details);

public interface IAuditLog
{
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}

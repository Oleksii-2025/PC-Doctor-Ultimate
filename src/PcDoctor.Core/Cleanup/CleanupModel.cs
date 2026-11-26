namespace PcDoctor.Core.Cleanup;

/// <summary>
/// Категории очистки. Каждая соответствует заранее известным безопасным папкам
/// (см. каталог целей в Infrastructure); других мест очистка не касается.
/// </summary>
public enum CleanupCategory
{
    UserTemp,
    WindowsTemp,
    ShaderCache,
    ErrorReports,
    EdgeCache,
    ChromeCache,
    FirefoxCache,
    CrashDumps,
}

/// <summary>Способ удаления. По умолчанию — в Корзину.</summary>
public enum DeletionMethod
{
    RecycleBin,
    Permanent,
}

/// <summary>
/// Идентичность файла на момент анализа. Перед удалением сравнивается целиком:
/// размер и дата изменения недостаточны, поэтому учитываются также идентификатор
/// файла NTFS и том (меняются при подмене файла другим), время создания и число жёстких ссылок.
/// </summary>
public readonly record struct FileIdentity(
    uint VolumeSerialNumber,
    ulong FileIndex,
    long Size,
    long CreationTimeUtcTicks,
    long LastWriteTimeUtcTicks,
    uint LinkCount)
{
    public DateTime LastWriteTimeUtc => new(LastWriteTimeUtcTicks, DateTimeKind.Utc);

    public DateTime CreationTimeUtc => new(CreationTimeUtcTicks, DateTimeKind.Utc);
}

/// <summary>Найденный файл-кандидат на удаление.</summary>
/// <param name="Root">Корневая папка категории, внутри которой обязан находиться файл.</param>
public sealed record CleanupItem(string Path, string Root, FileIdentity Identity)
{
    public long Size => Identity.Size;
}

/// <summary>Почему категория недоступна для очистки.</summary>
public enum CategoryStatus
{
    Available,

    /// <summary>Папок категории на этом компьютере нет.</summary>
    NotFound,

    /// <summary>Запущена программа, чей кэш очищается (например, браузер).</summary>
    AppRunning,

    /// <summary>Нет доступа без прав администратора.</summary>
    AccessDenied,

    /// <summary>Корневая папка не прошла проверку безопасности (ссылка, системная папка).</summary>
    Unsafe,
}

/// <summary>Результат анализа одной категории.</summary>
/// <param name="SkippedRecentCount">Файлы моложе минимального возраста — не предлагаются к удалению.</param>
/// <param name="SkippedLinkCount">Символические ссылки и junction-точки — не используются.</param>
public sealed record CategoryScan(
    CleanupCategory Category,
    CategoryStatus Status,
    IReadOnlyList<string> Roots,
    IReadOnlyList<CleanupItem> Items,
    bool SelectedByDefault,
    int SkippedRecentCount = 0,
    int SkippedLinkCount = 0,
    int InaccessibleCount = 0)
{
    public long TotalBytes => Items.Sum(i => i.Size);

    public bool IsSelectable => Status == CategoryStatus.Available && Items.Count > 0;
}

/// <summary>
/// Результат анализа: что можно удалить. Действует ограниченное время — после
/// этого перед удалением нужен новый анализ.
/// </summary>
public sealed record CleanupPlan(Guid Id, DateTimeOffset CreatedUtc, IReadOnlyList<CategoryScan> Categories)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>Минимальный возраст файла (по времени изменения и создания).</summary>
    public static readonly TimeSpan MinimumFileAge = TimeSpan.FromHours(24);

    public bool IsExpired(DateTimeOffset nowUtc) => nowUtc - CreatedUtc > Lifetime;

    /// <summary>Объём категорий, выбранных по умолчанию, — «можно переместить в Корзину».</summary>
    public long DefaultSelectionBytes =>
        Categories.Where(c => c.IsSelectable && c.SelectedByDefault).Sum(c => c.TotalBytes);
}

/// <summary>Подтверждённый пользователем запрос на очистку.</summary>
/// <param name="PermanentDeletionConfirmed">
/// Отдельное явное согласие на безвозвратное удаление; без него <see cref="DeletionMethod.Permanent"/> отклоняется.
/// </param>
public sealed record CleanupRequest(
    CleanupPlan Plan,
    IReadOnlySet<CleanupCategory> Categories,
    DeletionMethod Method,
    bool PermanentDeletionConfirmed = false);

/// <summary>Причина, по которой файл не был удалён.</summary>
public enum SkipReason
{
    /// <summary>Файл изменился или был заменён после анализа.</summary>
    Changed,
    Missing,
    InUse,

    /// <summary>Файл или одна из папок на пути стали ссылкой/junction-точкой.</summary>
    Link,

    /// <summary>Путь не прошёл проверку безопасности.</summary>
    Unsafe,
    AccessDenied,

    /// <summary>У файла есть другие имена (жёсткие ссылки) — удаление могло бы затронуть данные в другом месте.</summary>
    MultipleLinks,

    /// <summary>Корзина на этом диске отключена — файл не удаляется безвозвратно без согласия.</summary>
    RecycleBinUnavailable,

    /// <summary>Файл больше допустимого размера Корзины — Windows удалила бы его безвозвратно.</summary>
    TooLargeForRecycleBin,
    Failed,
}

public sealed record SkippedItem(string Path, long Size, SkipReason Reason);

/// <summary>Итог очистки.</summary>
public sealed record CleanupResult(
    DeletionMethod Method,
    int RemovedCount,
    long RemovedBytes,
    IReadOnlyList<SkippedItem> Skipped,
    bool Cancelled,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc);

/// <summary>Ход выполнения очистки.</summary>
public sealed record CleanupProgress(int Processed, int Total);

/// <summary>План устарел или заменён новым анализом — нужен повторный анализ.</summary>
public sealed class CleanupPlanExpiredException : InvalidOperationException
{
    public CleanupPlanExpiredException()
        : base("The cleanup plan has expired. Run the analysis again.")
    {
    }

    public CleanupPlanExpiredException(string message)
        : base(message)
    {
    }

    public CleanupPlanExpiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

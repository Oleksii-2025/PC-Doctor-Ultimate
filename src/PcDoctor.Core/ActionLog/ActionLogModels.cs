namespace PcDoctor.Core.ActionLog;

/// <summary>
/// Запись журнала действий (таблица audit_log), как она хранится: коды категории, действия и итога —
/// без перевода. Человекочитаемые тексты строит интерфейс. Неизвестные значения (например, из будущих версий)
/// возвращаются как есть.
/// </summary>
/// <param name="TimestampUtc"><c>null</c>, если сохранённое время не удалось разобрать (запись не теряется).</param>
public sealed record ActionLogRecord(
    long Id,
    DateTimeOffset? TimestampUtc,
    string Category,
    string Action,
    string? Target,
    string Outcome,
    string? Details);

/// <summary>Коды категорий, которые пишут модули программы.</summary>
public static class ActionLogCategories
{
    public const string Cleanup = "Cleanup";
    public const string Startup = "Startup";
    public const string History = "History";
    public const string Report = "Report";
    public const string ActionLog = "ActionLog";
}

/// <summary>Коды итогов в том виде, в каком они хранятся. «Completed» показывается как «Успешно».</summary>
public static class ActionLogOutcomes
{
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

/// <summary>Параметры выборки журнала. Все фильтры необязательны и объединяются через «И».</summary>
public sealed record ActionLogQuery
{
    /// <summary>Сколько записей показывать по умолчанию.</summary>
    public const int DefaultLimit = 1000;

    /// <summary>Верхняя граница лимита — защита от выборки всей таблицы в память.</summary>
    public const int MaxLimit = 10_000;

    /// <summary>Точный код категории.</summary>
    public string? Category { get; init; }

    /// <summary>Точный код итога.</summary>
    public string? Outcome { get; init; }

    /// <summary>Только записи не раньше этого момента.</summary>
    public DateTimeOffset? FromUtc { get; init; }

    /// <summary>Подстрока в категории, действии, объекте или подробностях (символы % и _ ищутся буквально).</summary>
    public string? SearchText { get; init; }

    public bool NewestFirst { get; init; } = true;

    public int Limit { get; init; } = DefaultLimit;
}

/// <summary>Результат выборки: записи в пределах лимита и общее число подходящих записей.</summary>
public sealed record ActionLogPage(IReadOnlyList<ActionLogRecord> Records, int TotalMatching)
{
    /// <summary>Подходящих записей больше, чем возвращено (сработал лимит).</summary>
    public bool IsTruncated => TotalMatching > Records.Count;
}

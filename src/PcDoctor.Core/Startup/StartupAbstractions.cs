namespace PcDoctor.Core.Startup;

public enum RegistryValueKind
{
    Text,
    ExpandText,
    Binary,
    Other,
}

/// <summary>Значение реестра в нейтральном виде.</summary>
/// <param name="Data">string для строк, byte[] для двоичных значений, иначе исходный объект.</param>
public sealed record RegistryValue(string Name, RegistryValueKind Kind, object? Data)
{
    public string? Text => Kind is RegistryValueKind.Text or RegistryValueKind.ExpandText ? Data as string : null;

    public byte[]? Bytes => Kind == RegistryValueKind.Binary ? Data as byte[] : null;
}

/// <summary>
/// Доступ к реестру для автозагрузки. Реализация работает только с переданными разделами;
/// удаление ключей и значений не предусмотрено.
/// </summary>
public interface IStartupRegistry
{
    /// <summary>Все значения раздела; <c>null</c>, если раздела нет.</summary>
    /// <exception cref="UnauthorizedAccessException">Нет доступа на чтение.</exception>
    IReadOnlyList<RegistryValue>? ReadValues(RegistryLocation location);

    /// <summary>
    /// Можно ли записывать в раздел без повышения прав. Проверка ничего не изменяет:
    /// раздел только открывается на запись (или его ближайший существующий родитель).
    /// </summary>
    bool CanWrite(RegistryLocation location);

    /// <summary>Записывает двоичное значение (создаёт раздел при необходимости).</summary>
    /// <exception cref="UnauthorizedAccessException">Нет прав на запись.</exception>
    void WriteBinary(RegistryLocation location, string name, byte[] data);
}

/// <summary>Файл в папке автозагрузки.</summary>
/// <param name="TargetPath">Для ярлыка — путь к цели; для обычного файла — сам файл.</param>
/// <param name="IsUnreadable">Ярлык повреждён или не читается.</param>
public sealed record StartupFolderItem(string FileName, string FullPath, string? TargetPath, string Arguments, bool IsUnreadable = false);

public interface IStartupFolderReader
{
    /// <summary>Путь к папке автозагрузки; <c>null</c>, если её нет.</summary>
    string? GetFolderPath(StartupFolderKind kind);

    /// <summary>Файлы папки (без desktop.ini). Пустой список, если папки нет.</summary>
    /// <exception cref="UnauthorizedAccessException">Нет доступа на чтение.</exception>
    IReadOnlyList<StartupFolderItem> ReadItems(StartupFolderKind kind);
}

/// <summary>Сведения о файле: существует ли, цифровая подпись, издатель и описание из файла.</summary>
public interface IExecutableInspector
{
    bool Exists(string path);

    ExecutableInfo Inspect(string path);
}

/// <summary>Журнал изменений автозагрузки — данные для восстановления исходного состояния.</summary>
public interface IStartupChangeLog
{
    Task SaveAsync(StartupChangeRecord record, CancellationToken cancellationToken = default);

    /// <summary>Самая первая запись об изменении — исходное состояние до вмешательства PC Doctor.</summary>
    Task<StartupChangeRecord?> FindOriginalAsync(string entryId, CancellationToken cancellationToken = default);
}

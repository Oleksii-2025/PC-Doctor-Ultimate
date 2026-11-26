namespace PcDoctor.Core.Cleanup;

/// <summary>
/// Главный «предохранитель» очистки. Проверяет каждый корень и каждый файл
/// при анализе и ещё раз непосредственно перед удалением.
/// <para>
/// <b>Папки-контейнеры</b> (Windows, профиль пользователя, AppData, корни дисков) могут
/// содержать разрешённые корни (например, <c>Windows\Temp</c>), но корень очистки
/// никогда не может совпадать с ними или быть их родителем.
/// </para>
/// <para>
/// <b>Строго защищённые папки</b> (Документы, Рабочий стол, Загрузки, OneDrive, Program Files,
/// данные самого PC Doctor) не могут ни содержать корень очистки, ни находиться внутри него.
/// </para>
/// Чистая логика над строками путей — без обращения к файловой системе.
/// </summary>
public sealed class PathSafetyPolicy
{
    /// <summary>Минимальная глубина корня: «C:\A\B». Защита от корней вида «C:\» или «C:\Users».</summary>
    public const int MinimumRootDepth = 2;

    private readonly string[] _containers;
    private readonly string[] _strict;

    public PathSafetyPolicy(IEnumerable<string> containerFolders, IEnumerable<string> strictlyProtectedFolders)
    {
        ArgumentNullException.ThrowIfNull(containerFolders);
        ArgumentNullException.ThrowIfNull(strictlyProtectedFolders);
        _containers = [.. Normalize(containerFolders)];
        _strict = [.. Normalize(strictlyProtectedFolders)];
    }

    /// <summary>Можно ли использовать папку как корень категории очистки.</summary>
    public bool IsSafeRoot(string root)
    {
        if (!TryCanonical(root, out var canonical))
        {
            return false;
        }

        if (Depth(canonical) < MinimumRootDepth)
        {
            return false;
        }

        // Корень не может совпадать с контейнером или быть его родителем.
        if (_containers.Any(c => IsSameOrAncestor(canonical, c)))
        {
            return false;
        }

        // Строго защищённые папки: ни внутри, ни снаружи.
        return !_strict.Any(s => IsSameOrAncestor(canonical, s) || IsSameOrAncestor(s, canonical));
    }

    /// <summary>Можно ли удалять файл: путь канонический и строго внутри безопасного корня.</summary>
    public bool IsSafeFile(string path, string root)
    {
        if (!IsSafeRoot(root) || !TryCanonical(path, out var canonical))
        {
            return false;
        }

        // Альтернативные потоки NTFS (file.txt:stream) не обрабатываем.
        if (canonical.IndexOf(':', 2) >= 0)
        {
            return false;
        }

        var name = Path.GetFileName(canonical);
        if (string.IsNullOrEmpty(name) || name is "." or "..")
        {
            return false;
        }

        TryCanonical(root, out var canonicalRoot);
        return IsStrictlyInside(canonical, canonicalRoot)
            && !_strict.Any(s => IsSameOrAncestor(s, canonical));
    }

    /// <summary>
    /// Путь должен уже быть в каноническом виде: полный, без «..», «.», двойных разделителей
    /// и префиксов \\?\ — иначе он отклоняется, а не «исправляется».
    /// </summary>
    private static bool TryCanonical(string? path, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var trimmedFull = Path.TrimEndingDirectorySeparator(full);
        if (!string.Equals(trimmed, trimmedFull, StringComparison.OrdinalIgnoreCase))
        {
            return false; // В пути были «..», «.» или лишние разделители.
        }

        canonical = trimmedFull;
        return true;
    }

    private static IEnumerable<string> Normalize(IEnumerable<string> folders) =>
        folders
            .Where(f => !string.IsNullOrWhiteSpace(f) && Path.IsPathFullyQualified(f))
            .Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static int Depth(string path) =>
        path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length - 1;

    /// <summary><paramref name="ancestor"/> совпадает с <paramref name="path"/> или содержит его.</summary>
    private static bool IsSameOrAncestor(string ancestor, string path) =>
        string.Equals(ancestor, path, StringComparison.OrdinalIgnoreCase) || IsStrictlyInside(path, ancestor);

    /// <summary>Строго внутри: «C:\Temp\a» внутри «C:\Temp», но «C:\Temp2\a» — нет.</summary>
    private static bool IsStrictlyInside(string path, string folder)
    {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.Length > prefix.Length && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

namespace PcDoctor.Core.Cleanup;

/// <summary>
/// Проверка файла непосредственно перед удалением. Файл удаляется, только если:
/// <list type="number">
/// <item>путь по-прежнему проходит политику безопасности;</item>
/// <item>ни одна папка от корня до файла не стала ссылкой или junction-точкой;</item>
/// <item>сам файл не стал ссылкой и сейчас не занят другой программой;</item>
/// <item>у файла одно имя (нет жёстких ссылок);</item>
/// <item>идентичность полностью совпадает с моментом анализа: том, идентификатор NTFS,
/// размер, время создания и изменения — т.е. файл не изменён и не подменён.</item>
/// </list>
/// </summary>
public sealed class CleanupItemVerifier(PathSafetyPolicy policy, IFileSystemInspector fileSystem)
{
    /// <returns><c>null</c> — файл можно удалять; иначе причина пропуска.</returns>
    public SkipReason? Verify(CleanupItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!policy.IsSafeFile(item.Path, item.Root))
        {
            return SkipReason.Unsafe;
        }

        if (fileSystem.PathContainsReparsePoint(item.Root, item.Path))
        {
            return SkipReason.Link;
        }

        var probe = fileSystem.Probe(item.Path, checkDeletable: true);
        switch (probe.Status)
        {
            case ProbeStatus.NotFound:
                return SkipReason.Missing;
            case ProbeStatus.AccessDenied:
                return SkipReason.AccessDenied;
            case ProbeStatus.InUse:
                return SkipReason.InUse;
            case ProbeStatus.ReparsePoint:
                return SkipReason.Link;
            case ProbeStatus.NotAFile:
                return SkipReason.Changed;
        }

        if (probe.Identity is not { } actual)
        {
            return SkipReason.Failed;
        }

        if (actual.LinkCount > 1)
        {
            return SkipReason.MultipleLinks;
        }

        return actual == item.Identity ? null : SkipReason.Changed;
    }
}

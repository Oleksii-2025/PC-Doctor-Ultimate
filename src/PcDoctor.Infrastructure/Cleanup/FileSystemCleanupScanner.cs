using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>Определяет, запущена ли программа (например, браузер), чей кэш очищается.</summary>
public interface IProcessDetector
{
    bool IsRunning(string processName);
}

public sealed class RunningProcessDetector : IProcessDetector
{
    public bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}

/// <summary>
/// Анализ: поиск файлов-кандидатов. Только чтение.
/// <list type="bullet">
/// <item>Обходятся только корни из разрешённого каталога, прошедшие политику безопасности.</item>
/// <item>Символические ссылки и junction-точки (и папки, и файлы) не открываются и не обходятся.</item>
/// <item>Берутся только файлы старше <see cref="CleanupPlan.MinimumFileAge"/> по времени изменения и создания.</item>
/// <item>Файлы с несколькими именами (жёсткие ссылки) пропускаются.</item>
/// <item>Для каждого файла запоминается полная идентичность для проверки перед удалением.</item>
/// </list>
/// </summary>
public sealed partial class FileSystemCleanupScanner(
    ICleanupTargetCatalog catalog,
    PathSafetyPolicy policy,
    IFileSystemInspector inspector,
    IProcessDetector processDetector,
    TimeProvider timeProvider,
    ILogger<FileSystemCleanupScanner> logger) : ICleanupScanner
{
    public Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(progress, cancellationToken), cancellationToken);

    private CleanupPlan Scan(IProgress<CleanupCategory>? progress, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var cutoff = (now - CleanupPlan.MinimumFileAge).UtcDateTime;
        var categories = new List<CategoryScan>();

        foreach (var target in catalog.GetTargets())
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(target.Category);
            categories.Add(ScanTarget(target, cutoff, cancellationToken));
        }

        var plan = new CleanupPlan(Guid.NewGuid(), now, categories);
        var fileCount = categories.Sum(c => c.Items.Count);
        var defaultBytes = plan.DefaultSelectionBytes;
        LogScanned(logger, fileCount, defaultBytes);

        return plan;
    }

    private CategoryScan ScanTarget(CleanupTarget target, DateTime cutoff, CancellationToken cancellationToken)
    {
        var existingRoots = target.Roots.Where(Directory.Exists).ToList();
        if (existingRoots.Count == 0)
        {
            return new CategoryScan(target.Category, CategoryStatus.NotFound, target.Roots, [], target.SelectedByDefault);
        }

        if (target.RequiredClosedProcesses.Any(processDetector.IsRunning))
        {
            return new CategoryScan(target.Category, CategoryStatus.AppRunning, existingRoots, [], target.SelectedByDefault);
        }

        var items = new List<CleanupItem>();
        int recent = 0, links = 0, inaccessible = 0, deniedRoots = 0, unsafeRoots = 0;

        foreach (var root in existingRoots)
        {
            // Сам корень: безопасный путь и не ссылка.
            if (!policy.IsSafeRoot(root) || inspector.PathContainsReparsePoint(root, Path.Combine(root, "x")))
            {
                unsafeRoots++;
                LogUnsafeRoot(logger, root);
                continue;
            }

            var counts = ScanRoot(root, cutoff, items, cancellationToken);
            recent += counts.Recent;
            links += counts.Links;
            inaccessible += counts.Inaccessible;
            if (counts.RootDenied)
            {
                deniedRoots++;
            }
        }

        var status = CategoryStatus.Available;
        if (unsafeRoots == existingRoots.Count)
        {
            status = CategoryStatus.Unsafe;
        }
        else if (deniedRoots + unsafeRoots == existingRoots.Count && items.Count == 0)
        {
            status = CategoryStatus.AccessDenied;
        }

        return new CategoryScan(target.Category, status, existingRoots, items, target.SelectedByDefault, recent, links, inaccessible);
    }

    private (int Recent, int Links, int Inaccessible, bool RootDenied) ScanRoot(
        string root, DateTime cutoff, List<CleanupItem> items, CancellationToken cancellationToken)
    {
        int recent = 0, links = 0, inaccessible = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        var rootDenied = false;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            IEnumerable<FileSystemInfo> entries;
            try
            {
                // Перечисление без рекурсии: каждую вложенную папку проверяем сами.
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                    AttributesToSkip = 0,
                    ReturnSpecialDirectories = false,
                }).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                if (directory == root)
                {
                    rootDenied = true;
                }

                inaccessible++;
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    links++; // Ссылки и junction-точки не обходим и не удаляем.
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                    continue;
                }

                if (entry.LastWriteTimeUtc > cutoff || entry.CreationTimeUtc > cutoff)
                {
                    recent++;
                    continue;
                }

                if (!policy.IsSafeFile(entry.FullName, root))
                {
                    inaccessible++;
                    continue;
                }

                var probe = inspector.Probe(entry.FullName, checkDeletable: false);
                switch (probe.Status)
                {
                    case ProbeStatus.Ok when probe.Identity is { LinkCount: 1 } identity:
                        items.Add(new CleanupItem(entry.FullName, root, identity));
                        break;
                    case ProbeStatus.ReparsePoint:
                        links++;
                        break;
                    case ProbeStatus.NotFound:
                        break; // Файл исчез во время анализа.
                    default:
                        inaccessible++; // Нет доступа или у файла несколько имён.
                        break;
                }
            }
        }

        return (recent, links, inaccessible, rootDenied);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleanup scan found {Count} files; default selection {Bytes} bytes")]
    private static partial void LogScanned(ILogger logger, int count, long bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup root rejected by safety policy: {Root}")]
    private static partial void LogUnsafeRoot(ILogger logger, string root);
}

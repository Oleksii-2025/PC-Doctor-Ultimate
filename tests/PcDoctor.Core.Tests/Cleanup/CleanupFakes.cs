using PcDoctor.Core.Cleanup;

namespace PcDoctor.Core.Tests.Cleanup;

internal static class CleanupTestData
{
    public const string Root = @"C:\Users\Test\AppData\Local\Temp";
    public const string CacheRoot = @"C:\Users\Test\AppData\Local\D3DSCache";

    public static PathSafetyPolicy Policy { get; } = new(
        [@"C:\", @"C:\Users\Test", @"C:\Users\Test\AppData\Local"],
        [@"C:\Users\Test\Documents"]);

    private static ulong _nextIndex = 1000;

    public static FileIdentity Identity(long size = 100) =>
        new(0xABCD, Interlocked.Increment(ref _nextIndex), size,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks,
            new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc).Ticks, 1);

    public static CleanupItem Item(string name, string root = Root, long size = 100) =>
        new($@"{root}\{name}", root, Identity(size));
}

/// <summary>Файловая система в памяти: путь → текущая идентичность и состояние.</summary>
internal sealed class FakeFileSystem : IFileSystemInspector
{
    public Dictionary<string, FileProbe> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> ReparseDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int ProbeCalls { get; private set; }

    public void Add(CleanupItem item) => Files[item.Path] = new FileProbe(ProbeStatus.Ok, item.Identity);

    public FileProbe Probe(string path, bool checkDeletable)
    {
        ProbeCalls++;
        return Files.TryGetValue(path, out var probe) ? probe : new FileProbe(ProbeStatus.NotFound);
    }

    public bool PathContainsReparsePoint(string root, string path) =>
        ReparseDirectories.Any(d => path.StartsWith(d + @"\", StringComparison.OrdinalIgnoreCase));
}

internal sealed class RecordingRemover(DeletionMethod method, FakeFileSystem fileSystem) : IFileRemover
{
    public List<CleanupItem> Removed { get; } = [];

    public Action<CleanupItem>? BeforeRemove { get; set; }

    public DeletionMethod Method => method;

    public IReadOnlyList<RemovalOutcome> Remove(IReadOnlyList<CleanupItem> verifiedItems)
    {
        var outcomes = new List<RemovalOutcome>();
        foreach (var item in verifiedItems)
        {
            BeforeRemove?.Invoke(item);
            Removed.Add(item);
            fileSystem.Files.Remove(item.Path);
            outcomes.Add(new RemovalOutcome(item, null));
        }

        return outcomes;
    }
}

internal sealed class FakeScanner(Func<CleanupPlan> planFactory) : ICleanupScanner
{
    public Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress, CancellationToken cancellationToken) =>
        Task.FromResult(planFactory());
}

internal sealed class FakeAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

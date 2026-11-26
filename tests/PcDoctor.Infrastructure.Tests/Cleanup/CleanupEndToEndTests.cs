using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Cleanup;
using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure.Cleanup;
using static PcDoctor.Infrastructure.Tests.Cleanup.TestFileSystem;

namespace PcDoctor.Infrastructure.Tests.Cleanup;

/// <summary>
/// Полный цикл «анализ → проверка → удаление» на реальной файловой системе,
/// но только в отдельной временной папке теста. Настоящие временные файлы не затрагиваются.
/// </summary>
public sealed class CleanupEndToEndTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _root;
    private readonly string _outside;
    private readonly WindowsFileSystemInspector _inspector = new();
    private readonly PathSafetyPolicy _policy;
    private readonly FakeProcesses _processes = new();

    public CleanupEndToEndTests()
    {
        _root = Path.Combine(_temp.Path, "Cache", "Root");
        _outside = Path.Combine(_temp.Path, "Documents");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        _policy = new PathSafetyPolicy([_temp.Path], [_outside]);
    }

    public void Dispose()
    {
        RemoveJunction(Path.Combine(_root, "evil"));
        _temp.Dispose();
    }

    private FileSystemCleanupScanner Scanner(params string[] requiredProcesses) => new(
        new FixedCatalog(new CleanupTarget(CleanupCategory.UserTemp, [_root], true, requiredProcesses)),
        _policy, _inspector, _processes, TimeProvider.System, NullLogger<FileSystemCleanupScanner>.Instance);

    private CleanupService Service() => new(
        Scanner(), new CleanupItemVerifier(_policy, _inspector),
        [new PermanentFileRemover()], new NullAuditLog(), TimeProvider.System, NullLogger<CleanupService>.Instance);

    [Fact]
    public async Task Scan_ListsOnlyOldRegularFiles_AndDoesNotFollowJunctions()
    {
        var old = CreateOldFile(Path.Combine(_root, "old.tmp"));
        var nested = CreateOldFile(Path.Combine(_root, "sub", "nested.tmp"));
        File.WriteAllText(Path.Combine(_root, "fresh.tmp"), "new"); // моложе 24 ч
        var precious = CreateOldFile(Path.Combine(_outside, "precious.docx"));
        CreateJunction(Path.Combine(_root, "evil"), _outside);
        var hardLinked = CreateOldFile(Path.Combine(_root, "hard.tmp"));
        CreateHardLink(Path.Combine(_temp.Path, "hard-elsewhere.tmp"), hardLinked);

        var scan = (await Scanner().ScanAsync(null, CancellationToken.None)).Categories.Single();

        Assert.Equal(CategoryStatus.Available, scan.Status);
        Assert.Equal(
            new[] { nested, old }.Order(StringComparer.OrdinalIgnoreCase),
            scan.Items.Select(i => i.Path).Order(StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(scan.Items, i => i.Path.Contains("precious", StringComparison.Ordinal));
        Assert.Equal(1, scan.SkippedRecentCount);
        Assert.Equal(1, scan.SkippedLinkCount);
        Assert.Equal(1, scan.InaccessibleCount); // файл с жёсткой ссылкой
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public async Task Scan_ReportsRunningApp_WithoutListingFiles()
    {
        CreateOldFile(Path.Combine(_root, "cache.bin"));
        _processes.Running.Add("browser");

        var scan = (await Scanner("browser").ScanAsync(null, CancellationToken.None)).Categories.Single();

        Assert.Equal(CategoryStatus.AppRunning, scan.Status);
        Assert.Empty(scan.Items);
    }

    [Fact]
    public async Task Scan_ReportsMissingFolder()
    {
        Directory.Delete(_root);

        var scan = (await Scanner().ScanAsync(null, CancellationToken.None)).Categories.Single();

        Assert.Equal(CategoryStatus.NotFound, scan.Status);
    }

    [Fact]
    public async Task FullCycle_RemovesVerifiedFiles_AndSkipsChangedLockedAndRedirected()
    {
        var plain = CreateOldFile(Path.Combine(_root, "plain.tmp"));
        var replaced = CreateOldFile(Path.Combine(_root, "replaced.tmp"));
        var locked = CreateOldFile(Path.Combine(_root, "locked.tmp"));
        var redirectedDir = Path.Combine(_root, "sub");
        var redirected = CreateOldFile(Path.Combine(redirectedDir, "x.tmp"));
        var precious = CreateOldFile(Path.Combine(_outside, "x.tmp"));

        var service = Service();
        var plan = await service.ScanAsync();
        Assert.Equal(4, plan.Categories.Single().Items.Count);

        // После анализа: подмена файла, блокировка, папка превращена в junction-точку на «Документы».
        var times = (File.GetCreationTimeUtc(replaced), File.GetLastWriteTimeUtc(replaced));
        File.Delete(replaced);
        CreateOldFile(replaced);
        File.SetCreationTimeUtc(replaced, times.Item1);
        File.SetLastWriteTimeUtc(replaced, times.Item2);
        using var lockStream = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);
        Directory.Delete(redirectedDir, recursive: true);
        CreateJunction(redirectedDir, _outside);

        try
        {
            var result = await service.ExecuteAsync(new CleanupRequest(plan, new HashSet<CleanupCategory> { CleanupCategory.UserTemp },
                DeletionMethod.Permanent, PermanentDeletionConfirmed: true));

            Assert.Equal(1, result.RemovedCount);
            Assert.False(File.Exists(plain));
            Assert.True(File.Exists(replaced));
            Assert.True(File.Exists(locked));
            Assert.True(File.Exists(precious)); // файл в «Документах» с тем же именем не тронут
            Assert.Contains(result.Skipped, s => s.Path == replaced && s.Reason == SkipReason.Changed);
            Assert.Contains(result.Skipped, s => s.Path == locked && s.Reason == SkipReason.InUse);
            Assert.Contains(result.Skipped, s => s.Path == redirected && s.Reason == SkipReason.Link);
        }
        finally
        {
            RemoveJunction(redirectedDir);
        }
    }

    [Fact]
    public void PermanentRemover_RechecksIdentityByHandle()
    {
        var file = CreateOldFile(Path.Combine(_root, "a.tmp"));
        var identity = _inspector.Probe(file, checkDeletable: false).Identity!.Value;
        var stale = new CleanupItem(file, _root, identity with { FileIndex = identity.FileIndex + 1 });

        var outcome = new PermanentFileRemover().Remove([stale]).Single();

        Assert.Equal(SkipReason.Changed, outcome.Failure);
        Assert.True(File.Exists(file));
    }

    /// <summary>
    /// Перемещение в Корзину на тестовом файле. Тест кладёт маленький файл в Корзину пользователя,
    /// поэтому выполняется только при PCDOCTOR_RUN_RECYCLE_BIN_TEST=1.
    /// </summary>
    [Fact]
    public void RecycleBinRemover_MovesFileToRecycleBin_WhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("PCDOCTOR_RUN_RECYCLE_BIN_TEST") != "1")
        {
            return;
        }

        var file = CreateOldFile(Path.Combine(_root, $"PcDoctor-recycle-test-{Guid.NewGuid():N}.tmp"), 16);
        var item = new CleanupItem(file, _root, _inspector.Probe(file, checkDeletable: false).Identity!.Value);

        var outcome = new RecycleBinFileRemover(NullLogger<RecycleBinFileRemover>.Instance).Remove([item]).Single();

        Assert.True(outcome.Removed, outcome.Failure?.ToString());
        Assert.False(File.Exists(file));
    }

    private sealed class FixedCatalog(params CleanupTarget[] targets) : ICleanupTargetCatalog
    {
        public IReadOnlyList<CleanupTarget> GetTargets() => targets;
    }

    private sealed class FakeProcesses : IProcessDetector
    {
        public HashSet<string> Running { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsRunning(string processName) => Running.Contains(processName);
    }

    private sealed class NullAuditLog : IAuditLog
    {
        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Cleanup;
using PcDoctor.Core.Cleanup;
using static PcDoctor.Core.Tests.Cleanup.CleanupTestData;

namespace PcDoctor.Core.Tests.Cleanup;

public class CleanupServiceTests
{
    private readonly FakeFileSystem _fs = new();
    private readonly FakeAuditLog _audit = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly RecordingRemover _recycle;
    private readonly RecordingRemover _permanent;
    private readonly List<CleanupItem> _tempItems;
    private readonly List<CleanupItem> _cacheItems;
    private CategoryStatus _cacheStatus = CategoryStatus.Available;

    public CleanupServiceTests()
    {
        _recycle = new RecordingRemover(DeletionMethod.RecycleBin, _fs);
        _permanent = new RecordingRemover(DeletionMethod.Permanent, _fs);
        _tempItems = [.. Enumerable.Range(0, 60).Select(i => Item($"t{i}.tmp"))];
        _cacheItems = [Item("c1.bin", CacheRoot), Item("c2.bin", CacheRoot)];
        foreach (var item in _tempItems.Concat(_cacheItems))
        {
            _fs.Add(item);
        }
    }

    private CleanupService CreateService() => new(
        new FakeScanner(() => new CleanupPlan(Guid.NewGuid(), _time.GetUtcNow(),
        [
            new CategoryScan(CleanupCategory.UserTemp, CategoryStatus.Available, [Root], _tempItems, SelectedByDefault: true),
            new CategoryScan(CleanupCategory.ShaderCache, _cacheStatus, [CacheRoot], _cacheItems, SelectedByDefault: true),
        ])),
        new CleanupItemVerifier(Policy, _fs),
        [_recycle, _permanent],
        _audit,
        _time,
        NullLogger<CleanupService>.Instance);

    private static CleanupRequest Request(CleanupPlan plan, DeletionMethod method = DeletionMethod.RecycleBin, bool confirmed = false, params CleanupCategory[] categories) =>
        new(plan, categories.Length == 0 ? new HashSet<CleanupCategory> { CleanupCategory.UserTemp } : categories.ToHashSet(), method, confirmed);

    [Fact]
    public async Task Scan_DoesNotRemoveAnything()
    {
        var service = CreateService();

        var plan = await service.ScanAsync();

        Assert.Same(plan, service.LastPlan);
        Assert.Empty(_recycle.Removed);
        Assert.Empty(_permanent.Removed);
    }

    [Fact]
    public async Task Execute_RemovesOnlySelectedCategories_ToRecycleBin()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();

        var result = await service.ExecuteAsync(Request(plan));

        Assert.Equal(_tempItems.Count, result.RemovedCount);
        Assert.Equal(_tempItems.Sum(i => i.Size), result.RemovedBytes);
        Assert.Equal(DeletionMethod.RecycleBin, result.Method);
        Assert.Equal(_tempItems, _recycle.Removed);
        Assert.Empty(_permanent.Removed);
        Assert.All(_cacheItems, c => Assert.True(_fs.Files.ContainsKey(c.Path)));
    }

    [Fact]
    public async Task FileReplacedAfterScan_IsNotRemoved()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        var victim = _tempItems[5];
        _fs.Files[victim.Path] = new FileProbe(ProbeStatus.Ok, victim.Identity with { FileIndex = 1 });

        var result = await service.ExecuteAsync(Request(plan));

        Assert.DoesNotContain(victim, _recycle.Removed);
        Assert.Contains(result.Skipped, s => s.Path == victim.Path && s.Reason == SkipReason.Changed);
    }

    [Fact]
    public async Task FileCreatedAfterScan_IsNeverRemoved()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        var newcomer = Item("new.tmp");
        _fs.Add(newcomer);

        await service.ExecuteAsync(Request(plan));

        Assert.DoesNotContain(_recycle.Removed, r => r.Path == newcomer.Path);
        Assert.True(_fs.Files.ContainsKey(newcomer.Path));
    }

    [Fact]
    public async Task JunctionAppearingAfterScan_IsDetectedRightBeforeRemoval()
    {
        var nested = Item(@"sub\x.tmp");
        _tempItems.Add(nested);
        _fs.Add(nested);
        var service = CreateService();
        var plan = await service.ScanAsync();
        _fs.ReparseDirectories.Add(Root + @"\sub");

        var result = await service.ExecuteAsync(Request(plan));

        Assert.DoesNotContain(nested, _recycle.Removed);
        Assert.Contains(result.Skipped, s => s.Path == nested.Path && s.Reason == SkipReason.Link);
    }

    [Fact]
    public async Task ItemOutsideRoot_IsRejected()
    {
        var outside = new CleanupItem(@"C:\Users\Test\Documents\cv.docx", Root, Identity());
        _tempItems.Add(outside);
        _fs.Add(outside);
        var service = CreateService();
        var plan = await service.ScanAsync();

        var result = await service.ExecuteAsync(Request(plan));

        Assert.DoesNotContain(outside, _recycle.Removed);
        Assert.Contains(result.Skipped, s => s.Path == outside.Path && s.Reason == SkipReason.Unsafe);
    }

    [Fact]
    public async Task ExpiredPlan_IsRejected_AndNothingRemoved()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        _time.Now += CleanupPlan.Lifetime + TimeSpan.FromSeconds(1);

        await Assert.ThrowsAsync<CleanupPlanExpiredException>(() => service.ExecuteAsync(Request(plan)));
        Assert.Empty(_recycle.Removed);
    }

    [Fact]
    public async Task SupersededPlan_IsRejected()
    {
        var service = CreateService();
        var old = await service.ScanAsync();
        await service.ScanAsync();

        await Assert.ThrowsAsync<CleanupPlanExpiredException>(() => service.ExecuteAsync(Request(old)));
        Assert.Empty(_recycle.Removed);
    }

    [Fact]
    public async Task PlanCannotBeReused_AfterExecution()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        await service.ExecuteAsync(Request(plan));

        Assert.Null(service.LastPlan);
        await Assert.ThrowsAsync<CleanupPlanExpiredException>(() => service.ExecuteAsync(Request(plan)));
    }

    [Fact]
    public async Task Permanent_RequiresExplicitConfirmation()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(Request(plan, DeletionMethod.Permanent, confirmed: false)));
        Assert.Empty(_permanent.Removed);

        var result = await service.ExecuteAsync(Request(plan, DeletionMethod.Permanent, confirmed: true));
        Assert.Equal(_tempItems.Count, _permanent.Removed.Count);
        Assert.Empty(_recycle.Removed);
        Assert.Equal(DeletionMethod.Permanent, result.Method);
    }

    [Fact]
    public async Task UnavailableCategory_IsIgnored_EvenIfRequested()
    {
        _cacheStatus = CategoryStatus.AppRunning;
        var service = CreateService();
        var plan = await service.ScanAsync();

        await service.ExecuteAsync(Request(plan, categories: [CleanupCategory.UserTemp, CleanupCategory.ShaderCache]));

        Assert.All(_cacheItems, c => Assert.DoesNotContain(c, _recycle.Removed));
    }

    [Fact]
    public async Task Cancellation_StopsBetweenBatches_AndReportsPartialResult()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        using var cts = new CancellationTokenSource();
        _recycle.BeforeRemove = _ => cts.Cancel();

        var result = await service.ExecuteAsync(Request(plan), cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(CleanupService.BatchSize, result.RemovedCount);
        Assert.Equal(_tempItems.Count - CleanupService.BatchSize, _tempItems.Count(i => _fs.Files.ContainsKey(i.Path)));
        Assert.Equal("Cancelled", Assert.Single(_audit.Entries).Outcome);
    }

    [Fact]
    public async Task Execute_WritesAuditEntryPerCategory()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();

        await service.ExecuteAsync(Request(plan, categories: [CleanupCategory.UserTemp, CleanupCategory.ShaderCache]));

        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, e =>
        {
            Assert.Equal("Cleanup", e.Category);
            Assert.Equal("MoveToRecycleBin", e.Action);
            Assert.Equal("Completed", e.Outcome);
        });
        Assert.Contains(_audit.Entries, e => e.Target == nameof(CleanupCategory.UserTemp) && e.Details!.Contains("\"removed\":60", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Progress_ReportsEveryBatch()
    {
        var service = CreateService();
        var plan = await service.ScanAsync();
        var reports = new List<CleanupProgress>();

        await service.ExecuteAsync(Request(plan), new SyncProgress<CleanupProgress>(reports.Add));

        Assert.Equal([25, 50, 60], reports.Select(r => r.Processed));
        Assert.All(reports, r => Assert.Equal(60, r.Total));
    }

    [Fact]
    public void DefaultSelectionBytes_CountsOnlyAvailableDefaultCategories()
    {
        var plan = new CleanupPlan(Guid.NewGuid(), DateTimeOffset.UtcNow,
        [
            new CategoryScan(CleanupCategory.UserTemp, CategoryStatus.Available, [Root], [Item("a", size: 10)], SelectedByDefault: true),
            new CategoryScan(CleanupCategory.ChromeCache, CategoryStatus.Available, [Root], [Item("b", size: 1000)], SelectedByDefault: false),
            new CategoryScan(CleanupCategory.WindowsTemp, CategoryStatus.AccessDenied, [Root], [Item("c", size: 500)], SelectedByDefault: true),
        ]);

        Assert.Equal(10, plan.DefaultSelectionBytes);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}

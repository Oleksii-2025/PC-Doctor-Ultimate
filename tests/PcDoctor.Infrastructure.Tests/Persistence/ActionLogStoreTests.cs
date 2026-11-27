using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

/// <summary>
/// Stage 1.2.1: чтение и очистка журнала действий (audit_log) на временной базе.
/// Схема не меняется; старые записи и другие таблицы не затрагиваются.
/// </summary>
public sealed class ActionLogStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _temp = new();
    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly SteppingTime _time = new(T0);
    private readonly SqliteAuditLog _log;

    public ActionLogStoreTests()
    {
        var data = Path.Combine(_temp.Path, "Data");
        Directory.CreateDirectory(data);
        _dbPath = Path.Combine(data, "pcdoctor.db");
        _factory = new SqliteConnectionFactory(_dbPath);
        new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync().GetAwaiter().GetResult();
        _log = new SqliteAuditLog(_factory, _time);
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>Время, которое тест сдвигает вручную.</summary>
    private sealed class SteppingTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task WriteAtAsync(DateTimeOffset when, string category, string action, string? target, string outcome, string? details = null)
    {
        _time.Now = when;
        await _log.WriteAsync(new AuditEntry(category, action, target, outcome, details));
    }

    /// <summary>Набор, похожий на настоящий журнал: очистка, автозагрузка, история и отчёты за несколько дней.</summary>
    private async Task SeedAsync()
    {
        await WriteAtAsync(T0, "Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", """{"removed":312,"bytes":61087727}""");
        await WriteAtAsync(T0.AddHours(1), "Startup", "Disable", "RunUser|OneDrive", "Completed", """{"source":"RunUser","Name":"OneDrive","command":"\"C:\\Program Files\\Microsoft OneDrive\\OneDrive.exe\" /background"}""");
        await WriteAtAsync(T0.AddDays(1), "Startup", "Enable", "RunUser|Tailscale", "Failed", """{"source":"RunUser","Name":"Tailscale"}""");
        await WriteAtAsync(T0.AddDays(2), "Cleanup", "DeletePermanently", "ShaderCache", "Cancelled", """{"removed":3}""");
        await WriteAtAsync(T0.AddDays(3), "History", "DeleteRun", "12", "Completed");
        await WriteAtAsync(T0.AddDays(4), "Report", "ExportPdf", "15", "Completed");
    }

    [Fact]
    public async Task EmptyJournal_ReturnsNothing()
    {
        var page = await _log.QueryAsync(new ActionLogQuery());

        Assert.Empty(page.Records);
        Assert.Equal(0, page.TotalMatching);
        Assert.False(page.IsTruncated);
    }

    [Fact]
    public async Task Records_ComeBackWithAllFields_NewestFirstByDefault()
    {
        await SeedAsync();

        var page = await _log.QueryAsync(new ActionLogQuery());

        Assert.Equal(6, page.TotalMatching);
        Assert.Equal(["Report", "History", "Cleanup", "Startup", "Startup", "Cleanup"], page.Records.Select(r => r.Category));
        var report = page.Records[0];
        Assert.Equal("ExportPdf", report.Action);
        Assert.Equal("15", report.Target);
        Assert.Equal("Completed", report.Outcome);
        Assert.Null(report.Details);
        Assert.Equal(T0.AddDays(4), report.TimestampUtc);
        Assert.Equal(TimeSpan.Zero, report.TimestampUtc!.Value.Offset);
    }

    [Fact]
    public async Task OldestFirst_IsSupported()
    {
        await SeedAsync();

        var page = await _log.QueryAsync(new ActionLogQuery { NewestFirst = false });

        Assert.Equal("MoveToRecycleBin", page.Records[0].Action);
        Assert.Equal("ExportPdf", page.Records[^1].Action);
    }

    [Fact]
    public async Task SameTimestamp_IsOrderedByInsertion()
    {
        await WriteAtAsync(T0, "Cleanup", "first", null, "Completed");
        await WriteAtAsync(T0, "Cleanup", "second", null, "Completed");

        Assert.Equal(["second", "first"], (await _log.QueryAsync(new ActionLogQuery())).Records.Select(r => r.Action));
        Assert.Equal(["first", "second"], (await _log.QueryAsync(new ActionLogQuery { NewestFirst = false })).Records.Select(r => r.Action));
    }

    [Fact]
    public async Task Filters_ByCategoryOutcomeAndPeriod_AreCombined()
    {
        await SeedAsync();

        Assert.Equal(2, (await _log.QueryAsync(new ActionLogQuery { Category = "Startup" })).TotalMatching);
        Assert.Equal(4, (await _log.QueryAsync(new ActionLogQuery { Outcome = ActionLogOutcomes.Completed })).TotalMatching);
        Assert.Equal("Tailscale", (await _log.QueryAsync(new ActionLogQuery { Outcome = ActionLogOutcomes.Failed })).Records.Single().Target!.Split('|')[1]);
        Assert.Equal("DeletePermanently", (await _log.QueryAsync(new ActionLogQuery { Outcome = ActionLogOutcomes.Cancelled })).Records.Single().Action);

        var lastThreeDays = await _log.QueryAsync(new ActionLogQuery { FromUtc = T0.AddDays(2) });
        Assert.Equal(["Report", "History", "Cleanup"], lastThreeDays.Records.Select(r => r.Category));

        var combined = await _log.QueryAsync(new ActionLogQuery { Category = "Cleanup", Outcome = "Completed", FromUtc = T0 });
        Assert.Equal("MoveToRecycleBin", combined.Records.Single().Action);
    }

    [Fact]
    public async Task PeriodFilter_AcceptsLocalTimeOffsets()
    {
        await SeedAsync();

        // Тот же момент в часовом поясе +03:00 — сравнение идёт в UTC.
        var fromLocal = T0.AddDays(3).ToOffset(TimeSpan.FromHours(3));

        Assert.Equal(2, (await _log.QueryAsync(new ActionLogQuery { FromUtc = fromLocal })).TotalMatching);
    }

    [Fact]
    public async Task Search_FindsTextInActionTargetAndDetails_CaseInsensitive()
    {
        await SeedAsync();

        Assert.Equal("RunUser|OneDrive", (await _log.QueryAsync(new ActionLogQuery { SearchText = "onedrive.exe" })).Records.Single().Target);
        Assert.Equal(2, (await _log.QueryAsync(new ActionLogQuery { SearchText = "  delete " })).TotalMatching); // DeletePermanently, DeleteRun
        Assert.Equal("ShaderCache", (await _log.QueryAsync(new ActionLogQuery { SearchText = "shadercache" })).Records.Single().Target);
        Assert.Empty((await _log.QueryAsync(new ActionLogQuery { SearchText = "nothing like this" })).Records);
    }

    [Fact]
    public async Task Search_TreatsLikeWildcardsLiterally()
    {
        await WriteAtAsync(T0, "Cleanup", "MoveToRecycleBin", "100%_done", "Completed");
        await WriteAtAsync(T0.AddMinutes(1), "Cleanup", "MoveToRecycleBin", "100 percent", "Completed");
        await WriteAtAsync(T0.AddMinutes(2), "Cleanup", "MoveToRecycleBin", @"C:\tmp", "Completed");

        Assert.Equal("100%_done", (await _log.QueryAsync(new ActionLogQuery { SearchText = "0%_" })).Records.Single().Target);
        Assert.Single((await _log.QueryAsync(new ActionLogQuery { SearchText = "%" })).Records);
        Assert.Single((await _log.QueryAsync(new ActionLogQuery { SearchText = "_" })).Records);
        Assert.Equal(@"C:\tmp", (await _log.QueryAsync(new ActionLogQuery { SearchText = @":\t" })).Records.Single().Target);
    }

    [Fact]
    public async Task Search_WithQuotes_IsSafe()
    {
        await SeedAsync();

        var page = await _log.QueryAsync(new ActionLogQuery { SearchText = "'; DROP TABLE audit_log; --" });

        Assert.Empty(page.Records);
        Assert.Equal(6, (await _log.QueryAsync(new ActionLogQuery())).TotalMatching);
    }

    [Fact]
    public async Task Limit_ReturnsNewestRecords_AndReportsTotal()
    {
        for (var i = 0; i < 25; i++)
        {
            await WriteAtAsync(T0.AddMinutes(i), "Cleanup", $"a{i}", null, "Completed");
        }

        var page = await _log.QueryAsync(new ActionLogQuery { Limit = 10 });

        Assert.Equal(10, page.Records.Count);
        Assert.Equal(25, page.TotalMatching);
        Assert.True(page.IsTruncated);
        Assert.Equal("a24", page.Records[0].Action);
        Assert.Equal("a15", page.Records[^1].Action);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ActionLogQuery.MaxLimit + 1)]
    public async Task InvalidLimit_IsRejected(int limit)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _log.QueryAsync(new ActionLogQuery { Limit = limit }));
    }

    [Fact]
    public async Task LegacyAndUnknownRows_AreReadWithoutLoss()
    {
        // Записи, сделанные «вручную»: неизвестные коды, пустые поля, время в другом формате и испорченное время.
        await using (var connection = await _factory.OpenAsync())
        {
            await connection.ExecuteAsync("""
                INSERT INTO audit_log (timestamp_utc, category, action, target, outcome, details) VALUES
                ('2026-11-01T08:00:00Z', 'FutureFeature', 'SomethingNew', NULL, 'PartiallyDone', NULL),
                ('2026-11-02 09:30:00', 'Cleanup', 'MoveToRecycleBin', 'UserTemp', 'Completed', 'not json at all'),
                ('not a date', 'History', 'DeleteRun', '7', 'Completed', '');
                """);
        }

        var page = await _log.QueryAsync(new ActionLogQuery());

        Assert.Equal(3, page.TotalMatching);
        var future = page.Records.Single(r => r.Category == "FutureFeature");
        Assert.Equal(("SomethingNew", "PartiallyDone"), (future.Action, future.Outcome));
        Assert.Null(future.Target);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), future.TimestampUtc);
        Assert.Equal("not json at all", page.Records.Single(r => r.Target == "UserTemp").Details);
        Assert.NotNull(page.Records.Single(r => r.Target == "UserTemp").TimestampUtc);
        Assert.Null(page.Records.Single(r => r.Target == "7").TimestampUtc); // время не разобрано, но запись не потеряна
    }

    [Fact]
    public async Task Clear_DeletesAllRecords_AndAddsOneMarkerWithTheCount()
    {
        await SeedAsync();
        _time.Now = T0.AddDays(10);

        var deleted = await _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", $$"""{"deleted":{{count}}}"""));

        Assert.Equal(6, deleted);
        var page = await _log.QueryAsync(new ActionLogQuery());
        var marker = Assert.Single(page.Records);
        Assert.Equal(("ActionLog", "Clear", "Completed"), (marker.Category, marker.Action, marker.Outcome));
        Assert.Equal("""{"deleted":6}""", marker.Details);
        Assert.Equal(T0.AddDays(10), marker.TimestampUtc);
    }

    [Fact]
    public async Task ClearEmptyJournal_ReportsZero()
    {
        var deleted = await _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", count.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(0, deleted);
        Assert.Equal("0", (await _log.QueryAsync(new ActionLogQuery())).Records.Single().Details);
    }

    [Fact]
    public async Task Clear_IsAtomic_WhenMarkerCannotBeCreated()
    {
        await SeedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _log.ClearAsync(_ => throw new InvalidOperationException("marker failed")));

        Assert.Equal(6, (await _log.QueryAsync(new ActionLogQuery())).TotalMatching); // ничего не удалено
    }

    [Fact]
    public async Task Clear_IsAtomic_WhenDatabaseRejectsTheMarker()
    {
        await SeedAsync();

        // Ошибка самой базы при вставке записи об очистке (NOT NULL) — DELETE откатывается.
        await Assert.ThrowsAnyAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            _log.ClearAsync(_ => new AuditEntry(null!, "Clear", null, "Completed", null)));

        var page = await _log.QueryAsync(new ActionLogQuery());
        Assert.Equal(6, page.TotalMatching);
        Assert.DoesNotContain(page.Records, r => r.Action == "Clear");
    }

    [Fact]
    public async Task Clear_Cancelled_KeepsEverything()
    {
        await SeedAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", null), cts.Token));

        Assert.Equal(6, (await _log.QueryAsync(new ActionLogQuery())).TotalMatching);
    }

    [Fact]
    public async Task Clear_WaitsForOtherWriter_AndBothChangesSurvive()
    {
        await SeedAsync();

        // Другая операция пишет в журнал одновременно с очисткой: SQLite упорядочивает записи,
        // поэтому либо запись попадает до очистки (и удаляется), либо после (и остаётся) — без ошибок.
        var clear = _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", null));
        var write = _log.WriteAsync(new AuditEntry("Report", "ExportPdf", "99", "Completed", null));
        await write;
        var deleted = await clear;

        var page = await _log.QueryAsync(new ActionLogQuery());
        Assert.Contains(page.Records, r => r.Action == "Clear");
        Assert.InRange(page.TotalMatching, 1, 2);
        Assert.InRange(deleted, 6, 7);
        Assert.Equal(7, deleted + page.TotalMatching - 1);
    }

    [Fact]
    public async Task Clear_DoesNotTouchOtherTablesOrBackups()
    {
        await SeedAsync();
        await new SqliteSettingsStore(_factory).SetAsync("ui.language", "fr-FR");
        var history = new SqliteDiagnosticReportRepository(_factory);
        await history.SaveAsync(new DiagnosticReport(T0, T0.AddSeconds(2), new HealthScore(88), []));
        await using (var connection = await _factory.OpenAsync())
        {
            await connection.ExecuteAsync("""
                INSERT INTO startup_changes (timestamp_utc, entry_id, source, name, command, action, previous_approval, new_approval)
                VALUES ('2026-11-20T10:00:00.0000000+00:00', 'RunUser|X', 'RunUser', 'X', 'x.exe', 'Disable', NULL, x'03');
                """);
        }

        var backups = Path.Combine(Path.GetDirectoryName(_dbPath)!, "Backups");
        Directory.CreateDirectory(backups);
        var backupFile = Path.Combine(backups, "pcdoctor-v4-20261120-100000.db");
        await File.WriteAllTextAsync(backupFile, "backup");

        await _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", null));

        Assert.Equal("fr-FR", await new SqliteSettingsStore(_factory).GetAsync("ui.language"));
        Assert.Single(await history.ListAsync());
        await using (var connection = await _factory.OpenAsync())
        {
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM startup_changes;"));
        }

        Assert.Equal("backup", await File.ReadAllTextAsync(backupFile));
    }

    [Fact]
    public async Task WritingContinues_AfterClear()
    {
        await SeedAsync();
        await _log.ClearAsync(count => new AuditEntry("ActionLog", "Clear", null, "Completed", null));

        await WriteAtAsync(T0.AddDays(20), "Report", "ExportPdf", "20", "Completed");

        var page = await _log.QueryAsync(new ActionLogQuery());
        Assert.Equal(["ExportPdf", "Clear"], page.Records.Select(r => r.Action));
        Assert.True(page.Records[0].Id > page.Records[1].Id);
    }

    [Fact]
    public async Task SchemaIsUnchanged_NoNewMigrationIsNeeded()
    {
        await using var connection = await _factory.OpenAsync();

        Assert.Equal(4, await connection.ExecuteScalarAsync<int>("SELECT MAX(version) FROM schema_version;"));
        var columns = (await connection.QueryAsync<string>("SELECT name FROM pragma_table_info('audit_log') ORDER BY cid;")).ToArray();
        Assert.Equal(["id", "timestamp_utc", "category", "action", "target", "outcome", "details"], columns);
    }
}

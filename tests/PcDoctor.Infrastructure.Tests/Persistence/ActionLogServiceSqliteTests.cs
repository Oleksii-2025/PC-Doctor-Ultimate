using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

/// <summary>Stage 1.2.2: сервис журнала действий поверх настоящей временной базы SQLite.</summary>
public sealed class ActionLogServiceSqliteTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _backup;
    private readonly SqliteAuditLog _log;
    private readonly ActionLogService _service;

    public ActionLogServiceSqliteTests()
    {
        var data = Path.Combine(_temp.Path, "Data");
        Directory.CreateDirectory(data);
        var backups = Path.Combine(_temp.Path, "Backups");
        Directory.CreateDirectory(backups);
        _backup = Path.Combine(backups, "pcdoctor-before-v4.db");
        File.WriteAllText(_backup, "backup bytes");

        var factory = new SqliteConnectionFactory(Path.Combine(data, "pcdoctor.db"));
        new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync().GetAwaiter().GetResult();
        _log = new SqliteAuditLog(factory, TimeProvider.System);
        _service = new ActionLogService(_log, _log, NullLogger<ActionLogService>.Instance);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task EmptyJournal_QueryClearAndExport_Work()
    {
        Assert.Empty((await _service.QueryAsync(new ActionLogQuery())).Records);

        var cleared = await _service.ClearAsync(confirmedByUser: true);
        Assert.Equal((ActionLogClearStatus.Success, 0), (cleared.Status, cleared.DeletedCount));

        var target = Path.Combine(_temp.Path, "journal.csv");
        var exported = await _service.ExportCsvAsync(new ActionLogQuery(), target, false, new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(ActionLogExportStatus.Success, exported.Status);
        Assert.Equal(1, exported.ExportedCount); // только запись об очистке
    }

    [Fact]
    public async Task RepeatedClear_DeletesOnlyPreviousMarker_AndKeepsBackups()
    {
        for (var i = 0; i < 7; i++)
        {
            await _log.WriteAsync(new AuditEntry("Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", null));
        }

        var first = await _service.ClearAsync(confirmedByUser: true);
        var second = await _service.ClearAsync(confirmedByUser: true);
        var third = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal([7, 1, 1], new[] { first.DeletedCount, second.DeletedCount, third.DeletedCount });
        var marker = Assert.Single((await _service.QueryAsync(new ActionLogQuery())).Records);
        Assert.Equal(("ActionLog", "Clear", "Completed", """{"deleted":1}"""), (marker.Category, marker.Action, marker.Outcome, marker.Details));
        Assert.Equal("backup bytes", File.ReadAllText(_backup));
    }

    [Fact]
    public async Task LegacySecrets_AreMasked_OnDisplayAndExport()
    {
        await _log.WriteAsync(new AuditEntry("Startup", "Disable", "RunUser|sync --password=hunter2", "Completed",
            """{"command":"sync.exe --token abc123","api_key":"k-999"}"""));

        var shown = Assert.Single((await _service.QueryAsync(new ActionLogQuery())).Records);
        var target = Path.Combine(_temp.Path, "журнал.csv");
        await _service.ExportCsvAsync(new ActionLogQuery(), target, false, new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("ru-RU")));
        var csv = await File.ReadAllTextAsync(target);

        foreach (var secret in new[] { "hunter2", "abc123", "k-999" })
        {
            Assert.DoesNotContain(secret, shown.Target + shown.Details, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, csv, StringComparison.Ordinal);
        }

        // Экспорт отмечен в журнале без пути к файлу.
        var exportEntry = (await _service.QueryAsync(new ActionLogQuery { Category = ActionLogCategories.ActionLog })).Records.Single();
        Assert.Equal(("ExportCsv", """{"records":1}"""), (exportEntry.Action, exportEntry.Details));
        Assert.Null(exportEntry.Target);
    }
}

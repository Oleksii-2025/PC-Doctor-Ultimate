using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Security;

namespace PcDoctor.Core.Tests.ActionLog;

/// <summary>Хранилище журнала в памяти: та же семантика очистки (удаление + запись об очистке атомарно).</summary>
internal sealed class InMemoryActionLogStore : IActionLogStore, IAuditLog
{
    private long _nextId = 1;

    public List<ActionLogRecord> Records { get; } = [];

    public Exception? FailQueryWith { get; set; }

    public Exception? FailClearWith { get; set; }

    public Exception? FailWriteWith { get; set; }

    public DateTimeOffset Now { get; set; } = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (FailWriteWith is { } ex)
        {
            throw ex;
        }

        Records.Add(new ActionLogRecord(_nextId++, Now, entry.Category, entry.Action, entry.Target, entry.Outcome, entry.Details));
        return Task.CompletedTask;
    }

    public Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailQueryWith is { } ex)
        {
            throw ex;
        }

        IEnumerable<ActionLogRecord> rows = Records;
        rows = query.NewestFirst ? rows.Reverse() : rows;
        if (query.Category is { } category)
        {
            rows = rows.Where(r => r.Category == category);
        }

        var all = rows.ToList();
        return Task.FromResult(new ActionLogPage([.. all.Take(query.Limit)], all.Count));
    }

    public Task<int> ClearAsync(Func<int, AuditEntry> createMarker, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailClearWith is { } ex)
        {
            throw ex;
        }

        var deleted = Records.Count;
        var marker = createMarker(deleted);
        Records.Clear();
        Records.Add(new ActionLogRecord(_nextId++, Now, marker.Category, marker.Action, marker.Target, marker.Outcome, marker.Details));
        return Task.FromResult(deleted);
    }
}

/// <summary>Stage 1.2.2: сервис журнала действий — маскировка, очистка, экспорт CSV, записи о собственных действиях.</summary>
public sealed class ActionLogServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));
    private readonly InMemoryActionLogStore _store = new();
    private readonly ActionLogService _service;
    private readonly IActionLogCsvFormat _format = new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("ru-RU"));

    public ActionLogServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _service = new ActionLogService(_store, _store, NullLogger<ActionLogService>.Instance);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Target(string name = "journal.csv") => Path.Combine(_folder, name);

    private Task SeedAsync(int count = 3)
    {
        for (var i = 0; i < count; i++)
        {
            _store.Records.Add(new ActionLogRecord(1000 + i, _store.Now.AddMinutes(i), "Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", $$"""{"removed":{{i}}}"""));
        }

        return Task.CompletedTask;
    }

    private ActionLogRecord LastOwnEntry() =>
        _store.Records.Last(r => r.Category == ActionLogCategories.ActionLog);

    // ---------- Чтение и маскировка ----------

    [Fact]
    public async Task Query_MasksSecretsInTargetAndDetails_AgainOnDisplay()
    {
        // Старая запись, которая попала в журнал без маскировки.
        _store.Records.Add(new ActionLogRecord(1, _store.Now, "Startup", "Disable", "RunUser|app --password=qwerty",
            "Completed", """{"command":"app.exe --token abc123 --api-key=zzz","token":"t0p","url":"https://bob:s3cr3t@example.com/x"}"""));

        var page = await _service.QueryAsync(new ActionLogQuery());

        var record = page.Records.Single();
        var all = record.Target + record.Details;
        foreach (var secret in new[] { "qwerty", "abc123", "zzz", "t0p", "s3cr3t" })
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }

        Assert.Contains(SecretRedactor.Mask, record.Details!, StringComparison.Ordinal);
        Assert.Equal("Startup", record.Category);
        Assert.Contains("qwerty", _store.Records.Single().Target!, StringComparison.Ordinal); // хранилище не изменяется
    }

    [Fact]
    public async Task Query_KeepsNullFieldsAndOrdinaryText()
    {
        _store.Records.Add(new ActionLogRecord(1, null, "History", "DeleteRun", null, "Completed", null));
        _store.Records.Add(new ActionLogRecord(2, _store.Now, "Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", """{"removed":3,"bytes":100}"""));

        var page = await _service.QueryAsync(new ActionLogQuery { NewestFirst = false });

        Assert.Null(page.Records[0].Target);
        Assert.Null(page.Records[0].Details);
        Assert.Null(page.Records[0].TimestampUtc);
        Assert.Equal("""{"removed":3,"bytes":100}""", page.Records[1].Details);
        Assert.Equal(2, page.TotalMatching);
    }

    // ---------- Очистка ----------

    [Fact]
    public async Task Clear_WithoutConfirmation_IsRejected_AndNothingChanges()
    {
        await SeedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ClearAsync(confirmedByUser: false));

        Assert.Equal(3, _store.Records.Count);
    }

    [Fact]
    public async Task Clear_DeletesEverything_AndLeavesOneRecordWithDeletedCount()
    {
        await SeedAsync(5);

        var result = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal(new ActionLogClearResult(ActionLogClearStatus.Success, 5), result);
        var marker = Assert.Single(_store.Records);
        Assert.Equal(("ActionLog", "Clear", "Completed", """{"deleted":5}"""), (marker.Category, marker.Action, marker.Outcome, marker.Details));
        Assert.Null(marker.Target);
    }

    [Fact]
    public async Task Clear_EmptyJournal_Works_AndRecordsZero()
    {
        var result = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal(ActionLogClearStatus.Success, result.Status);
        Assert.Equal(0, result.DeletedCount);
        Assert.Equal("""{"deleted":0}""", Assert.Single(_store.Records).Details);
    }

    [Fact]
    public async Task Clear_Repeated_RemovesPreviousMarkerOnly()
    {
        await SeedAsync(4);
        await _service.ClearAsync(confirmedByUser: true);

        var second = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal(1, second.DeletedCount);
        Assert.Equal("""{"deleted":1}""", Assert.Single(_store.Records).Details);
    }

    [Fact]
    public async Task Clear_DatabaseFailure_ReturnsFailed_KeepsRecords_AndDoesNotThrow()
    {
        await SeedAsync();
        _store.FailClearWith = new InvalidOperationException("database is locked");

        var result = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal(ActionLogClearStatus.Failed, result.Status);
        Assert.Equal(4, _store.Records.Count); // 3 старые + запись о неудаче
        Assert.Equal(("Clear", "Failed"), (LastOwnEntry().Action, LastOwnEntry().Outcome));
    }

    [Fact]
    public async Task Clear_DatabaseAndAuditFailure_StillReturnsFailedWithoutThrowing()
    {
        await SeedAsync();
        _store.FailClearWith = new IOException("disk error");
        _store.FailWriteWith = new IOException("disk error");

        var result = await _service.ClearAsync(confirmedByUser: true);

        Assert.Equal(ActionLogClearStatus.Failed, result.Status);
        Assert.Equal(3, _store.Records.Count);
    }

    [Fact]
    public async Task Clear_Cancelled_KeepsRecords()
    {
        await SeedAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await _service.ClearAsync(confirmedByUser: true, cts.Token);

        Assert.Equal(ActionLogClearStatus.Cancelled, result.Status);
        Assert.Equal(3, _store.Records.Count);
    }

    // ---------- Экспорт CSV ----------

    [Fact]
    public async Task Export_WritesCsv_AndRecordsEventWithoutPath()
    {
        await SeedAsync(3);

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), overwriteConfirmed: false, _format);

        Assert.Equal(ActionLogExportStatus.Success, result.Status);
        Assert.Equal((3, 3, false), (result.ExportedCount, result.TotalMatching, result.IsTruncated));
        var bytes = await File.ReadAllBytesAsync(Target());
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\";\"", lines[0], StringComparison.Ordinal); // ru-RU → «;»
        Assert.Single(Directory.GetFiles(_folder)); // временных файлов не осталось

        var entry = LastOwnEntry();
        Assert.Equal(("ExportCsv", "Completed", """{"records":3}"""), (entry.Action, entry.Outcome, entry.Details));
        Assert.Null(entry.Target);
        Assert.DoesNotContain(_folder, entry.Details!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Export_UsesFilter_AndMasksSecrets()
    {
        _store.Records.Add(new ActionLogRecord(1, _store.Now, "Startup", "Disable", "RunUser|x --token abc123", "Completed", """{"password":"hunter2"}"""));
        _store.Records.Add(new ActionLogRecord(2, _store.Now, "Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", null));

        var result = await _service.ExportCsvAsync(new ActionLogQuery { Category = "Startup" }, Target(), false, _format);

        Assert.Equal(1, result.ExportedCount);
        var text = await File.ReadAllTextAsync(Target());
        Assert.DoesNotContain("abc123", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UserTemp", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_EmptyJournal_WritesHeaderOnly()
    {
        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), false, _format);

        Assert.Equal(ActionLogExportStatus.Success, result.Status);
        Assert.Equal(0, result.ExportedCount);
        Assert.Single((await File.ReadAllTextAsync(Target())).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("relative.csv")]
    [InlineData("C:\\definitely\\missing\\folder\\journal.csv")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Export_InvalidPath_IsRejected_AndRecordedAsFailed(string path)
    {
        var result = await _service.ExportCsvAsync(new ActionLogQuery(), path, false, _format);

        Assert.Equal(ActionLogExportStatus.InvalidPath, result.Status);
        var entry = LastOwnEntry();
        Assert.Equal(("ExportCsv", "Failed", """{"reason":"InvalidPath"}"""), (entry.Action, entry.Outcome, entry.Details));
    }

    [Fact]
    public async Task Export_NonCsvExtension_IsRejected()
    {
        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target("journal.xlsx"), false, _format);

        Assert.Equal(ActionLogExportStatus.InvalidPath, result.Status);
        Assert.False(File.Exists(Target("journal.xlsx")));
    }

    [Fact]
    public async Task Export_ExistingFile_WithoutConfirmation_IsNotTouched_AndNotRecorded()
    {
        await SeedAsync();
        await File.WriteAllTextAsync(Target(), "my data");

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), overwriteConfirmed: false, _format);

        Assert.Equal(ActionLogExportStatus.OverwriteNotConfirmed, result.Status);
        Assert.Equal("my data", await File.ReadAllTextAsync(Target()));
        Assert.DoesNotContain(_store.Records, r => r.Category == ActionLogCategories.ActionLog);
    }

    [Fact]
    public async Task Export_ExistingFile_WithConfirmation_IsReplaced()
    {
        await SeedAsync();
        await File.WriteAllTextAsync(Target(), "old");

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), overwriteConfirmed: true, _format);

        Assert.Equal(ActionLogExportStatus.Success, result.Status);
        Assert.StartsWith("\"Id\"", (await File.ReadAllTextAsync(Target())).TrimStart('\uFEFF'), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_FileOpenedElsewhere_ReportsFileInUse_AndKeepsIt()
    {
        await SeedAsync();
        await File.WriteAllTextAsync(Target(), "opened in Excel");

        ActionLogExportResult result;
        using (new FileStream(Target(), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), overwriteConfirmed: true, _format);
        }

        Assert.Equal(ActionLogExportStatus.FileInUse, result.Status);
        Assert.Equal("opened in Excel", await File.ReadAllTextAsync(Target()));
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal("""{"reason":"FileInUse"}""", LastOwnEntry().Details);
    }

    [Fact]
    public async Task Export_ReadFailure_ReturnsFailed_LeavesNoFiles()
    {
        await SeedAsync();
        _store.FailQueryWith = new InvalidOperationException("database is corrupt");

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), false, _format);

        Assert.Equal(ActionLogExportStatus.Failed, result.Status);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Equal(("Failed", """{"reason":"Failed"}"""), (LastOwnEntry().Outcome, LastOwnEntry().Details));
    }

    [Fact]
    public async Task Export_FormatFailure_ReturnsFailed_AndKeepsPreviousFile()
    {
        await SeedAsync();
        await File.WriteAllTextAsync(Target(), "previous export");

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), overwriteConfirmed: true, new ThrowingFormat());

        Assert.Equal(ActionLogExportStatus.Failed, result.Status);
        Assert.Equal("previous export", await File.ReadAllTextAsync(Target()));
        Assert.Single(Directory.GetFiles(_folder)); // частично записанный временный файл удалён
    }

    [Fact]
    public async Task Export_Cancelled_LeavesNoFile_AndRecordsCancellation()
    {
        await SeedAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), false, _format, cts.Token);

        Assert.Equal(ActionLogExportStatus.Cancelled, result.Status);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Equal(("ExportCsv", "Cancelled"), (LastOwnEntry().Action, LastOwnEntry().Outcome));
    }

    [Fact]
    public async Task Export_AuditFailure_DoesNotBreakExport()
    {
        await SeedAsync();
        _store.FailWriteWith = new IOException("journal unavailable");

        var result = await _service.ExportCsvAsync(new ActionLogQuery(), Target(), false, _format);

        Assert.Equal(ActionLogExportStatus.Success, result.Status);
        Assert.True(File.Exists(Target()));
    }

    [Fact]
    public async Task Export_IsLimited_AndReportsTruncation()
    {
        for (var i = 0; i < ActionLogQuery.MaxLimit + 5; i++)
        {
            _store.Records.Add(new ActionLogRecord(i + 1, _store.Now, "Cleanup", "MoveToRecycleBin", null, "Completed", null));
        }

        var result = await _service.ExportCsvAsync(new ActionLogQuery { Limit = 10 }, Target(), false, _format);

        Assert.Equal((ActionLogQuery.MaxLimit, ActionLogQuery.MaxLimit + 5, true), (result.ExportedCount, result.TotalMatching, result.IsTruncated));
    }

    // ---------- Экспорт показанных записей (страница журнала) ----------

    [Fact]
    public async Task ExportShownRecords_KeepsGivenOrder_MasksSecrets_AndRecordsEvent()
    {
        ActionLogRecord[] shown =
        [
            new(2, _store.Now, "Startup", "Disable", "RunUser|x --token abc123", "Completed", """{"password":"hunter2"}"""),
            new(1, _store.Now.AddDays(-1), "Cleanup", "MoveToRecycleBin", "=HYPERLINK(\"http://evil\")", "Completed", null),
        ];

        var result = await _service.ExportCsvAsync(shown, Target(), overwriteConfirmed: false, _format);

        Assert.Equal((ActionLogExportStatus.Success, 2, 2, false), (result.Status, result.ExportedCount, result.TotalMatching, result.IsTruncated));
        var lines = (await File.ReadAllTextAsync(Target())).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("\"2\";", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("\"1\";", lines[2], StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\")\"", lines[2], StringComparison.Ordinal);
        Assert.Equal(("ExportCsv", "Completed", """{"records":2}"""), (LastOwnEntry().Action, LastOwnEntry().Outcome, LastOwnEntry().Details));
        Assert.Null(LastOwnEntry().Target);
    }

    [Fact]
    public async Task ExportShownRecords_KeepsAllFailureRules()
    {
        ActionLogRecord[] shown = [new(1, _store.Now, "Cleanup", "MoveToRecycleBin", null, "Completed", null)];
        await File.WriteAllTextAsync(Target(), "keep me");

        Assert.Equal(ActionLogExportStatus.OverwriteNotConfirmed,
            (await _service.ExportCsvAsync(shown, Target(), overwriteConfirmed: false, _format)).Status);
        Assert.Equal(ActionLogExportStatus.InvalidPath,
            (await _service.ExportCsvAsync(shown, "relative.csv", overwriteConfirmed: false, _format)).Status);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Assert.Equal(ActionLogExportStatus.Cancelled,
            (await _service.ExportCsvAsync(shown, Target(), overwriteConfirmed: true, _format, cts.Token)).Status);
        Assert.Equal("keep me", await File.ReadAllTextAsync(Target()));
        Assert.Single(Directory.GetFiles(_folder));
    }

    private sealed class ThrowingFormat : IActionLogCsvFormat
    {
        public CultureInfo Culture => CultureInfo.InvariantCulture;

        public IReadOnlyList<string> Headers { get; } = ["A"];

        public IReadOnlyList<string?> FormatRow(ActionLogRecord record) => throw new FormatException("bad row");
    }
}

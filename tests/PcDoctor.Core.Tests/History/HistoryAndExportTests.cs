using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.History;
using PcDoctor.Application.Reports;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Core.Reports;
using PcDoctor.Core.Tests.Cleanup;
using PcDoctor.Core.Tests.Fakes;

namespace PcDoctor.Core.Tests.History;

internal static class HistoryTestData
{
    private const long Gb = 1L << 30;

    public static DiagnosticReport Report(DateTimeOffset completed, int score, params CheckResult[] results) =>
        new(completed.AddSeconds(-3), completed, new HealthScore(score),
            results.Length > 0 ? results : [MemoryRules.Evaluate(32 * Gb, 5 * Gb)]);
}

public class HistoryServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private readonly InMemoryReportRepository _repository = new();
    private readonly FakeAuditLog _audit = new();
    private readonly DiagnosticsService _diagnostics;
    private readonly HistoryService _history;

    public HistoryServiceTests()
    {
        _diagnostics = new DiagnosticsService([], _repository, TimeProvider.System, NullLogger<DiagnosticsService>.Instance);
        _history = new HistoryService(_repository, _diagnostics, _audit, NullLogger<HistoryService>.Instance);
    }

    [Fact]
    public async Task List_ReturnsAllRuns_NewestFirst()
    {
        await _repository.SaveAsync(HistoryTestData.Report(T0, 90));
        await _repository.SaveAsync(HistoryTestData.Report(T0.AddDays(2), 60));
        await _repository.SaveAsync(HistoryTestData.Report(T0.AddDays(1), 75));

        var runs = await _history.ListAsync();

        Assert.Equal([60, 75, 90], runs.Select(r => r.Report.Score.Value));
    }

    [Fact]
    public async Task Get_ReturnsStoredResults_WithoutRecalculation()
    {
        var stored = HistoryTestData.Report(T0, 61, MemoryRules.Evaluate(16L << 30, 1L << 30));
        var id = await _repository.SaveAsync(stored);

        var run = await _history.GetAsync(id);

        Assert.NotNull(run);
        Assert.Equal(61, run.Report.Score.Value); // не пересчитано по правилам
        Assert.Same(stored.Results, run.Report.Results);
        Assert.Equal(stored.CompletedUtc, run.Report.CompletedUtc);
    }

    [Fact]
    public async Task Delete_WithoutConfirmation_IsRejected_AndNothingDeleted()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 90));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _history.DeleteAsync(id, confirmedByUser: false));

        Assert.NotNull(await _history.GetAsync(id));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Delete_WithConfirmation_RemovesOnlyThatRun_AndUpdatesLatest()
    {
        var older = await _repository.SaveAsync(HistoryTestData.Report(T0, 90));
        var latest = await _repository.SaveAsync(HistoryTestData.Report(T0.AddDays(1), 55));
        await _diagnostics.LoadLatestAsync();
        DiagnosticReport? announced = null;
        _diagnostics.LatestReportChanged += (_, r) => announced = r;

        var deleted = await _history.DeleteAsync(latest, confirmedByUser: true);

        Assert.True(deleted);
        Assert.Null(await _history.GetAsync(latest));
        Assert.NotNull(await _history.GetAsync(older));
        Assert.Equal(90, announced!.Score.Value);
        Assert.Equal(90, _diagnostics.LatestReport!.Score.Value);
        Assert.Equal(("History", "DeleteRun"), (_audit.Entries.Single().Category, _audit.Entries.Single().Action));
    }

    [Fact]
    public async Task Delete_MissingRun_ReturnsFalse()
    {
        Assert.False(await _history.DeleteAsync(999, confirmedByUser: true));
    }

    [Fact]
    public async Task Delete_KeepsGeneratedPdfOnDisk()
    {
        var folder = Path.Combine(Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var pdf = Path.Combine(folder, "report.pdf");
            File.WriteAllText(pdf, "%PDF-1.4");
            var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 80));
            await _repository.SetReportPathAsync(id, pdf);

            await _history.DeleteAsync(id, confirmedByUser: true);

            Assert.True(File.Exists(pdf));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed class ReportExportServiceTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));
    private readonly InMemoryReportRepository _repository = new();
    private readonly FakeWriter _writer = new();
    private readonly FakeAuditLog _audit = new();
    private readonly ReportExportService _service;

    public ReportExportServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _service = new ReportExportService(_repository, new FakeContentBuilder(), _writer, _audit, TimeProvider.System,
            NullLogger<ReportExportService>.Instance);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Target(string name = "report.pdf") => Path.Combine(_folder, name);

    [Fact]
    public async Task Export_CreatesPdf_AndRemembersPath()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));

        var result = await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        Assert.Equal(ReportExportStatus.Success, result.Status);
        Assert.Equal("%PDF-fake 84", File.ReadAllText(Target()));
        Assert.Equal(Target(), (await _repository.GetAsync(id))!.ReportPath);
        Assert.Single(Directory.GetFiles(_folder)); // временных файлов не осталось
    }

    [Fact]
    public async Task ExistingFile_WithoutConfirmation_IsNotOverwritten()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        File.WriteAllText(Target(), "my important file");

        var result = await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        Assert.Equal(ReportExportStatus.OverwriteNotConfirmed, result.Status);
        Assert.Equal("my important file", File.ReadAllText(Target()));
        Assert.Equal(0, _writer.Calls);
    }

    [Fact]
    public async Task ExistingFile_WithConfirmation_IsReplaced()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 70));
        File.WriteAllText(Target(), "old report");

        var result = await _service.ExportAsync(id, Target(), overwriteConfirmed: true);

        Assert.Equal(ReportExportStatus.Success, result.Status);
        Assert.Equal("%PDF-fake 70", File.ReadAllText(Target()));
    }

    [Fact]
    public async Task GenerationFailure_LeavesNoFile_AndKeepsHistory_ThenRetrySucceeds()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        File.WriteAllText(Target(), "previous report");
        _writer.FailAfterPartialWrite = true;

        var failed = await _service.ExportAsync(id, Target(), overwriteConfirmed: true);

        Assert.Equal(ReportExportStatus.Failed, failed.Status);
        Assert.Equal("previous report", File.ReadAllText(Target())); // старый файл не испорчен
        Assert.Single(Directory.GetFiles(_folder));                // частично записанный временный файл удалён
        var run = await _repository.GetAsync(id);
        Assert.NotNull(run);                                        // история на месте
        Assert.Null(run.ReportPath);

        _writer.FailAfterPartialWrite = false;
        var retry = await _service.ExportAsync(id, Target(), overwriteConfirmed: true);

        Assert.Equal(ReportExportStatus.Success, retry.Status);
        Assert.Equal("%PDF-fake 84", File.ReadAllText(Target()));
    }

    [Theory]
    [InlineData("relative.pdf")]
    [InlineData("C:\\definitely\\missing\\folder\\r.pdf")]
    [InlineData("")]
    public async Task InvalidPath_IsRejected(string path)
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));

        Assert.Equal(ReportExportStatus.InvalidPath, (await _service.ExportAsync(id, path, overwriteConfirmed: true)).Status);
        Assert.Equal(0, _writer.Calls);
    }

    [Fact]
    public async Task NonPdfExtension_IsRejected()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));

        Assert.Equal(ReportExportStatus.InvalidPath, (await _service.ExportAsync(id, Target("report.txt"), overwriteConfirmed: true)).Status);
    }

    [Fact]
    public async Task MissingRun_IsNotFound()
    {
        Assert.Equal(ReportExportStatus.NotFound, (await _service.ExportAsync(42, Target(), overwriteConfirmed: false)).Status);
        Assert.False(File.Exists(Target()));
    }

    [Fact]
    public async Task PathSaveFailure_StillKeepsCreatedReport()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        _repository.FailOnSetPath = true;

        var result = await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        Assert.Equal(ReportExportStatus.Success, result.Status);
        Assert.True(File.Exists(Target()));
    }

    // ---------- Stage 1.2.2: неудачный экспорт PDF попадает в журнал действий ----------

    [Fact]
    public async Task Success_IsRecordedOnce()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));

        await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Report", "ExportPdf", id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Completed", (string?)null),
            (entry.Category, entry.Action, entry.Target, entry.Outcome, entry.Details));
    }

    [Fact]
    public async Task GenerationFailure_IsRecordedAsFailed_WithoutPath()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        _writer.FailAfterPartialWrite = true;

        await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("ExportPdf", "Failed", """{"reason":"Failed"}"""), (entry.Action, entry.Outcome, entry.Details));
        Assert.DoesNotContain(_folder, entry.Details!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("report.pdf", entry.Target!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvalidPath_AndMissingRun_AreRecordedWithReason()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));

        await _service.ExportAsync(id, "relative.pdf", overwriteConfirmed: false);
        await _service.ExportAsync(4242, Target(), overwriteConfirmed: false);

        Assert.Equal(["""{"reason":"InvalidPath"}""", """{"reason":"NotFound"}"""], _audit.Entries.Select(e => e.Details));
        Assert.All(_audit.Entries, e => Assert.Equal("Failed", e.Outcome));
    }

    [Fact]
    public async Task FileInUse_IsRecordedWithReason()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        File.WriteAllText(Target(), "open in viewer");

        using (new FileStream(Target(), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(ReportExportStatus.FileInUse, (await _service.ExportAsync(id, Target(), overwriteConfirmed: true)).Status);
        }

        Assert.Equal("""{"reason":"FileInUse"}""", Assert.Single(_audit.Entries).Details);
    }

    [Fact]
    public async Task OverwriteQuestion_IsNotRecorded()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        File.WriteAllText(Target(), "existing");

        await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AuditFailure_DoesNotChangeExportResult()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        var service = new ReportExportService(_repository, new FakeContentBuilder(), _writer, new ThrowingAuditLog(), TimeProvider.System,
            NullLogger<ReportExportService>.Instance);

        Assert.Equal(ReportExportStatus.Success, (await service.ExportAsync(id, Target(), overwriteConfirmed: false)).Status);
        Assert.Equal(Target(), (await _repository.GetAsync(id))!.ReportPath);

        _writer.FailAfterPartialWrite = true;
        Assert.Equal(ReportExportStatus.Failed, (await service.ExportAsync(id, Target("other.pdf"), overwriteConfirmed: false)).Status);
    }

    [Fact]
    public async Task PathSaveFailure_StillRecordsSuccess()
    {
        var id = await _repository.SaveAsync(HistoryTestData.Report(T0, 84));
        _repository.FailOnSetPath = true;

        await _service.ExportAsync(id, Target(), overwriteConfirmed: false);

        Assert.Equal("Completed", Assert.Single(_audit.Entries).Outcome);
    }

    private sealed class ThrowingAuditLog : PcDoctor.Core.Cleanup.IAuditLog
    {
        public Task WriteAsync(PcDoctor.Core.Cleanup.AuditEntry entry, CancellationToken cancellationToken = default) =>
            throw new IOException("audit store unavailable");
    }

    private sealed class FakeContentBuilder : IReportContentBuilder
    {
        public ReportDocument Build(StoredDiagnosticRun run, DateTimeOffset generatedUtc) =>
            new("PC Doctor Ultimate", "Report", "Subtitle", run.Report.Score.Value, "Good", run.Report.Score.Severity,
                [], null, [], "Footer", "Page {0} of {1}", "en-US");
    }

    private sealed class FakeWriter : IPdfReportWriter
    {
        public int Calls { get; private set; }

        public bool FailAfterPartialWrite { get; set; }

        public void Write(ReportDocument document, Stream output)
        {
            Calls++;
            var bytes = System.Text.Encoding.ASCII.GetBytes($"%PDF-fake {document.Score}");
            output.Write(bytes);
            if (FailAfterPartialWrite)
            {
                throw new InvalidOperationException("renderer crashed");
            }
        }
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.Reports;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Reports;
using PcDoctor.Core.Security;
using PcDoctor.Core.Startup;
using PcDoctor.Core.Tests.Cleanup;
using PcDoctor.Core.Tests.Fakes;
using PcDoctor.Core.Tests.History;
using PcDoctor.Core.Tests.Startup;

namespace PcDoctor.Core.Tests.Quality;

/// <summary>Регрессионные тесты на дефекты, найденные при аудите этапа 6.</summary>
public class DiagnosticsRegressionTests
{
    [Fact]
    public async Task RunWithoutChecks_ProducesEmptyReport_InsteadOfCrashing()
    {
        var service = new DiagnosticsService([], new InMemoryReportRepository(), TimeProvider.System, NullLogger<DiagnosticsService>.Instance);

        var report = await service.RunAsync();

        Assert.Empty(report.Results);
        Assert.Equal(100, report.Score.Value);
    }

    [Fact]
    public async Task RepeatedRuns_DoNotDuplicateEventHandlersOrResults()
    {
        var repository = new InMemoryReportRepository();
        var service = new DiagnosticsService([new FakeCheck(CheckCategory.Cpu)], repository, TimeProvider.System, NullLogger<DiagnosticsService>.Instance);
        var completed = 0;
        service.RunCompleted += (_, _) => completed++;

        for (var i = 0; i < 5; i++)
        {
            var report = await service.RunAsync();
            Assert.Single(report.Results);
        }

        Assert.Equal(5, completed);
        Assert.Equal(5, repository.Saved.Count);
    }
}

public class SecretRedactorTests
{
    [Theory]
    [InlineData("app.exe --token=abc123", "app.exe --token=***")]
    [InlineData("app.exe --token abc123 --tray", "app.exe --token *** --tray")]
    [InlineData("sync.exe /password:\"p@ss word\"", "sync.exe /password:***")]
    [InlineData("tool.exe api_key=XYZ", "tool.exe api_key=***")]
    [InlineData("agent.exe -ApiKey 'k-1'", "agent.exe -ApiKey ***")]
    [InlineData("client.exe --url https://user:hunter2@example.com/x", "client.exe --url https://***@example.com/x")]
    [InlineData("Authorization: Bearer eyJhbGci", "Authorization: ***Bearer eyJhbGci")]
    public void Secrets_AreMasked(string input, string expected)
    {
        var redacted = SecretRedactor.Redact(input);

        Assert.DoesNotContain("abc123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("XYZ", redacted, StringComparison.Ordinal);
        if (!input.StartsWith("Authorization", StringComparison.Ordinal))
        {
            Assert.Equal(expected, redacted);
        }
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized")]
    [InlineData("C:\\Windows\\System32\\rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData("")]
    public void OrdinaryCommands_AreUnchanged(string input)
    {
        Assert.Equal(input, SecretRedactor.Redact(input));
    }
}

public sealed class StartupSecretTests : IDisposable
{
    private const string AppPath = @"C:\Program Files\Contoso\app.exe";
    private readonly FakeRegistry _registry = new();
    private readonly FakeChangeLog _changeLog = new();
    private readonly FakeAuditLog _audit = new();
    private readonly StartupService _service;

    public StartupSecretTests()
    {
        var inspector = new FakeInspector();
        inspector.Add(AppPath);
        _registry.SetString(StartupSources.EntriesLocation(StartupSource.RunUser), "Sync", $"\"{AppPath}\" --token=SuperSecret42");
        _service = new StartupService(_registry, new FakeStartupFolders(), inspector, _changeLog, _audit,
            StartupTestData.Folders, TimeProvider.System, NullLogger<StartupService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    [Fact]
    public async Task Tokens_InStartupCommands_AreNotStoredInJournals()
    {
        var entry = (await _service.ScanAsync()).Entries.Single();

        var result = await _service.SetEnabledAsync(entry, enable: false);

        Assert.Equal(StartupChangeStatus.Success, result.Status);
        Assert.DoesNotContain("SuperSecret42", _changeLog.Records.Single().Command, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecret42", _audit.Entries.Single().Details!, StringComparison.Ordinal);
        Assert.Contains("***", _audit.Entries.Single().Details!, StringComparison.Ordinal);
    }
}

public class StartupSecurityProtectionTests
{
    private static ExecutableInfo Signed(string signer) => new(true, new PublisherInfo(SignatureStatus.Valid, signer, null, null));

    [Theory]
    [InlineData(@"C:\Program Files\Windows Defender\MSASCuiL.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.2\MsMpEng.exe")]
    public void MicrosoftDefender_CannotBeDisabled(string path)
    {
        var protection = StartupRules.Protection(path, string.Empty, Signed("Microsoft Corporation"), StartupTestData.Folders);

        Assert.Equal(StartupProtection.SecurityProduct, protection);
    }

    [Fact]
    public void FakeDefenderWithoutSignature_IsNotProtected()
    {
        var unsigned = new ExecutableInfo(true, new PublisherInfo(SignatureStatus.NotSigned, null, "Microsoft Corporation", "Windows Defender"));

        Assert.Equal(StartupProtection.None,
            StartupRules.Protection(@"C:\Users\Test\AppData\Roaming\Windows Defender\MSASCuiL.exe", string.Empty, unsigned, StartupTestData.Folders));
    }
}

public sealed class ReportFileInUseTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));

    public ReportFileInUseTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ReportOpenInViewer_GivesFileInUse_AndChangesNothing()
    {
        var repository = new InMemoryReportRepository();
        var id = await repository.SaveAsync(HistoryTestData.Report(DateTimeOffset.UtcNow, 80));
        var target = Path.Combine(_folder, "report.pdf");
        File.WriteAllText(target, "opened report");
        var service = new ReportExportService(repository, new Builder(), new Writer(), new FakeAuditLog(), TimeProvider.System,
            NullLogger<ReportExportService>.Instance);

        ReportExportResult result;
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)) // «открыт в просмотрщике»
        {
            result = await service.ExportAsync(id, target, overwriteConfirmed: true);
        }

        Assert.Equal(ReportExportStatus.FileInUse, result.Status);
        Assert.Equal("opened report", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Null((await repository.GetAsync(id))!.ReportPath);

        // После закрытия просмотрщика повторная попытка проходит.
        Assert.Equal(ReportExportStatus.Success, (await service.ExportAsync(id, target, overwriteConfirmed: true)).Status);
    }

    private sealed class Builder : IReportContentBuilder
    {
        public ReportDocument Build(StoredDiagnosticRun run, DateTimeOffset generatedUtc) =>
            new("App", "T", "S", 80, "Good", Severity.Ok, [], null, [], "F", "{0}/{1}", "en-US");
    }

    private sealed class Writer : IPdfReportWriter
    {
        public void Write(ReportDocument document, Stream output) => output.Write("%PDF"u8);
    }
}

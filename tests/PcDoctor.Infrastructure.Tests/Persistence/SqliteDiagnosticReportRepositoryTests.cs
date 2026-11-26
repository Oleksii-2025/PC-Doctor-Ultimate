using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

public sealed class SqliteDiagnosticReportRepositoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteDiagnosticReportRepository _repository;

    public SqliteDiagnosticReportRepositoryTests()
    {
        _factory = new SqliteConnectionFactory(Path.Combine(_temp.Path, "reports.db"));
        _repository = new SqliteDiagnosticReportRepository(_factory);
    }

    public void Dispose() => _temp.Dispose();

    private Task<int> MigrateAsync() =>
        new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync();

    [Fact]
    public async Task GetLatest_ReturnsNull_WhenEmpty()
    {
        await MigrateAsync();

        Assert.Null(await _repository.GetLatestAsync());
    }

    [Fact]
    public async Task Save_ThenGetLatest_RoundTripsAllFields()
    {
        await MigrateAsync();
        var started = new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
        CheckResult[] results =
        [
            new("disk.space", CheckCategory.Storage, Severity.Warning, "DiskSpace_Low_Title", "DiskSpace_Detail",
                "DiskSpace_Low_Recommendation",
                [CheckValue.Bytes(10L << 30), CheckValue.Bytes(100L << 30), CheckValue.Percent(10)], "C:"),
            new("events.system", CheckCategory.EventLog, Severity.Critical, "Events_BlueScreen_Title", "Events_BlueScreen_Detail",
                null, [CheckValue.Count(2), CheckValue.Time(started), CheckValue.Key("Common_NoData")]),
        ];
        var report = new DiagnosticReport(started, started.AddSeconds(5), new HealthScore(61), results);

        await _repository.SaveAsync(report);
        var loaded = await _repository.GetLatestAsync();

        Assert.NotNull(loaded);
        Assert.Equal(report.StartedUtc, loaded.StartedUtc);
        Assert.Equal(report.CompletedUtc, loaded.CompletedUtc);
        Assert.Equal(61, loaded.Score.Value);
        Assert.Equal(results, loaded.Results.ToArray(), new CheckResultComparer());
    }

    [Fact]
    public async Task GetLatest_ReturnsMostRecentlySaved()
    {
        await MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        await _repository.SaveAsync(new DiagnosticReport(now, now, new HealthScore(50), []));
        await _repository.SaveAsync(new DiagnosticReport(now, now, new HealthScore(95), []));

        Assert.Equal(95, (await _repository.GetLatestAsync())!.Score.Value);
    }

    /// <summary>Records сравнивают списки по ссылке — сравниваем содержимое.</summary>
    private sealed class CheckResultComparer : IEqualityComparer<CheckResult>
    {
        public bool Equals(CheckResult? x, CheckResult? y) =>
            x is not null && y is not null
            && x with { Values = [] } == y with { Values = [] }
            && x.Values.SequenceEqual(y.Values);

        public int GetHashCode(CheckResult obj) => obj.CheckId.GetHashCode(StringComparison.Ordinal);
    }
}

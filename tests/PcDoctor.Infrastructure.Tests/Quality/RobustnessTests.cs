using System.Diagnostics;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Infrastructure.Cleanup;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Quality;

/// <summary>Сценарии «первый запуск», «повторный запуск», «повреждённая база» — на временных базах.</summary>
public sealed class DatabaseRobustnessTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _path;

    public DatabaseRobustnessTests()
    {
        _path = Path.Combine(_temp.Path, "Data", "pcdoctor.db");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    public void Dispose() => _temp.Dispose();

    private DatabaseMigrator Migrator() => new(new SqliteConnectionFactory(_path), NullLogger<DatabaseMigrator>.Instance);

    [Fact]
    public async Task FirstStart_CreatesDatabase_WithoutRecovery()
    {
        var migrator = Migrator();

        var version = await migrator.InitializeAsync();

        Assert.Equal(Migrations.All.Max(m => m.Version), version);
        Assert.True(File.Exists(_path));
        Assert.Null(migrator.RecoveredBackupPath);
    }

    [Fact]
    public async Task SecondStart_KeepsData_WithoutRecovery()
    {
        await Migrator().InitializeAsync();
        var repository = new SqliteDiagnosticReportRepository(new SqliteConnectionFactory(_path));
        await repository.SaveAsync(new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(70), []));
        SqliteConnection.ClearAllPools();

        var second = Migrator();
        await second.InitializeAsync();

        Assert.Null(second.RecoveredBackupPath);
        Assert.Single(await repository.ListAsync());
    }

    [Fact]
    public async Task CorruptedFile_IsKeptAsBackup_AndNewDatabaseIsCreated()
    {
        var garbage = new byte[4096];
        new Random(42).NextBytes(garbage);
        await File.WriteAllBytesAsync(_path, garbage);
        var migrator = Migrator();

        var version = await migrator.InitializeAsync();

        Assert.Equal(Migrations.All.Max(m => m.Version), version);
        Assert.NotNull(migrator.RecoveredBackupPath);
        Assert.Equal(garbage, await File.ReadAllBytesAsync(migrator.RecoveredBackupPath)); // повреждённый файл не удалён и не изменён
        var repository = new SqliteDiagnosticReportRepository(new SqliteConnectionFactory(_path));
        Assert.Empty(await repository.ListAsync());
        await repository.SaveAsync(new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(90), []));
        Assert.Single(await repository.ListAsync());
    }

    [Fact]
    public async Task TruncatedSqliteFile_IsRecovered()
    {
        await Migrator().InitializeAsync();
        SqliteConnection.ClearAllPools();
        var bytes = await File.ReadAllBytesAsync(_path);
        await File.WriteAllBytesAsync(_path, bytes[..100]); // заголовок SQLite есть, остальное обрезано

        var migrator = Migrator();
        await migrator.InitializeAsync();

        Assert.NotNull(migrator.RecoveredBackupPath);
        Assert.True(File.Exists(migrator.RecoveredBackupPath));
    }

    [Fact]
    public async Task EmptyFile_IsTreatedAsNewDatabase()
    {
        await File.WriteAllBytesAsync(_path, []);
        var migrator = Migrator();

        await migrator.InitializeAsync();

        Assert.Null(migrator.RecoveredBackupPath); // пустой файл SQLite считает новой базой
    }

    [Fact]
    public async Task ConnectionsAreReleased_AfterUse()
    {
        await Migrator().InitializeAsync();
        var repository = new SqliteDiagnosticReportRepository(new SqliteConnectionFactory(_path));
        for (var i = 0; i < 50; i++)
        {
            await repository.SaveAsync(new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(80), []));
            await repository.ListAsync();
        }

        SqliteConnectionFactory.ReleasePooledConnections();

        // Файл не удерживается открытым — его можно открыть монопольно.
        using var exclusive = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    [Fact]
    public async Task LargeHistory_SavesAndListsQuickly()
    {
        await Migrator().InitializeAsync();
        var repository = new SqliteDiagnosticReportRepository(new SqliteConnectionFactory(_path));
        CheckResult[] results =
        [
            MemoryRules.Evaluate(32L << 30, 5L << 30),
            DiskSpaceRules.Evaluate("C:", 100L << 30, 3L << 30, true),
            CpuRules.Evaluate(30, "CPU", []),
        ];
        for (var i = 0; i < 1000; i++)
        {
            await repository.SaveAsync(new DiagnosticReport(DateTimeOffset.UtcNow.AddMinutes(-i - 1), DateTimeOffset.UtcNow.AddMinutes(-i), new HealthScore(50 + (i % 50)), results));
        }

        var stopwatch = Stopwatch.StartNew();
        var runs = await repository.ListAsync();
        stopwatch.Stop();

        Assert.Equal(1000, runs.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Listing 1000 runs took {stopwatch.Elapsed}");
        Assert.True(runs[0].Report.CompletedUtc > runs[^1].Report.CompletedUtc);
    }

    [Fact]
    public async Task FailedMigration_DoesNotTouchExistingHistory()
    {
        await Migrator().InitializeAsync();
        var factory = new SqliteConnectionFactory(_path);
        var repository = new SqliteDiagnosticReportRepository(factory);
        await repository.SaveAsync(new DiagnosticReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new HealthScore(66), []));
        var broken = Migrations.All.Append(new Migration(999, "broken", "ALTER TABLE diagnostic_runs ADD COLUMN x; THIS IS NOT SQL;")).ToList();

        await Assert.ThrowsAnyAsync<SqliteException>(() => new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance, broken).InitializeAsync());

        Assert.Equal(66, (await repository.ListAsync()).Single().Report.Score.Value);
        await using var connection = await factory.OpenAsync();
        Assert.Equal(Migrations.All.Max(m => m.Version), await connection.ExecuteScalarAsync<int>("SELECT MAX(version) FROM schema_version;"));
    }
}

public class SystemFolderProtectionTests
{
    [Theory]
    [InlineData("SoftwareDistribution")]
    [InlineData(@"SoftwareDistribution\Download")]
    [InlineData("servicing")]
    [InlineData("Installer")]
    [InlineData("WinSxS")]
    [InlineData(@"System32\drivers")]
    [InlineData("Fonts")]
    public void WindowsUpdateAndSystemFolders_CanNeverBeCleanupRoots(string relative)
    {
        var policy = KnownFolders.CreatePolicy(AppPaths.CreateDefault());
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), relative);

        Assert.False(policy.IsSafeRoot(path), path);
        Assert.False(policy.IsSafeFile(Path.Combine(path, "file.tmp"), path));
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    [InlineData(Environment.SpecialFolder.Desktop)]
    [InlineData(Environment.SpecialFolder.MyPictures)]
    [InlineData(Environment.SpecialFolder.MyVideos)]
    [InlineData(Environment.SpecialFolder.MyMusic)]
    public void PersonalFolders_AreNeverInsideCleanupRoots(Environment.SpecialFolder folder)
    {
        var policy = KnownFolders.CreatePolicy(AppPaths.CreateDefault());
        var personal = Environment.GetFolderPath(folder);

        foreach (var target in new CleanupTargetCatalog().GetTargets())
        {
            foreach (var root in target.Roots)
            {
                Assert.False(policy.IsSafeFile(Path.Combine(personal, "cv.docx"), root), $"{target.Category}: {root}");
            }
        }
    }
}

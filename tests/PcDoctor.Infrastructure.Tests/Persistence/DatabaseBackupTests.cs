using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

/// <summary>
/// Резервное копирование перед миграцией, восстановление из копии и защита данных пользователя.
/// Только временные базы в отдельной временной папке — реальная база программы не используется.
/// </summary>
public sealed class DatabaseBackupTests : IDisposable
{
    private const string PdfPath = @"C:\Users\Test\Documents\PC Doctor\report-2026-11-20.pdf";

    /// <summary>«Будущая» миграция 5, которой ещё нет в программе: так проверяется обновление существующей базы.</summary>
    private static readonly IReadOnlyList<Migration> NextVersion =
        [.. Migrations.All, new Migration(5, "Test: note for diagnostic runs", "ALTER TABLE diagnostic_runs ADD COLUMN note TEXT NULL;")];

    private static readonly int CurrentVersion = Migrations.All.Max(m => m.Version);

    private readonly TempDirectory _temp = new();
    private readonly string _dbPath;
    private readonly string _backupDir;

    public DatabaseBackupTests()
    {
        var data = Path.Combine(_temp.Path, "Data");
        Directory.CreateDirectory(data);
        _dbPath = Path.Combine(data, "pcdoctor.db");
        _backupDir = Path.Combine(data, "Backups");
    }

    public void Dispose() => _temp.Dispose();

    private SqliteConnectionFactory Factory(string? path = null) => new(path ?? _dbPath);

    private DatabaseMigrator Migrator(IReadOnlyList<Migration>? migrations = null, string? backupDirectory = null) =>
        new(Factory(), NullLogger<DatabaseMigrator>.Instance, migrations ?? Migrations.All, backupDirectory);

    /// <summary>База текущей версии с настройками, историей проверок и путём к созданному PDF.</summary>
    private async Task<long> CreateUserDatabaseAsync()
    {
        await Migrator().InitializeAsync();
        var settings = new SqliteSettingsStore(Factory());
        await settings.SetAsync("ui.language", "fr-FR");
        await settings.SetAsync("ui.theme", "Dark");

        var history = new SqliteDiagnosticReportRepository(Factory());
        CheckResult[] results =
        [
            MemoryRules.Evaluate(32L << 30, 5L << 30),
            DiskSpaceRules.Evaluate("C:", 100L << 30, 3L << 30, true),
        ];
        var t0 = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
        await history.SaveAsync(new DiagnosticReport(t0, t0.AddSeconds(3), new HealthScore(91), results));
        var withPdf = await history.SaveAsync(new DiagnosticReport(t0.AddDays(1), t0.AddDays(1).AddSeconds(3), new HealthScore(47), results));
        await history.SetReportPathAsync(withPdf, PdfPath);
        SqliteConnection.ClearAllPools();
        return withPdf;
    }

    /// <summary>Проверка всех пользовательских данных в базе по указанному пути.</summary>
    private static async Task AssertUserDataAsync(string path, long runWithPdf)
    {
        var settings = new SqliteSettingsStore(new SqliteConnectionFactory(path));
        Assert.Equal("fr-FR", await settings.GetAsync("ui.language"));
        Assert.Equal("Dark", await settings.GetAsync("ui.theme"));

        var history = new SqliteDiagnosticReportRepository(new SqliteConnectionFactory(path));
        var runs = await history.ListAsync();
        Assert.Equal(2, runs.Count);
        Assert.Equal([47, 91], runs.Select(r => r.Report.Score.Value).Order().ToArray());
        Assert.Equal(2, runs.Single(r => r.Id == runWithPdf).Report.Results.Count);
        Assert.Equal(PdfPath, (await history.GetAsync(runWithPdf))!.ReportPath);
    }

    private static string Hash(string path)
    {
        SqliteConnection.ClearAllPools();
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static async Task<int> SchemaVersionAsync(string path)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync();
        return await connection.ExecuteScalarAsync<int>("SELECT MAX(version) FROM schema_version;");
    }

    private string[] BackupFiles() =>
        Directory.Exists(_backupDir) ? Directory.GetFiles(_backupDir) : [];

    [Fact]
    public async Task Migration_CreatesVerifiedBackup_InDataBackups()
    {
        await CreateUserDatabaseAsync();
        var migrator = Migrator(NextVersion);

        var version = await migrator.InitializeAsync();

        Assert.Equal(5, version);
        var backup = migrator.MigrationBackupPath;
        Assert.NotNull(backup);
        Assert.Equal(_backupDir, Path.GetDirectoryName(backup));
        Assert.Matches(@"^pcdoctor-v4-\d{8}-\d{6}(-\d+)?\.db$", Path.GetFileName(backup));
        Assert.Equal([backup], BackupFiles()); // временный .tmp не остаётся

        // Копия — целостная база SQLite в состоянии до миграции.
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync();
        Assert.Equal("ok", await connection.ExecuteScalarAsync<string>("PRAGMA integrity_check;"));
        Assert.Equal(CurrentVersion, await connection.ExecuteScalarAsync<int>("SELECT MAX(version) FROM schema_version;"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM pragma_table_info('diagnostic_runs') WHERE name = 'note';"));
    }

    [Fact]
    public async Task Backup_CanBeOpened_AndContainsAllUserData()
    {
        var runWithPdf = await CreateUserDatabaseAsync();
        var migrator = Migrator(NextVersion);
        await migrator.InitializeAsync();

        // Открываем копию копии, чтобы проверка не меняла саму резервную копию.
        var copy = Path.Combine(_temp.Path, "opened-backup.db");
        File.Copy(migrator.MigrationBackupPath!, copy);

        await AssertUserDataAsync(copy, runWithPdf);
    }

    [Fact]
    public async Task Upgrade_KeepsSettingsHistoryAndPdfPaths_AndDoesNotTouchPdfFiles()
    {
        var runWithPdf = await CreateUserDatabaseAsync();
        var pdf = Path.Combine(_temp.Path, "Documents", "report.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(pdf)!);
        await File.WriteAllBytesAsync(pdf, [0x25, 0x50, 0x44, 0x46, 1, 2, 3]);
        var pdfHash = Hash(pdf);

        await Migrator(NextVersion).InitializeAsync();

        await AssertUserDataAsync(_dbPath, runWithPdf);
        Assert.Equal(pdfHash, Hash(pdf));
        Assert.Equal(5, await SchemaVersionAsync(_dbPath));
    }

    [Fact]
    public async Task Restore_FromBackup_RecoversAllUserData_AndCanBeMigratedAgain()
    {
        var runWithPdf = await CreateUserDatabaseAsync();
        var migrator = Migrator(NextVersion);
        await migrator.InitializeAsync();
        var backup = migrator.MigrationBackupPath!;

        // После обновления данные «пострадали»: удалена проверка, изменена настройка.
        await new SqliteDiagnosticReportRepository(Factory()).DeleteAsync(runWithPdf);
        await new SqliteSettingsStore(Factory()).SetAsync("ui.language", "en-US");

        // Восстановление: программа закрыта (пул освобождён), копия возвращается на место базы.
        SqliteConnection.ClearAllPools();
        File.Copy(backup, _dbPath, overwrite: true);

        Assert.Equal(CurrentVersion, await SchemaVersionAsync(_dbPath));
        await AssertUserDataAsync(_dbPath, runWithPdf);

        // Следующий запуск новой версии снова делает копию и мигрирует восстановленную базу.
        var again = Migrator(NextVersion);
        Assert.Equal(5, await again.InitializeAsync());
        Assert.NotNull(again.MigrationBackupPath);
        Assert.NotEqual(backup, again.MigrationBackupPath);
        Assert.True(File.Exists(backup)); // прежняя копия сохранена
        await AssertUserDataAsync(_dbPath, runWithPdf);
    }

    [Fact]
    public async Task NoBackup_ForNewDatabase_OrWhenNothingToMigrate()
    {
        var fresh = Migrator();
        await fresh.InitializeAsync();
        Assert.Null(fresh.MigrationBackupPath);

        var restart = Migrator();
        await restart.InitializeAsync();
        Assert.Null(restart.MigrationBackupPath);

        Assert.Empty(BackupFiles());
    }

    [Fact]
    public async Task BackupCannotBeCreated_MigrationIsNotApplied_AndDatabaseIsUnchanged()
    {
        var runWithPdf = await CreateUserDatabaseAsync();
        var before = Hash(_dbPath);
        var blocked = Path.Combine(_temp.Path, "Data", "blocked");
        await File.WriteAllTextAsync(blocked, "a file where the backup folder should be");

        var ex = await Assert.ThrowsAsync<DatabaseBackupException>(() => Migrator(NextVersion, blocked).InitializeAsync());

        Assert.Equal(blocked, ex.BackupDirectory);
        Assert.Equal(before, Hash(_dbPath));
        Assert.Equal(CurrentVersion, await SchemaVersionAsync(_dbPath));
        await AssertUserDataAsync(_dbPath, runWithPdf);
    }

    [Fact]
    public async Task BackupFailsVerification_MigrationIsNotApplied_AndNoBrokenCopyRemains()
    {
        var runWithPdf = await CreateUserDatabaseAsync();
        var before = Hash(_dbPath);
        var migrator = Migrator(NextVersion);
        migrator.AfterBackupWritten = path =>
        {
            // Копия испорчена (сбой диска): страницы после заголовка заполнены мусором.
            var bytes = File.ReadAllBytes(path);
            Array.Fill<byte>(bytes, 0xAB, 100, bytes.Length - 100);
            File.WriteAllBytes(path, bytes);
        };

        await Assert.ThrowsAsync<DatabaseBackupException>(() => migrator.InitializeAsync());

        Assert.Null(migrator.MigrationBackupPath);
        Assert.Empty(BackupFiles()); // ни испорченной копии, ни .tmp
        Assert.Equal(before, Hash(_dbPath));
        Assert.Equal(CurrentVersion, await SchemaVersionAsync(_dbPath));
        await AssertUserDataAsync(_dbPath, runWithPdf);
    }

    [Fact]
    public async Task KeepsTenNewestBackups_AndRemovesOnlyOwnOldCopies()
    {
        await CreateUserDatabaseAsync();
        Directory.CreateDirectory(_backupDir);
        var old = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            var file = Path.Combine(_backupDir, $"pcdoctor-v{CurrentVersion}-2026010{i % 9 + 1}-1200{i:00}.db");
            await File.WriteAllTextAsync(file, "old backup");
            File.SetCreationTimeUtc(file, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i));
            old.Add(file);
        }

        var userFile = Path.Combine(_backupDir, "my-notes.txt");
        await File.WriteAllTextAsync(userFile, "not a backup");

        var migrator = Migrator(NextVersion);
        await migrator.InitializeAsync();

        var backups = Directory.GetFiles(_backupDir, "pcdoctor-v*.db");
        Assert.Equal(DatabaseMigrator.BackupsToKeep, backups.Length);
        Assert.Contains(migrator.MigrationBackupPath, backups);
        Assert.False(File.Exists(old[0])); // две самые старые копии удалены
        Assert.False(File.Exists(old[1]));
        Assert.All(old.Skip(2), f => Assert.True(File.Exists(f)));
        Assert.True(File.Exists(userFile)); // посторонние файлы не трогаются
    }

    [Fact]
    public async Task OldBackupsAreKept_WhenNewBackupFails()
    {
        await CreateUserDatabaseAsync();
        Directory.CreateDirectory(_backupDir);
        for (var i = 0; i < 12; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(_backupDir, $"pcdoctor-v{CurrentVersion}-20260101-1200{i:00}.db"), "old backup");
        }

        var migrator = Migrator(NextVersion);
        migrator.AfterBackupWritten = path => File.WriteAllText(path, "broken");

        await Assert.ThrowsAsync<DatabaseBackupException>(() => migrator.InitializeAsync());

        Assert.Equal(12, Directory.GetFiles(_backupDir, "pcdoctor-v*.db").Length);
    }

    [Fact]
    public async Task DatabaseFromNewerVersion_IsNotChanged_AndProgramRefusesToStart()
    {
        await CreateUserDatabaseAsync();
        await Migrator(NextVersion).InitializeAsync(); // база обновлена «новой» версией программы до схемы 5
        var backupsBefore = BackupFiles().Length;
        var before = Hash(_dbPath);

        var ex = await Assert.ThrowsAsync<DatabaseVersionTooNewException>(() => Migrator().InitializeAsync());

        Assert.Equal(5, ex.DatabaseVersion);
        Assert.Equal(CurrentVersion, ex.SupportedVersion);
        Assert.Equal(before, Hash(_dbPath));
        Assert.Equal(backupsBefore, BackupFiles().Length);
    }

    [Fact]
    public async Task CorruptedDatabase_IsKeptAside_WithoutMigrationBackup()
    {
        var garbage = new byte[8192];
        new Random(7).NextBytes(garbage);
        await File.WriteAllBytesAsync(_dbPath, garbage);
        var migrator = Migrator();

        await migrator.InitializeAsync();

        Assert.NotNull(migrator.RecoveredBackupPath);
        Assert.Equal(garbage, await File.ReadAllBytesAsync(migrator.RecoveredBackupPath));
        Assert.Null(migrator.MigrationBackupPath); // новая пустая база копии не требует
        Assert.Empty(BackupFiles());
        Assert.Equal(CurrentVersion, await SchemaVersionAsync(_dbPath));
    }
}

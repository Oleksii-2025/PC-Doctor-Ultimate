using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Применяет недостающие миграции по порядку, каждую в своей транзакции.
/// Перед миграцией существующей базы создаёт и проверяет резервную копию; без неё база не изменяется.
/// </summary>
public sealed partial class DatabaseMigrator : IDatabaseInitializer
{
    /// <summary>Сколько последних резервных копий хранить.</summary>
    public const int BackupsToKeep = 10;

    internal const string BackupFolderName = "Backups";
    private const string BackupPrefix = "pcdoctor-v";
    private const string BackupExtension = ".db";

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<DatabaseMigrator> _logger;
    private readonly IReadOnlyList<Migration> _migrations;
    private readonly string _backupDirectory;

    public DatabaseMigrator(SqliteConnectionFactory connectionFactory, ILogger<DatabaseMigrator> logger)
        : this(connectionFactory, logger, Migrations.All)
    {
    }

    internal DatabaseMigrator(
        SqliteConnectionFactory connectionFactory,
        ILogger<DatabaseMigrator> logger,
        IReadOnlyList<Migration> migrations,
        string? backupDirectory = null)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
        _migrations = [.. migrations.OrderBy(m => m.Version)];
        _backupDirectory = backupDirectory
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(connectionFactory.DatabasePath))!, BackupFolderName);
    }

    public string? RecoveredBackupPath { get; private set; }

    public string? MigrationBackupPath { get; private set; }

    /// <summary>Папка резервных копий: <c>Data\Backups</c> рядом с базой.</summary>
    public string BackupDirectory => _backupDirectory;

    /// <summary>Только для тестов: вызывается после записи копии и до её проверки.</summary>
    internal Action<string>? AfterBackupWritten { get; set; }

    public async Task<int> InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (IsCorruption(ex) && _connectionFactory.DatabasePath is { } path && File.Exists(path))
        {
            // Файл не является базой SQLite или повреждён: сохраняем его (не удаляем) и начинаем с новой базы.
            LogCorruption(_logger, ex, path);
            SqliteConnection.ClearAllPools();
            RecoveredBackupPath = MoveAside(path);
            return await MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>SQLITE_CORRUPT (11) и SQLITE_NOTADB (26). Занятая другим процессом база (BUSY/LOCKED) повреждением не считается.</summary>
    internal static bool IsCorruption(SqliteException ex) => ex.SqliteErrorCode is 11 or 26;

    private static string MoveAside(string path)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var backup = $"{path}.corrupt-{stamp}";
        for (var n = 2; File.Exists(backup); n++)
        {
            backup = $"{path}.corrupt-{stamp}-{n}";
        }

        File.Move(path, backup);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            if (File.Exists(path + suffix))
            {
                File.Move(path + suffix, backup + suffix);
            }
        }

        return backup;
    }

    private async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS schema_version (
                version     INTEGER NOT NULL PRIMARY KEY,
                name        TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """).ConfigureAwait(false);

        var current = await connection
            .ExecuteScalarAsync<int>("SELECT COALESCE(MAX(version), 0) FROM schema_version;")
            .ConfigureAwait(false);

        // База от более новой версии программы: ничего не меняем.
        var supported = _migrations.Count == 0 ? 0 : _migrations[^1].Version;
        if (current > supported)
        {
            LogDatabaseTooNew(_logger, current, supported);
            throw new DatabaseVersionTooNewException(current, supported);
        }

        var pending = _migrations.Where(m => m.Version > current).ToList();

        // Перед изменением существующей базы — проверенная резервная копия. Новая (пустая) база в копии не нуждается.
        if (pending.Count > 0 && current > 0)
        {
            MigrationBackupPath = await CreateVerifiedBackupAsync(connection, current, cancellationToken).ConfigureAwait(false);
            PruneOldBackups();
        }

        foreach (var migration in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync(migration.Sql, transaction: transaction).ConfigureAwait(false);
            await connection.ExecuteAsync(
                "INSERT INTO schema_version (version, name, applied_utc) VALUES (@Version, @Name, @AppliedUtc);",
                new
                {
                    migration.Version,
                    migration.Name,
                    AppliedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                },
                transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            LogMigrationApplied(_logger, migration.Version, migration.Name);
            current = migration.Version;
        }

        LogSchemaReady(_logger, current);
        return current;
    }

    /// <summary>
    /// Согласованная копия через SQLite Online Backup API: сначала во временный файл, затем проверка
    /// (integrity_check, версия схемы, число строк в каждой таблице) и только после этого — окончательное имя.
    /// </summary>
    private async Task<string> CreateVerifiedBackupAsync(SqliteConnection source, int version, CancellationToken cancellationToken)
    {
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(_backupDirectory);
            var final = UniqueBackupPath(version);
            temporary = final + ".tmp";

            await using (var destination = new SqliteConnection(BackupConnectionString(temporary, SqliteOpenMode.ReadWriteCreate)))
            {
                await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
                source.BackupDatabase(destination);
            }

            AfterBackupWritten?.Invoke(temporary);
            await VerifyBackupAsync(source, temporary, version, cancellationToken).ConfigureAwait(false);

            File.Move(temporary, final);
            temporary = null;
            LogBackupCreated(_logger, final, version);
            return final;
        }
        catch (SqliteException ex) when (IsCorruption(ex))
        {
            // Повреждена сама исходная база (ошибки чтения копии оборачиваются в VerifyBackupAsync):
            // обрабатывается как повреждение — файл сохраняется, создаётся новая база.
            DeleteQuietly(temporary);
            throw;
        }
        catch (OperationCanceledException)
        {
            DeleteQuietly(temporary);
            throw;
        }
#pragma warning disable CA1031 // Любая ошибка копирования или проверки означает: мигрировать нельзя.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DeleteQuietly(temporary);
            LogBackupFailed(_logger, ex, _backupDirectory);
            throw new DatabaseBackupException("Database backup before migration could not be created or verified.", _backupDirectory, ex);
        }
    }

    private static async Task VerifyBackupAsync(SqliteConnection source, string backupPath, int expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            await using var backup = new SqliteConnection(BackupConnectionString(backupPath, SqliteOpenMode.ReadOnly));
            await backup.OpenAsync(cancellationToken).ConfigureAwait(false);

            var integrity = await backup.ExecuteScalarAsync<string>("PRAGMA integrity_check;").ConfigureAwait(false);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new DatabaseBackupException($"Backup integrity check failed: {integrity}");
            }

            var version = await backup.ExecuteScalarAsync<int>("SELECT COALESCE(MAX(version), 0) FROM schema_version;").ConfigureAwait(false);
            if (version != expectedVersion)
            {
                throw new DatabaseBackupException($"Backup schema version {version} differs from {expectedVersion}.");
            }

            const string tablesSql = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            var sourceTables = (await source.QueryAsync<string>(tablesSql).ConfigureAwait(false)).ToList();
            var backupTables = (await backup.QueryAsync<string>(tablesSql).ConfigureAwait(false)).ToList();
            if (!sourceTables.SequenceEqual(backupTables, StringComparer.Ordinal))
            {
                throw new DatabaseBackupException("Backup tables differ from the database.");
            }

            foreach (var table in sourceTables)
            {
                var sql = $"SELECT COUNT(*) FROM \"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\";";
                var expected = await source.ExecuteScalarAsync<long>(sql).ConfigureAwait(false);
                var actual = await backup.ExecuteScalarAsync<long>(sql).ConfigureAwait(false);
                if (expected != actual)
                {
                    throw new DatabaseBackupException($"Backup row count differs in table {table}: {actual} instead of {expected}.");
                }
            }
        }
        catch (SqliteException ex)
        {
            // Ошибка чтения копии — испорчена копия, а не исходная база.
            throw new DatabaseBackupException("Backup file could not be read.", ex);
        }
    }

    /// <summary>Без пула соединений: файл копии освобождается сразу после закрытия.</summary>
    private static string BackupConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString();

    private string UniqueBackupPath(int version)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(_backupDirectory, $"{BackupPrefix}{version}-{stamp}{BackupExtension}");
        for (var n = 2; File.Exists(path) || File.Exists(path + ".tmp"); n++)
        {
            path = Path.Combine(_backupDirectory, $"{BackupPrefix}{version}-{stamp}-{n}{BackupExtension}");
        }

        return path;
    }

    /// <summary>
    /// Оставляет <see cref="BackupsToKeep"/> самых новых копий. Вызывается только после успешной проверки новой копии;
    /// удаляются только файлы копий самой программы (<c>pcdoctor-v*.db</c>) в папке Backups.
    /// </summary>
    private void PruneOldBackups()
    {
        try
        {
            var old = new DirectoryInfo(_backupDirectory)
                .GetFiles($"{BackupPrefix}*{BackupExtension}", SearchOption.TopDirectoryOnly)
                .Where(f => f.Name.EndsWith(BackupExtension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.CreationTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(BackupsToKeep);

            foreach (var file in old)
            {
                file.Delete();
                LogBackupPruned(_logger, file.FullName);
            }
        }
#pragma warning disable CA1031 // Сбой удаления старой копии не мешает работе: новая копия уже создана.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPruneFailed(_logger, ex, _backupDirectory);
        }
    }

    private static void DeleteQuietly(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Временный файл незавершённой копии; основная база не затрагивается.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Database file is corrupted and will be kept as a backup: {Path}")]
    private static partial void LogCorruption(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied database migration {Version}: {Name}")]
    private static partial void LogMigrationApplied(ILogger logger, int version, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database schema is at version {Version}")]
    private static partial void LogSchemaReady(ILogger logger, int version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verified database backup created before migration: {Path} (schema version {Version})")]
    private static partial void LogBackupCreated(ILogger logger, string path, int version);

    [LoggerMessage(Level = LogLevel.Error, Message = "Database backup failed; migrations were not applied. Backup folder: {Folder}")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception, string folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Old database backup removed: {Path}")]
    private static partial void LogBackupPruned(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Old database backups could not be removed from {Folder}")]
    private static partial void LogPruneFailed(ILogger logger, Exception exception, string folder);

    [LoggerMessage(Level = LogLevel.Error, Message = "Database schema version {DatabaseVersion} is newer than supported {SupportedVersion}; the database was not changed")]
    private static partial void LogDatabaseTooNew(ILogger logger, int databaseVersion, int supportedVersion);
}

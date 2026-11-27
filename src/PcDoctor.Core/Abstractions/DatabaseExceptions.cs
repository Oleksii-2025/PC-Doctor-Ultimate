namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Резервную копию базы перед миграцией не удалось создать или проверить.
/// Миграция в этом случае не выполняется, база остаётся без изменений.
/// </summary>
public sealed class DatabaseBackupException : Exception
{
    public DatabaseBackupException()
    {
    }

    public DatabaseBackupException(string message)
        : base(message)
    {
    }

    public DatabaseBackupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public DatabaseBackupException(string message, string backupDirectory, Exception? innerException = null)
        : base(message, innerException)
    {
        BackupDirectory = backupDirectory;
    }

    /// <summary>Папка, в которую не удалось записать копию.</summary>
    public string? BackupDirectory { get; }
}

/// <summary>
/// База данных создана более новой версией программы. Старая версия её не изменяет,
/// чтобы не повредить данные, которые она не понимает.
/// </summary>
public sealed class DatabaseVersionTooNewException : Exception
{
    public DatabaseVersionTooNewException()
    {
    }

    public DatabaseVersionTooNewException(string message)
        : base(message)
    {
    }

    public DatabaseVersionTooNewException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public DatabaseVersionTooNewException(int databaseVersion, int supportedVersion)
        : base($"Database schema version {databaseVersion} is newer than the supported version {supportedVersion}.")
    {
        DatabaseVersion = databaseVersion;
        SupportedVersion = supportedVersion;
    }

    public int DatabaseVersion { get; }

    public int SupportedVersion { get; }
}

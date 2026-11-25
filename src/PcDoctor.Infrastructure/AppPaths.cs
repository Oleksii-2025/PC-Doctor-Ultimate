using PcDoctor.Core.Abstractions;

namespace PcDoctor.Infrastructure;

/// <summary>
/// Папки данных приложения. По умолчанию — %LocalAppData%\PcDoctorUltimate.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    public const string AppFolderName = "PcDoctorUltimate";

    public AppPaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = rootDirectory;
        LogsDirectory = Path.Combine(rootDirectory, "Logs");
        DatabasePath = Path.Combine(rootDirectory, "Data", "pcdoctor.db");
    }

    public string RootDirectory { get; }

    public string LogsDirectory { get; }

    public string DatabasePath { get; }

    public static AppPaths CreateDefault() =>
        new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName));

    /// <summary>Создаёт недостающие папки. Ничего не удаляет.</summary>
    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
    }
}

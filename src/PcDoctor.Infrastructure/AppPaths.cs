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

    /// <summary>
    /// Необязательная переменная окружения с другой папкой данных (полный путь). Нужна для демонстрации
    /// и проверки программы на отдельной тестовой базе — настоящие данные пользователя при этом не затрагиваются.
    /// </summary>
    public const string DataDirectoryVariable = "PCDOCTOR_DATA_DIR";

    public static AppPaths CreateDefault() => CreateDefault(Environment.GetEnvironmentVariable);

    internal static AppPaths CreateDefault(Func<string, string?> getEnvironmentVariable)
    {
        var custom = getEnvironmentVariable(DataDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(custom) && Path.IsPathFullyQualified(custom))
        {
            return new AppPaths(Path.GetFullPath(custom));
        }

        return new AppPaths(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName));
    }

    /// <summary>Создаёт недостающие папки. Ничего не удаляет.</summary>
    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
    }
}

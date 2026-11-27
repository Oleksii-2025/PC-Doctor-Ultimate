using System.Reflection;

namespace PcDoctor.App;

/// <summary>Сведения о программе из атрибутов сборки (Directory.Build.props): версия, автор, авторские права.</summary>
public static class AppInfo
{
    public const string RepositoryUrl = "https://github.com/Oleksii-2025/PC-Doctor-Ultimate";

    public const string ThirdPartyNoticesFile = "THIRD-PARTY-NOTICES.txt";

    /// <summary>
    /// Именованный мьютекс, который существует, пока программа запущена. По нему установщик (AppMutex в
    /// installer/PcDoctorUltimate.iss) видит запущенную программу и просит закрыть её перед обновлением или удалением.
    /// Параллельный запуск нескольких окон он не запрещает.
    /// </summary>
    public const string RunningMutexName = "PcDoctorUltimate.Running";

    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    /// <summary>Версия без метаданных сборки, например «1.0.0».</summary>
    public static string Version { get; } =
        Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static string Author { get; } =
        Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? string.Empty;

    public static string Copyright { get; } =
        Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
}

using System.Runtime.InteropServices;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Системные папки через Windows Known Folders API (а не склейку строк) и
/// построение политики безопасности путей на их основе.
/// </summary>
public static partial class KnownFolders
{
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Папка временных файлов пользователя (переменная TEMP), без завершающего разделителя.</summary>
    public static string UserTemp => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));

    /// <summary>
    /// Политика: какие папки никогда не могут быть корнем очистки и что никогда не удаляется.
    /// </summary>
    public static PathSafetyPolicy CreatePolicy(IAppPaths appPaths)
    {
        ArgumentNullException.ThrowIfNull(appPaths);

        // Контейнеры: внутри них могут быть разрешённые корни, но корень не может совпасть с ними.
        var containers = new List<string>
        {
            WindowsDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData,
            RoamingAppData,
            Path.Combine(LocalAppData, "Microsoft"),
            Path.Combine(LocalAppData, "Microsoft", "Windows"),
            Path.Combine(LocalAppData, "Google"),
            Path.Combine(LocalAppData, "Mozilla"),
        };
        containers.AddRange(DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName));

        // Строго защищённые: ни внутри, ни снаружи корня очистки.
        var strict = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Path.Combine(WindowsDirectory, "System32"),
            Path.Combine(WindowsDirectory, "SysWOW64"),
            Path.Combine(WindowsDirectory, "WinSxS"),

            // Компоненты обновлений и обслуживания Windows — никогда не очищаются.
            Path.Combine(WindowsDirectory, "SoftwareDistribution"),
            Path.Combine(WindowsDirectory, "servicing"),
            Path.Combine(WindowsDirectory, "Installer"),
            Path.Combine(WindowsDirectory, "Boot"),
            Path.Combine(WindowsDirectory, "Fonts"),
            Path.Combine(WindowsDirectory, "assembly"),
            Path.Combine(WindowsDirectory, "Microsoft.NET"),
            Path.Combine(WindowsDirectory, "SystemApps"),
            Path.Combine(WindowsDirectory, "SystemResources"),
            appPaths.RootDirectory,
        };

        if (GetDownloadsFolder() is { } downloads)
        {
            strict.Add(downloads);
        }

        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } oneDrive)
            {
                strict.Add(oneDrive);
            }
        }

        return new PathSafetyPolicy(containers, strict.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>
    /// Папки для правил автозагрузки: системные папки Windows, подозрительные места запуска
    /// (временные папки, «Загрузки», Корзина, общая папка пользователей) и корни профиля.
    /// </summary>
    public static PcDoctor.Core.Startup.StartupFolders CreateStartupFolders()
    {
        var systemRoot = Path.GetPathRoot(WindowsDirectory) ?? @"C:\";
        var suspicious = new List<string>
        {
            UserTemp,
            Path.Combine(WindowsDirectory, "Temp"),
            Path.Combine(systemRoot, "$Recycle.Bin"),
            Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? systemRoot, "Public"),
        };

        if (GetDownloadsFolder() is { } downloads)
        {
            suspicious.Add(downloads);
        }

        return new PcDoctor.Core.Startup.StartupFolders(
            WindowsDirectory,
            Environment.SystemDirectory,
            suspicious,
            [
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                RoamingAppData,
                LocalAppData,
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ]);
    }

    private static string? GetDownloadsFolder()
    {
        var id = DownloadsFolderId;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var pointer) != 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    [LibraryImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
}

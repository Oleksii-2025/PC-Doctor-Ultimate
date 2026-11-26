using PcDoctor.Core.Startup;

namespace PcDoctor.Infrastructure.Startup;

/// <summary>
/// Папки «Автозагрузка»: текущего пользователя и общая. Файлы только читаются.
/// </summary>
public sealed class WindowsStartupFolderReader : IStartupFolderReader
{
    public string? GetFolderPath(StartupFolderKind kind)
    {
        var path = Environment.GetFolderPath(kind == StartupFolderKind.User
            ? Environment.SpecialFolder.Startup
            : Environment.SpecialFolder.CommonStartup);
        return string.IsNullOrEmpty(path) ? null : path;
    }

    public IReadOnlyList<StartupFolderItem> ReadItems(StartupFolderKind kind)
    {
        var folder = GetFolderPath(kind);
        if (folder is null || !Directory.Exists(folder))
        {
            return [];
        }

        return ReadFolder(folder);
    }

    /// <summary>Чтение произвольной папки — для тестов на временных данных.</summary>
    internal static IReadOnlyList<StartupFolderItem> ReadFolder(string folder)
    {
        var items = new List<StartupFolderItem>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
        }))
        {
            if (string.Equals(file.Name, "desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var link = ShellLinkReader.Read(file.FullName);
                items.Add(link is { } l
                    ? new StartupFolderItem(file.Name, file.FullName, l.Target, l.Arguments)
                    : new StartupFolderItem(file.Name, file.FullName, null, string.Empty, IsUnreadable: true));
            }
            else
            {
                // Обычный файл (.exe, .bat, .url…) — Windows открывает его сам.
                items.Add(new StartupFolderItem(file.Name, file.FullName, file.FullName, string.Empty));
            }
        }

        return items;
    }
}

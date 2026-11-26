using System.Text.Json;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Поиск реальных профилей браузеров. Только чтение файлов настроек браузера.
/// <list type="bullet">
/// <item>Chrome и Edge (Chromium): профили из файла «Local State» (profile.info_cache);
/// если файла нет — папки «Default» и «Profile N», содержащие файл «Preferences».</item>
/// <item>Firefox: профили из «profiles.ini»; кэш относительных профилей лежит
/// в %LocalAppData%\Mozilla\Firefox\&lt;путь профиля&gt;\cache2.</item>
/// </list>
/// Очищаются только папки кэша; пароли, история, закладки и cookies находятся в других
/// файлах профиля и не затрагиваются.
/// </summary>
public static class BrowserProfileLocator
{
    /// <summary>Папки кэша внутри профиля Chromium.</summary>
    public static readonly string[] ChromiumCacheFolders =
    [
        Path.Combine("Cache", "Cache_Data"),
        "Code Cache",
        "GPUCache",
    ];

    /// <summary>Папки кэша всех профилей Chromium-браузера, которые реально существуют.</summary>
    /// <param name="userDataDirectory">Например, %LocalAppData%\Google\Chrome\User Data.</param>
    public static IReadOnlyList<string> ChromiumCacheRoots(string userDataDirectory) =>
        [.. ChromiumProfiles(userDataDirectory)
            .SelectMany(profile => ChromiumCacheFolders.Select(folder => Path.Combine(profile, folder)))
            .Where(Directory.Exists)];

    public static IReadOnlyList<string> ChromiumProfiles(string userDataDirectory)
    {
        if (!Directory.Exists(userDataDirectory))
        {
            return [];
        }

        var fromLocalState = ReadChromiumLocalState(Path.Combine(userDataDirectory, "Local State"))
            .Select(name => Path.Combine(userDataDirectory, name))
            .Where(Directory.Exists)
            .ToList();
        if (fromLocalState.Count > 0)
        {
            return fromLocalState;
        }

        try
        {
            return [.. Directory.EnumerateDirectories(userDataDirectory)
                .Where(d => Path.GetFileName(d) is var name
                    && (name == "Default" || name.StartsWith("Profile ", StringComparison.Ordinal)))
                .Where(d => File.Exists(Path.Combine(d, "Preferences")))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Имена папок профилей из «Local State»; только простые имена без разделителей.</summary>
    internal static IReadOnlyList<string> ReadChromiumLocalState(string localStatePath)
    {
        try
        {
            if (!File.Exists(localStatePath))
            {
                return [];
            }

            using var stream = new FileStream(localStatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(stream);
            if (!json.RootElement.TryGetProperty("profile", out var profile)
                || !profile.TryGetProperty("info_cache", out var cache)
                || cache.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            return [.. cache.EnumerateObject().Select(p => p.Name).Where(IsSimpleFolderName)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Папки cache2 профилей Firefox, которые реально существуют.</summary>
    /// <param name="profilesIni">%AppData%\Mozilla\Firefox\profiles.ini</param>
    /// <param name="localFirefoxDirectory">%LocalAppData%\Mozilla\Firefox</param>
    public static IReadOnlyList<string> FirefoxCacheRoots(string profilesIni, string localFirefoxDirectory) =>
        [.. ReadFirefoxRelativeProfiles(profilesIni)
            .Select(relative => Path.Combine(localFirefoxDirectory, relative, "cache2"))
            .Where(Directory.Exists)];

    /// <summary>
    /// Относительные пути профилей из profiles.ini (IsRelative=1). Абсолютные профили
    /// пропускаются: для них расположение кэша нельзя определить надёжно.
    /// </summary>
    internal static IReadOnlyList<string> ReadFirefoxRelativeProfiles(string profilesIni)
    {
        string[] lines;
        try
        {
            if (!File.Exists(profilesIni))
            {
                return [];
            }

            lines = File.ReadAllLines(profilesIni);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var result = new List<string>();
        string? section = null;
        string? path = null;
        var isRelative = false;

        void Flush()
        {
            if (section is not null && section.StartsWith("Profile", StringComparison.OrdinalIgnoreCase)
                && isRelative && path is not null)
            {
                var relative = path.Replace('/', Path.DirectorySeparatorChar);
                if (IsSafeRelativePath(relative))
                {
                    result.Add(relative);
                }
            }
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                section = line[1..^1];
                path = null;
                isRelative = false;
            }
            else if (line.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
            {
                path = line[5..];
            }
            else if (line.StartsWith("IsRelative=", StringComparison.OrdinalIgnoreCase))
            {
                isRelative = line[11..] == "1";
            }
        }

        Flush();
        return [.. result.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsSimpleFolderName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.IndexOfAny([.. Path.GetInvalidFileNameChars(), Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0
        && name is not "." and not "..";

    private static bool IsSafeRelativePath(string relative) =>
        !Path.IsPathRooted(relative)
        && relative.Split(Path.DirectorySeparatorChar).All(part => part.Length > 0 && part is not "." and not "..");
}

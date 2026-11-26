using System.Text.RegularExpressions;

namespace PcDoctor.Core.Startup;

/// <summary>
/// Разбор команды автозапуска: исполняемый файл и аргументы.
/// Учитывает кавычки, переменные окружения и пути с пробелами без кавычек
/// («C:\Program Files\App\app.exe -min»).
/// </summary>
public static partial class StartupCommandLine
{
    private static readonly string[] RunnableExtensions = [".exe", ".com", ".bat", ".cmd", ".lnk", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".ps1", ".scr", ".msc", ".hta"];

    /// <param name="fileExists">Проверка существования файла (подменяется в тестах).</param>
    /// <param name="systemDirectory">Папка System32 — для команд без пути, например «rundll32.exe …».</param>
    public static (string? Executable, string Arguments) Split(string command, Func<string, bool> fileExists, string? systemDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileExists);
        var text = Environment.ExpandEnvironmentVariables(command ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return (null, string.Empty);
        }

        string executable;
        string arguments;

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            if (end < 0)
            {
                return (null, text); // Незакрытая кавычка — повреждённая команда.
            }

            executable = text[1..end];
            arguments = text[(end + 1)..].Trim();
        }
        else
        {
            (executable, arguments) = SplitUnquoted(text, fileExists);
        }

        executable = executable.Trim();
        if (executable.Length == 0)
        {
            return (null, arguments);
        }

        // Команда без пути («ctfmon.exe», «rundll32 …») — ищем в System32.
        if (!Path.IsPathRooted(executable) && systemDirectory is not null)
        {
            var candidate = Path.Combine(systemDirectory, executable);
            if (fileExists(candidate))
            {
                executable = candidate;
            }
            else if (!Path.HasExtension(executable) && fileExists(candidate + ".exe"))
            {
                executable = candidate + ".exe";
            }
        }

        return (executable, arguments);
    }

    /// <summary>Абсолютные пути к файлам, упомянутые в аргументах (для команд через rundll32, wscript и т. п.).</summary>
    public static IReadOnlyList<string> ReferencedPaths(string arguments)
    {
        var expanded = Environment.ExpandEnvironmentVariables(arguments ?? string.Empty);
        return [.. AbsolutePathRegex().Matches(expanded)
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).TrimEnd(',', ';'))
            .Where(p => p.Length > 3)];
    }

    private static (string Executable, string Arguments) SplitUnquoted(string text, Func<string, bool> fileExists)
    {
        var parts = text.Split(' ');

        // Самый длинный префикс, который является существующим файлом с «запускаемым» расширением.
        for (var count = parts.Length; count >= 1; count--)
        {
            var candidate = string.Join(' ', parts.Take(count));
            if (HasRunnableExtension(candidate) && fileExists(candidate))
            {
                return (candidate, string.Join(' ', parts.Skip(count)).Trim());
            }
        }

        // Файл не найден: берём префикс до первого «запускаемого» расширения.
        for (var count = 1; count <= parts.Length; count++)
        {
            var candidate = string.Join(' ', parts.Take(count));
            if (HasRunnableExtension(candidate))
            {
                return (candidate, string.Join(' ', parts.Skip(count)).Trim());
            }
        }

        return (parts[0], string.Join(' ', parts.Skip(1)).Trim());
    }

    private static bool HasRunnableExtension(string path) =>
        RunnableExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("\"([A-Za-z]:\\\\[^\"]+)\"|([A-Za-z]:\\\\[^\\s\",]+)")]
    private static partial Regex AbsolutePathRegex();
}

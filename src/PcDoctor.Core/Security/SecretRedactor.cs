using System.Text.RegularExpressions;

namespace PcDoctor.Core.Security;

/// <summary>
/// Маскирует значения, похожие на пароли, токены и ключи, в тексте, который сохраняется
/// в журналы и базу данных (например, командные строки программ автозапуска).
/// </summary>
public static partial class SecretRedactor
{
    public const string Mask = "***";

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        // ключ=значение, ключ: значение, --ключ значение
        var result = KeyValueRegex().Replace(text, m => m.Groups["prefix"].Value + Mask);

        // https://user:password@host → https://***@host
        return UrlCredentialsRegex().Replace(result, m => m.Groups["scheme"].Value + Mask + "@");
    }

    [GeneratedRegex(
        """(?<prefix>(?:--?|/)?\b(?:password|passwd|pwd|pass|token|access[_-]?token|refresh[_-]?token|secret|client[_-]?secret|api[_-]?key|apikey|auth|authorization|bearer|private[_-]?key)\b(?:\s*[=:]\s*|\s+))(?<value>"[^"]*"|'[^']*'|[^\s"']+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueRegex();

    [GeneratedRegex(@"(?<scheme>\b[a-z][a-z0-9+.-]*://)[^/\s:@]+:[^/\s@]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentialsRegex();
}

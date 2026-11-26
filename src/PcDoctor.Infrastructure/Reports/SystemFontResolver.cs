using PdfSharp.Fonts;

namespace PcDoctor.Infrastructure.Reports;

/// <summary>
/// Шрифты для PDF из системной папки Windows: Segoe UI (кириллица, латиница с диакритикой —
/// русский, английский, французский), запасной вариант — Arial. Шрифт встраивается в PDF,
/// поэтому отчёт одинаково выглядит на любом компьютере. Файлы шрифтов только читаются.
/// </summary>
internal sealed class SystemFontResolver : IFontResolver
{
    public const string FamilyName = "PC Doctor Sans";

    private static readonly (string Regular, string Bold)[] Candidates =
    [
        ("segoeui.ttf", "segoeuib.ttf"),
        ("arial.ttf", "arialbd.ttf"),
    ];

    private static readonly Lock Gate = new();
    private static bool _registered;

    private readonly string _regular;
    private readonly string _bold;

    private SystemFontResolver(string regular, string bold)
    {
        _regular = regular;
        _bold = bold;
    }

    /// <summary>Регистрирует резолвер один раз на процесс.</summary>
    /// <exception cref="InvalidOperationException">В системе нет подходящего шрифта.</exception>
    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_registered)
            {
                return;
            }

            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (var (regular, bold) in Candidates)
            {
                var regularPath = Path.Combine(fonts, regular);
                var boldPath = Path.Combine(fonts, bold);
                if (File.Exists(regularPath) && File.Exists(boldPath))
                {
                    GlobalFontSettings.FontResolver = new SystemFontResolver(regularPath, boldPath);
                    _registered = true;
                    return;
                }
            }

            throw new InvalidOperationException("No suitable system font (Segoe UI or Arial) was found for the PDF report.");
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
        new(bold ? "pcdoctor-bold" : "pcdoctor-regular");

    public byte[]? GetFont(string faceName) =>
        File.ReadAllBytes(faceName == "pcdoctor-bold" ? _bold : _regular);
}

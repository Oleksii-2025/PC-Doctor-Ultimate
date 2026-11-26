using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcDoctor.App.Localization;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.App.ViewModels;

/// <summary>Файл в предварительном просмотре.</summary>
public sealed record CleanupFileRow(string Name, string Folder, string Size, string Modified);

/// <summary>
/// Категория очистки в предварительном просмотре: флажок, объём, пояснение и список файлов.
/// </summary>
public sealed partial class CleanupCategoryViewModel : ObservableObject
{
    /// <summary>Сколько самых крупных файлов показывать в списке.</summary>
    public const int MaxPreviewFiles = 200;

    private readonly Action _selectionChanged;

    public CleanupCategoryViewModel(CategoryScan scan, bool isSelected, Localizer localizer, Action selectionChanged)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(localizer);
        Scan = scan;
        _selectionChanged = selectionChanged;
        var loc = localizer;

        Title = loc[$"CleanupCategory_{scan.Category}"];
        Description = loc[$"CleanupCategory_{scan.Category}_Description"];
        Glyph = GlyphFor(scan.Category);
        IsSelectable = scan.IsSelectable;
        IsSelected = isSelected && scan.IsSelectable;

        SizeText = loc.FormatBytes(scan.TotalBytes);
        CountText = scan.Status == CategoryStatus.Available
            ? loc.Format("Cleanup_Files", scan.Items.Count.ToString("N0", loc.Culture), SizeText)
            : string.Empty;

        StatusNote = scan.Status switch
        {
            CategoryStatus.NotFound => loc["Cleanup_Status_NotFound"],
            CategoryStatus.AppRunning => loc.Format("Cleanup_Status_AppRunning", AppNameFor(scan.Category)),
            CategoryStatus.AccessDenied => loc["Cleanup_Status_AccessDenied"],
            CategoryStatus.Unsafe => loc["Cleanup_Status_Unsafe"],
            _ when scan.Items.Count == 0 => loc["Cleanup_Status_Empty"],
            _ => string.Empty,
        };

        ScanNotes = scan.Status == CategoryStatus.Available
            && (scan.SkippedRecentCount + scan.SkippedLinkCount + scan.InaccessibleCount) > 0
            ? loc.Format("Cleanup_ScanNotes", scan.SkippedRecentCount, scan.SkippedLinkCount, scan.InaccessibleCount)
            : string.Empty;

        Files = [.. scan.Items
            .OrderByDescending(i => i.Size)
            .Take(MaxPreviewFiles)
            .Select(i => new CleanupFileRow(
                Path.GetFileName(i.Path),
                Path.GetDirectoryName(i.Path) ?? string.Empty,
                loc.FormatBytes(i.Size),
                i.Identity.LastWriteTimeUtc.ToLocalTime().ToString("g", loc.Culture)))];

        FilesLimitedText = scan.Items.Count > MaxPreviewFiles
            ? loc.Format("Cleanup_FilesLimited", MaxPreviewFiles, scan.Items.Count.ToString("N0", loc.Culture))
            : string.Empty;
    }

    public CategoryScan Scan { get; }

    public string Title { get; }

    public string Description { get; }

    public string Glyph { get; }

    public bool IsSelectable { get; }

    public string SizeText { get; }

    public string CountText { get; }

    public string StatusNote { get; }

    public bool HasStatusNote => StatusNote.Length > 0;

    public string ScanNotes { get; }

    public bool HasScanNotes => ScanNotes.Length > 0;

    public IReadOnlyList<CleanupFileRow> Files { get; }

    public bool HasFiles => Files.Count > 0;

    public string FilesLimitedText { get; }

    public bool HasFilesLimited => FilesLimitedText.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _selectionChanged();

    /// <summary>Открывает папку категории в Проводнике (только просмотр).</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        var folder = Scan.Roots.FirstOrDefault(Directory.Exists);
        if (folder is not null)
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
    }

    private static string GlyphFor(CleanupCategory category) => category switch
    {
        CleanupCategory.UserTemp or CleanupCategory.WindowsTemp => "",
        CleanupCategory.ShaderCache => "",
        CleanupCategory.ErrorReports => "",
        CleanupCategory.EdgeCache or CleanupCategory.ChromeCache or CleanupCategory.FirefoxCache => "",
        CleanupCategory.CrashDumps => "",
        _ => "",
    };

    private static string AppNameFor(CleanupCategory category) => category switch
    {
        CleanupCategory.EdgeCache => "Microsoft Edge",
        CleanupCategory.ChromeCache => "Google Chrome",
        CleanupCategory.FirefoxCache => "Mozilla Firefox",
        _ => category.ToString(),
    };
}

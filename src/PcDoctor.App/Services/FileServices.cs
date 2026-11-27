using System.Diagnostics;
using PcDoctor.App.Localization;

namespace PcDoctor.App.Services;

/// <summary>Выбранный пользователем файл для сохранения.</summary>
/// <param name="OverwriteConfirmed">Файл уже существовал и пользователь подтвердил его замену в диалоге.</param>
public sealed record SaveFileChoice(string Path, bool OverwriteConfirmed);

public interface IFileDialogService
{
    /// <returns><c>null</c>, если пользователь отменил выбор.</returns>
    SaveFileChoice? AskSavePdf(string suggestedFileName);

    /// <returns><c>null</c>, если пользователь отменил выбор.</returns>
    SaveFileChoice? AskSaveCsv(string suggestedFileName);
}

public interface IFileLauncher
{
    /// <summary>Открывает файл в связанной программе. <c>false</c>, если файла нет.</summary>
    bool Open(string path);
}

/// <summary>
/// Стандартное окно «Сохранить как» Windows. Если выбран существующий файл, Windows сама
/// спрашивает подтверждение замены (OverwritePrompt) — без него файл не выбирается.
/// </summary>
public sealed class WpfFileDialogService(Localizer localizer) : IFileDialogService
{
    public SaveFileChoice? AskSavePdf(string suggestedFileName) =>
        AskSave(localizer["Report_SaveDialogTitle"], localizer["Report_FileFilter"], ".pdf", suggestedFileName);

    public SaveFileChoice? AskSaveCsv(string suggestedFileName) =>
        AskSave(localizer["ActionLog_SaveDialogTitle"], localizer["ActionLog_FileFilter"], ".csv", suggestedFileName);

    private static SaveFileChoice? AskSave(string title, string filter, string extension, string suggestedFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = suggestedFileName,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };

        var owner = System.Windows.Application.Current?.MainWindow;
        var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (accepted != true)
        {
            return null;
        }

        // Существующий файл можно выбрать только после подтверждения замены в окне Windows.
        return new SaveFileChoice(dialog.FileName, File.Exists(dialog.FileName));
    }
}

public sealed class ShellFileLauncher : IFileLauncher
{
    public bool Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }
}

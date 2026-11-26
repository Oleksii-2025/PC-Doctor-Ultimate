using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Свободное место на всех локальных (несъёмных) дисках. Только чтение.
/// </summary>
public sealed class DiskSpaceCheck : IDiagnosticCheck
{
    public string Id => DiskSpaceRules.CheckId;

    public CheckCategory Category => CheckCategory.Storage;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed)
            // Сначала системный диск, затем по букве.
            .OrderByDescending(d => string.Equals(d.Name, systemRoot, StringComparison.OrdinalIgnoreCase))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase);

        var results = new List<CheckResult>();
        foreach (var drive in drives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isSystem = string.Equals(drive.Name, systemRoot, StringComparison.OrdinalIgnoreCase);
            try
            {
                results.Add(drive.IsReady
                    ? DiskSpaceRules.Evaluate(DisplayName(drive), drive.TotalSize, drive.AvailableFreeSpace, isSystem)
                    : DiskSpaceRules.Unavailable(drive.Name.TrimEnd('\\')));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(DiskSpaceRules.Unavailable(drive.Name.TrimEnd('\\')));
            }
        }

        return Task.FromResult<IReadOnlyList<CheckResult>>(results);
    }

    private static string DisplayName(DriveInfo drive)
    {
        var letter = drive.Name.TrimEnd('\\');
        try
        {
            return string.IsNullOrWhiteSpace(drive.VolumeLabel) ? letter : $"{letter} ({drive.VolumeLabel})";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return letter;
        }
    }
}

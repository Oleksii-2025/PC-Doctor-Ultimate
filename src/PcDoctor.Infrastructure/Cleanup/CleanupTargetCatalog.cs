using PcDoctor.Core.Cleanup;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Описание категории очистки: где искать, выбрана ли по умолчанию и какие программы
/// должны быть закрыты.
/// </summary>
public sealed record CleanupTarget(
    CleanupCategory Category,
    IReadOnlyList<string> Roots,
    bool SelectedByDefault,
    IReadOnlyList<string> RequiredClosedProcesses);

/// <summary>
/// Разрешённый список мест очистки. Всё, чего здесь нет, приложение не трогает.
/// </summary>
public interface ICleanupTargetCatalog
{
    IReadOnlyList<CleanupTarget> GetTargets();
}

public sealed class CleanupTargetCatalog : ICleanupTargetCatalog
{
    public IReadOnlyList<CleanupTarget> GetTargets()
    {
        var local = KnownFolders.LocalAppData;
        var roaming = KnownFolders.RoamingAppData;

        return
        [
            new(CleanupCategory.UserTemp, [KnownFolders.UserTemp], SelectedByDefault: true, []),
            new(CleanupCategory.WindowsTemp, [Path.Combine(KnownFolders.WindowsDirectory, "Temp")], SelectedByDefault: true, []),
            new(CleanupCategory.ShaderCache,
                [
                    Path.Combine(local, "D3DSCache"),
                    Path.Combine(local, "NVIDIA", "DXCache"),
                    Path.Combine(local, "NVIDIA", "GLCache"),
                    Path.Combine(local, "AMD", "DxCache"),
                    Path.Combine(local, "Intel", "ShaderCache"),
                ],
                SelectedByDefault: true, []),
            new(CleanupCategory.ErrorReports,
                [
                    Path.Combine(local, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(local, "Microsoft", "Windows", "WER", "ReportQueue"),
                ],
                SelectedByDefault: true, []),
            new(CleanupCategory.EdgeCache,
                BrowserProfileLocator.ChromiumCacheRoots(Path.Combine(local, "Microsoft", "Edge", "User Data")),
                SelectedByDefault: false, ["msedge"]),
            new(CleanupCategory.ChromeCache,
                BrowserProfileLocator.ChromiumCacheRoots(Path.Combine(local, "Google", "Chrome", "User Data")),
                SelectedByDefault: false, ["chrome"]),
            new(CleanupCategory.FirefoxCache,
                BrowserProfileLocator.FirefoxCacheRoots(
                    Path.Combine(roaming, "Mozilla", "Firefox", "profiles.ini"),
                    Path.Combine(local, "Mozilla", "Firefox")),
                SelectedByDefault: false, ["firefox"]),
            new(CleanupCategory.CrashDumps, [Path.Combine(local, "CrashDumps")], SelectedByDefault: false, []),
        ];
    }
}

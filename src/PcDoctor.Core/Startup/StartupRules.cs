namespace PcDoctor.Core.Startup;

/// <summary>Папки, нужные правилам классификации.</summary>
/// <param name="SuspiciousFolders">Временные папки, «Загрузки», Корзина, общая папка пользователей.</param>
/// <param name="ProfileRoots">Папки, файлы прямо в которых подозрительны (корень профиля, AppData\Roaming, ProgramData).</param>
public sealed record StartupFolders(
    string WindowsDirectory,
    string SystemDirectory,
    IReadOnlyList<string> SuspiciousFolders,
    IReadOnlyList<string> ProfileRoots);

/// <summary>
/// Классификация записи автозагрузки: защита от отключения и предупреждения.
/// <para>
/// Защита назначается только при <b>действительной цифровой подписи</b>, поэтому вредоносная
/// программа не может «притвориться» системной, просто указав в файле имя Microsoft или антивируса.
/// </para>
/// </summary>
public static class StartupRules
{
    /// <summary>Системные посредники, которыми часто запускают сторонний код.</summary>
    private static readonly string[] ScriptHosts =
        ["cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe"];

    /// <summary>Средства безопасности Windows (имена файлов) — защищены при подписи Microsoft.</summary>
    private static readonly string[] WindowsSecurityFiles =
        ["SecurityHealthSystray.exe", "MSASCuiL.exe", "MsMpEng.exe", "NisSrv.exe", "SecurityHealthService.exe"];

    /// <summary>
    /// Производители антивирусов и средств безопасности. Сравнивается только с именем подписанта
    /// из действительной подписи (не с тем, что файл пишет о себе).
    /// </summary>
    private static readonly string[] SecurityVendors =
    [
        "Kaspersky", "ESET", "Bitdefender", "Avast", "AVG Technologies", "NortonLifeLock", "Gen Digital", "Symantec",
        "McAfee", "Sophos", "Trend Micro", "Malwarebytes", "F-Secure", "WithSecure", "Doctor Web", "Avira",
        "Panda Security", "Webroot", "CrowdStrike", "SentinelOne", "G DATA", "Emsisoft", "Check Point", "Fortinet",
        "Palo Alto Networks", "Cisco Systems", "Comodo", "Zemana", "HitmanPro",
    ];

    public static StartupProtection Protection(string? executablePath, string arguments, ExecutableInfo executable, StartupFolders folders)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(folders);
        if (executablePath is null || !executable.Exists || executable.Publisher.Signature != SignatureStatus.Valid)
        {
            return StartupProtection.None;
        }

        var signer = executable.Publisher.Signer ?? string.Empty;
        var microsoft = signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        var fileName = Path.GetFileName(executablePath);

        if (microsoft && (WindowsSecurityFiles.Contains(fileName, StringComparer.OrdinalIgnoreCase)
            || executablePath.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase)))
        {
            return StartupProtection.SecurityProduct;
        }

        if (SecurityVendors.Any(v => signer.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            return StartupProtection.SecurityProduct;
        }

        if (microsoft && IsInside(executablePath, folders.WindowsDirectory))
        {
            // Посредник (rundll32, cmd…) защищён, только если всё, что он запускает, тоже внутри Windows.
            if (IsScriptHost(executablePath)
                && StartupCommandLine.ReferencedPaths(arguments).Any(p => !IsInside(p, folders.WindowsDirectory)))
            {
                return StartupProtection.None;
            }

            return StartupProtection.SystemComponent;
        }

        return StartupProtection.None;
    }

    public static IReadOnlyList<StartupWarning> Warnings(
        string? executablePath, string arguments, ExecutableInfo executable, StartupProtection protection, StartupFolders folders)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(folders);
        var warnings = new List<StartupWarning>();

        if (executablePath is null || !executable.Exists)
        {
            warnings.Add(StartupWarning.FileNotFound);
        }
        else if (executable.Publisher.Signature == SignatureStatus.Invalid)
        {
            warnings.Add(StartupWarning.InvalidSignature);
        }
        else if (executable.Publisher.Signature != SignatureStatus.Valid)
        {
            warnings.Add(StartupWarning.UnknownPublisher);
        }

        if (protection == StartupProtection.None)
        {
            var paths = new List<string>();
            if (executablePath is not null)
            {
                paths.Add(executablePath);
            }

            paths.AddRange(StartupCommandLine.ReferencedPaths(arguments));
            if (paths.Any(p => IsSuspiciousLocation(p, folders)))
            {
                warnings.Add(StartupWarning.SuspiciousLocation);
            }

            if (executablePath is not null && IsScriptHost(executablePath))
            {
                warnings.Add(StartupWarning.ScriptHost);
            }
        }

        return warnings;
    }

    public static bool IsScriptHost(string path) =>
        ScriptHosts.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsSuspiciousLocation(string path, StartupFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (folders.SuspiciousFolders.Any(f => IsInside(path, f)))
        {
            return true;
        }

        // Файл прямо в корне профиля, AppData\Roaming или ProgramData (а не в папке программы).
        var directory = Path.GetDirectoryName(path);
        return directory is not null && folders.ProfileRoots.Any(r => SamePath(directory, r));
    }

    public static bool IsInside(string path, string folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder))
        {
            return false;
        }

        var prefix = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

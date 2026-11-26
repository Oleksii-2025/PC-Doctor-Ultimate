namespace PcDoctor.Core.Startup;

public enum RegistryRoot
{
    CurrentUser,
    LocalMachine,
}

/// <summary>Раздел реестра (всегда 64-разрядное представление).</summary>
public sealed record RegistryLocation(RegistryRoot Root, string SubKey)
{
    public override string ToString() => $@"{(Root == RegistryRoot.CurrentUser ? "HKCU" : "HKLM")}\{SubKey}";
}

public enum StartupFolderKind
{
    User,
    Common,
}

/// <summary>
/// Где находятся записи каждого источника и где Windows хранит отметку «отключено»
/// (раздел StartupApproved — тот же механизм использует Диспетчер задач).
/// </summary>
public static class StartupSources
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static IReadOnlyList<StartupSource> RegistrySources { get; } =
    [
        StartupSource.RunUser,
        StartupSource.RunMachine,
        StartupSource.RunMachine32,
        StartupSource.RunOnceUser,
        StartupSource.RunOnceMachine,
    ];

    public static bool IsFolder(StartupSource source) =>
        source is StartupSource.StartupFolderUser or StartupSource.StartupFolderCommon;

    /// <summary>RunOnce только отображается: Windows не поддерживает для него отметку «отключено».</summary>
    public static bool IsReadOnly(StartupSource source) =>
        source is StartupSource.RunOnceUser or StartupSource.RunOnceMachine;

    /// <summary>Запись действует для всех пользователей; изменение обычно требует прав администратора.</summary>
    public static bool IsMachineWide(StartupSource source) =>
        source is StartupSource.RunMachine or StartupSource.RunMachine32
            or StartupSource.StartupFolderCommon or StartupSource.RunOnceMachine;

    public static StartupFolderKind FolderKind(StartupSource source) => source switch
    {
        StartupSource.StartupFolderUser => StartupFolderKind.User,
        StartupSource.StartupFolderCommon => StartupFolderKind.Common,
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    /// <summary>Раздел реестра с самими записями.</summary>
    public static RegistryLocation EntriesLocation(StartupSource source) => source switch
    {
        StartupSource.RunUser => new(RegistryRoot.CurrentUser, Run),
        StartupSource.RunMachine => new(RegistryRoot.LocalMachine, Run),
        StartupSource.RunMachine32 => new(RegistryRoot.LocalMachine, Run32),
        StartupSource.RunOnceUser => new(RegistryRoot.CurrentUser, RunOnce),
        StartupSource.RunOnceMachine => new(RegistryRoot.LocalMachine, RunOnce),
        _ => throw new ArgumentOutOfRangeException(nameof(source), "Folder sources have no registry location."),
    };

    /// <summary>Раздел с отметками «включено/отключено»; <c>null</c> — источник не поддерживает отключение.</summary>
    public static RegistryLocation? ApprovalLocation(StartupSource source) => source switch
    {
        StartupSource.RunUser => new(RegistryRoot.CurrentUser, $@"{Approved}\Run"),
        StartupSource.RunMachine => new(RegistryRoot.LocalMachine, $@"{Approved}\Run"),
        StartupSource.RunMachine32 => new(RegistryRoot.LocalMachine, $@"{Approved}\Run32"),
        StartupSource.StartupFolderUser => new(RegistryRoot.CurrentUser, $@"{Approved}\StartupFolder"),
        StartupSource.StartupFolderCommon => new(RegistryRoot.LocalMachine, $@"{Approved}\StartupFolder"),
        _ => null,
    };
}

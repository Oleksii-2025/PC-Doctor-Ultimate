using PcDoctor.App.Localization;
using PcDoctor.Core.Startup;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Запись автозагрузки для отображения: название, издатель, путь, источник, состояние,
/// предупреждения и доступное действие. Пересоздаётся после каждого сканирования и смены языка.
/// </summary>
public sealed class StartupEntryViewModel
{
    public StartupEntryViewModel(StartupEntry entry, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(localizer);
        Entry = entry;
        var loc = localizer;
        var publisher = entry.Executable.Publisher;

        Title = entry.DisplayName;
        IsSigned = publisher.Signature == SignatureStatus.Valid;
        PublisherText = IsSigned
            ? loc.Format("Startup_Publisher_Signed", publisher.Signer ?? publisher.CompanyName ?? "?")
            : publisher.CompanyName is { } claimed
                ? loc.Format("Startup_Publisher_FileClaims", claimed)
                : loc["Startup_Publisher_Unknown"];

        // Назначение программы не придумываем: только описание, которое файл сообщает о себе.
        Description = publisher.FileDescription is { } d && !string.Equals(d, Title, StringComparison.OrdinalIgnoreCase)
            ? loc.Format("Startup_Description", d)
            : string.Empty;

        PathText = entry.ExecutablePath ?? entry.Command;
        SourceText = loc[$"StartupSource_{entry.Source}"];
        Location = StartupSources.IsFolder(entry.Source)
            ? Path.Combine(FolderPath(entry.Source), entry.Name)
            : $@"{StartupSources.EntriesLocation(entry.Source)}\{entry.Name}";

        (GroupOrder, GroupTitle) = entry switch
        {
            { IsReadOnly: true } or { IsCorrupted: true } => (3, loc["Startup_Group_ViewOnly"]),
            { State: StartupState.Disabled } => (2, loc["Startup_Group_Disabled"]),
            _ => (1, loc["Startup_Group_Enabled"]),
        };

        StateText = entry.State switch
        {
            StartupState.Disabled when entry.DisabledAtUtc is { } at =>
                loc.Format("Startup_DisabledSince", at.ToLocalTime().ToString("g", loc.Culture)),
            StartupState.Disabled => loc["Startup_State_Disabled"],
            StartupState.Unknown => loc["Startup_State_Unknown"],
            _ => loc["Startup_State_Enabled"],
        };

        IsEnabled = entry.State == StartupState.Enabled;
        Warnings = [.. entry.Warnings.Select(w => loc[$"StartupWarning_{w}"])];
        ProtectionText = entry.Protection == StartupProtection.None ? string.Empty : loc[$"StartupProtection_{entry.Protection}"];
        Note = entry.IsReadOnly ? loc["Startup_RunOnce_Note"] : string.Empty;

        CanAct = entry.CanDisable || entry.CanEnable;
        IsEnableAction = entry.CanEnable;
        ActionText = loc[IsEnableAction ? "Startup_Enable" : "Startup_Disable"];
    }

    public StartupEntry Entry { get; }

    public string Title { get; }

    public string PublisherText { get; }

    public bool IsSigned { get; }

    public string Description { get; }

    public bool HasDescription => Description.Length > 0;

    public string PathText { get; }

    public string SourceText { get; }

    /// <summary>Где хранится запись: раздел и значение реестра или файл в папке «Автозагрузка».</summary>
    public string Location { get; }

    public int GroupOrder { get; }

    public string GroupTitle { get; }

    public string StateText { get; }

    public bool IsEnabled { get; }

    public IReadOnlyList<string> Warnings { get; }

    public bool HasWarnings => Warnings.Count > 0;

    public string ProtectionText { get; }

    public bool IsProtected => ProtectionText.Length > 0;

    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    public bool CanAct { get; }

    /// <summary>Действие — «Включить» (иначе «Отключить»).</summary>
    public bool IsEnableAction { get; }

    public string ActionText { get; }

    /// <summary>Совпадает ли запись с поисковым запросом (название, издатель, путь, источник).</summary>
    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query)
        || Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || PublisherText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || PathText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || SourceText.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private static string FolderPath(StartupSource source) =>
        Environment.GetFolderPath(source == StartupSource.StartupFolderUser
            ? Environment.SpecialFolder.Startup
            : Environment.SpecialFolder.CommonStartup);
}

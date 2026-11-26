namespace PcDoctor.Core.Startup;

/// <summary>
/// Источник автозагрузки. Планировщик заданий, службы и другие механизмы на этом этапе не затрагиваются.
/// </summary>
public enum StartupSource
{
    /// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</summary>
    RunUser,

    /// <summary>HKLM\Software\Microsoft\Windows\CurrentVersion\Run</summary>
    RunMachine,

    /// <summary>HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run (32-разрядные программы)</summary>
    RunMachine32,

    /// <summary>Папка «Автозагрузка» текущего пользователя.</summary>
    StartupFolderUser,

    /// <summary>Общая папка «Автозагрузка» для всех пользователей.</summary>
    StartupFolderCommon,

    /// <summary>HKCU\…\RunOnce — только просмотр.</summary>
    RunOnceUser,

    /// <summary>HKLM\…\RunOnce — только просмотр.</summary>
    RunOnceMachine,
}

/// <summary>Состояние записи с точки зрения Windows.</summary>
public enum StartupState
{
    Enabled,
    Disabled,

    /// <summary>Отметка состояния повреждена — изменять запись небезопасно.</summary>
    Unknown,
}

public enum SignatureStatus
{
    /// <summary>Действительная цифровая подпись (встроенная или в каталоге Windows).</summary>
    Valid,
    NotSigned,

    /// <summary>Подпись есть, но недействительна (файл изменён после подписания, отозванный сертификат и т. п.).</summary>
    Invalid,

    /// <summary>Файл не найден или проверить подпись не удалось.</summary>
    Unknown,
}

/// <summary>
/// Сведения об издателе. <see cref="Signer"/> заполняется только при действительной подписи;
/// <see cref="CompanyName"/> и <see cref="FileDescription"/> — то, что сообщает о себе сам файл.
/// </summary>
public sealed record PublisherInfo(SignatureStatus Signature, string? Signer, string? CompanyName, string? FileDescription)
{
    public static PublisherInfo Unknown { get; } = new(SignatureStatus.Unknown, null, null, null);
}

/// <summary>Сведения об исполняемом файле записи автозагрузки.</summary>
public sealed record ExecutableInfo(bool Exists, PublisherInfo Publisher)
{
    public static ExecutableInfo Missing { get; } = new(false, PublisherInfo.Unknown);
}

/// <summary>Почему запись нельзя отключить.</summary>
public enum StartupProtection
{
    None,

    /// <summary>Компонент Windows (файл в папке Windows с действительной подписью Microsoft).</summary>
    SystemComponent,

    /// <summary>Антивирус или средство безопасности с действительной подписью производителя.</summary>
    SecurityProduct,
}

/// <summary>Предупреждения для пользователя. Только информируют — ничего не блокируют, кроме повреждённых записей.</summary>
public enum StartupWarning
{
    /// <summary>У файла нет действительной цифровой подписи.</summary>
    UnknownPublisher,

    /// <summary>Подпись недействительна.</summary>
    InvalidSignature,

    /// <summary>Файл, на который указывает запись, не найден.</summary>
    FileNotFound,

    /// <summary>Файл во временной папке, «Загрузках», Корзине или прямо в корне профиля.</summary>
    SuspiciousLocation,

    /// <summary>Запуск через системного посредника (cmd, PowerShell, wscript, mshta, rundll32…).</summary>
    ScriptHost,

    /// <summary>Запись повреждена (неверный тип значения, нечитаемый ярлык).</summary>
    CorruptedEntry,

    /// <summary>Отметка состояния в StartupApproved повреждена.</summary>
    UnknownState,
}

/// <summary>Запись автозагрузки.</summary>
/// <param name="Name">Имя значения реестра или имя файла в папке автозагрузки (включая расширение).</param>
/// <param name="Command">Команда запуска так, как она записана (для ярлыка — цель и аргументы).</param>
/// <param name="ApprovalData">Текущее значение отметки StartupApproved; <c>null</c> — отметки нет (запись включена).</param>
public sealed record StartupEntry(
    StartupSource Source,
    string Name,
    string Command,
    string? ExecutablePath,
    ExecutableInfo Executable,
    StartupState State,
    DateTimeOffset? DisabledAtUtc,
    byte[]? ApprovalData,
    StartupProtection Protection,
    IReadOnlyList<StartupWarning> Warnings)
{
    public string Id => $"{Source}|{Name}";

    /// <summary>Отображаемое имя: имя значения или имя ярлыка без расширения.</summary>
    public string DisplayName => StartupSources.IsFolder(Source) ? Path.GetFileNameWithoutExtension(Name) : Name;

    public bool IsReadOnly => StartupSources.IsReadOnly(Source);

    public bool IsCorrupted => Warnings.Contains(StartupWarning.CorruptedEntry) || State == StartupState.Unknown;

    public bool CanDisable => State == StartupState.Enabled && !IsReadOnly && !IsCorrupted && Protection == StartupProtection.None;

    public bool CanEnable => State == StartupState.Disabled && !IsReadOnly && !IsCorrupted;
}

/// <summary>Результат сканирования.</summary>
/// <param name="UnavailableSources">Источники, которые не удалось прочитать (нет доступа и т. п.).</param>
public sealed record StartupScanResult(
    IReadOnlyList<StartupEntry> Entries,
    IReadOnlyList<StartupSource> UnavailableSources,
    DateTimeOffset ScannedUtc);

/// <summary>Итог изменения состояния записи.</summary>
public enum StartupChangeStatus
{
    Success,

    /// <summary>Запись исчезла после сканирования.</summary>
    EntryMissing,

    /// <summary>Запись изменилась после сканирования — нужно обновить список.</summary>
    EntryChanged,

    /// <summary>Системный компонент или средство безопасности — отключение запрещено.</summary>
    Protected,

    /// <summary>Источник только для просмотра (RunOnce) или запись повреждена.</summary>
    NotSupported,

    AlreadyInState,

    /// <summary>Нужны права администратора (записи HKLM и общей папки). Ничего не изменено.</summary>
    RequiresElevation,

    AccessDenied,

    /// <summary>Не удалось сохранить данные для восстановления — изменение не выполнялось.</summary>
    BackupFailed,
    Failed,
}

public sealed record StartupChangeResult(StartupChangeStatus Status, StartupEntry? Entry = null)
{
    public bool Succeeded => Status == StartupChangeStatus.Success;
}

/// <summary>
/// Запись журнала изменений автозагрузки — всё, что нужно для восстановления исходного состояния.
/// </summary>
/// <param name="PreviousApproval">Значение отметки StartupApproved до изменения; <c>null</c>, если её не было.</param>
public sealed record StartupChangeRecord(
    string EntryId,
    StartupSource Source,
    string Name,
    string Command,
    string Action,
    byte[]? PreviousApproval,
    byte[] NewApproval,
    DateTimeOffset TimestampUtc);

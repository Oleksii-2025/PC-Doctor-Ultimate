using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Startup;
using PcDoctor.Core.Tests.Cleanup;
using static PcDoctor.Core.Tests.Startup.StartupTestData;

namespace PcDoctor.Core.Tests.Startup;

public sealed class StartupServiceTests : IDisposable
{
    private const string AppPath = @"C:\Program Files\Contoso\app.exe";
    private const string ToolPath = @"C:\Program Files (x86)\Tool\tool.exe";

    private static readonly RegistryLocation RunUser = StartupSources.EntriesLocation(StartupSource.RunUser);
    private static readonly RegistryLocation RunMachine = StartupSources.EntriesLocation(StartupSource.RunMachine);
    private static readonly RegistryLocation RunMachine32 = StartupSources.EntriesLocation(StartupSource.RunMachine32);
    private static readonly RegistryLocation RunOnceUser = StartupSources.EntriesLocation(StartupSource.RunOnceUser);
    private static readonly RegistryLocation ApprovedUser = StartupSources.ApprovalLocation(StartupSource.RunUser)!;
    private static readonly RegistryLocation ApprovedMachine = StartupSources.ApprovalLocation(StartupSource.RunMachine)!;
    private static readonly RegistryLocation ApprovedFolderUser = StartupSources.ApprovalLocation(StartupSource.StartupFolderUser)!;

    private readonly FakeRegistry _registry = new();
    private readonly FakeStartupFolders _folders = new();
    private readonly FakeInspector _inspector = new();
    private readonly FakeChangeLog _changeLog = new();
    private readonly FakeAuditLog _audit = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly StartupService _service;

    public StartupServiceTests()
    {
        _inspector.Add(AppPath, description: "Contoso helper");
        _inspector.Add(ToolPath);
        _inspector.Add(@"C:\Windows\System32\SecurityHealthSystray.exe", signer: "Microsoft Windows");
        _registry.SetString(RunUser, "Contoso", $"\"{AppPath}\" --tray");
        _service = new StartupService(_registry, _folders, _inspector, _changeLog, _audit, Folders, _time, NullLogger<StartupService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private async Task<StartupEntry> Entry(string name)
    {
        var scan = await _service.ScanAsync();
        return scan.Entries.Single(e => e.Name == name);
    }

    // ---------- Обнаружение и источник ----------

    [Fact]
    public async Task Scan_FindsEntriesFromAllSources_WithCorrectSource()
    {
        _registry.SetString(RunMachine, "Tool", ToolPath);
        _registry.SetString(RunMachine32, "Tool32", ToolPath);
        _registry.SetString(RunOnceUser, "Cleanup", ToolPath);
        _folders.Items[StartupFolderKind.User].Add(new StartupFolderItem("Notes.lnk", @"C:\Users\Test\Startup\Notes.lnk", AppPath, "-quiet"));
        _folders.Items[StartupFolderKind.Common].Add(new StartupFolderItem("Agent.lnk", @"C:\ProgramData\Startup\Agent.lnk", ToolPath, ""));

        var scan = await _service.ScanAsync();

        Assert.Equal(StartupSource.RunUser, scan.Entries.Single(e => e.Name == "Contoso").Source);
        Assert.Equal(StartupSource.RunMachine, scan.Entries.Single(e => e.Name == "Tool").Source);
        Assert.Equal(StartupSource.RunMachine32, scan.Entries.Single(e => e.Name == "Tool32").Source);
        Assert.Equal(StartupSource.RunOnceUser, scan.Entries.Single(e => e.Name == "Cleanup").Source);
        var notes = scan.Entries.Single(e => e.Name == "Notes.lnk");
        Assert.Equal(StartupSource.StartupFolderUser, notes.Source);
        Assert.Equal("Notes", notes.DisplayName);
        Assert.Equal(AppPath, notes.ExecutablePath);
        Assert.Equal(StartupSource.StartupFolderCommon, scan.Entries.Single(e => e.Name == "Agent.lnk").Source);
        Assert.Empty(scan.UnavailableSources);
    }

    [Fact]
    public async Task Scan_ReadsPublisherAndDescription()
    {
        var entry = await Entry("Contoso");

        Assert.Equal(AppPath, entry.ExecutablePath);
        Assert.Equal(SignatureStatus.Valid, entry.Executable.Publisher.Signature);
        Assert.Equal("Contoso helper", entry.Executable.Publisher.FileDescription);
        Assert.Equal(StartupState.Enabled, entry.State);
        Assert.True(entry.CanDisable);
    }

    [Fact]
    public async Task Scan_DetectsDisabledEntry_WithDisableTime()
    {
        var when = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        _registry.SetBinary(ApprovedUser, "Contoso", StartupApproval.CreateDisabled(when));

        var entry = await Entry("Contoso");

        Assert.Equal(StartupState.Disabled, entry.State);
        Assert.Equal(when, entry.DisabledAtUtc);
        Assert.True(entry.CanEnable);
        Assert.False(entry.CanDisable);
    }

    [Fact]
    public async Task RunOnce_IsViewOnly()
    {
        _registry.SetString(RunOnceUser, "Once", ToolPath);

        var entry = await Entry("Once");

        Assert.True(entry.IsReadOnly);
        Assert.False(entry.CanDisable);
        Assert.Equal(StartupChangeStatus.NotSupported, (await _service.SetEnabledAsync(entry, enable: false)).Status);
        Assert.Empty(_registry.Writes);
    }

    // ---------- Недоступные и повреждённые записи ----------

    [Fact]
    public async Task UnreadableSource_IsReported_OtherSourcesStillShown()
    {
        _registry.SetString(RunMachine, "Tool", ToolPath);
        _registry.ReadDenied.Add(RunMachine.ToString());
        _folders.DenyCommon = true;

        var scan = await _service.ScanAsync();

        Assert.Contains(StartupSource.RunMachine, scan.UnavailableSources);
        Assert.Contains(StartupSource.StartupFolderCommon, scan.UnavailableSources);
        Assert.Contains(scan.Entries, e => e.Name == "Contoso");
    }

    [Fact]
    public async Task NonStringRunValue_IsCorrupted_AndCannotBeChanged()
    {
        _registry.SetValue(RunUser, new RegistryValue("Broken", RegistryValueKind.Other, 42));

        var entry = await Entry("Broken");

        Assert.Contains(StartupWarning.CorruptedEntry, entry.Warnings);
        Assert.False(entry.CanDisable);
        Assert.Equal(StartupChangeStatus.NotSupported, (await _service.SetEnabledAsync(entry, enable: false)).Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task CorruptedApprovalValue_GivesUnknownState_AndNoChanges()
    {
        _registry.SetBinary(ApprovedUser, "Contoso", [0x03]);

        var entry = await Entry("Contoso");

        Assert.Equal(StartupState.Unknown, entry.State);
        Assert.Contains(StartupWarning.UnknownState, entry.Warnings);
        Assert.Equal(StartupChangeStatus.NotSupported, (await _service.SetEnabledAsync(entry, enable: true)).Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task UnreadableShortcut_IsCorrupted()
    {
        _folders.Items[StartupFolderKind.User].Add(new StartupFolderItem("Bad.lnk", @"C:\Users\Test\Startup\Bad.lnk", null, "", IsUnreadable: true));

        var entry = await Entry("Bad.lnk");

        Assert.Contains(StartupWarning.CorruptedEntry, entry.Warnings);
        Assert.False(entry.CanDisable);
    }

    [Fact]
    public async Task UnreadableApprovalKey_GivesUnknownState()
    {
        _registry.ReadDenied.Add(ApprovedUser.ToString());

        var entry = await Entry("Contoso");

        Assert.Equal(StartupState.Unknown, entry.State);
        Assert.False(entry.CanDisable);
    }

    // ---------- Отключение и включение ----------

    [Fact]
    public async Task Disable_WritesApprovalOnly_AndKeepsRunEntryIntact()
    {
        var entry = await Entry("Contoso");
        var originalRun = _registry.Get(RunUser, "Contoso");

        var result = await _service.SetEnabledAsync(entry, enable: false);

        Assert.Equal(StartupChangeStatus.Success, result.Status);
        var write = Assert.Single(_registry.Writes);
        Assert.Equal(ApprovedUser, write.Location);
        Assert.Equal("Contoso", write.Name);
        Assert.Equal(StartupApproval.CreateDisabled(_time.GetUtcNow()), write.Data);
        Assert.Equal(originalRun, _registry.Get(RunUser, "Contoso")); // сама запись автозагрузки не изменилась
        Assert.Equal(StartupState.Disabled, result.Entry!.State);
    }

    [Fact]
    public async Task Disable_SavesRestoreDataBeforeWriting()
    {
        byte[] original = [0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        _registry.SetBinary(ApprovedUser, "Contoso", original);
        var entry = await Entry("Contoso");

        await _service.SetEnabledAsync(entry, enable: false);

        var record = Assert.Single(_changeLog.Records);
        Assert.Equal("RunUser|Contoso", record.EntryId);
        Assert.Equal("Disable", record.Action);
        Assert.Equal(original, record.PreviousApproval);
        Assert.Equal(entry.Command, record.Command);
    }

    [Fact]
    public async Task Enable_RestoresOriginalApprovalBytes()
    {
        byte[] original = [0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        _registry.SetBinary(ApprovedUser, "Contoso", original);
        await _service.SetEnabledAsync(await Entry("Contoso"), enable: false);

        var result = await _service.SetEnabledAsync(await Entry("Contoso"), enable: true);

        Assert.Equal(StartupChangeStatus.Success, result.Status);
        Assert.Equal(original, _registry.Get(ApprovedUser, "Contoso")!.Bytes);
        Assert.Equal(StartupState.Enabled, result.Entry!.State);
    }

    [Fact]
    public async Task Enable_EntryDisabledOutsidePcDoctor_UsesStandardEnabledValue()
    {
        _registry.SetBinary(ApprovedUser, "Contoso", StartupApproval.CreateDisabled(_time.GetUtcNow().AddDays(-3)));

        await _service.SetEnabledAsync(await Entry("Contoso"), enable: true);

        Assert.Equal(StartupApproval.CreateEnabled(), _registry.Get(ApprovedUser, "Contoso")!.Bytes);
    }

    [Fact]
    public async Task StartupFolderEntry_UsesStartupFolderApprovalKey()
    {
        _folders.Items[StartupFolderKind.User].Add(new StartupFolderItem("Notes.lnk", @"C:\Users\Test\Startup\Notes.lnk", AppPath, ""));

        await _service.SetEnabledAsync(await Entry("Notes.lnk"), enable: false);

        Assert.Equal((ApprovedFolderUser, "Notes.lnk"), (_registry.Writes.Single().Location, _registry.Writes.Single().Name));
    }

    [Fact]
    public async Task AlreadyDisabled_IsNotWrittenAgain()
    {
        var entry = await Entry("Contoso");
        await _service.SetEnabledAsync(entry, enable: false);

        var second = await _service.SetEnabledAsync(await Entry("Contoso"), enable: false);

        Assert.Equal(StartupChangeStatus.AlreadyInState, second.Status);
        Assert.Single(_registry.Writes);
    }

    // ---------- Права и ошибки ----------

    [Fact]
    public async Task MachineEntry_WithoutAdminRights_RequiresElevation_AndChangesNothing()
    {
        _registry.SetString(RunMachine, "Tool", ToolPath);
        _registry.WriteDenied.Add("HKLM");

        var result = await _service.SetEnabledAsync(await Entry("Tool"), enable: false);

        Assert.Equal(StartupChangeStatus.RequiresElevation, result.Status);
        Assert.Empty(_registry.Writes);
        Assert.Empty(_changeLog.Records);
        Assert.Null(_registry.Get(ApprovedMachine, "Tool"));
    }

    [Fact]
    public async Task WriteDeniedAtWriteTime_ReportsAccessProblem()
    {
        var entry = await Entry("Contoso");
        _registry.ThrowOnWrite = true;

        var result = await _service.SetEnabledAsync(entry, enable: false);

        Assert.Equal(StartupChangeStatus.AccessDenied, result.Status);
        Assert.Null(_registry.Get(ApprovedUser, "Contoso"));
    }

    [Fact]
    public async Task BackupFailure_PreventsChange()
    {
        var entry = await Entry("Contoso");
        _changeLog.FailOnSave = true;

        var result = await _service.SetEnabledAsync(entry, enable: false);

        Assert.Equal(StartupChangeStatus.BackupFailed, result.Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task EntryChangedAfterScan_IsNotModified()
    {
        var entry = await Entry("Contoso");
        _registry.SetString(RunUser, "Contoso", @"C:\Users\Test\AppData\Local\Temp\other.exe");

        var result = await _service.SetEnabledAsync(entry, enable: false);

        Assert.Equal(StartupChangeStatus.EntryChanged, result.Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task ApprovalChangedAfterScan_IsNotModified()
    {
        var entry = await Entry("Contoso");
        _registry.SetBinary(ApprovedUser, "Contoso", StartupApproval.CreateDisabled(_time.GetUtcNow()));

        Assert.Equal(StartupChangeStatus.EntryChanged, (await _service.SetEnabledAsync(entry, enable: false)).Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task EntryRemovedAfterScan_IsReported()
    {
        var entry = await Entry("Contoso");
        var forged = entry with { Name = "Gone" };

        Assert.Equal(StartupChangeStatus.EntryMissing, (await _service.SetEnabledAsync(forged, enable: false)).Status);
        Assert.Empty(_registry.Writes);
    }

    // ---------- Защита системных компонентов ----------

    [Fact]
    public async Task SecurityComponent_CannotBeDisabled_EvenIfRequestedDirectly()
    {
        _registry.SetString(RunMachine, "SecurityHealth", @"C:\Windows\system32\SecurityHealthSystray.exe");
        var entry = await Entry("SecurityHealth");

        Assert.Equal(StartupProtection.SecurityProduct, entry.Protection);
        Assert.False(entry.CanDisable);

        // Даже если вызвать сервис в обход интерфейса (подменив признак защиты), он перечитает запись и откажет.
        var result = await _service.SetEnabledAsync(entry with { Protection = StartupProtection.None }, enable: false);
        Assert.Equal(StartupChangeStatus.Protected, result.Status);
        Assert.Empty(_registry.Writes);
    }

    [Fact]
    public async Task Change_IsWrittenToAuditLog()
    {
        await _service.SetEnabledAsync(await Entry("Contoso"), enable: false);

        var audit = Assert.Single(_audit.Entries);
        Assert.Equal(("Startup", "Disable", "RunUser|Contoso", "Completed"), (audit.Category, audit.Action, audit.Target, audit.Outcome));
    }
}

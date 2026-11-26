using System.Security.Principal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using PcDoctor.Core.Startup;
using PcDoctor.Infrastructure.Persistence;
using PcDoctor.Infrastructure.Startup;

namespace PcDoctor.Infrastructure.Tests.Startup;

/// <summary>
/// Реестр проверяется только в изолированном разделе HKCU\Software\PcDoctorUltimateTests\{guid},
/// который удаляется после теста. Настоящие разделы автозагрузки не затрагиваются.
/// </summary>
public sealed class WindowsStartupRegistryTests : IDisposable
{
    private const string TestRoot = @"Software\PcDoctorUltimateTests";
    private readonly string _subKey = $@"{TestRoot}\{Guid.NewGuid():N}";
    private readonly WindowsStartupRegistry _registry = new();

    public void Dispose()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        root.DeleteSubKeyTree(_subKey, throwOnMissingSubKey: false);
        using var parent = root.OpenSubKey(TestRoot, writable: true);
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
        {
            root.DeleteSubKey(TestRoot, throwOnMissingSubKey: false);
        }
    }

    private RegistryLocation Location(string child = "") =>
        new(RegistryRoot.CurrentUser, child.Length == 0 ? _subKey : $@"{_subKey}\{child}");

    [Fact]
    public void MissingKey_ReadsAsNull()
    {
        Assert.Null(_registry.ReadValues(Location("missing")));
    }

    [Fact]
    public void WriteBinary_CreatesKey_AndReadsBack()
    {
        var data = StartupApproval.CreateDisabled(DateTimeOffset.UtcNow);

        _registry.WriteBinary(Location("Approved"), "App", data);

        var value = Assert.Single(_registry.ReadValues(Location("Approved"))!);
        Assert.Equal(("App", PcDoctor.Core.Startup.RegistryValueKind.Binary), (value.Name, value.Kind));
        Assert.Equal(data, value.Bytes);
    }

    [Fact]
    public void StringValues_AreReadWithoutExpandingVariables()
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
        using (var key = root.CreateSubKey(_subKey))
        {
            key.SetValue("Plain", @"C:\App\a.exe");
            key.SetValue("Expand", @"%ProgramFiles%\App\a.exe", Microsoft.Win32.RegistryValueKind.ExpandString);
            key.SetValue("Number", 7, Microsoft.Win32.RegistryValueKind.DWord);
        }

        var values = _registry.ReadValues(Location())!.ToDictionary(v => v.Name);

        Assert.Equal(@"C:\App\a.exe", values["Plain"].Text);
        Assert.Equal(@"%ProgramFiles%\App\a.exe", values["Expand"].Text);
        Assert.Equal(PcDoctor.Core.Startup.RegistryValueKind.Other, values["Number"].Kind);
        Assert.Null(values["Number"].Text);
    }

    [Fact]
    public void CanWrite_UserKeys_EvenIfNotCreatedYet_WithoutCreatingThem()
    {
        Assert.True(_registry.CanWrite(Location(@"deep\not\created")));
        Assert.Null(_registry.ReadValues(Location(@"deep\not\created"))); // проверка ничего не создала
    }

    [Fact]
    public void CanWrite_MachineStartupApproved_MatchesAdministratorRights()
    {
        var location = StartupSources.ApprovalLocation(StartupSource.RunMachine)!;
        using var identity = WindowsIdentity.GetCurrent();
        var isAdmin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        Assert.Equal(isAdmin, _registry.CanWrite(location));
    }
}

public sealed class ShellLinkAndFolderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Shortcut_TargetAndArguments_AreRead()
    {
        var link = Path.Combine(_temp.Path, "App.lnk");
        ShellLinkReader.Create(link, @"C:\Windows\System32\notepad.exe", "/A readme.txt");

        var result = ShellLinkReader.Read(link);

        Assert.NotNull(result);
        Assert.Equal(@"C:\Windows\System32\notepad.exe", result.Value.Target, ignoreCase: true);
        Assert.Equal("/A readme.txt", result.Value.Arguments);
    }

    [Fact]
    public void CorruptedShortcut_IsReportedAsUnreadable()
    {
        var link = Path.Combine(_temp.Path, "Broken.lnk");
        File.WriteAllBytes(link, [1, 2, 3, 4, 5]);

        Assert.Null(ShellLinkReader.Read(link));
        var item = Assert.Single(WindowsStartupFolderReader.ReadFolder(_temp.Path));
        Assert.True(item.IsUnreadable);
    }

    [Fact]
    public void Folder_ListsShortcutsAndFiles_ButNotDesktopIni()
    {
        ShellLinkReader.Create(Path.Combine(_temp.Path, "App.lnk"), @"C:\Windows\System32\notepad.exe", "");
        File.WriteAllText(Path.Combine(_temp.Path, "run.bat"), "@echo off");
        File.WriteAllText(Path.Combine(_temp.Path, "desktop.ini"), "[.ShellClassInfo]");

        var items = WindowsStartupFolderReader.ReadFolder(_temp.Path).OrderBy(i => i.FileName).ToList();

        Assert.Equal(["App.lnk", "run.bat"], items.Select(i => i.FileName));
        Assert.Equal(Path.Combine(_temp.Path, "run.bat"), items[1].TargetPath);
    }
}

public sealed class AuthenticodeInspectorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AuthenticodeInspector _inspector = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void WindowsFile_IsSignedByMicrosoft()
    {
        var info = _inspector.Inspect(Path.Combine(Environment.SystemDirectory, "cmd.exe"));

        Assert.True(info.Exists);
        Assert.Equal(SignatureStatus.Valid, info.Publisher.Signature);
        Assert.Contains("Microsoft", info.Publisher.Signer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnsignedFile_HasNoPublisher()
    {
        var file = Path.Combine(_temp.Path, "tool.exe");
        File.WriteAllBytes(file, [0x4D, 0x5A, 0, 0, 1, 2, 3]);

        var info = _inspector.Inspect(file);

        Assert.True(info.Exists);
        Assert.NotEqual(SignatureStatus.Valid, info.Publisher.Signature);
        Assert.Null(info.Publisher.Signer);
    }

    [Fact]
    public void TamperedSignedFile_HasInvalidSignature()
    {
        var original = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, "dotnet.exe");
        if (!File.Exists(original))
        {
            original = @"C:\Program Files\dotnet\dotnet.exe";
        }

        var copy = Path.Combine(_temp.Path, "tampered.exe");
        var bytes = File.ReadAllBytes(original);
        Assert.Equal(SignatureStatus.Valid, _inspector.Inspect(original).Publisher.Signature);
        bytes[bytes.Length / 2] ^= 0xFF; // изменение внутри подписанной области
        File.WriteAllBytes(copy, bytes);

        Assert.Equal(SignatureStatus.Invalid, _inspector.Inspect(copy).Publisher.Signature);
    }

    [Fact]
    public void MissingFile_IsMissing()
    {
        var info = _inspector.Inspect(Path.Combine(_temp.Path, "nope.exe"));

        Assert.False(info.Exists);
        Assert.False(_inspector.Exists(Path.Combine(_temp.Path, "nope.exe")));
    }
}

public sealed class SqliteStartupChangeLogTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task FindOriginal_ReturnsFirstRecord_WithExactBytes()
    {
        var factory = new SqliteConnectionFactory(Path.Combine(_temp.Path, "startup.db"));
        await new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync();
        var log = new SqliteStartupChangeLog(factory);
        byte[] original = [0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var disabled = StartupApproval.CreateDisabled(DateTimeOffset.UtcNow);

        await log.SaveAsync(new StartupChangeRecord("RunUser|App", StartupSource.RunUser, "App", "app.exe", "Disable", original, disabled, DateTimeOffset.UtcNow));
        await log.SaveAsync(new StartupChangeRecord("RunUser|App", StartupSource.RunUser, "App", "app.exe", "Enable", disabled, original, DateTimeOffset.UtcNow));
        await log.SaveAsync(new StartupChangeRecord("RunUser|Other", StartupSource.RunUser, "Other", "o.exe", "Disable", null, disabled, DateTimeOffset.UtcNow));

        var first = await log.FindOriginalAsync("RunUser|App");
        var other = await log.FindOriginalAsync("RunUser|Other");

        Assert.NotNull(first);
        Assert.Equal("Disable", first.Action);
        Assert.Equal(original, first.PreviousApproval);
        Assert.Equal(disabled, first.NewApproval);
        Assert.Null(other!.PreviousApproval);
        Assert.Null(await log.FindOriginalAsync("RunUser|None"));
    }
}

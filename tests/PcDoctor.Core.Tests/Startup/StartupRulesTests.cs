using PcDoctor.Core.Startup;
using static PcDoctor.Core.Tests.Startup.StartupTestData;

namespace PcDoctor.Core.Tests.Startup;

public class StartupApprovalTests
{
    [Fact]
    public void MissingValue_MeansEnabled()
    {
        Assert.Equal((StartupState.Enabled, (DateTimeOffset?)null), StartupApproval.Parse(present: false, null));
    }

    [Theory]
    [InlineData(0x02, StartupState.Enabled)]
    [InlineData(0x06, StartupState.Enabled)]
    [InlineData(0x03, StartupState.Disabled)]
    [InlineData(0x07, StartupState.Disabled)]
    public void FirstByte_DefinesState(byte flag, StartupState expected)
    {
        byte[] data = [flag, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        Assert.Equal(expected, StartupApproval.Parse(true, data).State);
    }

    [Fact]
    public void CreateDisabled_RoundTripsTime()
    {
        var when = new DateTimeOffset(2026, 11, 26, 10, 30, 0, TimeSpan.Zero);

        var data = StartupApproval.CreateDisabled(when);
        var (state, disabledAt) = StartupApproval.Parse(true, data);

        Assert.Equal(StartupApproval.Length, data.Length);
        Assert.Equal(StartupState.Disabled, state);
        Assert.Equal(when, disabledAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 3, 0 })]
    public void CorruptedValue_IsUnknown(byte[]? data)
    {
        Assert.Equal(StartupState.Unknown, StartupApproval.Parse(true, data).State);
    }

    [Fact]
    public void CreateEnabled_IsRecognizedAsEnabled()
    {
        Assert.True(StartupApproval.IsEnabled(StartupApproval.CreateEnabled()));
        Assert.False(StartupApproval.IsEnabled(StartupApproval.CreateDisabled(DateTimeOffset.UtcNow)));
    }
}

public class StartupCommandLineTests
{
    private static readonly HashSet<string> Existing = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Program Files\Contoso App\app.exe",
        @"C:\Windows\System32\rundll32.exe",
        @"C:\Windows\System32\ctfmon.exe",
    };

    private static (string? Exe, string Args) Split(string command) =>
        StartupCommandLine.Split(command, Existing.Contains, @"C:\Windows\System32");

    [Fact]
    public void QuotedPath_WithArguments()
    {
        Assert.Equal((@"C:\Program Files\Contoso App\app.exe", "--minimized"), Split("\"C:\\Program Files\\Contoso App\\app.exe\" --minimized"));
    }

    [Fact]
    public void UnquotedPathWithSpaces_IsResolvedByExistingFile()
    {
        Assert.Equal((@"C:\Program Files\Contoso App\app.exe", "-tray -x"), Split(@"C:\Program Files\Contoso App\app.exe -tray -x"));
    }

    [Fact]
    public void CommandWithoutPath_IsFoundInSystem32()
    {
        Assert.Equal(@"C:\Windows\System32\rundll32.exe", Split(@"rundll32.exe C:\Users\Test\AppData\x.dll,Start").Exe);
        Assert.Equal(@"C:\Windows\System32\ctfmon.exe", Split("ctfmon").Exe);
    }

    [Fact]
    public void EnvironmentVariables_AreExpanded()
    {
        var windows = Environment.GetEnvironmentVariable("SystemRoot")!;
        var (exe, _) = StartupCommandLine.Split(@"%SystemRoot%\System32\cmd.exe /c x", _ => false, null);

        Assert.Equal(Path.Combine(windows, @"System32\cmd.exe"), exe);
    }

    [Fact]
    public void MissingFile_StillGivesBestGuess()
    {
        Assert.Equal(@"C:\Gone\tool.exe", Split(@"C:\Gone\tool.exe /start").Exe);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"C:\\unterminated")]
    public void EmptyOrBrokenCommand_HasNoExecutable(string command)
    {
        Assert.Null(Split(command).Exe);
    }

    [Fact]
    public void ReferencedPaths_FindsQuotedAndUnquotedPaths()
    {
        var paths = StartupCommandLine.ReferencedPaths("/c \"C:\\Users\\Test\\My Scripts\\run.vbs\" D:\\tools\\x.dll,Entry");

        Assert.Equal([@"C:\Users\Test\My Scripts\run.vbs", @"D:\tools\x.dll"], paths);
    }
}

public class StartupRulesTests
{
    private static ExecutableInfo Signed(string signer) => new(true, new PublisherInfo(SignatureStatus.Valid, signer, null, null));

    private static ExecutableInfo Unsigned(string? claimedCompany = null) =>
        new(true, new PublisherInfo(SignatureStatus.NotSigned, null, claimedCompany, null));

    [Fact]
    public void MicrosoftSignedFileInWindows_IsProtectedSystemComponent()
    {
        Assert.Equal(StartupProtection.SystemComponent,
            StartupRules.Protection(@"C:\Windows\System32\ctfmon.exe", string.Empty, Signed("Microsoft Windows"), Folders));
    }

    [Fact]
    public void WindowsSecurityTrayIcon_IsSecurityProduct()
    {
        Assert.Equal(StartupProtection.SecurityProduct,
            StartupRules.Protection(@"C:\Windows\System32\SecurityHealthSystray.exe", string.Empty, Signed("Microsoft Windows"), Folders));
    }

    [Theory]
    [InlineData("Kaspersky Lab JSC")]
    [InlineData("ESET, spol. s r.o.")]
    [InlineData("Malwarebytes Inc")]
    public void AntivirusWithValidSignature_IsSecurityProduct(string signer)
    {
        Assert.Equal(StartupProtection.SecurityProduct,
            StartupRules.Protection(@"C:\Program Files\AV\avui.exe", string.Empty, Signed(signer), Folders));
    }

    [Fact]
    public void FileClaimingToBeAntivirus_WithoutSignature_IsNotProtected()
    {
        // Вредоносный файл может написать о себе что угодно — защищаем только по действительной подписи.
        Assert.Equal(StartupProtection.None,
            StartupRules.Protection(@"C:\Windows\System32\kaspersky.exe", string.Empty, Unsigned("Kaspersky Lab"), Folders));
    }

    [Fact]
    public void Rundll32_LoadingDllFromAppData_IsNotProtected_AndWarned()
    {
        const string rundll = @"C:\Windows\System32\rundll32.exe";
        const string args = @"C:\Users\Test\AppData\Roaming\evil.dll,Start";
        var info = Signed("Microsoft Windows");

        var protection = StartupRules.Protection(rundll, args, info, Folders);
        var warnings = StartupRules.Warnings(rundll, args, info, protection, Folders);

        Assert.Equal(StartupProtection.None, protection);
        Assert.Contains(StartupWarning.ScriptHost, warnings);
        Assert.Contains(StartupWarning.SuspiciousLocation, warnings); // DLL прямо в AppData\Roaming
    }

    [Fact]
    public void Rundll32_WithSystemDll_IsProtected()
    {
        Assert.Equal(StartupProtection.SystemComponent, StartupRules.Protection(
            @"C:\Windows\System32\rundll32.exe", @"C:\Windows\System32\shell32.dll,Control_RunDLL", Signed("Microsoft Windows"), Folders));
    }

    [Fact]
    public void ThirdPartySignedApp_IsNotProtected_AndHasNoWarnings()
    {
        const string path = @"C:\Program Files\Contoso\app.exe";
        var info = Signed("Contoso Ltd");
        var protection = StartupRules.Protection(path, string.Empty, info, Folders);

        Assert.Equal(StartupProtection.None, protection);
        Assert.Empty(StartupRules.Warnings(path, string.Empty, info, protection, Folders));
    }

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp\setup\x.exe")]
    [InlineData(@"C:\Users\Test\Downloads\tool.exe")]
    [InlineData(@"C:\Users\Test\run.exe")]
    [InlineData(@"C:\ProgramData\svc.exe")]
    public void SuspiciousLocations_AreWarned(string path)
    {
        var warnings = StartupRules.Warnings(path, string.Empty, Unsigned(), StartupProtection.None, Folders);

        Assert.Contains(StartupWarning.SuspiciousLocation, warnings);
        Assert.Contains(StartupWarning.UnknownPublisher, warnings);
    }

    [Fact]
    public void NormalProgramFolder_UnderRoaming_IsNotSuspicious()
    {
        Assert.False(StartupRules.IsSuspiciousLocation(@"C:\Users\Test\AppData\Roaming\Contoso\app.exe", Folders));
    }

    [Fact]
    public void MissingFile_IsWarned()
    {
        Assert.Equal([StartupWarning.FileNotFound],
            StartupRules.Warnings(@"C:\Program Files\Gone\x.exe", string.Empty, ExecutableInfo.Missing, StartupProtection.None, Folders));
    }

    [Fact]
    public void InvalidSignature_IsWarned()
    {
        var info = new ExecutableInfo(true, new PublisherInfo(SignatureStatus.Invalid, null, "Contoso", null));

        Assert.Contains(StartupWarning.InvalidSignature,
            StartupRules.Warnings(@"C:\Program Files\Contoso\app.exe", string.Empty, info, StartupProtection.None, Folders));
    }
}

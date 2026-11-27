using System.Text.RegularExpressions;

namespace PcDoctor.App.Tests.About;

/// <summary>
/// Статическая проверка сценария установщика installer/PcDoctorUltimate.iss (без Inno Setup):
/// установка без прав администратора, постоянный AppId, совпадение с программой, сохранность данных пользователя.
/// </summary>
public partial class InstallerScriptTests
{
    private static readonly Lazy<string> RepositoryRoot = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PcDoctor.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (PcDoctor.slnx) not found.");
    });

    private static string ScriptPath => Path.Combine(RepositoryRoot.Value, "installer", "PcDoctorUltimate.iss");

    private static string Script => File.ReadAllText(ScriptPath);

    /// <summary>Значение директивы из [Setup] (первое вхождение «Имя=значение» в начале строки).</summary>
    private static string Directive(string name)
    {
        var match = Regex.Match(Script, $@"^{Regex.Escape(name)}=(.*)$", RegexOptions.Multiline);
        Assert.True(match.Success, $"{name} is missing");
        return match.Groups[1].Value.Trim();
    }

    private static string Define(string name)
    {
        var match = Regex.Match(Script, $@"#define {Regex.Escape(name)} ""([^""]*)""");
        Assert.True(match.Success, $"#define {name} is missing");
        return match.Groups[1].Value;
    }

    [Fact]
    public void Script_IsUtf8WithBom_ForInnoSetup6()
    {
        var bytes = File.ReadAllBytes(ScriptPath);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
    }

    [Fact]
    public void InstallsForCurrentUser_WithoutAdministratorRights()
    {
        Assert.Equal("lowest", Directive("PrivilegesRequired"));
        Assert.DoesNotContain("PrivilegesRequiredOverridesAllowed", Script, StringComparison.Ordinal);
        Assert.Equal(@"{localappdata}\Programs\{#AppName}", Directive("DefaultDirName"));
        Assert.Equal("PC Doctor Ultimate", Define("AppName"));
    }

    [Fact]
    public void AppId_IsPermanentGuid()
    {
        Assert.Matches(@"^\{\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}$", Directive("AppId"));
        Assert.Equal("{{D6A2FAD4-7168-453B-B24D-4EFC818ADF22}", Directive("AppId"));
    }

    [Fact]
    public void MatchesTheProgram_VersionPublisherMutexAndExe()
    {
        Assert.Equal(AppInfo.Version, Define("AppVersion"));
        Assert.Equal(AppInfo.Author, Define("AppPublisher"));
        Assert.Equal(AppInfo.RepositoryUrl, Define("AppUrl"));
        Assert.Equal(AppInfo.RunningMutexName, Define("AppMutexName"));
        Assert.Equal("{#AppMutexName}", Directive("AppMutex"));
        Assert.Equal(typeof(AppInfo).Assembly.GetName().Name + ".exe", Define("AppExeName"));
        Assert.Contains("Copyright © 2026 {#AppPublisher}", Directive("AppCopyright"), StringComparison.Ordinal);
    }

    [Fact]
    public void HasRussianEnglishAndFrench_WithLocalizedUninstallMessage()
    {
        Assert.Contains(@"Name: ""russian""; MessagesFile: ""compiler:Languages\Russian.isl""", Script, StringComparison.Ordinal);
        Assert.Contains(@"Name: ""english""; MessagesFile: ""compiler:Default.isl""", Script, StringComparison.Ordinal);
        Assert.Contains(@"Name: ""french""; MessagesFile: ""compiler:Languages\French.isl""", Script, StringComparison.Ordinal);
        foreach (var language in new[] { "russian", "english", "french" })
        {
            Assert.Matches($@"(?m)^{language}\.UserDataKept=.*%1", Script);
        }
    }

    [Fact]
    public void DesktopShortcut_IsOptional_AndIconIsSet()
    {
        Assert.Matches(@"(?m)^Name: ""desktopicon"";.*Flags: unchecked", Script);
        Assert.Matches(@"(?m)^Name: ""\{autodesktop\}\\\{#AppName\}"";.*Tasks: desktopicon", Script);
        Assert.Equal(@"..\src\PcDoctor.App\Assets\PcDoctorUltimate.ico", Directive("SetupIconFile"));
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Value, "src", "PcDoctor.App", "Assets", "PcDoctorUltimate.ico")));
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Value, "LICENSE")));
        Assert.Equal(@"{app}\{#AppExeName}", Directive("UninstallDisplayIcon"));
    }

    [Fact]
    public void NeverDeletesUserData()
    {
        // Удаляются только файлы, установленные установщиком: никаких [UninstallDelete]/[InstallDelete] и DelTree.
        Assert.DoesNotMatch(@"(?m)^\[(Uninstall|Install)Delete\]", Script);
        Assert.DoesNotContain("DelTree", Script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DeleteFile", Script, StringComparison.OrdinalIgnoreCase);

        // Устанавливаются только файлы программы — в папку {app}, не в папку данных.
        var files = Regex.Matches(Script, @"(?m)^Source: .*$").Select(m => m.Value).ToList();
        Assert.Single(files);
        Assert.Contains(@"DestDir: ""{app}""", files[0], StringComparison.Ordinal);
        Assert.DoesNotContain("PcDoctorUltimate\\Data", Script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReleaseScript_UsesSelfContainedFolderPublish_AndArtifactsAreIgnored()
    {
        var release = File.ReadAllText(Path.Combine(RepositoryRoot.Value, "build", "release.ps1"));
        Assert.Contains("'--self-contained', 'true'", release, StringComparison.Ordinal);
        Assert.Contains("-p:PublishSingleFile=false", release, StringComparison.Ordinal);
        Assert.Contains("$Runtime = 'win-x64'", release, StringComparison.Ordinal);

        var gitignore = File.ReadAllLines(Path.Combine(RepositoryRoot.Value, ".gitignore"));
        Assert.Contains("artifacts/", gitignore);
        Assert.Contains("*.db", gitignore);
    }
}

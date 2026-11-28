using System.Text.RegularExpressions;
using PcDoctor.Infrastructure;

namespace PcDoctor.App.Tests.About;

/// <summary>
/// Статическая проверка build/release.ps1 (скрипт не запускается):
/// готовые выпуски никогда не удаляются и не перезаписываются, а проверка запуска программы
/// работает с отдельной временной папкой данных и не затрагивает настоящую базу пользователя.
/// </summary>
public class ReleaseScriptTests
{
    /// <summary>
    /// Текст скрипта с окончаниями строк LF. В рабочей копии файл может быть и с CRLF (core.autocrlf=true при клонировании
    /// на Windows), а проверки ниже ищут фрагменты с «\n» — поэтому окончания строк приводятся к одному виду.
    /// </summary>
    private static readonly Lazy<string> ScriptText = new(() =>
        NormalizeLineEndings(File.ReadAllText(Path.Combine(RepositoryFiles.Root, "build", "release.ps1"))));

    private static string Script => ScriptText.Value;

    /// <summary>CRLF, CR и другие переводы строк → LF.</summary>
    internal static string NormalizeLineEndings(string text) => text.ReplaceLineEndings("\n");

    /// <summary>Тело функции Test-Launch: от её объявления до первого вызова проверки запуска.</summary>
    private static string TestLaunchBody
    {
        get
        {
            var start = Script.IndexOf("function Test-Launch(", StringComparison.Ordinal);
            Assert.True(start >= 0, "function Test-Launch is missing");
            var end = Script.IndexOf("if (-not $SkipLaunchTest)", start, StringComparison.Ordinal);
            Assert.True(end > start, "Test-Launch call is missing");
            return Script[start..end];
        }
    }

    private static int IndexOf(string text, string value, int startIndex = 0)
    {
        var index = text.IndexOf(value, startIndex, StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{value}' is missing in release.ps1");
        return index;
    }

    [Fact]
    public void Script_IsUtf8WithBom_ForWindowsPowerShell()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryFiles.Root, "build", "release.ps1"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
    }

    [Fact]
    public void EachRelease_HasItsOwnFolder_WithItsOwnChecksums()
    {
        Assert.Contains("$Name = \"PcDoctorUltimate-$Version-$Runtime\"", Script, StringComparison.Ordinal);
        Assert.Contains("$DistDir = Join-Path $Artifacts \"dist\\$Version\"", Script, StringComparison.Ordinal);
        Assert.Contains("$ZipPath = Join-Path $DistDir \"$Name.zip\"", Script, StringComparison.Ordinal);
        Assert.Contains("$SumsPath = Join-Path $DistDir 'SHA256SUMS.txt'", Script, StringComparison.Ordinal);

        // Суммы считаются только по файлам папки этой версии.
        Assert.Contains("Get-ChildItem -LiteralPath $DistDir -File", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("Join-Path $Artifacts 'dist'", Script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("LF")]
    [InlineData("CRLF")]
    public void ExistingRelease_StopsTheScript_BeforeBuildAndAnyCleanup(string lineEndings)
    {
        // Скрипт в том виде, в каком он может оказаться в рабочей копии (LF или CRLF), читается так же, как в тестах.
        var script = NormalizeLineEndings(lineEndings == "CRLF" ? Script.Replace("\n", "\r\n", StringComparison.Ordinal) : Script);

        // Выпуск новой схемы (dist\<версия>) и прежней (архив прямо в dist, как у 1.0.0) считаются готовыми.
        Assert.Contains("$LegacyZipPath = Join-Path $Artifacts \"dist\\$Name.zip\"", script, StringComparison.Ordinal);
        var newLayoutCheck = IndexOf(script, "if (Test-Path -LiteralPath $DistDir) {\n    Fail ");
        var legacyCheck = IndexOf(script, "if (Test-Path -LiteralPath $LegacyZipPath) {\n    Fail ");

        var firstBuild = IndexOf(script, "Invoke-Checked 'dotnet'");
        var firstCleanup = IndexOf(script, "Reset-Folder $PublishDir");
        var cleanupFunction = IndexOf(script, "function Reset-Folder(");

        foreach (var check in new[] { newLayoutCheck, legacyCheck })
        {
            Assert.True(check < firstBuild, "The existing-release check must run before the build.");
            Assert.True(check < firstCleanup, "The existing-release check must run before any cleanup.");
            Assert.True(check < cleanupFunction, "The existing-release check must run before cleanup helpers are defined.");
        }
    }

    [Theory]
    [InlineData("a {\n    Fail x\n")]
    [InlineData("a {\r\n    Fail x\r\n")]
    [InlineData("a {\r    Fail x\r")]
    [InlineData("a {\r\n    Fail x\n")]
    public void ScriptText_LineEndings_AreNormalizedToLf(string text)
    {
        Assert.Equal("a {\n    Fail x\n", NormalizeLineEndings(text));
    }

    [Fact]
    public void ReleaseFiles_AreNeverDeletedOrReplaced()
    {
        // Никакого удаления архива, сумм или папки выпуска.
        Assert.DoesNotMatch(@"Remove-Item[^\n]*\$(ZipPath|SumsPath|DistDir|LegacyZipPath)\b", Script);
        Assert.DoesNotContain("foreach ($old in", Script, StringComparison.Ordinal);

        // Папка выпуска создаётся только новой (без -Force) и ещё раз проверяется перед созданием.
        Assert.Contains("New-Item -ItemType Directory -Path $DistDir | Out-Null", Script, StringComparison.Ordinal);
        Assert.True(
            IndexOf(Script, "Fail \"Release folder appeared during the build: $DistDir\"") < IndexOf(Script, "New-Item -ItemType Directory -Path $DistDir"),
            "The release folder must be checked right before it is created.");

        // ZIP открывается только как новый файл: существующий вызовет ошибку, а не перезапись.
        Assert.Contains("[System.IO.File]::Open($ZipPath, [System.IO.FileMode]::CreateNew)", Script, StringComparison.Ordinal);

        // Файл сумм не заменяется.
        Assert.True(
            IndexOf(Script, "if (Test-Path -LiteralPath $SumsPath) { Fail ") < IndexOf(Script, "WriteAllLines($SumsPath"),
            "SHA256SUMS.txt must be checked before it is written.");
    }

    [Fact]
    public void LaunchTest_UsesSeparateAbsoluteDataFolder_InsideArtifacts()
    {
        var body = TestLaunchBody;

        // Та же переменная, что читает программа (AppPaths), и папка внутри artifacts.
        Assert.Equal("PCDOCTOR_DATA_DIR", AppPaths.DataDirectoryVariable);
        Assert.Contains("$LaunchDataRoot = Join-Path $Artifacts 'launch-data'", Script, StringComparison.Ordinal);
        Assert.Contains("$dataDir = [System.IO.Path]::GetFullPath((Join-Path $LaunchDataRoot $DataFolderName))", body, StringComparison.Ordinal);

        // Путь должен быть полным — иначе программа молча возьмёт настоящую папку данных.
        var absoluteCheck = IndexOf(body, "-notmatch '^[A-Za-z]:\\\\'");
        Assert.Contains("Fail \"Launch data folder is not an absolute path: $dataDir\"", body, StringComparison.Ordinal);
        Assert.Contains("Fail \"Launch data folder is inside the real user data folder: $dataDir\"", body, StringComparison.Ordinal);

        var reset = IndexOf(body, "Reset-Folder $dataDir");
        var setVariable = IndexOf(body, $"$env:{AppPaths.DataDirectoryVariable} = $dataDir");
        var start = IndexOf(body, "Start-Process -FilePath $exePath");
        Assert.True(absoluteCheck < reset && reset < setVariable && setVariable < start,
            "The data folder must be validated and prepared, and the variable set, before the program starts.");

        // Обе проверки запуска — каждая со своей папкой данных.
        Assert.Contains("Test-Launch $PublishDir 'Published app' 'publish'", Script, StringComparison.Ordinal);
        Assert.Contains("Test-Launch (Join-Path $extractRoot $Name) 'App from ZIP' 'zip'", Script, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(Script, @"(?m)^\s*Test-Launch "));
    }

    [Fact]
    public void LaunchTest_ChecksTheVariableWasAccepted_AndTestDatabaseIsIsolated()
    {
        var body = TestLaunchBody;

        // Программа пишет папку данных в свой журнал при запуске — по этой строке видно, что переменная принята.
        var appStartup = File.ReadAllText(Path.Combine(RepositoryFiles.AppProjectDirectory, "App.xaml.cs"));
        Assert.Contains("\"PC Doctor Ultimate is starting. Data folder: {DataFolder}\"", appStartup, StringComparison.Ordinal);
        Assert.Contains("Join-Path $dataDir 'Logs'", body, StringComparison.Ordinal);
        Assert.Contains(".Contains(\"Data folder: $dataDir\")", body, StringComparison.Ordinal);

        // Тестовая база — там, где её создаёт программа для этой папки данных.
        var expectedDb = new AppPaths(@"X:\launch").DatabasePath;
        Assert.Equal(@"X:\launch\Data\pcdoctor.db", expectedDb);
        Assert.Contains("$isolatedDb = Join-Path $dataDir 'Data\\pcdoctor.db'", body, StringComparison.Ordinal);
        Assert.Contains("if (-not (Test-Path -LiteralPath $isolatedDb)) { Fail ", body, StringComparison.Ordinal);
    }

    [Fact]
    public void LaunchTest_VerifiesRealUserDataIsUnchanged()
    {
        var body = TestLaunchBody;

        // Настоящая папка данных — та же, что у программы по умолчанию.
        Assert.Equal("PcDoctorUltimate", AppPaths.AppFolderName);
        Assert.Contains(
            "$RealDataDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PcDoctorUltimate\\Data'",
            Script,
            StringComparison.Ordinal);

        // Снимок (база, служебные файлы SQLite, резервные копии) до запуска и сравнение после закрытия.
        Assert.Contains("Get-ChildItem -LiteralPath $RealDataDir -Recurse -File -Force", Script, StringComparison.Ordinal);
        var before = IndexOf(body, "$realBefore = Get-RealDataSnapshot");
        var start = IndexOf(body, "Start-Process -FilePath $exePath");
        var closed = IndexOf(body, "$process.WaitForExit(15000)");
        var compare = IndexOf(body, "if ((Get-RealDataSnapshot) -ne $realBefore) { Fail ");
        Assert.True(before < start && closed < compare, "The real data folder must be captured before start and compared after exit.");
    }

    [Fact]
    public void LaunchTest_RestoresEnvironment_EvenOnFailure()
    {
        var body = TestLaunchBody;

        var saved = IndexOf(body, "PCDOCTOR_DATA_DIR = $env:PCDOCTOR_DATA_DIR");
        var tryBlock = IndexOf(body, "    try {");
        var finallyBlock = IndexOf(body, "    finally {");
        Assert.True(saved < tryBlock && tryBlock < finallyBlock, "The original value must be saved before try.");

        var restore = body[finallyBlock..];
        foreach (var variable in new[] { "DOTNET_ROOT", "DOTNET_MULTILEVEL_LOOKUP", "PATH", AppPaths.DataDirectoryVariable })
        {
            Assert.Contains($"$env:{variable} = $saved.{variable}", restore, StringComparison.Ordinal);
        }
    }
}

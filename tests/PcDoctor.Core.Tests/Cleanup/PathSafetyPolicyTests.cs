using PcDoctor.Core.Cleanup;

namespace PcDoctor.Core.Tests.Cleanup;

public class PathSafetyPolicyTests
{
    private const string Local = @"C:\Users\Test\AppData\Local";
    private const string Temp = Local + @"\Temp";

    private static readonly PathSafetyPolicy Policy = new(
        containerFolders: [@"C:\", @"D:\", @"C:\Windows", @"C:\Users\Test", Local, @"C:\Users\Test\AppData\Roaming"],
        strictlyProtectedFolders:
        [
            @"C:\Users\Test\Documents",
            @"C:\Users\Test\Desktop",
            @"C:\Program Files",
            Local + @"\PcDoctorUltimate",
            @"C:\Work\Project\Docs",
        ]);

    [Theory]
    [InlineData(Temp)]
    [InlineData(Temp + @"\")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(Local + @"\D3DSCache")]
    [InlineData(@"D:\Temp\Cache")]
    public void SafeRoots_AreAccepted(string root)
    {
        Assert.True(Policy.IsSafeRoot(root));
    }

    [Theory]
    [InlineData(@"C:\")]                                // корень диска
    [InlineData(@"C:\Users")]                           // слишком мелко
    [InlineData(@"C:\Users\Test")]                      // профиль целиком
    [InlineData(Local)]                                 // AppData\Local целиком
    [InlineData(@"C:\Windows")]                         // папка Windows
    [InlineData(@"C:\Users\Test\Documents")]            // документы
    [InlineData(@"C:\Users\Test\Documents\Temp")]       // внутри документов
    [InlineData(@"C:\Program Files\App\Cache")]         // внутри Program Files
    [InlineData(Local + @"\PcDoctorUltimate\Logs")]     // данные самого приложения
    [InlineData(@"C:\Work\Project")]                    // содержит защищённую папку
    [InlineData(@"Temp")]                               // относительный путь
    [InlineData(Temp + @"\..\..")]                      // выход через «..»
    [InlineData(@"C:\Users\Test\AppData\Local\.\Temp")] // «.» в пути
    [InlineData(@"\\server\share\Temp")]                // сетевой путь
    [InlineData(@"\\?\C:\Users\Test\AppData\Local\Temp")] // префикс \\?\
    [InlineData(@"C:/Users/Test/AppData/Local/Temp")]   // прямые слэши
    [InlineData("")]
    public void DangerousRoots_AreRejected(string root)
    {
        Assert.False(Policy.IsSafeRoot(root));
    }

    [Theory]
    [InlineData(Temp + @"\a.tmp")]
    [InlineData(Temp + @"\sub\deep\b.log")]
    public void FilesInsideRoot_AreAccepted(string path)
    {
        Assert.True(Policy.IsSafeFile(path, Temp));
    }

    [Fact]
    public void LongPathInsideRoot_IsAccepted()
    {
        var deep = Temp + string.Concat(Enumerable.Repeat(@"\very-long-folder-name-0123456789", 10)) + @"\file.tmp";
        Assert.True(deep.Length > 260);
        Assert.True(Policy.IsSafeFile(deep, Temp));
    }

    [Theory]
    [InlineData(Temp)]                                   // сам корень
    [InlineData(Temp + @"2\a.tmp")]                      // общий префикс: Temp2 ≠ Temp
    [InlineData(Local + @"\other.tmp")]                  // рядом с корнем
    [InlineData(Temp + @"\..\Documents\a.txt")]          // выход через «..»
    [InlineData(Temp + @"\sub\..\..\x.tmp")]
    [InlineData(Temp + @"\a.tmp:hidden")]                // альтернативный поток NTFS
    [InlineData(Temp + @"\a.tmp.")]                      // точка в конце (Windows обрежет)
    [InlineData(Temp + @"\a.tmp ")]                      // пробел в конце
    [InlineData(Temp + @"\\a.tmp")]                      // двойной разделитель
    [InlineData(@"C:\Users\Test\Documents\a.txt")]
    [InlineData(@"a.tmp")]
    public void FilesOutsideOrNonCanonical_AreRejected(string path)
    {
        Assert.False(Policy.IsSafeFile(path, Temp));
    }

    [Fact]
    public void FileUnderUnsafeRoot_IsRejected()
    {
        Assert.False(Policy.IsSafeFile(@"C:\Users\Test\Documents\a.txt", @"C:\Users\Test\Documents"));
        Assert.False(Policy.IsSafeFile(@"C:\Users\Test\x.txt", @"C:\Users\Test"));
    }
}

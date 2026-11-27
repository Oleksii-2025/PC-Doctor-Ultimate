namespace PcDoctor.Infrastructure.Tests;

public class AppPathsTests
{
    [Fact]
    public void Default_IsUnderLocalAppData()
    {
        var paths = AppPaths.CreateDefault(_ => null);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.Equal(Path.Combine(localAppData, "PcDoctorUltimate"), paths.RootDirectory);
        Assert.StartsWith(paths.RootDirectory, paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.RootDirectory, paths.LogsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DataDirectoryVariable_RedirectsAllData()
    {
        var paths = AppPaths.CreateDefault(name => name == AppPaths.DataDirectoryVariable ? @"D:\PcDoctor Demo" : null);

        Assert.Equal(@"D:\PcDoctor Demo", paths.RootDirectory);
        Assert.Equal(@"D:\PcDoctor Demo\Data\pcdoctor.db", paths.DatabasePath);
        Assert.Equal(@"D:\PcDoctor Demo\Logs", paths.LogsDirectory);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\folder")]
    [InlineData(@"\no-drive")]
    public void InvalidDataDirectoryVariable_IsIgnored(string value)
    {
        var paths = AppPaths.CreateDefault(name => name == AppPaths.DataDirectoryVariable ? value : null);

        Assert.Equal(AppPaths.CreateDefault(_ => null).RootDirectory, paths.RootDirectory);
    }

    [Fact]
    public void EnsureCreated_CreatesFolders()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(Path.Combine(temp.Path, "root"));

        paths.EnsureCreated();

        Assert.True(Directory.Exists(paths.LogsDirectory));
        Assert.True(Directory.Exists(Path.GetDirectoryName(paths.DatabasePath)));
    }
}

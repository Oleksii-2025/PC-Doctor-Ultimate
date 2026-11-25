namespace PcDoctor.Infrastructure.Tests;

public class AppPathsTests
{
    [Fact]
    public void Default_IsUnderLocalAppData()
    {
        var paths = AppPaths.CreateDefault();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.StartsWith(localAppData, paths.RootDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.RootDirectory, paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.RootDirectory, paths.LogsDirectory, StringComparison.OrdinalIgnoreCase);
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

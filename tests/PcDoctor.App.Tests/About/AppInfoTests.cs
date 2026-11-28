namespace PcDoctor.App.Tests.About;

/// <summary>Сведения о программе, которые видит пользователь в «О программе», в свойствах EXE и в установщике.</summary>
public class AppInfoTests
{
    [Fact]
    public void Version_Is_1_1_0_WithoutCommitHash()
    {
        Assert.Equal("1.1.0", AppInfo.Version);
    }

    [Fact]
    public void Author_And_Copyright_UseFullName()
    {
        Assert.Equal("Oleksii Ovchynnykov", AppInfo.Author);
        Assert.Equal("Copyright © 2026 Oleksii Ovchynnykov", AppInfo.Copyright);
    }

    [Fact]
    public void LicenseFiles_AreShippedNextToTheProgram()
    {
        var appFolder = Path.GetDirectoryName(typeof(AppInfo).Assembly.Location)!;

        var notices = File.ReadAllText(Path.Combine(appFolder, AppInfo.ThirdPartyNoticesFile));
        var license = File.ReadAllText(Path.Combine(appFolder, "LICENSE.txt"));

        Assert.Contains("Copyright (c) 2026 Oleksii Ovchynnykov", license, StringComparison.Ordinal);
        Assert.Contains("MIT License", license, StringComparison.Ordinal);
        foreach (var component in new[] { "PDFsharp", "Serilog", "Dapper", "SQLitePCLRaw", "CommunityToolkit.Mvvm", "Microsoft.Data.Sqlite", "Apache License, Version 2.0" })
        {
            Assert.Contains(component, notices, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RepositoryUrl_PointsToGitHub()
    {
        Assert.StartsWith("https://github.com/", AppInfo.RepositoryUrl, StringComparison.Ordinal);
    }
}

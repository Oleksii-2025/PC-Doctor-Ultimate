using PcDoctor.Infrastructure.Cleanup;

namespace PcDoctor.Infrastructure.Tests.Cleanup;

public sealed class BrowserProfileLocatorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Chromium_UsesProfilesFromLocalState()
    {
        var userData = Path.Combine(_temp.Path, "User Data");
        foreach (var profile in new[] { "Default", "Profile 1", "Profile 7", "System Profile" })
        {
            Directory.CreateDirectory(Path.Combine(userData, profile, "Cache", "Cache_Data"));
        }

        Directory.CreateDirectory(Path.Combine(userData, "Profile 1", "Code Cache"));
        File.WriteAllText(Path.Combine(userData, "Local State"),
            """{ "profile": { "info_cache": { "Default": {}, "Profile 1": {}, "..\\..\\Windows": {}, "Missing": {} } } }""");

        var roots = BrowserProfileLocator.ChromiumCacheRoots(userData);

        Assert.Equal(
            [
                Path.Combine(userData, "Default", "Cache", "Cache_Data"),
                Path.Combine(userData, "Profile 1", "Cache", "Cache_Data"),
                Path.Combine(userData, "Profile 1", "Code Cache"),
            ],
            roots);
    }

    [Fact]
    public void Chromium_FallsBackToFoldersWithPreferences()
    {
        var userData = Path.Combine(_temp.Path, "User Data");
        Directory.CreateDirectory(Path.Combine(userData, "Default", "GPUCache"));
        File.WriteAllText(Path.Combine(userData, "Default", "Preferences"), "{}");
        Directory.CreateDirectory(Path.Combine(userData, "Profile 2", "GPUCache")); // без Preferences — не профиль

        Assert.Equal([Path.Combine(userData, "Default", "GPUCache")], BrowserProfileLocator.ChromiumCacheRoots(userData));
    }

    [Fact]
    public void Chromium_CorruptLocalState_IsIgnored()
    {
        var userData = Path.Combine(_temp.Path, "User Data");
        Directory.CreateDirectory(userData);
        File.WriteAllText(Path.Combine(userData, "Local State"), "{ not json");

        Assert.Empty(BrowserProfileLocator.ChromiumCacheRoots(userData));
    }

    [Fact]
    public void Firefox_ReadsRelativeProfilesOnly()
    {
        var ini = Path.Combine(_temp.Path, "profiles.ini");
        File.WriteAllText(ini, """
            [Install308046B0AF4A39CB]
            Default=Profiles/abc.default-release

            [Profile0]
            Name=default-release
            IsRelative=1
            Path=Profiles/abc.default-release

            [Profile1]
            Name=work
            IsRelative=0
            Path=D:\FirefoxWork

            [Profile2]
            Name=evil
            IsRelative=1
            Path=Profiles/../../../Windows

            [Profile3]
            Name=old
            IsRelative=1
            Path=Profiles/old.default
            """);
        var local = Path.Combine(_temp.Path, "Local", "Firefox");
        Directory.CreateDirectory(Path.Combine(local, "Profiles", "abc.default-release", "cache2"));

        Assert.Equal(
            [Path.Combine("Profiles", "abc.default-release"), Path.Combine("Profiles", "old.default")],
            BrowserProfileLocator.ReadFirefoxRelativeProfiles(ini));
        Assert.Equal(
            [Path.Combine(local, "Profiles", "abc.default-release", "cache2")],
            BrowserProfileLocator.FirefoxCacheRoots(ini, local));
    }

    [Fact]
    public void MissingBrowser_GivesNoRoots()
    {
        Assert.Empty(BrowserProfileLocator.ChromiumCacheRoots(Path.Combine(_temp.Path, "none")));
        Assert.Empty(BrowserProfileLocator.FirefoxCacheRoots(Path.Combine(_temp.Path, "none.ini"), _temp.Path));
    }
}

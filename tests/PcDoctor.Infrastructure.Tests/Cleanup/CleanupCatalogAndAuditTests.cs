using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure.Cleanup;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Cleanup;

public class CleanupCatalogTests
{
    [Fact]
    public void AllCatalogRoots_PassTheRealSafetyPolicy()
    {
        var policy = KnownFolders.CreatePolicy(AppPaths.CreateDefault());

        foreach (var target in new CleanupTargetCatalog().GetTargets())
        {
            Assert.All(target.Roots, root => Assert.True(policy.IsSafeRoot(root), $"{target.Category}: {root}"));
        }
    }

    [Fact]
    public void RealPolicy_ProtectsUserFoldersAndSystem()
    {
        var policy = KnownFolders.CreatePolicy(AppPaths.CreateDefault());

        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            AppPaths.CreateDefault().RootDirectory,
            Path.GetPathRoot(Environment.SystemDirectory)!,
        })
        {
            Assert.False(policy.IsSafeRoot(folder), folder);
        }
    }

    [Fact]
    public void BrowserCaches_AreNotSelectedByDefault_AndRequireClosedBrowser()
    {
        var targets = new CleanupTargetCatalog().GetTargets();

        foreach (var (category, process) in new[]
        {
            (CleanupCategory.EdgeCache, "msedge"),
            (CleanupCategory.ChromeCache, "chrome"),
            (CleanupCategory.FirefoxCache, "firefox"),
        })
        {
            var target = targets.Single(t => t.Category == category);
            Assert.False(target.SelectedByDefault);
            Assert.Contains(process, target.RequiredClosedProcesses);
        }
    }
}

public sealed class SqliteAuditLogTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Write_StoresEntryInAuditLog()
    {
        var factory = new SqliteConnectionFactory(Path.Combine(_temp.Path, "audit.db"));
        await new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync();
        var log = new SqliteAuditLog(factory, TimeProvider.System);

        await log.WriteAsync(new AuditEntry("Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", """{"removed":3}"""));

        await using var connection = await factory.OpenAsync();
        var row = await connection.QuerySingleAsync<(string Category, string Action, string Target, string Outcome, string Details)>(
            "SELECT category, action, target, outcome, details FROM audit_log;");
        Assert.Equal(("Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", """{"removed":3}"""), row);
    }
}

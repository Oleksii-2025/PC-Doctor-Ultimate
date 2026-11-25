using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

public sealed class DatabaseMigratorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly SqliteConnectionFactory _factory;

    public DatabaseMigratorTests()
    {
        _factory = new SqliteConnectionFactory(Path.Combine(_temp.Path, "test.db"));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Initialize_CreatesSchema_AtLatestVersion()
    {
        var migrator = new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance);

        var version = await migrator.InitializeAsync();

        Assert.Equal(Migrations.All.Max(m => m.Version), version);
        await using var connection = await _factory.OpenAsync();
        var tables = (await connection.QueryAsync<string>(
            "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;")).ToList();
        Assert.Contains("schema_version", tables);
        Assert.Contains("app_settings", tables);
        Assert.Contains("audit_log", tables);
    }

    [Fact]
    public async Task Initialize_IsIdempotent()
    {
        var migrator = new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance);

        var first = await migrator.InitializeAsync();
        var second = await migrator.InitializeAsync();

        Assert.Equal(first, second);
        await using var connection = await _factory.OpenAsync();
        var applied = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM schema_version;");
        Assert.Equal(Migrations.All.Count, applied);
    }

    [Fact]
    public async Task Initialize_AppliesOnlyNewMigrations()
    {
        Migration[] v1 = [new(1, "one", "CREATE TABLE t1 (id INTEGER);")];
        Migration[] v2 = [.. v1, new(2, "two", "CREATE TABLE t2 (id INTEGER);")];

        await new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance, v1).InitializeAsync();
        var version = await new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance, v2).InitializeAsync();

        Assert.Equal(2, version);
    }

    [Fact]
    public async Task Initialize_RollsBackFailedMigration()
    {
        Migration[] migrations =
        [
            new(1, "ok", "CREATE TABLE good (id INTEGER);"),
            new(2, "broken", "CREATE TABLE half (id INTEGER); THIS IS NOT SQL;"),
        ];
        var migrator = new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance, migrations);

        await Assert.ThrowsAnyAsync<Exception>(() => migrator.InitializeAsync());

        await using var connection = await _factory.OpenAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT MAX(version) FROM schema_version;"));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE name = 'half';"));
    }
}

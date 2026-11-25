using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.Infrastructure.Tests.Persistence;

public sealed class SqliteSettingsStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteSettingsStore _store;

    public SqliteSettingsStoreTests()
    {
        _factory = new SqliteConnectionFactory(Path.Combine(_temp.Path, "settings.db"));
        _store = new SqliteSettingsStore(_factory);
    }

    public void Dispose() => _temp.Dispose();

    private Task<int> MigrateAsync() =>
        new DatabaseMigrator(_factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync();

    [Fact]
    public async Task Get_ReturnsNull_ForMissingKey()
    {
        await MigrateAsync();

        Assert.Null(await _store.GetAsync("missing"));
    }

    [Fact]
    public async Task Set_ThenGet_ReturnsValue()
    {
        await MigrateAsync();

        await _store.SetAsync("ui.language", "fr-FR");

        Assert.Equal("fr-FR", await _store.GetAsync("ui.language"));
    }

    [Fact]
    public async Task Set_OverwritesExistingValue()
    {
        await MigrateAsync();

        await _store.SetAsync("ui.theme", "Light");
        await _store.SetAsync("ui.theme", "Dark");

        Assert.Equal("Dark", await _store.GetAsync("ui.theme"));
    }
}

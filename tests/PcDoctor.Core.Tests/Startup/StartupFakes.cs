using PcDoctor.Core.Startup;

namespace PcDoctor.Core.Tests.Startup;

/// <summary>Реестр в памяти: изолированные тестовые данные вместо настоящего реестра Windows.</summary>
internal sealed class FakeRegistry : IStartupRegistry
{
    private readonly Dictionary<string, Dictionary<string, RegistryValue>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> ReadDenied { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> WriteDenied { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Разрешение есть, но сама запись падает (например, права отозваны между проверкой и записью).</summary>
    public bool ThrowOnWrite { get; set; }

    public List<(RegistryLocation Location, string Name, byte[] Data)> Writes { get; } = [];

    public void SetString(RegistryLocation location, string name, string value, RegistryValueKind kind = RegistryValueKind.Text) =>
        Key(location)[name] = new RegistryValue(name, kind, value);

    public void SetValue(RegistryLocation location, RegistryValue value) => Key(location)[value.Name] = value;

    public void SetBinary(RegistryLocation location, string name, byte[] data) =>
        Key(location)[name] = new RegistryValue(name, RegistryValueKind.Binary, data);

    public RegistryValue? Get(RegistryLocation location, string name) =>
        _keys.TryGetValue(location.ToString(), out var key) && key.TryGetValue(name, out var value) ? value : null;

    public IReadOnlyList<RegistryValue>? ReadValues(RegistryLocation location)
    {
        if (ReadDenied.Contains(location.ToString()))
        {
            throw new UnauthorizedAccessException(location.ToString());
        }

        return _keys.TryGetValue(location.ToString(), out var key) ? [.. key.Values] : null;
    }

    public bool CanWrite(RegistryLocation location) =>
        !WriteDenied.Contains(location.ToString()) && !(location.Root == RegistryRoot.LocalMachine && WriteDenied.Contains("HKLM"));

    public void WriteBinary(RegistryLocation location, string name, byte[] data)
    {
        if (ThrowOnWrite || !CanWrite(location))
        {
            throw new UnauthorizedAccessException(location.ToString());
        }

        Writes.Add((location, name, data));
        SetBinary(location, name, data);
    }

    private Dictionary<string, RegistryValue> Key(RegistryLocation location)
    {
        if (!_keys.TryGetValue(location.ToString(), out var key))
        {
            key = new Dictionary<string, RegistryValue>(StringComparer.OrdinalIgnoreCase);
            _keys[location.ToString()] = key;
        }

        return key;
    }
}

internal sealed class FakeStartupFolders : IStartupFolderReader
{
    public Dictionary<StartupFolderKind, List<StartupFolderItem>> Items { get; } = new()
    {
        [StartupFolderKind.User] = [],
        [StartupFolderKind.Common] = [],
    };

    public bool DenyCommon { get; set; }

    public string? GetFolderPath(StartupFolderKind kind) => kind == StartupFolderKind.User ? @"C:\Users\Test\Startup" : @"C:\ProgramData\Startup";

    public IReadOnlyList<StartupFolderItem> ReadItems(StartupFolderKind kind) =>
        kind == StartupFolderKind.Common && DenyCommon ? throw new UnauthorizedAccessException() : Items[kind];
}

internal sealed class FakeInspector : IExecutableInspector
{
    public Dictionary<string, ExecutableInfo> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Exists(string path) => Files.ContainsKey(path);

    public ExecutableInfo Inspect(string path) => Files.TryGetValue(path, out var info) ? info : ExecutableInfo.Missing;

    public void Add(string path, SignatureStatus signature = SignatureStatus.Valid, string? signer = "Contoso Ltd", string? company = "Contoso", string? description = null) =>
        Files[path] = new ExecutableInfo(true, new PublisherInfo(signature, signature == SignatureStatus.Valid ? signer : null, company, description));
}

internal sealed class FakeChangeLog : IStartupChangeLog
{
    public List<StartupChangeRecord> Records { get; } = [];

    public bool FailOnSave { get; set; }

    public Task SaveAsync(StartupChangeRecord record, CancellationToken cancellationToken = default)
    {
        if (FailOnSave)
        {
            throw new IOException("database is locked");
        }

        Records.Add(record);
        return Task.CompletedTask;
    }

    public Task<StartupChangeRecord?> FindOriginalAsync(string entryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Records.FirstOrDefault(r => r.EntryId == entryId));
}

internal static class StartupTestData
{
    public static StartupFolders Folders { get; } = new(
        @"C:\Windows",
        @"C:\Windows\System32",
        [@"C:\Users\Test\AppData\Local\Temp", @"C:\Users\Test\Downloads"],
        [@"C:\Users\Test", @"C:\Users\Test\AppData\Roaming", @"C:\ProgramData"]);
}

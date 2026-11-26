using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Startup;
using PcDoctor.Infrastructure.Cleanup;
using PcDoctor.Infrastructure.Startup;
using Xunit.Abstractions;

namespace PcDoctor.Infrastructure.Tests.Startup;

/// <summary>
/// Сканирование настоящей автозагрузки этого компьютера — ТОЛЬКО ЧТЕНИЕ.
/// Методы изменения в этом тесте не вызываются; журнал изменений и аудит — заглушки,
/// которые падают при любой попытке записи.
/// </summary>
public class RealStartupReadOnlyTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Scan_ReadsRealStartup_WithoutChanges()
    {
        var registry = new ReadOnlyGuardRegistry(new WindowsStartupRegistry());
        using var service = new StartupService(registry, new WindowsStartupFolderReader(), new AuthenticodeInspector(),
            new ThrowingChangeLog(), new ThrowingAuditLog(), KnownFolders.CreateStartupFolders(), TimeProvider.System,
            NullLogger<StartupService>.Instance);

        var result = await service.ScanAsync();

        Assert.Equal(0, registry.Writes);
        Assert.All(result.Entries, e => Assert.False(string.IsNullOrEmpty(e.Name)));
        foreach (var e in result.Entries)
        {
            output.WriteLine($"{e.Source,-20} {e.State,-9} {e.Protection,-16} {e.Executable.Publisher.Signature,-10} " +
                $"{e.Executable.Publisher.Signer ?? "-",-30} [{string.Join(",", e.Warnings)}] {e.DisplayName}");
        }

        output.WriteLine($"Unavailable: {string.Join(",", result.UnavailableSources)}");
    }

    private sealed class ReadOnlyGuardRegistry(IStartupRegistry inner) : IStartupRegistry
    {
        public int Writes { get; private set; }

        public IReadOnlyList<RegistryValue>? ReadValues(RegistryLocation location) => inner.ReadValues(location);

        public bool CanWrite(RegistryLocation location) => inner.CanWrite(location);

        public void WriteBinary(RegistryLocation location, string name, byte[] data)
        {
            Writes++;
            throw new InvalidOperationException("Read-only test must not write.");
        }
    }

    private sealed class ThrowingChangeLog : IStartupChangeLog
    {
        public Task SaveAsync(StartupChangeRecord record, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Read-only test must not change anything.");

        public Task<StartupChangeRecord?> FindOriginalAsync(string entryId, CancellationToken cancellationToken = default) =>
            Task.FromResult<StartupChangeRecord?>(null);
    }

    private sealed class ThrowingAuditLog : IAuditLog
    {
        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Read-only test must not change anything.");
    }
}

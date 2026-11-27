using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PcDoctor.Application;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure;
using PcDoctor.Infrastructure.Persistence;

namespace PcDoctor.App.Tests.ActionLog;

/// <summary>Stage 1.2.2: запись и чтение журнала идут через один экземпляр SqliteAuditLog.</summary>
public sealed class ActionLogCompositionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void AuditLogAndActionLogStore_AreTheSameSingleton()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new AppPaths(_root));
        services.AddApplication();
        using var provider = services.BuildServiceProvider();

        var writer = provider.GetRequiredService<IAuditLog>();
        var reader = provider.GetRequiredService<IActionLogStore>();
        var concrete = provider.GetRequiredService<SqliteAuditLog>();

        Assert.Same(concrete, writer);
        Assert.Same(concrete, reader);
        Assert.Same(writer, provider.GetRequiredService<IAuditLog>());
        Assert.Single(services, d => d.ServiceType == typeof(IAuditLog));
        Assert.Single(services, d => d.ServiceType == typeof(IActionLogStore));
        Assert.IsType<ActionLogService>(provider.GetRequiredService<IActionLogService>());
        Assert.Same(provider.GetRequiredService<IActionLogService>(), provider.GetRequiredService<IActionLogService>());
        Assert.NotNull(provider.GetRequiredService<ILogger<ActionLogService>>());
    }
}

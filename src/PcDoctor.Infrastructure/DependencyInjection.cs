using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Infrastructure.Diagnostics;
using PcDoctor.Infrastructure.Persistence;
using PcDoctor.Infrastructure.SystemInfo;

namespace PcDoctor.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton(new SqliteConnectionFactory(paths.DatabasePath));
        services.AddSingleton<IDatabaseInitializer, DatabaseMigrator>();
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IDiagnosticReportRepository, SqliteDiagnosticReportRepository>();
        services.AddSingleton<ISystemOverviewProvider, BasicSystemOverviewProvider>();

        // Диагностические проверки (только чтение). Порядок регистрации — порядок выполнения:
        // загрузку процессора меряем первой, пока другие проверки не нагружают систему.
        services.AddSingleton<IDiagnosticCheck, CpuLoadCheck>();
        services.AddSingleton<IDiagnosticCheck, MemoryCheck>();
        services.AddSingleton<IDiagnosticCheck, DiskSpaceCheck>();
        services.AddSingleton<IDiagnosticCheck, DriveHealthCheck>();
        services.AddSingleton<IDiagnosticCheck, EventLogCheck>();
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Core.Abstractions;
using PcDoctor.Infrastructure.Persistence;
using PcDoctor.Infrastructure.SystemInfo;

namespace PcDoctor.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton(new SqliteConnectionFactory(paths.DatabasePath));
        services.AddSingleton<IDatabaseInitializer, DatabaseMigrator>();
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<ISystemOverviewProvider, BasicSystemOverviewProvider>();
        return services;
    }
}

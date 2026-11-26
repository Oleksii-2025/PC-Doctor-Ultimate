using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Application.Cleanup;
using PcDoctor.Application.Dashboard;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IDashboardService, DashboardService>();
        services.AddSingleton<CleanupItemVerifier>();
        services.AddSingleton<ICleanupService, CleanupService>();
        services.AddSingleton<IStartupService, StartupService>();
        return services;
    }
}

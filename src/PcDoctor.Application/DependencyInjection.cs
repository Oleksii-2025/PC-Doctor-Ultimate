using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Application.Dashboard;
using PcDoctor.Application.Diagnostics;

namespace PcDoctor.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IDashboardService, DashboardService>();
        return services;
    }
}

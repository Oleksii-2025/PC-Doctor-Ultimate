using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Application.Dashboard;

namespace PcDoctor.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<IDashboardService, DashboardService>();
        return services;
    }
}

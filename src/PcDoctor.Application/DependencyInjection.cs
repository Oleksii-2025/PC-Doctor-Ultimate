using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Application.Cleanup;
using PcDoctor.Application.Dashboard;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.History;
using PcDoctor.Application.Reports;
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
        services.AddSingleton<IHistoryService, HistoryService>();
        services.AddSingleton<IReportExportService, ReportExportService>();
        services.AddSingleton<Monitoring.IMonitoringService, Monitoring.MonitoringService>();
        services.AddSingleton<ActionLog.IActionLogService, ActionLog.ActionLogService>();
        return services;
    }
}

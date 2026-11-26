using Microsoft.Extensions.Logging;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.Application.Dashboard;

public interface IDashboardService
{
    Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Собирает данные для главного экрана: сведения о системе и последний отчёт диагностики.
/// </summary>
public sealed partial class DashboardService(
    ISystemOverviewProvider overviewProvider,
    IDiagnosticsService diagnostics,
    ILogger<DashboardService> logger) : IDashboardService
{
    public async Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var overview = await overviewProvider.GetOverviewAsync(cancellationToken).ConfigureAwait(false);
        var report = await diagnostics.LoadLatestAsync(cancellationToken).ConfigureAwait(false);
        LogSnapshotBuilt(logger, overview.MachineName, report is not null);
        return new DashboardSnapshot(overview, report);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Dashboard snapshot built for {MachineName}, has report: {HasReport}")]
    private static partial void LogSnapshotBuilt(ILogger logger, string machineName, bool hasReport);
}

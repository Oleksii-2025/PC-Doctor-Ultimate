using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.Application.Dashboard;

public interface IDashboardService
{
    Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Собирает данные для главного экрана.
/// Оценка состояния появится вместе с диагностическими проверками (этап 2).
/// </summary>
public sealed partial class DashboardService(
    ISystemOverviewProvider overviewProvider,
    ILogger<DashboardService> logger) : IDashboardService
{
    public async Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var overview = await overviewProvider.GetOverviewAsync(cancellationToken).ConfigureAwait(false);
        LogSnapshotBuilt(logger, overview.MachineName);
        return new DashboardSnapshot(overview, HealthScore: null, LastCheckUtc: null);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Dashboard snapshot built for {MachineName}")]
    private static partial void LogSnapshotBuilt(ILogger logger, string machineName);
}

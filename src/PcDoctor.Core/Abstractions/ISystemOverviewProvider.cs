using PcDoctor.Core.SystemInfo;

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Источник базовых сведений о системе. Только чтение.
/// </summary>
public interface ISystemOverviewProvider
{
    Task<SystemOverview> GetOverviewAsync(CancellationToken cancellationToken = default);
}

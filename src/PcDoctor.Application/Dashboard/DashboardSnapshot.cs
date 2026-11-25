using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.SystemInfo;

namespace PcDoctor.Application.Dashboard;

/// <summary>
/// Данные для главного экрана.
/// </summary>
/// <param name="Overview">Базовые сведения о системе.</param>
/// <param name="HealthScore">Оценка состояния; <c>null</c>, если проверка ещё не выполнялась.</param>
/// <param name="LastCheckUtc">Время последней проверки; <c>null</c>, если проверок не было.</param>
public sealed record DashboardSnapshot(
    SystemOverview Overview,
    HealthScore? HealthScore,
    DateTimeOffset? LastCheckUtc);

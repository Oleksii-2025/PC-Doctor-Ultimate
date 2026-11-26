using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.SystemInfo;

namespace PcDoctor.Application.Dashboard;

/// <summary>
/// Данные для главного экрана.
/// </summary>
/// <param name="Overview">Базовые сведения о системе.</param>
/// <param name="LatestReport">Последний отчёт диагностики; <c>null</c>, если проверка ещё не выполнялась.</param>
public sealed record DashboardSnapshot(SystemOverview Overview, DiagnosticReport? LatestReport);

using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// История диагностических проверок.
/// </summary>
public interface IDiagnosticReportRepository
{
    Task SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default);

    Task<DiagnosticReport?> GetLatestAsync(CancellationToken cancellationToken = default);
}

using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Сохранённая проверка: результаты в том виде, в каком они были на момент проверки,
/// и путь к последнему созданному PDF-отчёту (если создавался).
/// </summary>
public sealed record StoredDiagnosticRun(long Id, DiagnosticReport Report, string? ReportPath);

/// <summary>
/// История диагностических проверок.
/// </summary>
public interface IDiagnosticReportRepository
{
    /// <returns>Идентификатор сохранённой проверки.</returns>
    Task<long> SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default);

    Task<DiagnosticReport?> GetLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>Все сохранённые проверки, начиная с самой новой.</summary>
    Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default);

    Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Удаляет одну запись истории. Файлы PDF-отчётов не удаляются.</summary>
    /// <returns><c>false</c>, если записи не было.</returns>
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Запоминает путь к созданному PDF-отчёту.</summary>
    Task SetReportPathAsync(long id, string path, CancellationToken cancellationToken = default);
}

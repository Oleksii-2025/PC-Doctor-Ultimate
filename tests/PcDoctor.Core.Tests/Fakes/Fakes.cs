using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Tests.Fakes;

internal sealed class InMemoryReportRepository : IDiagnosticReportRepository
{
    public List<DiagnosticReport> Saved { get; } = [];

    public bool FailOnSave { get; set; }

    public Task SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default)
    {
        if (FailOnSave)
        {
            throw new InvalidOperationException("Disk is full");
        }

        Saved.Add(report);
        return Task.CompletedTask;
    }

    public Task<DiagnosticReport?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Saved.LastOrDefault());
}

/// <summary>Проверка с заданным результатом, задержкой или исключением.</summary>
internal sealed class FakeCheck(
    CheckCategory category,
    Severity severity = Severity.Ok,
    Exception? error = null,
    TimeSpan? delay = null) : IDiagnosticCheck
{
    public int Runs { get; private set; }

    public string Id => $"fake.{category}";

    public CheckCategory Category => category;

    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        Runs++;
        if (delay is { } d)
        {
            await Task.Delay(d, cancellationToken);
        }

        if (error is not null)
        {
            throw error;
        }

        return [Result(category, severity)];
    }

    public static CheckResult Result(CheckCategory category, Severity severity) =>
        new($"fake.{category}", category, severity, "T", "D", null, []);
}

using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Infrastructure.Native;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Использование оперативной памяти (GlobalMemoryStatusEx). Только чтение.
/// </summary>
public sealed class MemoryCheck : IDiagnosticCheck
{
    public string Id => MemoryRules.CheckId;

    public CheckCategory Category => CheckCategory.Memory;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        var status = NativeMethods.GetMemoryStatus();
        IReadOnlyList<CheckResult> results =
            [MemoryRules.Evaluate((long)status.TotalPhys, (long)status.AvailPhys)];
        return Task.FromResult(results);
    }
}

using System.Diagnostics;
using Microsoft.Win32;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Infrastructure.Native;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Средняя загрузка процессора за <see cref="SampleDuration"/> и самые «тяжёлые» процессы.
/// Источник — GetSystemTimes и время процессора процессов. Только чтение.
/// </summary>
public sealed class CpuLoadCheck : IDiagnosticCheck
{
    public static readonly TimeSpan SampleDuration = TimeSpan.FromSeconds(2);
    private const double MinProcessPercentToReport = 5;
    private const int TopProcessCount = 3;

    public string Id => CpuRules.CheckId;

    public CheckCategory Category => CheckCategory.Cpu;

    public async Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken)
    {
        var processesBefore = SnapshotProcessTimes();
        var wallClock = Stopwatch.StartNew();
        if (!NativeMethods.GetSystemTimes(out var idle1, out var kernel1, out var user1))
        {
            throw new System.ComponentModel.Win32Exception();
        }

        await Task.Delay(SampleDuration, cancellationToken).ConfigureAwait(false);

        if (!NativeMethods.GetSystemTimes(out var idle2, out var kernel2, out var user2))
        {
            throw new System.ComponentModel.Win32Exception();
        }

        var elapsed = wallClock.Elapsed;
        var processesAfter = SnapshotProcessTimes();

        var total = (kernel2 - kernel1) + (user2 - user1);
        var busy = total - (idle2 - idle1);
        var load = total > 0 ? busy * 100.0 / total : 0;

        var top = TopProcesses(processesBefore, processesAfter, elapsed);
        return [CpuRules.Evaluate(load, GetProcessorName(), top)];
    }

    /// <summary>Время процессора по процессам. Процессы, к которым нет доступа, пропускаются.</summary>
    private static Dictionary<int, (string Name, TimeSpan Cpu)> SnapshotProcessTimes()
    {
        var result = new Dictionary<int, (string, TimeSpan)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == 0)
                {
                    continue; // «Бездействие системы»
                }

                try
                {
                    result[process.Id] = (process.ProcessName, process.TotalProcessorTime);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Системные и защищённые процессы недоступны без прав администратора — это нормально.
                }
            }
        }

        return result;
    }

    private static List<ProcessLoad> TopProcesses(
        Dictionary<int, (string Name, TimeSpan Cpu)> before,
        Dictionary<int, (string Name, TimeSpan Cpu)> after,
        TimeSpan elapsed)
    {
        var capacity = elapsed.TotalMilliseconds * Environment.ProcessorCount;
        if (capacity <= 0)
        {
            return [];
        }

        return after
            .Where(a => before.TryGetValue(a.Key, out var b) && b.Name == a.Value.Name)
            .Select(a => new ProcessLoad(a.Value.Name, (a.Value.Cpu - before[a.Key].Cpu).TotalMilliseconds * 100 / capacity))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessLoad(g.Key, g.Sum(p => p.CpuPercent)))
            .Where(p => p.CpuPercent >= MinProcessPercentToReport)
            .OrderByDescending(p => p.CpuPercent)
            .Take(TopProcessCount)
            .ToList();
    }

    private static string? GetProcessorName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
        return (key?.GetValue("ProcessorNameString") as string)?.Trim();
    }
}

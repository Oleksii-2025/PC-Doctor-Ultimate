using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Infrastructure.Diagnostics;
using Xunit.Abstractions;

namespace PcDoctor.Infrastructure.Tests.Diagnostics;

/// <summary>
/// Запуск реальных проверок на текущем компьютере. Проверяем, что каждая проверка
/// отрабатывает без исключений (в том числе без прав администратора) и возвращает
/// осмысленные результаты. Результаты выводятся в лог теста.
/// </summary>
public class RealMachineCheckTests(ITestOutputHelper output)
{
    public static TheoryData<string> Checks => new() { "cpu", "memory", "disk", "drive", "events" };

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task Check_RunsWithoutErrors_OnThisMachine(string name)
    {
        IDiagnosticCheck check = name switch
        {
            "cpu" => new CpuLoadCheck(),
            "memory" => new MemoryCheck(),
            "disk" => new DiskSpaceCheck(),
            "drive" => new DriveHealthCheck(NullLogger<DriveHealthCheck>.Instance),
            _ => new EventLogCheck(TimeProvider.System, NullLogger<EventLogCheck>.Instance),
        };

        var results = await check.RunAsync(CancellationToken.None);

        Assert.NotEmpty(results);
        Assert.All(results, r =>
        {
            Assert.Equal(check.Category, r.Category);
            Assert.NotEqual("Check_Failed_Title", r.TitleKey);
        });

        foreach (var r in results)
        {
            var values = string.Join("; ", r.Values.Select(v => v.Text ?? v.Number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
            output.WriteLine($"[{r.Severity}] {r.TitleKey} | {r.Subject} | {values}");
        }
    }
}

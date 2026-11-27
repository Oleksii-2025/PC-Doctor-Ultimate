using PcDoctor.Core.Monitoring;

namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Чтение текущих показателей системы для мониторинга. Только чтение, без прав администратора.
/// Каждый метод может выбросить исключение, если показатель недоступен.
/// </summary>
public interface ISystemMetricsReader
{
    CpuTimes ReadCpuTimes();

    MemorySnapshot ReadMemory();

    /// <summary>Локальные и съёмные диски. Диск, к которому нет доступа, возвращается как недоступный.</summary>
    IReadOnlyList<DiskUsage> ReadDisks();
}

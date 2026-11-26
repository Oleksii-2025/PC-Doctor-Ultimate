namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Группа диагностических проверок. Порядок значений — порядок отображения.
/// </summary>
public enum CheckCategory
{
    Cpu,
    Memory,
    Storage,
    DriveHealth,
    EventLog,
}

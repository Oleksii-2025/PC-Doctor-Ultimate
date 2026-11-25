namespace PcDoctor.Core.Diagnostics;

/// <summary>
/// Уровень важности результата диагностической проверки.
/// Значения упорядочены по возрастанию серьёзности.
/// </summary>
public enum Severity
{
    Ok = 0,
    Info = 1,
    Warning = 2,
    Critical = 3,
}

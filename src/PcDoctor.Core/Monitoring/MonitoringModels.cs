namespace PcDoctor.Core.Monitoring;

/// <summary>
/// Показание GetSystemTimes: накопленное время простоя, ядра (включает простой) и пользователя по всем процессорам,
/// в 100-нс тиках. Само по себе это не загрузка — загрузка считается только по разнице двух показаний.
/// </summary>
public readonly record struct CpuTimes(long Idle, long Kernel, long User);

/// <summary>Мгновенная загрузка процессора за интервал между двумя показаниями.</summary>
public static class CpuUsageCalculator
{
    /// <returns>
    /// Загрузка 0–100 % или <c>null</c>, если по этим показаниям посчитать нельзя
    /// (прошло слишком мало времени, счётчики сброшены или данные противоречивы).
    /// </returns>
    public static double? Calculate(CpuTimes previous, CpuTimes current)
    {
        var idle = current.Idle - previous.Idle;
        var kernel = current.Kernel - previous.Kernel;
        var user = current.User - previous.User;
        var total = kernel + user; // время ядра уже включает время простоя

        if (idle < 0 || kernel < 0 || user < 0 || total <= 0 || idle > total)
        {
            return null;
        }

        var busy = total - idle;
        return Math.Clamp(busy * 100.0 / total, 0, 100);
    }
}

/// <summary>Физическая память (GlobalMemoryStatusEx).</summary>
public sealed record MemorySnapshot
{
    private MemorySnapshot(long totalBytes, long availableBytes)
    {
        TotalBytes = totalBytes;
        AvailableBytes = availableBytes;
    }

    public long TotalBytes { get; }

    public long AvailableBytes { get; }

    public long UsedBytes => TotalBytes - AvailableBytes;

    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;

    /// <exception cref="ArgumentOutOfRangeException">Нет физической памяти или отрицательные значения.</exception>
    public static MemorySnapshot Create(long totalBytes, long availableBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(availableBytes);

        // Доступно не может быть больше, чем всего: при расхождении счётчиков считаем память свободной.
        return new MemorySnapshot(totalBytes, Math.Min(availableBytes, totalBytes));
    }
}

public enum DiskKind
{
    Fixed,
    Removable,
}

/// <summary>Логический диск. Недоступный диск (исчез, нет носителя, нет доступа) — без объёмов.</summary>
public sealed record DiskUsage
{
    private DiskUsage(string name, string? label, DiskKind kind, long totalBytes, long freeBytes, bool isAvailable)
    {
        Name = name;
        Label = label;
        Kind = kind;
        TotalBytes = totalBytes;
        FreeBytes = freeBytes;
        IsAvailable = isAvailable;
    }

    /// <summary>Буква диска, например «C:».</summary>
    public string Name { get; }

    public string? Label { get; }

    public DiskKind Kind { get; }

    public long TotalBytes { get; }

    public long FreeBytes { get; }

    public bool IsAvailable { get; }

    public long UsedBytes => TotalBytes - FreeBytes;

    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;

    public static DiskUsage Available(string name, string? label, DiskKind kind, long totalBytes, long freeBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(freeBytes);
        return totalBytes == 0
            ? Unavailable(name, kind)
            : new DiskUsage(name, string.IsNullOrWhiteSpace(label) ? null : label, kind, totalBytes, Math.Min(freeBytes, totalBytes), true);
    }

    public static DiskUsage Unavailable(string name, DiskKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new DiskUsage(name, null, kind, 0, 0, false);
    }
}

/// <summary>
/// Один замер мониторинга. Метрика со значением <c>null</c> и без ошибки — ещё не измерена
/// (CPU в первом замере) или не обновлялась в этом замере (диски обновляются реже).
/// </summary>
public sealed record MonitoringSample(
    long SessionId,
    DateTimeOffset TimestampUtc,
    double? CpuPercent,
    bool CpuFailed,
    MemorySnapshot? Memory,
    bool MemoryFailed,
    IReadOnlyList<DiskUsage>? Disks,
    bool DisksFailed);

/// <summary>Допустимые интервалы опроса: 1, 2 и 5 секунд.</summary>
public static class MonitoringIntervals
{
    public static IReadOnlyList<TimeSpan> All { get; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    public static TimeSpan Default => All[0];

    public static bool IsValid(TimeSpan interval) => All.Contains(interval);

    /// <exception cref="ArgumentOutOfRangeException">Интервал не из списка 1, 2 и 5 секунд.</exception>
    public static TimeSpan Validate(TimeSpan interval) =>
        IsValid(interval)
            ? interval
            : throw new ArgumentOutOfRangeException(nameof(interval), interval, "Sampling interval must be 1, 2 or 5 seconds.");
}

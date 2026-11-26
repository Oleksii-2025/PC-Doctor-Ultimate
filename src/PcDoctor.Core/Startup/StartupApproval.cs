namespace PcDoctor.Core.Startup;

/// <summary>
/// Формат отметки StartupApproved (REG_BINARY, 12 байт), который использует Windows и Диспетчер задач:
/// байт 0 — состояние (чётное значение, например 0x02 или 0x06, — включено; нечётное, например 0x03, — отключено),
/// байты 4–11 — время отключения (FILETIME, UTC). Отсутствие отметки означает «включено».
/// </summary>
public static class StartupApproval
{
    public const int Length = 12;
    public const byte EnabledFlag = 0x02;
    public const byte DisabledFlag = 0x03;

    /// <summary>Стандартная отметка «включено».</summary>
    public static byte[] CreateEnabled() => [EnabledFlag, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Отметка «отключено» с временем отключения.</summary>
    public static byte[] CreateDisabled(DateTimeOffset disabledAtUtc)
    {
        var data = new byte[Length];
        data[0] = DisabledFlag;
        BitConverter.TryWriteBytes(data.AsSpan(4), disabledAtUtc.UtcDateTime.ToFileTimeUtc());
        return data;
    }

    /// <param name="present">Есть ли значение отметки.</param>
    /// <param name="data">Данные значения; <c>null</c>, если тип значения не REG_BINARY.</param>
    public static (StartupState State, DateTimeOffset? DisabledAtUtc) Parse(bool present, byte[]? data)
    {
        if (!present)
        {
            return (StartupState.Enabled, null);
        }

        if (data is null || data.Length < 4)
        {
            return (StartupState.Unknown, null);
        }

        if ((data[0] & 1) == 0)
        {
            return (StartupState.Enabled, null);
        }

        DateTimeOffset? when = null;
        if (data.Length >= Length)
        {
            var fileTime = BitConverter.ToInt64(data, 4);
            if (fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc())
            {
                when = new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime));
            }
        }

        return (StartupState.Disabled, when);
    }

    /// <summary>Это отметка «включено»?</summary>
    public static bool IsEnabled(byte[]? data) => data is { Length: >= 4 } && (data[0] & 1) == 0;
}

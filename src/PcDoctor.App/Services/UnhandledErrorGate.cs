namespace PcDoctor.App.Services;

/// <summary>
/// Защищает глобальный обработчик ошибок интерфейса от каскада. Ошибка при отрисовке повторяется на каждом кадре,
/// а окно сообщения запускает вложенный цикл сообщений, в котором отрисовка снова падает. Без защиты это давало
/// цепочку вложенных окон ошибок и в итоге переполнение стека.
/// <list type="bullet">
/// <item>одновременно открыто не больше одного окна ошибки (повторный вход — только запись в журнал);</item>
/// <item>та же самая ошибка повторно показывается не раньше чем через <see cref="RepeatWindow"/>;</item>
/// <item>одинаковые ошибки пишутся в журнал один раз за <see cref="RepeatWindow"/>, затем — сводка с числом повторов.</item>
/// </list>
/// Вызывается в потоке интерфейса.
/// </summary>
public sealed class UnhandledErrorGate(TimeProvider timeProvider)
{
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, Entry> _seen = new(StringComparer.Ordinal);
    private bool _dialogOpen;

    /// <summary>Что сделать с очередной необработанной ошибкой.</summary>
    /// <param name="LogDetails">Записать ошибку полностью.</param>
    /// <param name="SuppressedSinceLastLog">Сколько таких же ошибок не было записано с прошлой записи.</param>
    /// <param name="ShowDialog">Показать окно ошибки (тогда после закрытия вызвать <see cref="DialogClosed"/>).</param>
    public readonly record struct Decision(bool LogDetails, int SuppressedSinceLastLog, bool ShowDialog);

    public Decision OnError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var signature = Signature(error);
        var now = timeProvider.GetUtcNow();

        bool log;
        var suppressed = 0;
        bool showAllowedForSignature;
        if (_seen.TryGetValue(signature, out var entry) && now - entry.LastLoggedUtc < RepeatWindow)
        {
            log = false;
            _seen[signature] = entry with { Suppressed = entry.Suppressed + 1 };
            showAllowedForSignature = false;
        }
        else
        {
            log = true;
            suppressed = entry?.Suppressed ?? 0;
            _seen[signature] = new Entry(now, 0);
            showAllowedForSignature = true;
        }

        var show = showAllowedForSignature && !_dialogOpen;
        if (show)
        {
            _dialogOpen = true;
        }

        return new Decision(log, suppressed, show);
    }

    public void DialogClosed() => _dialogOpen = false;

    /// <summary>Тип, сообщение и место возникновения — без номеров строк и адресов.</summary>
    internal static string Signature(Exception error)
    {
        var origin = error.TargetSite is { } site ? $"{site.DeclaringType?.FullName}.{site.Name}" : string.Empty;
        return $"{error.GetType().FullName}|{error.Message}|{origin}";
    }

    private sealed record Entry(DateTimeOffset LastLoggedUtc, int Suppressed);
}

namespace PcDoctor.Application.Monitoring;

/// <summary>
/// Ограничивает запись повторяющихся ошибок метрик в журнал: первая ошибка пишется сразу, та же самая
/// повторяющаяся ошибка — не чаще раза в <see cref="RepeatPeriod"/> (с числом пропущенных повторов),
/// а восстановление метрики пишется один раз. Пользователь видит ошибку в карточке при каждом замере.
/// </summary>
internal sealed class MetricErrorLog(TimeProvider timeProvider)
{
    public static readonly TimeSpan RepeatPeriod = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, State> _states = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public enum Decision
    {
        /// <summary>Не писать в журнал.</summary>
        Suppress,

        /// <summary>Записать ошибку (первую, новую или напоминание).</summary>
        LogFailure,

        /// <summary>Записать, что метрика снова доступна.</summary>
        LogRecovery,
    }

    /// <param name="suppressed">Сколько повторов не было записано с прошлой записи.</param>
    public Decision OnFailure(string metric, Exception error, out int suppressed)
    {
        var signature = $"{error.GetType().FullName}: {error.Message}";
        var now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_states.TryGetValue(metric, out var state) || state.Signature != signature || now - state.LastLoggedUtc >= RepeatPeriod)
            {
                suppressed = state?.Suppressed ?? 0;
                _states[metric] = new State(signature, now, 0);
                return Decision.LogFailure;
            }

            _states[metric] = state with { Suppressed = state.Suppressed + 1 };
            suppressed = 0;
            return Decision.Suppress;
        }
    }

    public Decision OnSuccess(string metric)
    {
        lock (_gate)
        {
            return _states.Remove(metric) ? Decision.LogRecovery : Decision.Suppress;
        }
    }

    private sealed record State(string Signature, DateTimeOffset LastLoggedUtc, int Suppressed);
}

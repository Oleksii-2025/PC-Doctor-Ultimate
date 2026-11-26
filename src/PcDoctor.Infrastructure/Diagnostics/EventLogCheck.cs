using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Ошибки и критические события из журналов «Система» и «Приложение» за последние дни.
/// Журналы только читаются; ничего не очищается и не изменяется.
/// </summary>
public sealed partial class EventLogCheck(TimeProvider timeProvider, ILogger<EventLogCheck> logger) : IDiagnosticCheck
{
    /// <summary>Ограничение на количество читаемых записей из одного журнала — защита от очень больших журналов.</summary>
    public const int MaxEntriesPerLog = 5000;

    public string Id => EventLogRules.CheckId;

    public CheckCategory Category => CheckCategory.EventLog;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<CheckResult>>(() => Run(cancellationToken), cancellationToken);

    private List<CheckResult> Run(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var entries = new List<EventLogEntry>();
        var unavailable = new List<CheckResult>();

        foreach (var log in new[] { EventLogRules.SystemLog, EventLogRules.ApplicationLog })
        {
            try
            {
                entries.AddRange(ReadErrors(log, EventLogRules.WindowDays, cancellationToken));
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
            {
                LogReadFailed(logger, ex, log);
                unavailable.Add(EventLogRules.Unavailable(log));
            }
        }

        // Без журнала «Система» оценивать нечего — показываем только причину.
        return unavailable.Any(u => u.Values[0].Text == $"LogName_{EventLogRules.SystemLog}")
            ? unavailable
            : [.. EventLogRules.Evaluate(entries, now), .. unavailable];
    }

    private static List<EventLogEntry> ReadErrors(string logName, int days, CancellationToken cancellationToken)
    {
        var milliseconds = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var xpath = string.Create(CultureInfo.InvariantCulture,
            $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {milliseconds}]]]");

        var query = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
        using var reader = new EventLogReader(query);

        var result = new List<EventLogEntry>();
        while (result.Count < MaxEntriesPerLog)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var record = reader.ReadEvent();
            if (record is null)
            {
                break;
            }

            if (record.TimeCreated is not { } created)
            {
                continue;
            }

            result.Add(new EventLogEntry(
                logName,
                record.ProviderName ?? string.Empty,
                record.Id,
                new DateTimeOffset(created.ToUniversalTime(), TimeSpan.Zero),
                FirstProperty(record)));
        }

        return result;
    }

    private static string? FirstProperty(EventRecord record)
    {
        try
        {
            return record.Properties.Count > 0 ? record.Properties[0].Value?.ToString() : null;
        }
        catch (EventLogException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot read event log {LogName}")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string logName);
}

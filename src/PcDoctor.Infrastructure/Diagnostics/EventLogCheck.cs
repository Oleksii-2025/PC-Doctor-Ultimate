using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;

namespace PcDoctor.Infrastructure.Diagnostics;

/// <summary>
/// Ошибки и критические события из журналов «Система» и «Приложение» за последние дни.
/// Журналы только читаются; ничего не очищается и не изменяется.
/// <para>
/// Чтение ограничено по времени: каждое обращение к журналу — не дольше <see cref="ReadTimeout"/>, весь журнал —
/// не дольше <see cref="LogTimeout"/>. Неполные данные не выдаются за полные: журнал «Система», не прочитанный в срок,
/// означает «проверка не выполнена», журнал «Приложение» — «журнал недоступен» (информационно).
/// </para>
/// </summary>
public sealed partial class EventLogCheck(TimeProvider timeProvider, ILogger<EventLogCheck> logger) : IDiagnosticCheck
{
    /// <summary>Ограничение на количество читаемых записей из одного журнала — защита от очень больших журналов.</summary>
    public const int MaxEntriesPerLog = 5000;

    /// <summary>Срок одного обращения к журналу (порция записей).</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Срок чтения одного журнала целиком.</summary>
    public static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(20);

    public string Id => EventLogRules.CheckId;

    public CheckCategory Category => CheckCategory.EventLog;

    public Task<IReadOnlyList<CheckResult>> RunAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<CheckResult>>(() => Run(cancellationToken), cancellationToken);

    /// <summary>Чем закончилось чтение одного журнала.</summary>
    internal enum LogOutcome
    {
        Read,

        /// <summary>Журнал недоступен (нет доступа, служба журнала недоступна) — не сбой проверки.</summary>
        Unavailable,

        /// <summary>Журнал не прочитан в срок.</summary>
        TimedOut,
    }

    private IReadOnlyList<CheckResult> Run(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();

        // Записи журнала используются только после полного чтения: частично прочитанный журнал не оценивается.
        var (systemOutcome, systemEntries) = ReadLog(EventLogRules.SystemLog, cancellationToken);
        if (systemOutcome == LogOutcome.TimedOut)
        {
            // Основа оценки — журнал «Система»; без него проверка не выполнена, журнал «Приложение» не читаем.
            return Assemble([], systemOutcome, LogOutcome.Unavailable, now);
        }

        var (applicationOutcome, applicationEntries) = ReadLog(EventLogRules.ApplicationLog, cancellationToken);
        return Assemble([.. systemEntries, .. applicationEntries], systemOutcome, applicationOutcome, now);
    }

    private (LogOutcome Outcome, List<EventLogEntry> Entries) ReadLog(string log, CancellationToken cancellationToken)
    {
        try
        {
            return (LogOutcome.Read, ReadErrors(log, EventLogRules.WindowDays, cancellationToken));
        }
        catch (TimeoutException ex)
        {
            LogReadTimedOut(logger, ex, log);
            return (LogOutcome.TimedOut, []);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            LogReadFailed(logger, ex, log);
            return (LogOutcome.Unavailable, []);
        }
    }

    /// <summary>
    /// Итог проверки по результатам чтения двух журналов:
    /// <list type="bullet">
    /// <item>журнал «Система» не прочитан в срок — проверка не выполнена (<see cref="CheckResult.Failed"/>);</item>
    /// <item>журнал «Система» недоступен — только сведения о недоступности, без оценки;</item>
    /// <item>журнал «Приложение» недоступен или не прочитан в срок — информационно, оценка строится по журналу «Система».</item>
    /// </list>
    /// </summary>
    internal static IReadOnlyList<CheckResult> Assemble(
        IReadOnlyList<EventLogEntry> entries, LogOutcome system, LogOutcome application, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (system == LogOutcome.TimedOut)
        {
            return [CheckResult.Failed(EventLogRules.CheckId, CheckCategory.EventLog)];
        }

        var applicationNote = application == LogOutcome.Read ? [] : new[] { EventLogRules.Unavailable(EventLogRules.ApplicationLog) };
        if (system == LogOutcome.Unavailable)
        {
            return [EventLogRules.Unavailable(EventLogRules.SystemLog), .. applicationNote];
        }

        return [.. EventLogRules.Evaluate(entries, nowUtc), .. applicationNote];
    }

    private List<EventLogEntry> ReadErrors(string logName, int days, CancellationToken cancellationToken)
    {
        var milliseconds = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var xpath = string.Create(CultureInfo.InvariantCulture,
            $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {milliseconds}]]]");

        var query = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
        using var reader = new EventLogReader(query);

        return ReadEntries(
            timeout =>
            {
                using var record = reader.ReadEvent(timeout);
                if (record is null)
                {
                    return (false, null);
                }

                return (true, record.TimeCreated is { } created
                    ? new EventLogEntry(
                        logName,
                        record.ProviderName ?? string.Empty,
                        record.Id,
                        new DateTimeOffset(created.ToUniversalTime(), TimeSpan.Zero),
                        FirstProperty(record))
                    : null);
            },
            timeProvider,
            ReadTimeout,
            LogTimeout,
            MaxEntriesPerLog,
            cancellationToken);
    }

    /// <summary>
    /// Ограниченное по времени чтение записей журнала.
    /// </summary>
    /// <param name="readNext">
    /// Чтение следующей записи с указанным сроком: <c>(false, null)</c> — записей больше нет;
    /// <c>(true, null)</c> — запись без времени создания (пропускается).
    /// </param>
    /// <exception cref="TimeoutException">
    /// Журнал не прочитан полностью в срок: общий срок истёк или обращение вернуло пустой ответ только по истечении
    /// своего срока (это не конец журнала, а тайм-аут).
    /// </exception>
    internal static List<EventLogEntry> ReadEntries(
        Func<TimeSpan, (bool HasRecord, EventLogEntry? Entry)> readNext,
        TimeProvider timeProvider,
        TimeSpan readTimeout,
        TimeSpan logTimeout,
        int maxEntries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(readNext);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var result = new List<EventLogEntry>();
        var started = timeProvider.GetTimestamp();
        while (result.Count < maxEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var remaining = logTimeout - timeProvider.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"The event log was not read within {logTimeout.TotalSeconds} s.");
            }

            var wait = remaining < readTimeout ? remaining : readTimeout;
            var before = timeProvider.GetTimestamp();
            (bool HasRecord, EventLogEntry? Entry) next;
            try
            {
                next = readNext(wait);
            }
            catch (EventLogException ex) when (timeProvider.GetElapsedTime(before) >= wait)
            {
                // Ошибка пришла только по истечении срока обращения — это тайм-аут, а не недоступность журнала.
                throw new TimeoutException($"The event log did not respond within {wait.TotalSeconds} s.", ex);
            }

            var (hasRecord, entry) = next;
            if (!hasRecord)
            {
                if (timeProvider.GetElapsedTime(before) >= wait)
                {
                    throw new TimeoutException($"The event log did not respond within {wait.TotalSeconds} s.");
                }

                break; // Записей больше нет.
            }

            if (entry is not null)
            {
                result.Add(entry);
            }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event log {LogName} was not read within the time limit; it is reported as unavailable")]
    private static partial void LogReadTimedOut(ILogger logger, Exception exception, string logName);
}

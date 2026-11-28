using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Runtime.InteropServices;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Infrastructure.Diagnostics;

namespace PcDoctor.Infrastructure.Tests.Diagnostics;

/// <summary>Управляемое время для проверки сроков чтения (только отметки времени).</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>
/// Ограничения времени при обращении к журналу событий и WMI: без настоящих журналов и WMI —
/// цикл чтения проверяется на управляемом источнике записей.
/// </summary>
public class DiagnosticsTimeLimitTests
{
    private static readonly TimeSpan Read = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Log = TimeSpan.FromSeconds(20);

    private static EventLogEntry Entry(int id) =>
        new(EventLogRules.SystemLog, "disk", id, new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));

    /// <summary>Источник записей: по очереди выдаёт заданные ответы, сдвигая время на указанную длительность.</summary>
    private static Func<TimeSpan, (bool, EventLogEntry?)> Source(
        ManualTimeProvider time, List<TimeSpan> waits, params Func<TimeSpan, (TimeSpan Took, bool Has, EventLogEntry? Entry)>[] steps)
    {
        var index = 0;
        return wait =>
        {
            waits.Add(wait);
            var (took, has, entry) = steps[Math.Min(index++, steps.Length - 1)](wait);
            time.Advance(took);
            return (has, entry);
        };
    }

    [Fact]
    public void EventLog_ReadsUntilTheEnd_SkippingRecordsWithoutTime()
    {
        var time = new ManualTimeProvider();
        var waits = new List<TimeSpan>();
        var steps = new Func<TimeSpan, (TimeSpan, bool, EventLogEntry?)>[]
        {
            _ => (TimeSpan.FromMilliseconds(5), true, Entry(7)),
            _ => (TimeSpan.FromMilliseconds(5), true, null),
            _ => (TimeSpan.FromMilliseconds(5), true, Entry(11)),
            _ => (TimeSpan.FromMilliseconds(1), false, null),
        };

        var entries = EventLogCheck.ReadEntries(Source(time, waits, steps), time, Read, Log, 100, CancellationToken.None);

        Assert.Equal([7, 11], entries.Select(e => e.EventId));
        Assert.All(waits, w => Assert.Equal(Read, w)); // каждое обращение — с конечным сроком
    }

    [Fact]
    public void EventLog_EmptyAnswerOnlyAfterTheReadTimeout_IsATimeout_NotTheEndOfTheLog()
    {
        var time = new ManualTimeProvider();
        var steps = new Func<TimeSpan, (TimeSpan, bool, EventLogEntry?)>[]
        {
            _ => (TimeSpan.FromMilliseconds(5), true, Entry(7)),
            wait => (wait, false, null), // журнал не ответил за отведённый срок
        };

        Assert.Throws<TimeoutException>(() =>
            EventLogCheck.ReadEntries(Source(time, [], steps), time, Read, Log, 100, CancellationToken.None));
    }

    [Fact]
    public void EventLog_WholeLogLimit_StopsSlowReading_AndShortensTheLastWait()
    {
        var time = new ManualTimeProvider();
        var waits = new List<TimeSpan>();
        var steps = new Func<TimeSpan, (TimeSpan, bool, EventLogEntry?)>[]
        {
            _ => (TimeSpan.FromSeconds(6), true, Entry(7)), // каждая порция медленная, но в пределах своего срока
        };

        Assert.Throws<TimeoutException>(() =>
            EventLogCheck.ReadEntries(Source(time, waits, steps), time, Read, Log, 100, CancellationToken.None));

        // 0, 6, 12, 18 с — четыре обращения; последнее ограничено остатком общего срока (2 с), затем срок исчерпан.
        Assert.Equal([Read, Read, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2)], waits);
    }

    [Fact]
    public void EventLog_StopsAtTheEntryLimit()
    {
        var time = new ManualTimeProvider();
        var steps = new Func<TimeSpan, (TimeSpan, bool, EventLogEntry?)>[] { _ => (TimeSpan.Zero, true, Entry(7)) };

        var entries = EventLogCheck.ReadEntries(Source(time, [], steps), time, Read, Log, 3, CancellationToken.None);

        Assert.Equal(3, entries.Count);
    }

    [Fact]
    public void EventLog_Cancellation_StopsReading()
    {
        var time = new ManualTimeProvider();
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        (bool, EventLogEntry?) Next(TimeSpan wait)
        {
            if (++reads == 2)
            {
                cancellation.Cancel();
            }

            return (true, Entry(7));
        }

        Assert.Throws<OperationCanceledException>(() =>
            EventLogCheck.ReadEntries(Next, time, Read, Log, 100, cancellation.Token));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void EventLog_ReaderErrors_ArePropagated_SoTheLogIsReportedUnavailable()
    {
        var time = new ManualTimeProvider();

        Assert.Throws<EventLogException>(() =>
            EventLogCheck.ReadEntries(_ => throw new EventLogException("service unavailable"), time, Read, Log, 100, CancellationToken.None));
    }

    [Fact]
    public void EventLog_ReaderErrorOnlyAfterTheReadTimeout_IsATimeout()
    {
        var time = new ManualTimeProvider();
        (bool, EventLogEntry?) Next(TimeSpan wait)
        {
            time.Advance(wait); // журнал «молчал» весь срок, затем сообщил об ошибке
            throw new EventLogException("timeout");
        }

        var error = Assert.Throws<TimeoutException>(() =>
            EventLogCheck.ReadEntries(Next, time, Read, Log, 100, CancellationToken.None));
        Assert.IsType<EventLogException>(error.InnerException);
    }

    [Fact]
    public void EventLog_Limits_AreFinite_AndFitIntoTheCheckTimeout()
    {
        Assert.True(EventLogCheck.ReadTimeout > TimeSpan.Zero && EventLogCheck.ReadTimeout <= EventLogCheck.LogTimeout);
        // Два журнала читаются последовательно — вместе меньше срока проверки в службе диагностики (60 с).
        Assert.True(EventLogCheck.LogTimeout * 2 < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void Wmi_Queries_HaveAFiniteStepTimeout_AndForwardOnlyEnumeration()
    {
        var options = DriveHealthCheck.CreateQueryOptions();

        Assert.Equal(DriveHealthCheck.QueryTimeout, options.Timeout);
        Assert.True(options.Timeout > TimeSpan.Zero && options.Timeout < TimeSpan.FromSeconds(60));
        Assert.True(options.ReturnImmediately);
        Assert.False(options.Rewindable);
    }

#pragma warning disable CA2201 // COMException создаётся только как образец ошибки, которую возвращает WMI; не выбрасывается.
    public static TheoryData<Exception, string> WmiFailures => new()
    {
        { new UnauthorizedAccessException(), "NoAccess" },
        { new COMException("E_ACCESSDENIED", unchecked((int)0x80070005)), "NoAccess" },
        { new COMException("WBEM_E_ACCESS_DENIED", unchecked((int)0x80041003)), "NoAccess" },
        { new TimeoutException(), "TimedOut" },
        { new COMException("WBEM_E_TIMED_OUT", unchecked((int)0x80043001)), "TimedOut" },
        { new COMException("ERROR_TIMEOUT", unchecked((int)0x800705B4)), "TimedOut" },
        { new ManagementException("Not found"), "Failed" },
        { new COMException("RPC server unavailable", unchecked((int)0x800706BA)), "Failed" },
    };
#pragma warning restore CA2201

    [Theory]
    [MemberData(nameof(WmiFailures))]
    public void WmiFailures_AreClassified_AccessDeniedTimeoutOrOther(Exception failure, string expected)
    {
        var status = Enum.Parse<DriveHealthCheck.CountersStatus>(expected);

        Assert.Equal(status, DriveHealthCheck.ClassifyCountersFailure(failure));
        Assert.Equal(status == DriveHealthCheck.CountersStatus.NoAccess, DriveHealthCheck.IsAccessDenied(failure));
        Assert.Equal(status == DriveHealthCheck.CountersStatus.TimedOut, DriveHealthCheck.IsTimeout(failure));
    }

    [Fact]
    public void WmiTimeoutStatus_IsRecognised()
    {
        Assert.True(DriveHealthCheck.IsTimeoutStatus(ManagementStatus.Timedout));
        Assert.False(DriveHealthCheck.IsTimeoutStatus(ManagementStatus.AccessDenied));
        Assert.False(DriveHealthCheck.IsTimeoutStatus(ManagementStatus.NotFound));
    }

    public static TheoryData<Exception, bool> StorageFailures => new()
    {
        { new TimeoutException(), true },
        { new ManagementException("Not found"), false },
        { new UnauthorizedAccessException(), false },
    };

    [Theory]
    [MemberData(nameof(StorageFailures))]
    public void DriveStorageQuery_TimeoutIsNotCompleted_OtherUnavailabilityIsInformational(Exception failure, bool notCompleted)
    {
        var check = new DriveHealthCheck(Microsoft.Extensions.Logging.Abstractions.NullLogger<DriveHealthCheck>.Instance);

        var result = check.StorageFailureResult(failure);

        if (notCompleted)
        {
            Assert.True(CheckResult.IsFailed(result));
            Assert.Equal(Severity.Warning, result.Severity);
            Assert.Equal(CheckCategory.DriveHealth, result.Category);
        }
        else
        {
            Assert.Equal(DriveHealthRules.Unavailable(), result, CheckResultComparer.Instance);
            Assert.Equal(Severity.Info, result.Severity);
        }
    }

    [Fact]
    public void DriveCounters_Notes_FollowTheStatus()
    {
        var check = new DriveHealthCheck(Microsoft.Extensions.Logging.Abstractions.NullLogger<DriveHealthCheck>.Instance);

        // Только подтверждённый отказ в доступе (или пустой ответ) — «нужны права администратора».
        Assert.Equal("DriveCounters_NoAccess_Title", check.CountersNote(DriveHealthCheck.CountersStatus.NoAccess)!.TitleKey);

        // Тайм-аут — проверка выполнена не полностью, а не «нужны права».
        var timedOut = check.CountersNote(DriveHealthCheck.CountersStatus.TimedOut)!;
        Assert.True(CheckResult.IsFailed(timedOut));
        Assert.Equal(Severity.Warning, timedOut.Severity);

        // Другие сбои и полученные данные — без пояснения.
        Assert.Null(check.CountersNote(DriveHealthCheck.CountersStatus.Failed));
        Assert.Null(check.CountersNote(DriveHealthCheck.CountersStatus.Available));
    }

    [Fact]
    public void EventLog_SystemTimeout_IsNotCompleted()
    {
        var results = EventLogCheck.Assemble([Entry(7)], EventLogCheck.LogOutcome.TimedOut, EventLogCheck.LogOutcome.Read, Now);

        var result = Assert.Single(results);
        Assert.True(CheckResult.IsFailed(result));
        Assert.Equal(Severity.Warning, result.Severity);
        Assert.Equal(CheckCategory.EventLog, result.Category);
    }

    [Fact]
    public void EventLog_ApplicationTimeout_IsInformational_AndSystemIsStillEvaluated()
    {
        var results = EventLogCheck.Assemble([], EventLogCheck.LogOutcome.Read, EventLogCheck.LogOutcome.TimedOut, Now);

        Assert.Contains(results, r => r.TitleKey == "Events_Ok_Title" && r.Severity == Severity.Ok);
        var app = Assert.Single(results, r => r.TitleKey == "Events_Unavailable_Title");
        Assert.Equal(Severity.Info, app.Severity);
        Assert.Equal($"LogName_{EventLogRules.ApplicationLog}", app.Values[0].Text);
        Assert.DoesNotContain(results, CheckResult.IsFailed);
    }

    [Fact]
    public void EventLog_SystemUnavailableWithoutTimeout_IsInformational_WithoutAssessment()
    {
        var results = EventLogCheck.Assemble([], EventLogCheck.LogOutcome.Unavailable, EventLogCheck.LogOutcome.Unavailable, Now);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(Severity.Info, r.Severity));
        Assert.DoesNotContain(results, r => r.Severity == Severity.Ok); // без журнала «Система» — никакого «в норме»
        Assert.DoesNotContain(results, CheckResult.IsFailed);
    }

    [Fact]
    public void EventLog_BothRead_IsEvaluatedAsBefore()
    {
        var results = EventLogCheck.Assemble([Entry(7)], EventLogCheck.LogOutcome.Read, EventLogCheck.LogOutcome.Read, Now);

        Assert.Contains(results, r => r.TitleKey == "Events_DiskErrors_Title" && r.Severity == Severity.Critical);
        Assert.DoesNotContain(results, r => r.TitleKey == "Events_Unavailable_Title");
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 27, 13, 0, 0, TimeSpan.Zero);

    /// <summary>Сравнение результатов по содержимому (Values — список, record сравнивает его по ссылке).</summary>
    private sealed class CheckResultComparer : IEqualityComparer<CheckResult>
    {
        public static readonly CheckResultComparer Instance = new();

        public bool Equals(CheckResult? x, CheckResult? y) =>
            x is not null && y is not null
            && x.CheckId == y.CheckId && x.Category == y.Category && x.Severity == y.Severity
            && x.TitleKey == y.TitleKey && x.DetailKey == y.DetailKey && x.Values.SequenceEqual(y.Values);

        public int GetHashCode(CheckResult obj) => HashCode.Combine(obj.CheckId, obj.TitleKey);
    }
}

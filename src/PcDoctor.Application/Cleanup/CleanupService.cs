using System.Text.Json;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Application.Cleanup;

public interface ICleanupService
{
    /// <summary>Последний актуальный план; <c>null</c> — анализа не было или план использован.</summary>
    CleanupPlan? LastPlan { get; }

    bool IsBusy { get; }

    /// <summary>План изменился (новый анализ или очистка). Может прийти из фонового потока.</summary>
    event EventHandler? PlanChanged;

    /// <summary>Анализ — только чтение. Повторный вызов во время анализа возвращает ту же задачу.</summary>
    Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Удаляет только файлы подтверждённого плана после повторной проверки каждого.</summary>
    /// <exception cref="CleanupPlanExpiredException">План устарел или заменён — нужен новый анализ.</exception>
    Task<CleanupResult> ExecuteAsync(CleanupRequest request, IProgress<CleanupProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Очистка: анализ → подтверждённый запрос → проверка каждого файла непосредственно
/// перед удалением → удаление → журнал действий.
/// </summary>
public sealed partial class CleanupService(
    ICleanupScanner scanner,
    CleanupItemVerifier verifier,
    IEnumerable<IFileRemover> removers,
    IAuditLog auditLog,
    TimeProvider timeProvider,
    ILogger<CleanupService> logger) : ICleanupService
{
    /// <summary>Файлы проверяются и удаляются небольшими порциями — между проверкой и удалением проходят миллисекунды.</summary>
    public const int BatchSize = 25;

    private readonly IReadOnlyList<IFileRemover> _removers = [.. removers];
    private readonly Lock _gate = new();
    private Task<CleanupPlan>? _scan;
    private bool _executing;

    public CleanupPlan? LastPlan { get; private set; }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _executing || _scan is { IsCompleted: false };
            }
        }
    }

    public event EventHandler? PlanChanged;

    public Task<CleanupPlan> ScanAsync(IProgress<CleanupCategory>? progress = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_executing)
            {
                throw new InvalidOperationException("Cleanup is in progress.");
            }

            if (_scan is { IsCompleted: false })
            {
                return _scan;
            }

            _scan = ScanCoreAsync(progress, cancellationToken);
            return _scan;
        }
    }

    public async Task<CleanupResult> ExecuteAsync(
        CleanupRequest request, IProgress<CleanupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (_executing || _scan is { IsCompleted: false })
            {
                throw new InvalidOperationException("Another cleanup operation is in progress.");
            }

            // Удалять можно только по последнему актуальному плану.
            if (LastPlan is null || LastPlan.Id != request.Plan.Id || request.Plan.IsExpired(timeProvider.GetUtcNow()))
            {
                throw new CleanupPlanExpiredException();
            }

            if (request.Method == DeletionMethod.Permanent && !request.PermanentDeletionConfirmed)
            {
                throw new InvalidOperationException("Permanent deletion requires explicit confirmation.");
            }

            _executing = true;
        }

        try
        {
            return await Task.Run(() => ExecuteCoreAsync(request, progress, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _executing = false;
                LastPlan = null; // После очистки план использован — нужен новый анализ.
            }

            PlanChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<CleanupPlan> ScanCoreAsync(IProgress<CleanupCategory>? progress, CancellationToken cancellationToken)
    {
        var plan = await scanner.ScanAsync(progress, cancellationToken).ConfigureAwait(false);
        LastPlan = plan;
        PlanChanged?.Invoke(this, EventArgs.Empty);
        return plan;
    }

    private async Task<CleanupResult> ExecuteCoreAsync(
        CleanupRequest request, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        var remover = _removers.Single(r => r.Method == request.Method);
        var started = timeProvider.GetUtcNow();
        var selected = request.Plan.Categories
            .Where(c => request.Categories.Contains(c.Category) && c.IsSelectable)
            .ToList();
        var total = selected.Sum(c => c.Items.Count);

        var skipped = new List<SkippedItem>();
        int processed = 0, removedCount = 0;
        long removedBytes = 0;
        var cancelled = false;

        foreach (var category in selected)
        {
            int categoryRemoved = 0;
            long categoryBytes = 0;
            var categorySkipped = new List<SkippedItem>();

            foreach (var batch in category.Items.Chunk(BatchSize))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                // Проверка непосредственно перед удалением.
                var verified = new List<CleanupItem>(batch.Length);
                foreach (var item in batch)
                {
                    if (verifier.Verify(item) is { } reason)
                    {
                        categorySkipped.Add(new SkippedItem(item.Path, item.Size, reason));
                    }
                    else
                    {
                        verified.Add(item);
                    }
                }

                if (verified.Count > 0)
                {
                    foreach (var outcome in remover.Remove(verified))
                    {
                        if (outcome.Removed)
                        {
                            categoryRemoved++;
                            categoryBytes += outcome.Item.Size;
                        }
                        else
                        {
                            categorySkipped.Add(new SkippedItem(outcome.Item.Path, outcome.Item.Size, outcome.Failure!.Value));
                        }
                    }
                }

                processed += batch.Length;
                progress?.Report(new CleanupProgress(processed, total));
            }

            removedCount += categoryRemoved;
            removedBytes += categoryBytes;
            skipped.AddRange(categorySkipped);
            await WriteAuditAsync(request.Method, category.Category, categoryRemoved, categoryBytes, categorySkipped, cancelled).ConfigureAwait(false);

            if (cancelled)
            {
                break;
            }
        }

        var result = new CleanupResult(request.Method, removedCount, removedBytes, skipped, cancelled, started, timeProvider.GetUtcNow());
        LogCompleted(logger, request.Method, removedCount, removedBytes, skipped.Count, cancelled);
        return result;
    }

    private async Task WriteAuditAsync(
        DeletionMethod method, CleanupCategory category, int removed, long bytes, List<SkippedItem> skipped, bool cancelled)
    {
        var details = JsonSerializer.Serialize(new
        {
            removed,
            bytes,
            skipped = skipped.GroupBy(s => s.Reason).ToDictionary(g => g.Key.ToString(), g => g.Count()),
        });

        try
        {
            await auditLog.WriteAsync(new AuditEntry(
                "Cleanup",
                method == DeletionMethod.RecycleBin ? "MoveToRecycleBin" : "DeletePermanently",
                category.ToString(),
                cancelled ? "Cancelled" : "Completed",
                details)).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Ошибка записи журнала не должна скрывать результат уже выполненной очистки.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAuditFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleanup ({Method}) completed: removed {Count} files, {Bytes} bytes; skipped {Skipped}; cancelled {Cancelled}")]
    private static partial void LogCompleted(ILogger logger, DeletionMethod method, int count, long bytes, int skipped, bool cancelled);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to write cleanup audit entry")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception);
}

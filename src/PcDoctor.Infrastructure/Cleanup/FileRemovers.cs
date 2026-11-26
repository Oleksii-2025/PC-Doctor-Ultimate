using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using PcDoctor.Core.Cleanup;
using static PcDoctor.Infrastructure.Native.FileNativeMethods;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Перемещение файлов в Корзину через Windows Shell (SHFileOperation с FOF_ALLOWUNDO).
/// <list type="bullet">
/// <item>Если Корзина на диске отключена — файл пропускается (не удаляется безвозвратно).</item>
/// <item>Если файл больше максимального размера Корзины — пропускается.</item>
/// <item>FOF_WANTNUKEWARNING: если Windows всё же не сможет поместить файл в Корзину,
/// она спросит пользователя, а не удалит его молча.</item>
/// </list>
/// Файлы обрабатываются по одному: так результат каждого файла известен точно, а интервал
/// между проверкой файла и его перемещением минимален.
/// </summary>
public sealed partial class RecycleBinFileRemover(ILogger<RecycleBinFileRemover> logger) : IFileRemover
{
    private const string BitBucketVolumeKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";

    public DeletionMethod Method => DeletionMethod.RecycleBin;

    public IReadOnlyList<RemovalOutcome> Remove(IReadOnlyList<CleanupItem> verifiedItems)
    {
        ArgumentNullException.ThrowIfNull(verifiedItems);
        var outcomes = new List<RemovalOutcome>(verifiedItems.Count);
        var volumeSettings = new Dictionary<string, (bool Enabled, long? MaxBytes)>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in verifiedItems)
        {
            if (!Environment.Is64BitProcess)
            {
                outcomes.Add(new RemovalOutcome(item, SkipReason.RecycleBinUnavailable));
                continue;
            }

            var volume = GetVolumeGuid(item.Path) ?? string.Empty;
            if (!volumeSettings.TryGetValue(volume, out var settings))
            {
                settings = ReadRecycleBinSettings(volume);
                volumeSettings[volume] = settings;
            }

            if (!settings.Enabled)
            {
                outcomes.Add(new RemovalOutcome(item, SkipReason.RecycleBinUnavailable));
                continue;
            }

            if (settings.MaxBytes is { } max && item.Size > max)
            {
                outcomes.Add(new RemovalOutcome(item, SkipReason.TooLargeForRecycleBin));
                continue;
            }

            outcomes.Add(new RemovalOutcome(item, MoveToRecycleBin(item.Path)));
        }

        return outcomes;
    }

    private SkipReason? MoveToRecycleBin(string path)
    {
        // Список путей для SHFileOperation завершается двойным нулём.
        var from = Marshal.StringToHGlobalUni(path + "\0\0");
        try
        {
            var operation = new ShFileOpStruct
            {
                Func = FoDelete,
                From = from,
                Flags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning),
            };

            var result = ShFileOperation(ref operation);
            if (result == 0 && operation.AnyOperationsAborted == 0 && !File.Exists(path))
            {
                return null;
            }

            LogRecycleFailed(logger, result);
            return File.Exists(path) ? SkipReason.InUse : SkipReason.Failed;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    /// <summary>Настройки Корзины тома: включена ли и максимальный размер.</summary>
    private static (bool Enabled, long? MaxBytes) ReadRecycleBinSettings(string volumeGuid)
    {
        if (string.IsNullOrEmpty(volumeGuid))
        {
            return (true, null); // Нет сведений — полагаемся на FOF_WANTNUKEWARNING.
        }

        using var key = Registry.CurrentUser.OpenSubKey($@"{BitBucketVolumeKey}\{volumeGuid}", writable: false);
        if (key is null)
        {
            return (true, null);
        }

        var nuke = key.GetValue("NukeOnDelete") is int n && n != 0;
        long? maxBytes = key.GetValue("MaxCapacity") is int megabytes && megabytes > 0
            ? megabytes * 1024L * 1024L
            : null;
        return (!nuke, maxBytes);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "SHFileOperation did not move a file to the Recycle Bin (code {Code})")]
    private static partial void LogRecycleFailed(ILogger logger, int code);
}

/// <summary>
/// Безвозвратное удаление — только по отдельному явному согласию пользователя.
/// Файл открывается без перехода по ссылкам, его идентичность сверяется ещё раз
/// по открытому дескриптору, и удаляется именно этот открытый файл — подменить его
/// между проверкой и удалением невозможно.
/// </summary>
public sealed class PermanentFileRemover : IFileRemover
{
    public DeletionMethod Method => DeletionMethod.Permanent;

    public IReadOnlyList<RemovalOutcome> Remove(IReadOnlyList<CleanupItem> verifiedItems)
    {
        ArgumentNullException.ThrowIfNull(verifiedItems);
        return [.. verifiedItems.Select(item => new RemovalOutcome(item, DeleteByHandle(item)))];
    }

    private static SkipReason? DeleteByHandle(CleanupItem item)
    {
        using var handle = CreateFile(item.Path, FileReadAttributes | Delete, FileShareReadWriteDelete, IntPtr.Zero,
            OpenExisting, FileFlagOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return WindowsFileSystemInspector.MapError(Marshal.GetLastPInvokeError()) switch
            {
                ProbeStatus.NotFound => SkipReason.Missing,
                ProbeStatus.InUse => SkipReason.InUse,
                _ => SkipReason.AccessDenied,
            };
        }

        var probe = WindowsFileSystemInspector.ReadIdentity(handle);
        if (probe.Status == ProbeStatus.ReparsePoint)
        {
            return SkipReason.Link;
        }

        if (probe.Identity is not { } identity || identity != item.Identity)
        {
            return SkipReason.Changed;
        }

        if (identity.LinkCount > 1)
        {
            return SkipReason.MultipleLinks;
        }

        return MarkForDeletion(handle) ? null : SkipReason.AccessDenied;
    }
}

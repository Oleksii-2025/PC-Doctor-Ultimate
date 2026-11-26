using System.Runtime.InteropServices;
using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure.Native;
using static PcDoctor.Infrastructure.Native.FileNativeMethods;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Сведения о файлах через Win32 API. Файл открывается с флагом FILE_FLAG_OPEN_REPARSE_POINT,
/// поэтому для ссылок и junction-точек читаются сведения о самой ссылке, а не о её цели.
/// </summary>
public sealed class WindowsFileSystemInspector : IFileSystemInspector
{
    public FileProbe Probe(string path, bool checkDeletable)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Для проверки «можно ли удалить» запрашиваем право DELETE: если файл открыт другой
        // программой без разрешения на удаление, Windows вернёт ошибку совместного доступа.
        // Сам файл при этом не изменяется.
        var access = checkDeletable ? FileReadAttributes | Delete : FileReadAttributes;
        using var handle = CreateFile(path, access, FileShareReadWriteDelete, IntPtr.Zero, OpenExisting,
            FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return new FileProbe(MapError(Marshal.GetLastPInvokeError()));
        }

        return ReadIdentity(handle);
    }

    public bool PathContainsReparsePoint(string root, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var rootFull = Path.TrimEndingDirectorySeparator(root);
        var directory = Path.GetDirectoryName(path);
        var insideRoot = directory is not null
            && (string.Equals(directory, rootFull, StringComparison.OrdinalIgnoreCase)
                || directory.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (!insideRoot)
        {
            return true; // Файл вне корня — считаем небезопасным.
        }

        // Проверяем каждую папку от корня (включительно) вниз до папки файла.
        var current = rootFull;
        if (IsReparseOrMissing(current))
        {
            return true;
        }

        var relative = directory!.Length > rootFull.Length ? directory[(rootFull.Length + 1)..] : string.Empty;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (IsReparseOrMissing(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Идентичность файла по открытому дескриптору.</summary>
    internal static FileProbe ReadIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
        {
            return new FileProbe(MapError(Marshal.GetLastPInvokeError()));
        }

        if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
        {
            return new FileProbe(ProbeStatus.ReparsePoint);
        }

        if ((info.FileAttributes & FileAttributeDirectory) != 0)
        {
            return new FileProbe(ProbeStatus.NotAFile);
        }

        var identity = new FileIdentity(
            info.VolumeSerialNumber,
            ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow,
            (long)(((ulong)info.FileSizeHigh << 32) | info.FileSizeLow),
            DateTime.FromFileTimeUtc(info.CreationTime).Ticks,
            DateTime.FromFileTimeUtc(info.LastWriteTime).Ticks,
            info.NumberOfLinks);

        return new FileProbe(ProbeStatus.Ok, identity);
    }

    internal static ProbeStatus MapError(int error) => error switch
    {
        ErrorFileNotFound or ErrorPathNotFound or ErrorInvalidName => ProbeStatus.NotFound,
        ErrorAccessDenied => ProbeStatus.AccessDenied,
        ErrorSharingViolation or ErrorLockViolation => ProbeStatus.InUse,
        _ => ProbeStatus.AccessDenied,
    };

    private static bool IsReparseOrMissing(string directory)
    {
        var attributes = GetFileAttributes(directory);
        return attributes == InvalidFileAttributes
            || (attributes & FileAttributeReparsePoint) != 0
            || (attributes & FileAttributeDirectory) == 0;
    }
}

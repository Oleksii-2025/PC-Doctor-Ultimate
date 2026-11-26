using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcDoctor.Infrastructure.Native;

/// <summary>
/// Win32 API для безопасной работы с файлами при очистке:
/// чтение идентичности файла без перехода по ссылкам, удаление через дескриптор,
/// перемещение в Корзину и сведения о Корзине.
/// </summary>
internal static partial class FileNativeMethods
{
    public const uint FileReadAttributes = 0x0080;
    public const uint Delete = 0x00010000;
    public const uint FileShareReadWriteDelete = 0x1 | 0x2 | 0x4;
    public const uint OpenExisting = 3;
    public const uint FileFlagOpenReparsePoint = 0x00200000;
    public const uint FileFlagBackupSemantics = 0x02000000;

    public const uint FileAttributeDirectory = 0x10;
    public const uint FileAttributeReparsePoint = 0x400;

    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;
    public const int ErrorAccessDenied = 5;
    public const int ErrorSharingViolation = 32;
    public const int ErrorLockViolation = 33;
    public const int ErrorInvalidName = 123;

    private const int FileDispositionInfoClass = 4;

    // FILETIME — два DWORD с выравниванием 4, поэтому Pack = 4 (иначе long сместится на 8).
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public IntPtr From;
        public IntPtr To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public IntPtr ProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ShQueryRecycleBinInfo
    {
        public uint Size;
        public long SizeBytes;
        public long NumItems;
    }

    public const uint FoDelete = 3;
    public const ushort FofSilent = 0x0004;
    public const ushort FofNoConfirmation = 0x0010;
    public const ushort FofAllowUndo = 0x0040;
    public const ushort FofNoErrorUi = 0x0400;

    /// <summary>
    /// Если Windows не сможет поместить файл в Корзину, она спросит пользователя,
    /// а не удалит файл безвозвратно молча.
    /// </summary>
    public const ushort FofWantNukeWarning = 0x4000;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial uint GetFileAttributes(string fileName);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string fileName, [Out] char[] volumePath, uint bufferLength);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint bufferLength);

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int ShFileOperation(ref ShFileOpStruct operation);

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int ShQueryRecycleBin(string? rootPath, ref ShQueryRecycleBinInfo info);

    public const uint InvalidFileAttributes = 0xFFFFFFFF;

    /// <summary>Помечает открытый файл на удаление; файл удаляется при закрытии дескриптора.</summary>
    internal static bool MarkForDeletion(SafeFileHandle file)
    {
        byte deleteFile = 1;
        return SetFileInformationByHandle(file, FileDispositionInfoClass, ref deleteFile, 1);
    }

    /// <summary>GUID тома вида «{…}» для пути — нужен для настроек Корзины этого диска.</summary>
    internal static string? GetVolumeGuid(string path)
    {
        var mount = new char[1024];
        if (!GetVolumePathName(path, mount, (uint)mount.Length))
        {
            return null;
        }

        var name = new char[1024];
        if (!GetVolumeNameForVolumeMountPoint(new string(mount).TrimEnd('\0'), name, (uint)name.Length))
        {
            return null;
        }

        // \\?\Volume{GUID}\ → {GUID}
        var volume = new string(name).TrimEnd('\0');
        var start = volume.IndexOf('{', StringComparison.Ordinal);
        var end = volume.IndexOf('}', StringComparison.Ordinal);
        return start >= 0 && end > start ? volume[start..(end + 1)] : null;
    }
}

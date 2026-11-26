using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace PcDoctor.Infrastructure.Startup;

/// <summary>
/// Чтение ярлыков (.lnk) через Windows Shell (IShellLinkW). Ярлык только читается:
/// не запускается и не «исправляется» (метод Resolve не вызывается).
/// </summary>
public static class ShellLinkReader
{
    private const int MaxPath = 32768;
    private const uint SlgpRawPath = 0x4;
    private const int StgmRead = 0;

    /// <returns>Цель и аргументы; <c>null</c>, если ярлык повреждён или не указывает на файл.</returns>
    public static (string Target, string Arguments)? Read(string shortcutPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(shortcutPath);
        object? link = null;
        try
        {
            link = new ShellLinkCoClass();
            ((IPersistFile)link).Load(shortcutPath, StgmRead);
            var shellLink = (IShellLinkW)link;

            var target = new StringBuilder(MaxPath);
            shellLink.GetPath(target, target.Capacity, IntPtr.Zero, SlgpRawPath);
            var arguments = new StringBuilder(MaxPath);
            shellLink.GetArguments(arguments, arguments.Capacity);

            var targetPath = Environment.ExpandEnvironmentVariables(target.ToString());
            return string.IsNullOrWhiteSpace(targetPath) ? null : (targetPath, arguments.ToString());
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or FileNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (link is not null)
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
    }

    /// <summary>Создание ярлыка — используется только тестами (во временной папке).</summary>
    internal static void Create(string shortcutPath, string target, string arguments)
    {
        object link = new ShellLinkCoClass();
        try
        {
            var shellLink = (IShellLinkW)link;
            shellLink.SetPath(target);
            shellLink.SetArguments(arguments);
            ((IPersistFile)link).Save(shortcutPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);

        void GetIDList(out IntPtr idList);

        void SetIDList(IntPtr idList);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int maxPath);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int maxPath);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int showCmd);

        void SetShowCmd(int showCmd);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int icon);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);

        void Resolve(IntPtr hwnd, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}

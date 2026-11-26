using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcDoctor.Infrastructure.Tests.Cleanup;

/// <summary>Создание тестовых файлов, ссылок и junction-точек во временной папке теста.</summary>
internal static class TestFileSystem
{
    public static readonly DateTime OldTime = DateTime.UtcNow.AddDays(-3);

    public static string CreateOldFile(string path, int size = 64)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        MakeOld(path);
        return path;
    }

    public static void MakeOld(string path)
    {
        File.SetCreationTimeUtc(path, OldTime);
        File.SetLastWriteTimeUtc(path, OldTime);
    }

    /// <summary>Junction-точка (не требует прав администратора). Повторяется при сбое запуска cmd.</summary>
    public static void CreateJunction(string link, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (RunCmd($"mklink /J \"{link}\" \"{target}\"") && Directory.Exists(link))
            {
                return;
            }

            if (attempt == 3)
            {
                throw new InvalidOperationException($"Could not create junction {link}");
            }
        }
    }

    /// <summary>Жёсткая ссылка на файл (не требует прав администратора).</summary>
    public static void CreateHardLink(string link, string target)
    {
        if (!NativeMethods.CreateHardLink(link, target, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>Удаляет junction-точку как ссылку, не трогая папку, на которую она указывает.</summary>
    public static void RemoveJunction(string link)
    {
        if (Directory.Exists(link))
        {
            Directory.Delete(link, recursive: false);
        }
    }

    private static bool RunCmd(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {arguments}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
    }
}

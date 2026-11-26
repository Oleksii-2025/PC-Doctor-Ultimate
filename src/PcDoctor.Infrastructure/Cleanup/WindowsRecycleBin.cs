using System.Diagnostics;
using PcDoctor.Core.Cleanup;
using static PcDoctor.Infrastructure.Native.FileNativeMethods;

namespace PcDoctor.Infrastructure.Cleanup;

/// <summary>
/// Сведения о Корзине и её открытие в Проводнике. Очистка Корзины намеренно не реализована.
/// </summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    public RecycleBinInfo? Query()
    {
        var info = new ShQueryRecycleBinInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<ShQueryRecycleBinInfo>() };
        return ShQueryRecycleBin(null, ref info) == 0 ? new RecycleBinInfo(info.SizeBytes, info.NumItems) : null;
    }

    public void Open()
    {
        using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
    }
}

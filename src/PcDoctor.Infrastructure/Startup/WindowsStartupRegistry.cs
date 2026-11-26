using Microsoft.Win32;
using PcDoctor.Core.Startup;
using CoreKind = PcDoctor.Core.Startup.RegistryValueKind;
using Win32Kind = Microsoft.Win32.RegistryValueKind;

namespace PcDoctor.Infrastructure.Startup;

/// <summary>
/// Реестр через Microsoft.Win32 в 64-разрядном представлении (без перенаправления WOW64).
/// Только чтение значений, проверка прав и запись двоичного значения; удаление не реализовано.
/// </summary>
public sealed class WindowsStartupRegistry : IStartupRegistry
{
    public IReadOnlyList<RegistryValue>? ReadValues(RegistryLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        using var root = OpenRoot(location.Root);
        using var key = root.OpenSubKey(location.SubKey, writable: false);
        if (key is null)
        {
            return null;
        }

        var values = new List<RegistryValue>();
        foreach (var name in key.GetValueNames())
        {
            var kind = key.GetValueKind(name);
            // Команды читаем как записаны (без раскрытия %переменных%), раскрываем при разборе.
            var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            values.Add(new RegistryValue(name, MapKind(kind), data));
        }

        return values;
    }

    public bool CanWrite(RegistryLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        try
        {
            using var root = OpenRoot(location.Root);

            // Раздел может ещё не существовать — тогда проверяем ближайший существующий родитель
            // (право создать в нём подраздел). Ничего не создаётся и не изменяется.
            var subKey = location.SubKey;
            while (true)
            {
                using var readable = root.OpenSubKey(subKey, writable: false);
                if (readable is not null)
                {
                    using var writable = root.OpenSubKey(subKey, writable: true);
                    return writable is not null;
                }

                var separator = subKey.LastIndexOf('\\');
                if (separator <= 0)
                {
                    return false;
                }

                subKey = subKey[..separator];
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void WriteBinary(RegistryLocation location, string name, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            using var root = OpenRoot(location.Root);
            using var key = root.CreateSubKey(location.SubKey, writable: true);
            key.SetValue(name, data, Win32Kind.Binary);
        }
        catch (System.Security.SecurityException ex)
        {
            throw new UnauthorizedAccessException(ex.Message, ex);
        }
    }

    private static RegistryKey OpenRoot(RegistryRoot root) =>
        RegistryKey.OpenBaseKey(root == RegistryRoot.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);

    private static CoreKind MapKind(Win32Kind kind) => kind switch
    {
        Win32Kind.String => CoreKind.Text,
        Win32Kind.ExpandString => CoreKind.ExpandText,
        Win32Kind.Binary => CoreKind.Binary,
        _ => CoreKind.Other,
    };
}

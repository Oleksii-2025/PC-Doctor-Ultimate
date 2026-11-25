namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Расположение данных приложения на диске.
/// </summary>
public interface IAppPaths
{
    /// <summary>Корневая папка данных, например %LocalAppData%\PcDoctorUltimate.</summary>
    string RootDirectory { get; }

    string LogsDirectory { get; }

    string DatabasePath { get; }
}

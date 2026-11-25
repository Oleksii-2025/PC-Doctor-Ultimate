namespace PcDoctor.Core.Abstractions;

/// <summary>
/// Хранилище пользовательских настроек «ключ — значение».
/// </summary>
public interface ISettingsStore
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}

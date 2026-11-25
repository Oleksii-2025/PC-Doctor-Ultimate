namespace PcDoctor.Infrastructure.Tests;

/// <summary>
/// Уникальная временная папка для теста. Удаляется после теста — только она сама.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PcDoctorTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        // SQLite держит пул соединений — освобождаем файлы перед удалением.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Временная папка ОС; не критично, если не удалилась.
        }
    }
}

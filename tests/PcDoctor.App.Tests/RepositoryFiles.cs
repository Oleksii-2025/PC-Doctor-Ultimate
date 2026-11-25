namespace PcDoctor.App.Tests;

/// <summary>Доступ к исходным файлам репозитория из тестов.</summary>
internal static class RepositoryFiles
{
    public static string Root { get; } = FindRoot();

    public static string AppProjectDirectory => Path.Combine(Root, "src", "PcDoctor.App");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PcDoctor.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (PcDoctor.slnx) not found.");
    }
}

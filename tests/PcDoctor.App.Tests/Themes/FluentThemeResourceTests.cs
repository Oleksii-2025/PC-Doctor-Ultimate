using System.Text.RegularExpressions;
using System.Windows;

namespace PcDoctor.App.Tests.Themes;

/// <summary>
/// Каждая DynamicResource в разметке приложения должна существовать во Fluent-теме WPF
/// (в светлом и тёмном вариантах) или в собственных ресурсах приложения.
/// Иначе элемент молча останется без цвета.
/// </summary>
public partial class FluentThemeResourceTests
{
    public static TheoryData<string> FluentDictionaries => new()
    {
        "pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml",
        "pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml",
    };

    [Theory]
    [MemberData(nameof(FluentDictionaries))]
    public void AllDynamicResourceKeys_ExistInFluentTheme(string dictionaryUri)
    {
        var usedKeys = Directory
            .EnumerateFiles(RepositoryFiles.AppProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .SelectMany(f => DynamicResourceRegex().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet();

        var missing = RunOnSta(() =>
        {
            EnsurePackUriSchemeRegistered();
            var theme = new ResourceDictionary { Source = new Uri(dictionaryUri, UriKind.Absolute) };
            return usedKeys.Where(key => !ContainsKey(theme, key)).OrderBy(k => k).ToList();
        });

        Assert.True(missing.Count == 0, $"Missing in {dictionaryUri}: {string.Join(", ", missing)}");
    }

    private static bool ContainsKey(ResourceDictionary dictionary, string key) =>
        dictionary.Contains(key) || dictionary.MergedDictionaries.Any(d => ContainsKey(d, key));

    private static void EnsurePackUriSchemeRegistered()
    {
        // Регистрирует схему pack:// без запуска приложения.
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        if (System.Windows.Application.Current is null)
        {
            _ = new System.Windows.Application();
        }
    }

    private static T RunOnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
#pragma warning disable CA1031 // Исключение переносится в поток теста.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new InvalidOperationException("STA action failed", error);
        }

        return result;
    }

    [GeneratedRegex(@"\{DynamicResource\s+([A-Za-z0-9_]+)\}")]
    private static partial Regex DynamicResourceRegex();
}

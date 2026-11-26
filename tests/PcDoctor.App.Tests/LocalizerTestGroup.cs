namespace PcDoctor.App.Tests;

/// <summary>
/// Тесты, меняющие язык общего <see cref="PcDoctor.App.Localization.Localizer.Instance"/>,
/// выполняются последовательно, чтобы не мешать друг другу.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalizerTestGroup
{
    public const string Name = "Localizer";
}

using System.Windows.Data;
using System.Windows.Markup;

namespace PcDoctor.App.Localization;

/// <summary>
/// Локализованная строка в XAML: <c>Text="{l:Loc Nav_Dashboard}"</c>.
/// Возвращает привязку, поэтому текст обновляется при смене языка без перезапуска.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}

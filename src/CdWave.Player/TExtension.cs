using System.Windows.Markup;
using CdWave.Core.Localization;

namespace CdWave.Player;

/// <summary>Un testo della lingua in uso nello XAML: <c>Header="{local:T menu.file}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Key);
}

using Microsoft.UI.Xaml.Markup;
using LocalTypeless.Core;

namespace LocalTypeless;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => L10n.Get(Key);
}

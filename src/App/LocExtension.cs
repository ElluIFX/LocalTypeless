using Microsoft.UI.Xaml.Markup;
using OpenTypeless.Core;

namespace OpenTypeless;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => L10n.Get(Key);
}

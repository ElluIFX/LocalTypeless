using System.Globalization;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace LocalTypeless;

[MarkupExtensionReturnType(ReturnType = typeof(FontFamily))]
public sealed class HeadingFontExtension : MarkupExtension
{
    protected override object ProvideValue() => new FontFamily(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "Microsoft YaHei UI" : "Segoe UI Variable");
}

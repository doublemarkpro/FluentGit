using Microsoft.UI.Xaml.Markup;

namespace FluentGit;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class TranslateExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    protected override object ProvideValue() => L.Text(Key);
}
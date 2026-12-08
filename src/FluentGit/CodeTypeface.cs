using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace FluentGit;

[Bindable]
public sealed class CodeTypeface : DependencyObject
{
    internal static readonly CodeTypeface FileTree = new(), History = new(), Interface = new();
    internal const int MinSize = 8, MaxSize = 48;
    public static readonly DependencyProperty FamilyProperty = DependencyProperty.Register(nameof(Family), typeof(FontFamily), typeof(CodeTypeface), new PropertyMetadata(null));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(CodeTypeface), new PropertyMetadata(12d));
    public static readonly DependencyProperty GutterWidthProperty = DependencyProperty.Register(nameof(GutterWidth), typeof(double), typeof(CodeTypeface), new PropertyMetadata(34d));
    public FontFamily Family => (FontFamily)GetValue(FamilyProperty);
    public double Size => (double)GetValue(SizeProperty);
    public double GutterWidth => (double)GetValue(GutterWidthProperty);
    public static readonly DependencyProperty HeaderHeightProperty = DependencyProperty.Register(nameof(HeaderHeight), typeof(double), typeof(CodeTypeface), new PropertyMetadata(32d));
    public double HeaderHeight => (double)GetValue(HeaderHeightProperty);

    internal static void Apply(ClientSettings settings)
    {
        Interface.Set(settings.InterfaceFontFamily, Math.Clamp(settings.InterfaceFontSize, UiText.MinSize, UiText.MaxSize), "Segoe UI Variable, Segoe UI", 14);
        var resources = Application.Current.Resources;
        resources["ContentControlThemeFontFamily"] = Interface.Family;
        resources["ControlContentThemeFontSize"] = Interface.Size;
        // Reserve the same text line, padding and border as the history search box on every page.
        var line = new TextBlock { FontFamily = Interface.Family, FontSize = Interface.Size,
            Text = L.Text("搜索说明、作者、路径或哈希") };
        line.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var padding = (Thickness)resources["TextControlThemePadding"];
        var border = (Thickness)resources["TextControlBorderThemeThickness"];
        Interface.SetValue(HeaderHeightProperty,
            Math.Max(32, Math.Ceiling(line.DesiredSize.Height + padding.Top + padding.Bottom + border.Top + border.Bottom)));
        FileTree.Set(settings.TreeFontFamily, settings.TreeFontSize, "Cascadia Mono, Consolas", 13);
        History.Set(settings.DiffFontFamily, settings.DiffFontSize, "Consolas", 12);
    }

    private void Set(string? family, double size, string defaultFamily, double defaultSize)
    {
        string name = string.IsNullOrWhiteSpace(family) ? defaultFamily : family.Trim();
        if (Family?.Source != name) SetValue(FamilyProperty, new FontFamily(name));
        size = double.IsFinite(size) ? Math.Clamp(size, MinSize, MaxSize) : defaultSize;
        SetValue(SizeProperty, size);
        SetValue(GutterWidthProperty, Math.Ceiling(size * 2.8));
    }

    internal void BindTo(TextBlock text)
    {
        text.SetBinding(TextBlock.FontFamilyProperty, new Binding { Source = this, Path = new(nameof(Family)), Mode = BindingMode.OneWay });
        text.SetBinding(TextBlock.FontSizeProperty, new Binding { Source = this, Path = new(nameof(Size)), Mode = BindingMode.OneWay });
    }
}

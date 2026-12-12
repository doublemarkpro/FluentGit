using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace FluentGit;

internal static partial class Chrome
{
    internal static Thickness WorkspacePadding => (Thickness)Application.Current.Resources["WorkspacePadding"];
    internal static double WorkspaceTitleSize => (double)Application.Current.Resources["WorkspaceTitleSize"];
    internal static double WorkspaceRowSpacing => (double)Application.Current.Resources["WorkspaceRowSpacing"];
    internal const string Ink = "#172A27", Muted = "#526960", Green = "#117560",
        Line = "#D9E3DD", Paper = "#FFFFFF", CanvasColor = "#F4F7F4", Tint = "#DDF0E8";

    internal static Color Color(string hex) => Windows.UI.Color.FromArgb(255,
        Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16),
        Convert.ToByte(hex.Substring(5, 2), 16));
    private static readonly Dictionary<string, SolidColorBrush> Colors = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> DarkColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#E2E6E3"]="#333936", ["#B9E5C5"]="#22543A", ["#78C992"]="#287747", ["#39935E"]="#42A264", ["#17653C"]="#7CD790",
        [Ink]="#E5F1EB", [Muted]="#B4C9BF", [Green]="#75DAB8", [Line]="#3C4F46", [Paper]="#232D28", [CanvasColor]="#1A221E", [Tint]="#254C3F",
        ["#596D66"]="#BACAC1", ["#D8E1DC"]="#3C4F46", ["#F7F9F7"]="#19241F", ["#E4F4E9"]="#1E4032", ["#FCE8E6"]="#512D30", ["#EAF0F3"]="#2C3E50",
        ["#233932"]="#E5F1EB", ["#5C7068"]="#B4C9BF", ["#156147"]="#9EE2BF", ["#913C38"]="#FFB3AF", ["#355E86"]="#ADCFFC",
        ["#E6F5EA"]="#234335", ["#FCECEA"]="#4D2B2E", ["#E9F0F6"]="#2B3C4C", ["#F2F5F3"]="#28332D", ["#F8FAF8"]="#19231F",
        ["#A44543"]="#F7AFA9", ["#B24C41"]="#F7AFA9", ["#E4F3D8"]="#294B3B",
        ["#A9DFC0"]="#2E6045", ["#F1B6AF"]="#74433E", ["#16755D"]="#75DAB8", ["#7563AD"]="#BAA5ED",
        ["#397DB6"]="#84BFF0", ["#B57039"]="#E5AF78", ["#AD587F"]="#E39CC1", ["#417C80"]="#8BD3D3"
    };
    internal static bool IsDark { get; private set; }
    internal static event Action? PaletteChanged;
    internal static void ApplyColors(bool enabled, Color accent)
    {
        IsDark = enabled;
        SetAccent(accent);
        foreach (var (key, brush) in Colors) brush.Color = ResolveColor(key);
        PaletteChanged?.Invoke();
        _ = ApplicationIcon.ApplyAsync(accent, onAccent.Color);
    }
    internal static SolidColorBrush Brush(string hex)
    {
        if (!Colors.TryGetValue(hex, out var brush)) Colors[hex] = brush = new(ResolveColor(hex));
        return brush;
    }
    internal static TextBlock Label(string value, double size = 14, string color = Ink, bool bold = false) =>
        UiText.AtSize(new TextBlock { Text = value, Foreground = Brush(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, size);

    internal const string BranchGlyph = "git-branch";
    internal static IconElement Icon(string glyph, double size = 16, string color = Muted)
    {
        if (glyph != BranchGlyph) return new FontIcon { Glyph = glyph, FontSize = size, Foreground = Brush(color),
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
        var template = (DataTemplate)Application.Current.Resources["BranchIcon"];
        var icon = (PathIcon)template.LoadContent();
        icon.Data.Transform = new ScaleTransform { ScaleX = size / 20, ScaleY = size / 20 };
        icon.Width = icon.Height = size;
        icon.Foreground = Brush(color);
        return icon;
    }

    internal static StackPanel Row(double spacing = 8) => new() { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
    // Center the ink box rather than the font's line box (which includes baseline padding).
    internal static Grid ActionContent(string title, string glyph, string color = Ink, bool bold = false)
    {
        var grid = new Grid { ColumnSpacing = glyph.Length > 0 ? 6 : 0, MinHeight = 20,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        grid.ColumnDefinitions.Add(AutoCol());
        grid.ColumnDefinitions.Add(AutoCol());
        if (glyph.Length > 0)
        {
            var icon = Icon(glyph, 15, color == Ink ? Muted : color);
            icon.VerticalAlignment = VerticalAlignment.Center;
            Place(grid, icon);
        }
        var caption = Label(title, 13, color, bold);
        caption.TextLineBounds = TextLineBounds.Tight;
        Place(grid, caption, column: 1);
        return grid;
    }
    internal static Button Button(string text, string glyph, RoutedEventHandler onClick, bool accent = false)
    {
        var content = Row();
        content.Children.Add(Icon(glyph, 15, accent ? "#FAFFFC" : Muted));
        content.Children.Add(Label(text, 13, accent ? "#FAFFFC" : Ink, true));
        var button = new Button { Content = content, CornerRadius = new(6), Padding = new(12, 6, 12, 6) };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += onClick;
        Name(button, text);
        return button;
    }

    internal static Button IconButton(string name, string glyph, RoutedEventHandler click)
    {
        var button = new Button { Content = Icon(glyph), Width = 32, Height = 32, Padding = new(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new(0) };
        button.Click += click;
        Name(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }
    internal static void Name(DependencyObject element, string name) => AutomationProperties.SetName(element, name);
    internal static MenuFlyoutItem Item(string title, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += async (_, _) => await action();
        return item;
    }

    internal static Border BrandMark(double size = 27)
    {
        var canvas = new Canvas { Width = 28, Height = 28 };
        void Segment(double x, double y, double x2, double y2) => canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            { X1 = x, Y1 = y, X2 = x2, Y2 = y2, Stroke = onAccent, StrokeThickness = 2.25 });
        void Node(double x, double y, SolidColorBrush fill)
        {
            var node = new Ellipse { Width = 5.5, Height = 5.5, Fill = fill };
            Canvas.SetLeft(node, x - 2.75); Canvas.SetTop(node, y - 2.75); canvas.Children.Add(node);
        }
        Segment(9, 7, 9, 21); Segment(9, 17, 18.5, 10); Segment(18.5, 10, 18.5, 7);
        Node(9, 7, onAccent); Node(9, 21, onAccent); Node(18.5, 7, brandTip);
        return new Border { Width = size, Height = size, Background = accentFill, CornerRadius = new(size / 3.6),
            Child = new Viewbox { Child = canvas } };
    }

    internal static void Place(Grid grid, FrameworkElement child, int row = 0, int column = 0)
    {
        Grid.SetRow(child, row); Grid.SetColumn(child, column); grid.Children.Add(child);
    }
    internal static RowDefinition AutoRow() => new() { Height = GridLength.Auto };
    internal static RowDefinition StarRow() => new() { Height = new(1, GridUnitType.Star) };
    internal static ColumnDefinition StarCol() => new() { Width = new(1, GridUnitType.Star) };
    internal static ColumnDefinition AutoCol() => new() { Width = GridLength.Auto };
}

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FluentGit;

internal sealed class CodeFontPicker : Grid
{
    private readonly ComboBox family = new() { HorizontalAlignment = HorizontalAlignment.Stretch, IsTextSearchEnabled = true };
    private readonly NumberBox size = new() { Header = L.Text("字号"), Minimum = CodeTypeface.MinSize, Maximum = CodeTypeface.MaxSize,
        SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
    private readonly CodeTypeface current;
    internal string FamilyName => family.SelectedItem as string ?? current.Family.Source;
    internal double FontSizeValue => double.IsFinite(size.Value) ? size.Value : current.Size;

    internal CodeFontPicker(string title, CodeTypeface current, IReadOnlyList<string> installed)
    {
        this.current = current;
        if (current == CodeTypeface.Interface) { size.Header = L.Text("基准字号"); size.Minimum = UiText.MinSize; size.Maximum = UiText.MaxSize; }
        ColumnSpacing = 10;
        ColumnDefinitions.Add(Chrome.StarCol());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        family.Header = title;
        var selected = current.Family.Source;
        family.ItemsSource = installed.Contains(selected) ? installed : new[] { selected }.Concat(installed).ToArray();
        family.SelectedItem = selected;
        size.Value = current.Size;
        Chrome.Name(size, L.Format($"{title}字号"));
        Chrome.Place(this, family);
        Chrome.Place(this, size, column: 1);
        RowSpacing = 4;
        RowDefinitions.Add(Chrome.AutoRow()); RowDefinitions.Add(Chrome.AutoRow());
        var preview = new TextBlock { Text = current == CodeTypeface.Interface ? L.Text("提交历史 · FluentGit 0123") :
                current == CodeTypeface.FileTree ? "int main() { return 0; }" : "+ const count = 42;",
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 3, 8, 3) };
        var surface = new Border { Child = preview, CornerRadius = new(4), Background = Chrome.Brush(Chrome.CanvasColor) };
        Chrome.Place(this, surface, row: 1);
        Grid.SetColumnSpan(surface, 2);
        void Preview()
        {
            preview.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(FamilyName);
            preview.FontSize = FontSizeValue;
        }
        family.SelectionChanged += (_, _) => Preview();
        size.ValueChanged += (_, _) => Preview();
        Preview();
    }

    internal void Select(string name, double points)
    {
        if (!family.Items.Contains(name))
            family.ItemsSource = new[] { name }.Concat(family.Items.Cast<string>()).ToArray();
        family.SelectedItem = name;
        size.Value = points;
    }

    // With no family filter GDI enumerates the Windows typefaces, including per-user installs.
    internal static IReadOnlyList<string> InstalledFamilies()
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var dc = GetDC(0);
        if (dc != 0)
        {
            try
            {
                EnumFontFamiliesW(dc, null, (ref LogicalFont font, nint metric, uint kind, nint data) =>
                {
                    if (!string.IsNullOrWhiteSpace(font.Face) && !font.Face.StartsWith('@')) names.Add(font.Face);
                    return 1;
                }, 0);
            }
            finally { ReleaseDC(0, dc); }
        }
        return names.ToArray();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogicalFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSetId, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Face;
    }
    private delegate int FontCallback(ref LogicalFont font, nint metric, uint kind, nint data);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int EnumFontFamiliesW(nint dc, string? family, FontCallback callback, nint data);
}

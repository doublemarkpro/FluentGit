using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentGit;

internal sealed class AccentSelector : StackPanel
{
    private static readonly (string Name, string Value)[] Choices =
    [
        (L.Text("跟随 Windows"), "system"), (L.Text("海蓝"), "#0067C0"), (L.Text("墨绿"), "#117560"),
        (L.Text("紫罗兰"), "#8250B5"), (L.Text("琥珀"), "#BA6400"), (L.Text("玫红"), "#B33163"), (L.Text("自定义颜色"), "custom")
    ];
    private readonly ComboBox choices = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox hex = new() { PlaceholderText = "#RRGGBB", MaxLength = 7 };
    private readonly Border sample = new() { Width = 23, Height = 18, CornerRadius = new(3) };
    private readonly TextBlock error = UiText.AtSize(new TextBlock { Text = L.Text("请输入六位十六进制颜色，例如 #3468D1。") }, 12);
    internal void FocusHex() => hex.Focus(FocusState.Programmatic);
    internal string? Value => choices.SelectedIndex == Choices.Length - 1
        ? Chrome.TryAccent(hex.Text, out _) ? hex.Text.ToUpperInvariant() : null
        : choices.SelectedIndex >= 0 ? Choices[choices.SelectedIndex].Value : null;

    internal AccentSelector(string stored, Color system)
    {
        Spacing = 4;
        string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var customSwatch = new SolidColorBrush(system);
        foreach (var item in Choices)
        {
            var row = Chrome.Row(10);
            var brush = item.Value == "custom" ? customSwatch :
                new SolidColorBrush(Chrome.TryAccent(item.Value, out var preset) ? preset : system);
            row.Children.Add(new Border { Width = 20, Height = 14, CornerRadius = new(3),
                Background = brush, BorderBrush = Chrome.Brush(Chrome.Line), BorderThickness = new(1) });
            row.Children.Add(new TextBlock { Text = item.Name });
            var option = new ComboBoxItem { Content = row };
            Chrome.Name(option, item.Name);
            choices.Items.Add(option);
        }
        // Render UIElement items in the closed selector too (ComboBox otherwise snapshots them).
        var selectedSwatch = new Border { Width = 24, Height = 18, CornerRadius = new(4),
            BorderBrush = Chrome.Brush(Chrome.Line), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
        var code = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var preview = Chrome.Row(8);
        preview.Children.Add(selectedSwatch); preview.Children.Add(code);

        Chrome.Name(hex, L.Text("自定义强调色十六进制值"));
        var picker = new ColorPicker { IsAlphaEnabled = false, IsColorChannelTextInputVisible = false,
            IsHexInputVisible = false, IsMoreButtonVisible = false };
        var flyout = new Flyout { Content = picker };
        flyout.Opening += (_, _) => { if (Chrome.TryAccent(hex.Text, out var color)) picker.Color = color; };
        picker.ColorChanged += (_, e) => hex.Text = Hex(e.NewColor);
        var pick = new Button { Content = sample, Flyout = flyout };
        Chrome.Name(pick, L.Text("从色谱选择强调色")); ToolTipService.SetToolTip(pick, L.Text("从色谱选择强调色"));
        var edit = new Grid { ColumnSpacing = 8 };
        edit.ColumnDefinitions.Add(Chrome.StarCol()); edit.ColumnDefinitions.Add(Chrome.AutoCol());
        Chrome.Place(edit, hex); Chrome.Place(edit, pick, column: 1);
        var selection = new Grid { ColumnSpacing = 10, RowSpacing = 4 };
        selection.RowDefinitions.Add(Chrome.AutoRow()); selection.RowDefinitions.Add(Chrome.AutoRow());
        selection.ColumnDefinitions.Add(Chrome.StarCol()); selection.ColumnDefinitions.Add(Chrome.AutoCol());
        Chrome.Place(selection, choices); Chrome.Place(selection, preview, column: 1);
        Chrome.Name(choices, L.Text("强调色"));
        Children.Add(Chrome.Label(L.Text("强调色"))); Children.Add(selection); Children.Add(edit); Children.Add(error);
        void FitSelection()
        {
            double scale = Math.Max(1, choices.FontSize / 14);
            bool stacked = selection.ActualWidth < 270 * scale;
            selection.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(selection.ActualWidth - (stacked ? 0 : 104 * scale), 0, 210 * scale));
            Grid.SetColumn(preview, stacked ? 0 : 1);
            Grid.SetRow(preview, stacked ? 1 : 0);
            selection.RowSpacing = stacked ? 4 : 0;
        }
        selection.SizeChanged += (_, _) => FitSelection();
        choices.RegisterPropertyChangedCallback(Control.FontSizeProperty, (_, _) => FitSelection());
        void Update()
        {
            edit.Visibility = choices.SelectedIndex == Choices.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
            error.Visibility = Value == null ? Visibility.Visible : Visibility.Collapsed;
            if (Chrome.TryAccent(hex.Text, out var color)) customSwatch.Color = color;
            sample.Background = customSwatch;
            preview.Visibility = Value == null ? Visibility.Collapsed : Visibility.Visible;
            var effective = Chrome.TryAccent(Value, out var value) ? value : system;
            selectedSwatch.Background = new SolidColorBrush(effective);
            code.Text = Hex(effective);
        }
        choices.SelectionChanged += (_, _) => Update(); hex.TextChanged += (_, _) => Update();
        Select(stored, system);
        Update();
    }

    internal void Select(string stored, Color system)
    {
        int selected = Array.FindIndex(Choices, item => string.Equals(item.Value, stored, StringComparison.OrdinalIgnoreCase));
        bool custom = Chrome.TryAccent(stored, out var color);
        if (!custom) color = system;
        hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        choices.SelectedIndex = selected >= 0 ? selected : custom ? Choices.Length - 1 : 0;
    }
}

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
    private readonly ComboBox choices = new() { Header = L.Text("强调色"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox hex = new() { PlaceholderText = "#RRGGBB", MaxLength = 7 };
    private readonly Border sample = new() { Width = 23, Height = 18, CornerRadius = new(3) };
    private readonly TextBlock error = UiText.AtSize(new TextBlock { Text = L.Text("请输入六位十六进制颜色，例如 #3468D1。") }, 12);
    internal event EventHandler? ValidityChanged;
    internal string? Value => choices.SelectedIndex == Choices.Length - 1
        ? Chrome.TryAccent(hex.Text, out _) ? hex.Text.ToUpperInvariant() : null
        : choices.SelectedIndex >= 0 ? Choices[choices.SelectedIndex].Value : null;

    internal AccentSelector(string stored, Color system)
    {
        Spacing = 4;
        string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        foreach (var item in Choices) choices.Items.Add(item.Name);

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
        Children.Add(choices); Children.Add(edit); Children.Add(error);
        void Update()
        {
            edit.Visibility = choices.SelectedIndex == Choices.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
            error.Visibility = Value == null ? Visibility.Visible : Visibility.Collapsed;
            if (Chrome.TryAccent(hex.Text, out var color)) sample.Background = new SolidColorBrush(color);
            ValidityChanged?.Invoke(this, EventArgs.Empty);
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

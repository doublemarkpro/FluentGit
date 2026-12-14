using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using FluentGit.Core;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentGit.Views;

internal static class HistoryVisuals
{
    internal static readonly string[] BranchColors = ["#16755D", "#7563AD", "#397DB6", "#B57039", "#AD587F", "#417C80"];
    internal static readonly Brush[] BranchBrushes = BranchColors.Select(Brush).ToArray();
    internal static readonly Brush Ink = Brush("#172A27");
    internal static readonly Brush Muted = Brush("#596D66");
    internal static readonly Brush Stroke = Brush("#D8E1DC");
    internal static readonly Brush White = Brush("#FFFFFF");
    internal static readonly Brush Canvas = Brush("#F7F9F7");
    internal static readonly Brush Accent = Brush("#117560");
    internal static readonly Brush Added = Brush("#E4F4E9");
    internal static readonly Brush Removed = Brush("#FCE8E6");
    internal static readonly Brush Hunk = Brush("#EAF0F3");
    internal static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    internal static SolidColorBrush Brush(string hex) => Chrome.Brush(hex);

    internal static TextBlock Text(string value, double size = 13, bool bold = false, Brush? foreground = null) =>
        UiText.AtSize(new TextBlock { Text = value, Foreground = foreground ?? Ink, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, size);

    internal static Button Icon(string glyph, string label)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 15 }, MinWidth = 32, Height = 32,
            Padding = new Thickness(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }

    internal static Border Card(UIElement content) => new() { Child = content, CornerRadius = new CornerRadius(8),
        BorderBrush = Stroke, BorderThickness = new Thickness(1), Background = White };
    internal static Grid Grid(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }
    internal static void Rows(Grid grid, params GridLength[] heights)
    {
        foreach (var height in heights) grid.RowDefinitions.Add(new RowDefinition { Height = height });
    }

    internal static void Put(Grid grid, FrameworkElement element, int row = 0, int col = 0)
    {
        Microsoft.UI.Xaml.Controls.Grid.SetRow(element, row);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(element, col);
        grid.Children.Add(element);
    }

    internal static ListViewItem? ItemAt(DependencyObject origin, ListView view)
    {
        for (var node = origin; node != null && node != view; node = VisualTreeHelper.GetParent(node))
            if (node is ListViewItem item) return item;
        return null;
    }

    internal static GridLength Star(double value = 1) => new(value, GridUnitType.Star);
    internal static GridLength Auto => GridLength.Auto;

    internal static ListView List(DataTemplate template, bool selectable = true)
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
        var view = new ListView { SelectionMode = selectable ? ListViewSelectionMode.Single : ListViewSelectionMode.None,
            ItemTemplate = template, ItemContainerStyle = style, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), SingleSelectionFollowsFocus = false, IsItemClickEnabled = false };
        ScrollViewer.SetHorizontalScrollBarVisibility(view, ScrollBarVisibility.Disabled);
        return view;
    }

    private static DataTemplate Template(string body) => (DataTemplate)XamlReader.Load(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:ui='using:FluentGit'>" + body + "</DataTemplate>");

    internal static void EnableInlineHighlights(ListView list)
    {
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not HistoryDiffRow row) return;
            // A phase callback runs after the item's template has been applied and rebound.
            args.RegisterUpdateCallback((_, update) =>
            {
                if (update.InRecycleQueue || update.Item != row || update.ItemContainer.ContentTemplateRoot is not FrameworkElement root) return;
                void Paint(string name, IReadOnlyList<DiffSpan> ranges, bool added, int offset)
                {
                    if (root.FindName(name) is not TextBlock block) return;
                    block.TextHighlighters.Clear();
                    if (ranges.Count == 0) return;
                    var highlighter = new TextHighlighter { Background = Brush(added ? "#A9DFC0" : "#F1B6AF"), Foreground = Ink };
                    foreach (var span in ranges) highlighter.Ranges.Add(new TextRange { StartIndex = span.Start + offset, Length = span.Length });
                    block.TextHighlighters.Add(highlighter);
                }
                Paint("InlineLeft", row.RemovedSpans, false, 0);
                Paint("InlineRight", row.AddedSpans, true, 0);
                var plus = row.Text.StartsWith('+');
                Paint("InlineUnified", plus ? row.AddedSpans : row.RemovedSpans, plus, 1);
            });
        };
    }

    internal static DataTemplate HistoryTemplate()
    {
        var paths = string.Join("", BranchColors.Select((color, i) =>
            $"<Path Width='{{Binding GraphWidth}}' Height='36' Stretch='None' Stroke='{{Binding Branch{i}}}' StrokeThickness='1.8' Data='{{Binding Line{i}}}'/>"));
        return Template("""
          <Grid MinHeight="36" Padding="10,0" ColumnSpacing="8">
            <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <Viewbox Width="{Binding GraphWidth}" Stretch="Fill">
              <Canvas Width="{Binding GraphWidth}" Height="36">
          """ + paths + """
                <Ellipse Canvas.Left="{Binding NodeLeft}" Canvas.Top="14" Width="8" Height="8" Stroke="{ThemeResource SolidBackgroundFillColorBaseBrush}" StrokeThickness="1" Fill="{Binding NodeBrush}"/>
              </Canvas>
            </Viewbox>
            <StackPanel Grid.Column="1" VerticalAlignment="Center" Visibility="{Binding CompactVisibility}">
              <TextBlock Text="{Binding Subject}" ui:UiText.BaseSize="13" TextTrimming="CharacterEllipsis" ToolTipService.ToolTip="{Binding Subject}"/>
              <Grid ColumnSpacing="5">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Border Grid.Column="2" Padding="4,0" CornerRadius="4" VerticalAlignment="Center" Visibility="{Binding FirmwareVisibility}" Background="{ThemeResource SubtleFillColorSecondaryBrush}">
                  <StackPanel Orientation="Horizontal" Spacing="4">
                    <FontIcon Glyph="&#xE7B8;" FontSize="13" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"/>
                    <TextBlock Text="{Binding FirmwareBadge}" ui:UiText.BaseSize="12" VerticalAlignment="Center" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"/>
                  </StackPanel>
                </Border>
                <TextBlock Text="{Binding Reference}" MaxWidth="92" Visibility="{Binding ReferenceVisibility}" ui:UiText.BaseSize="11" FontWeight="SemiBold" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="1" Text="{Binding Metadata}" ui:UiText.BaseSize="11" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis"/>
              </Grid>
            </StackPanel>
            <Grid Grid.Column="1" ColumnSpacing="8" Visibility="{Binding TableVisibility}">
              <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <Grid ColumnSpacing="6"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <Border Grid.Column="2" Padding="6,2" CornerRadius="4" VerticalAlignment="Center" Visibility="{Binding FirmwareVisibility}" Background="{ThemeResource SubtleFillColorSecondaryBrush}">
                  <StackPanel Orientation="Horizontal" Spacing="4">
                    <FontIcon Glyph="&#xE7B8;" FontSize="13" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"/>
                    <TextBlock Text="{Binding FirmwareBadge}" ui:UiText.BaseSize="12" VerticalAlignment="Center" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"/>
                  </StackPanel>
                </Border>
                <Border Background="{ThemeResource SubtleFillColorSecondaryBrush}" CornerRadius="4" Padding="5,1" MaxWidth="135" VerticalAlignment="Center" Visibility="{Binding ReferenceVisibility}">
                  <TextBlock Text="{Binding Reference}" ui:UiText.BaseSize="11" FontWeight="SemiBold" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" TextTrimming="CharacterEllipsis"/>
                </Border>
                <TextBlock Grid.Column="1" Text="{Binding Subject}" ui:UiText.BaseSize="13" Foreground="{ThemeResource TextFillColorPrimaryBrush}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
              </Grid>
              <TextBlock Grid.Column="1" ui:UiText.ColumnWidth="88" Text="{Binding Author}" Visibility="{Binding AuthorVisibility}" ui:UiText.BaseSize="12" VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis"/>
              <TextBlock Grid.Column="2" ui:UiText.ColumnWidth="76" Text="{Binding Hash}" ui:UiText.BaseSize="12" VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
              <TextBlock Grid.Column="3" ui:UiText.ColumnWidth="40" Text="{Binding Date}" Visibility="{Binding DateVisibility}" ui:UiText.BaseSize="12" VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
            </Grid>
          </Grid>
          """);
    }

    internal static DataTemplate FileTemplate() => Template("""
        <Grid MinHeight="43" Padding="10,0" ColumnSpacing="8">
          <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <Border Background="{Binding MarkBackground}" MinWidth="21" MinHeight="21" CornerRadius="4" VerticalAlignment="Center">
            <TextBlock Text="{Binding Mark}" Foreground="{Binding MarkForeground}" ui:UiText.BaseSize="11" FontWeight="SemiBold" HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center">
            <TextBlock Text="{Binding Name}" ui:UiText.BaseSize="12" Foreground="{ThemeResource TextFillColorPrimaryBrush}" TextTrimming="CharacterEllipsis"/>
            <TextBlock Text="{Binding Folder}" Visibility="{Binding FolderVisibility}" ui:UiText.BaseSize="10" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis"/>
          </StackPanel>
        </Grid>
        """);

    private const string DiffFont = """FontFamily="{Binding Family, Source={StaticResource HistoryCodeTypeface}, Mode=OneWay}" FontSize="{Binding Size, Source={StaticResource HistoryCodeTypeface}, Mode=OneWay}" """;
    private const string Gutter = """MinWidth="{Binding GutterWidth, Source={StaticResource HistoryCodeTypeface}, Mode=OneWay}" """;

    internal static DataTemplate DiffTemplate(bool split) => Template(split ? $$"""
        <Grid MinHeight="23">
          <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <Grid Background="{Binding LeftBackground}" ColumnSpacing="5" Padding="5,2">
            <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding OldNumber}" {{DiffFont}} {{Gutter}} Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextAlignment="Right"/>
            <TextBlock x:Name="InlineLeft" Grid.Column="1" IsTextSelectionEnabled="True" TextWrapping="Wrap" Text="{Binding Left}" {{DiffFont}} Foreground="{ThemeResource TextFillColorPrimaryBrush}"/>
          </Grid>
          <Grid Grid.Column="1" Background="{Binding RightBackground}" BorderBrush="{ThemeResource DividerStrokeColorDefaultBrush}" BorderThickness="1,0,0,0" ColumnSpacing="5" Padding="5,2">
            <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding NewNumber}" {{DiffFont}} {{Gutter}} Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextAlignment="Right"/>
            <TextBlock x:Name="InlineRight" Grid.Column="1" IsTextSelectionEnabled="True" TextWrapping="Wrap" Text="{Binding Right}" {{DiffFont}} Foreground="{ThemeResource TextFillColorPrimaryBrush}"/>
          </Grid>
        </Grid>
        """ : $$"""
        <Grid Background="{Binding Background}" MinHeight="23" Padding="5,2" ColumnSpacing="5">
          <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <TextBlock Text="{Binding OldNumber}" {{DiffFont}} {{Gutter}} Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextAlignment="Right"/>
          <TextBlock Grid.Column="1" Text="{Binding NewNumber}" {{DiffFont}} {{Gutter}} Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextAlignment="Right"/>
          <TextBlock x:Name="InlineUnified" Grid.Column="2" Text="{Binding Text}" IsTextSelectionEnabled="True" TextWrapping="Wrap" {{DiffFont}} Foreground="{ThemeResource TextFillColorPrimaryBrush}"/>
        </Grid>
        """);
}

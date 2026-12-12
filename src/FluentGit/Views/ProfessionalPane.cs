using FluentGit.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Graphics;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

// Absolute desktop coordinates can be negative. Ignore a remembered placement if its display is gone.
internal static class DetailPlacement
{
    private sealed record Position(int X, int Y, int Width, int Height);

    internal static void Attach(Window window, FrameworkElement owner, string key)
    {
        string file = Path.Combine(ClientSettings.Folder, "window-" + key + ".json");
        var app = window.AppWindow;
        var area = DisplayArea.GetFromWindowId(owner.XamlRoot.ContentIslandEnvironment.AppWindowId, DisplayAreaFallback.Primary).WorkArea;
        double scale = owner.XamlRoot.RasterizationScale;
        int width = Math.Min((int)(1060 * scale), area.Width), height = Math.Min((int)(720 * scale), area.Height);
        var normal = new Position(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Position>(File.ReadAllText(file)) is { Width: > 300, Height: > 200 } saved)
            {
                var display = DisplayArea.GetFromPoint(new PointInt32(saved.X + saved.Width / 2, saved.Y + saved.Height / 2),
                    DisplayAreaFallback.None);
                if (display != null)
                {
                    area = display.WorkArea;
                    int w = Math.Min(area.Width, saved.Width), h = Math.Min(area.Height, saved.Height);
                    normal = new(Math.Clamp(saved.X, area.X, area.X + area.Width - w),
                        Math.Clamp(saved.Y, area.Y, area.Y + area.Height - h), w, h);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        app.MoveAndResize(new RectInt32(normal.X, normal.Y, normal.Width, normal.Height));
        app.Changed += (_, e) =>
        {
            if ((e.DidSizeChange || e.DidPositionChange) &&
                app.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
                normal = new(app.Position.X, app.Position.Y, app.Size.Width, app.Size.Height);
        };
        window.Closed += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(ClientSettings.Folder);
                File.WriteAllText(file, JsonSerializer.Serialize(normal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
    }
}

[Microsoft.UI.Xaml.Data.Bindable]
public sealed partial class ReviewItem
{
    public string Title { get; set; } = "";
    public string Details { get; set; } = "";
    internal object Data { get; init; } = null!;
    public string Hint => Title + "\n" + Details + (Data is RepositoryMatch match ? "\n" + match.Root : "");
}

internal sealed partial class ProfessionalPane
{
    private static readonly List<Window> LiveWindows = [];
    private readonly Window window;
    private readonly Grid root = new() { RowSpacing = 10, Padding = new(16), Background = Brush(CanvasColor) };
    private readonly TextBlock status = Label("", 13, Muted);
    private readonly Border body = new();
    private readonly ProgressRing spinner = new() { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly Button cancel;
    private CancellationTokenSource? read;
    private bool closed;

    internal ProfessionalPane(FrameworkElement owner, string key, string title)
    {
        window = new Window { Content = root, Title = title + " — FluentGit" };
        root.RequestedTheme = owner.ActualTheme;
        H.Rows(root, H.Auto, H.Auto, H.Star());
        var stats = H.Grid(H.Auto, H.Star(), H.Auto);
        stats.ColumnSpacing = 7;
        Place(stats, spinner);
        Place(stats, status, column: 1);
        cancel = IconButton(L.Text("取消"), "\uE711", (_, _) => read?.Cancel());
        cancel.Visibility = Visibility.Collapsed;
        Place(stats, cancel, column: 2);
        Place(root, stats, 1);
        Place(root, body, 2);
        DetailPlacement.Attach(window, owner, key);
        ApplicationIcon.Attach(window);
        void UpdateFrame() => HistoryView.ApplyDetailFrame(window);
        void UpdateTheme(FrameworkElement _, object __) => root.RequestedTheme = owner.ActualTheme;
        UpdateFrame();
        Chrome.PaletteChanged += UpdateFrame;
        owner.ActualThemeChanged += UpdateTheme;
        LiveWindows.Add(window);
        window.Closed += (_, _) =>
        {
            closed = true;
            read?.Cancel();
            Chrome.PaletteChanged -= UpdateFrame;
            owner.ActualThemeChanged -= UpdateTheme;
            LiveWindows.Remove(window);
        };
    }

    private void Show(FrameworkElement controls, FrameworkElement content)
    {
        Place(root, controls);
        body.Child = content;
        window.Activate();
    }

    private void Status(string text)
    {
        status.Text = text;
        ToolTipService.SetToolTip(status, text);
    }

    // Latest selection wins, including rapid keyboard movement through a large result set.
    private async Task LoadAsync(Func<CancellationToken, Task> action)
    {
        if (closed) return;
        read?.Cancel();
        using var request = new CancellationTokenSource();
        read = request;
        spinner.Visibility = cancel.Visibility = Visibility.Visible;
        spinner.IsActive = true;
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!closed && read == request) Status(L.Text("已取消"));
        }
        catch (Exception ex) { if (!closed && read == request) Status(ex.Message); }
        finally
        {
            if (read == request)
            {
                read = null;
                spinner.IsActive = false;
                spinner.Visibility = cancel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static Button Action(string title, Func<Task> run, bool accent = false)
    {
        var button = new Button { Content = title };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += async (_, _) => await run();
        return button;
    }

    private static Grid Bar(params FrameworkElement[] elements)
    {
        var grid = new Grid { ColumnSpacing = 7 };
        for (int i = 0; i < elements.Length; i++)
        {
            grid.ColumnDefinitions.Add(elements[i] is TextBox or AutoSuggestBox ? StarCol() : AutoCol());
            Place(grid, elements[i], column: i);
        }
        return grid;
    }

    private static ListView List(string name)
    {
        var template = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel Spacing="2" Padding="10,6,18,6" ToolTipService.ToolTip="{Binding Hint}">
                <TextBlock Text="{Binding Title}" FontSize="14" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" />
                <TextBlock Text="{Binding Details}" FontSize="12" TextTrimming="CharacterEllipsis"
                    Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
              </StackPanel>
            </DataTemplate>
            """);
        var list = H.List(template);
        Chrome.Name(list, name);
        return list;
    }

    private static Grid Columns(FrameworkElement items, FrameworkElement details)
    {
        var layout = H.Grid(H.Star(.38), H.Star(.62));
        layout.ColumnSpacing = 10;
        Place(layout, H.Card(items));
        Place(layout, H.Card(details), column: 1);
        return layout;
    }

    private static ListView DiffPanel()
    {
        var view = H.List(H.DiffTemplate(false), selectable: false);
        H.EnableInlineHighlights(view);
        return view;
    }

    private async Task PatchAsync(ListView view, Func<CancellationToken, Task<string>> fetch, string label)
    {
        view.ItemsSource = null;
        await LoadAsync(async token =>
        {
            var patch = await fetch(token);
            token.ThrowIfCancellationRequested();
            // Commit results can contain an entire project. Keep the UI preview bounded and retain file headers.
            const int cap = 1 << 20;
            if (patch.Length > cap)
            {
                patch = patch[..(char.IsHighSurrogate(patch[cap - 1]) ? cap - 1 : cap)];
                label += L.Text("（仅显示前 1 Mi 个字符）");
            }
            var rows = HistoryDiff.Parse(patch, false, includeFiles: true);
            view.ItemsSource = rows;
            Status(label + (rows.Count > 0 ? "" : "  ·  " + L.Text("无文本差异")));
        });
    }
}

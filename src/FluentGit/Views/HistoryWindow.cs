using FluentGit.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using Windows.System;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private readonly List<Window> _detailWindows = [];
    private bool _standaloneLayout;

    private Task OpenCommitWindowAsync()
    {
        if (_repository is not { } repo || Selected is not { } commit) return Task.CompletedTask;
        var lifetime = new CancellationTokenSource();
        var child = new HistoryView { _repository = repo, _outerToken = lifetime.Token, RequestedTheme = ActualTheme };
        child.SetStandaloneLayout(true);
        child._matches.Add(commit);
        var window = new Window { Content = child, Title = $"{commit.ShortHash} · {commit.Subject} — FluentGit" };
        var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        window.AppWindow.Resize(new SizeInt32(Math.Min(1060, area.Width), Math.Min(720, area.Height)));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentGit.ico");
        if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
        child.RepositoryChanged += (_, _) => { if (_repository == repo) RepositoryChanged?.Invoke(this, EventArgs.Empty); };
        if (BrowseTreeRequested != null)
            child.BrowseTreeRequested += hash => { if (_repository == repo) BrowseTreeRequested?.Invoke(hash); };
        child.Shortcut(child, VirtualKey.Escape, VirtualKeyModifiers.None, () => { window.Close(); return Task.CompletedTask; });
        void UpdateTheme(FrameworkElement _, object __) => child.RequestedTheme = ActualTheme;
        ActualThemeChanged += UpdateTheme;
        window.Closed += (_, _) =>
        {
            ActualThemeChanged -= UpdateTheme;
            lifetime.Cancel();
            lifetime.Dispose();
            _detailWindows.Remove(window);
        };
        _detailWindows.Add(window);
        window.Activate();
        child.ShowRows(commit.Hash);
        return Task.CompletedTask;
    }

    private void SetStandaloneLayout(bool enabled)
    {
        if (Content is not Grid page || _standaloneLayout == enabled) return;
        _standaloneLayout = enabled;
        page.RowDefinitions[0].Height = enabled ? new GridLength(0) : Auto;
        page.RowDefinitions[1].Height = enabled ? new GridLength(0) : Star(1.05);
        page.RowSpacing = enabled ? 0 : 12;
        foreach (var part in page.Children.OfType<FrameworkElement>().Where(p => Microsoft.UI.Xaml.Controls.Grid.GetRow(p) < 2))
            part.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        ShowInspector(true);
    }
}

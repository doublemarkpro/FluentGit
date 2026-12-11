using FluentGit.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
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
        ApplicationIcon.Attach(window);
        void UpdateFrame() => ApplyDetailFrame(window);
        UpdateFrame();
        Chrome.PaletteChanged += UpdateFrame;
        child.RepositoryChanged += (_, _) => { if (_repository == repo) RepositoryChanged?.Invoke(this, EventArgs.Empty); };
        if (BrowseTreeRequested != null)
            child.BrowseTreeRequested += hash => { if (_repository == repo) BrowseTreeRequested?.Invoke(hash); };
        child.Shortcut(child, VirtualKey.Escape, VirtualKeyModifiers.None, () => { window.Close(); return Task.CompletedTask; });
        void UpdateTheme(FrameworkElement _, object __) => child.RequestedTheme = ActualTheme;
        ActualThemeChanged += UpdateTheme;
        window.Closed += (_, _) =>
        {
            ActualThemeChanged -= UpdateTheme;
            Chrome.PaletteChanged -= UpdateFrame;
            lifetime.Cancel();
            lifetime.Dispose();
            _detailWindows.Remove(window);
        };
        _detailWindows.Add(window);
        window.Activate();
        child.ShowRows([commit.Hash]);
        return Task.CompletedTask;
    }

    private static void ApplyDetailFrame(Window window)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var title = window.AppWindow.TitleBar;
        var canvas = Chrome.Brush(Chrome.CanvasColor).Color;
        var ink = Chrome.Brush(Chrome.Ink).Color;
        var muted = Chrome.Brush(Chrome.Muted).Color;
        var line = Chrome.Brush(Chrome.Line).Color;
        bool highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        title.BackgroundColor = title.InactiveBackgroundColor = title.ButtonBackgroundColor = title.ButtonInactiveBackgroundColor = highContrast ? null : canvas;
        title.ForegroundColor = title.ButtonForegroundColor = title.ButtonHoverForegroundColor = highContrast ? null : ink;
        title.InactiveForegroundColor = title.ButtonInactiveForegroundColor = highContrast ? null : muted;
        title.ButtonHoverBackgroundColor = highContrast ? null : line;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            const int DwmBorderColor = 34;
            uint border = highContrast ? uint.MaxValue : (uint)(line.R | line.G << 8 | line.B << 16);
            DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(window), DwmBorderColor, ref border, sizeof(uint));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);

    private void SetStandaloneLayout(bool enabled)
    {
        if (Content is not Grid page || _standaloneLayout == enabled) return;
        _standaloneLayout = enabled;
        page.Background = enabled ? Chrome.Brush(Chrome.CanvasColor) : null;
        page.RowDefinitions[0].Height = enabled ? new GridLength(0) : Auto;
        page.RowSpacing = enabled ? 0 : Chrome.WorkspaceRowSpacing;
        foreach (var part in page.Children.OfType<FrameworkElement>().Where(p => Microsoft.UI.Xaml.Controls.Grid.GetRow(p) == 0))
            part.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        ShowInspector(true);
    }
}

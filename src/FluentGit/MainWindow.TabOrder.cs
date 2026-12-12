using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    internal const string ActivityRepositoryFormat = "FluentGit.ActivityRepositoryPath";
    private const double MinimumTabWidth = 132, TabScrollButtonWidth = 24, TabSideMargin = 2;

    private void ConfigureTabStrip()
    {
        tabs.ColumnDefinitions.Add(AutoCol());
        tabs.ColumnDefinitions.Add(StarCol());
        tabs.ColumnDefinitions.Add(AutoCol());
        tabs.ColumnDefinitions.Add(AutoCol());
        scrollTabsLeft.Width = scrollTabsRight.Width = TabScrollButtonWidth;
        scrollTabsLeft.Visibility = scrollTabsRight.Visibility = Visibility.Collapsed;
        tabScroll.Content = tabList;
        tabScroll.HorizontalSnapPointsType = SnapPointsType.Mandatory;
        Place(tabs, scrollTabsLeft);
        Place(tabs, tabScroll, column: 1);
        Place(tabs, scrollTabsRight, column: 2);
        Place(tabs, openTab, column: 3);

        void UpdateButtons()
        {
            // BringIntoView scrolls to the tab border and can leave its outer margin offscreen.
            scrollTabsLeft.IsEnabled = tabScroll.HorizontalOffset > TabSideMargin + .5;
            scrollTabsRight.IsEnabled = tabScroll.ScrollableWidth - tabScroll.HorizontalOffset > TabSideMargin + .5;
            scrollTabsLeft.Opacity = scrollTabsLeft.IsEnabled ? 1 : .4;
            scrollTabsRight.Opacity = scrollTabsRight.IsEnabled ? 1 : .4;
        }
        tabScroll.RegisterPropertyChangedCallback(ScrollViewer.ScrollableWidthProperty, (_, _) => UpdateButtons());
        tabScroll.RegisterPropertyChangedCallback(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, (_, _) =>
        {
            // The expanded scrollbar in the left sidebar needs its own space beside the close buttons.
            double gutter = tabScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? (double)Application.Current.Resources["ScrollBarSize"] + 2 : 0;
            tabList.Margin = new(0, 0, gutter, 0);
        });
        tabScroll.ViewChanged += (_, _) => UpdateButtons();
        tabs.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (Settings.VerticalTabs || tabScroll.ScrollableWidth <= 0) return;
            var pointer = e.GetCurrentPoint(tabScroll).Properties;
            if (pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0) return;
            e.Handled = true;
            ScrollTabs(pointer.MouseWheelDelta < 0 ? 1 : -1);
        }), true);
        tabScroll.SizeChanged += (_, _) => RevealCurrentTab();
    }

    private void FitTabStrip(double available)
    {
        int count = tabList.Children.Count;
        bool overflow = !Settings.VerticalTabs && count > 1 && count * MinimumTabWidth > available;
        scrollTabsLeft.Visibility = scrollTabsRight.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (Settings.VerticalTabs || count == 0)
        {
            tabScroll.Width = double.NaN;
            return;
        }

        // When scrolling, use whole tab slots so an isolated close button cannot peek in at either end.
        if (overflow) available -= 2 * TabScrollButtonWidth;
        int slots = overflow ? Math.Max(1, (int)(available / MinimumTabWidth)) : count;
        double slotWidth = Math.Max(0, Math.Floor(available / slots));
        tabScroll.Width = overflow ? slots * slotWidth : double.NaN;
        foreach (FrameworkElement tab in tabList.Children)
        {
            tab.MaxWidth = Math.Max(0, slotWidth - 2 * TabSideMargin);
            tab.Width = overflow ? tab.MaxWidth : double.NaN;
        }
    }

    private void RevealCurrentTab()
    {
        int index = current == null ? -1 : sessions.IndexOf(current);
        if (Settings.VerticalTabs)
        {
            if (index >= 0 && index < tabList.Children.Count)
                tabList.Children[index].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            return;
        }
        if (scrollTabsLeft.Visibility != Visibility.Visible) return;
        // Resizing changes the slot width. Snap the old pixel offset to the new grid,
        // even if the selected tab is already fully visible.
        double step = TabSlotWidth();
        if (step <= 0) return;
        int visible = Math.Max(1, (int)Math.Round(tabScroll.ActualWidth / step));
        double first = Math.Round(tabScroll.HorizontalOffset / step);
        if (index >= 0) first = Math.Clamp(first, index - visible + 1, index);
        tabScroll.ChangeView(Math.Clamp(first * step, 0, tabScroll.ScrollableWidth), null, null, true);
    }

    private double TabSlotWidth() => tabList.Children.Count == 0 ? 0 :
        LayoutInformation.GetLayoutSlot((FrameworkElement)tabList.Children[0]).Width;

    private void ScrollTabs(int direction)
    {
        double step = TabSlotWidth();
        if (step <= 0) return;
        double next = (Math.Round(tabScroll.HorizontalOffset / step) + direction) * step;
        tabScroll.ChangeView(Math.Clamp(next, 0, tabScroll.ScrollableWidth), null, null, !systemColors.AnimationsEnabled);
    }

    private void ConfigureActivityRepositoryDrop(Grid target)
    {
        target.AllowDrop = true;
        target.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        bool Accept(DragEventArgs e)
        {
            if (!e.DataView.Contains(ActivityRepositoryFormat)) return false;
            if (target == navigation && (Settings.VerticalTabs || current != null || e.GetPosition(navigation).X < destinationColumn.ActualWidth))
                return false;
            e.AcceptedOperation = DataPackageOperation.Link;
            e.DragUIOverride.Caption = L.Text("在标签页中打开仓库");
            e.Handled = true;
            return true;
        }
        target.DragOver += (_, e) => Accept(e);
        target.Drop += async (_, e) =>
        {
            if (!Accept(e)) return;
            var deferral = e.GetDeferral();
            await RunAsync(L.Text("打开仓库"), async () =>
            {
                string? path;
                try { path = await e.DataView.GetDataAsync(ActivityRepositoryFormat) as string; }
                finally { deferral.Complete(); }
                if (path != null && Settings.ActivityRepositories.ContainsKey(path))
                    await OpenRepositoryAsync(path);
            });
        };
    }

    private sealed class TabDragPreview
    {
        private readonly Border[] tabs;
        private readonly Rect[] slots;
        private readonly Border source;
        private readonly int from;
        private readonly bool vertical;
        private readonly double press, size, stride;
        private readonly Microsoft.UI.Xaml.Media.Brush background, outline;
        internal int Destination { get; private set; }

        internal TabDragPreview(StackPanel list, Border source, Point pressPoint, bool animations)
        {
            this.source = source;
            tabs = list.Children.Cast<Border>().ToArray();
            // Layout slots stay fixed while the compositor translates the tabs on screen.
            slots = tabs.Select(LayoutInformation.GetLayoutSlot).ToArray();
            from = Destination = Array.IndexOf(tabs, source);
            vertical = list.Orientation == Orientation.Vertical;
            press = Axis(pressPoint);
            size = End(from) - Start(from);
            stride = size + list.Spacing;
            background = source.Background;
            outline = source.BorderBrush;
            source.Background = Brush(Tint);
            source.BorderBrush = Brush(Green);
            source.Opacity = .74;
            Canvas.SetZIndex(source, 1);
            if (animations)
                foreach (var tab in tabs.Where(t => t != source))
                    tab.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(155) };
        }

        private double Axis(Point p) => vertical ? p.Y : p.X;
        private double Start(int i) => vertical ? slots[i].Top : slots[i].Left;
        private double End(int i) => vertical ? slots[i].Bottom : slots[i].Right;
        private double Middle(int i) => (Start(i) + End(i)) / 2;
        private Vector3 Offset(double value) => vertical ? new(0, (float)value, 0) : new((float)value, 0, 0);

        internal void Move(Point point)
        {
            double offset = Math.Clamp(Axis(point) - press, Start(0) - Start(from), End(tabs.Length - 1) - End(from));
            source.Translation = Offset(offset);
            double edge = Start(from) + offset;
            int to = from;
            if (offset > 0)
            {
                while (to + 1 < tabs.Length && edge + size >= Middle(to + 1)) to++;
            }
            else
            {
                while (to > 0 && edge <= Middle(to - 1)) to--;
            }
            if (to == Destination) return;
            Destination = to;
            for (int i = 0; i < tabs.Length; i++)
            {
                if (i != from)
                    tabs[i].Translation = Offset(i > from && i <= to ? -stride : i < from && i >= to ? stride : 0);
            }
        }

        internal void Clear()
        {
            foreach (var tab in tabs)
            {
                tab.TranslationTransition = null;
                tab.Translation = Vector3.Zero;
            }
            Canvas.SetZIndex(source, 0);
            source.Opacity = 1;
            source.Background = background;
            source.BorderBrush = outline;
        }
    }

    private void AttachTabDrag(Border tab, Button button, RepositoryPage session, Action choose)
    {
        uint? pointer = null;
        Point press = default, viewportPoint = default;
        TabDragPreview? preview = null;
        bool pointerClick = false;
        DispatcherTimer? scrollTimer = null;

        bool Inside(Point p) => p.X >= 0 && p.Y >= 0 && p.X <= tabScroll.ActualWidth && p.Y <= tabScroll.ActualHeight;
        Point InList(Point p) => tabScroll.TransformToVisual(tabList).TransformPoint(p);

        void Reset()
        {
            scrollTimer?.Stop();
            if (preview != null)
            {
                preview.Clear();
                ToolTipService.SetToolTip(button, session.Repository.Root);
                preview = null;
            }
            pointer = null;
            pointerClick = false;
        }
        double ScrollStep()
        {
            bool vertical = Settings.VerticalTabs;
            double at = vertical ? viewportPoint.Y : viewportPoint.X;
            double extent = vertical ? tabScroll.ViewportHeight : tabScroll.ViewportWidth;
            double current = vertical ? tabScroll.VerticalOffset : tabScroll.HorizontalOffset;
            double max = vertical ? tabScroll.ScrollableHeight : tabScroll.ScrollableWidth;
            if (!Inside(viewportPoint)) return 0;
            if (at < 20 && current > 0) return -Math.Min(12, current);
            return at > extent - 20 && current < max ? Math.Min(12, max - current) : 0;
        }
        void Update(Point point)
        {
            viewportPoint = point;
            var location = InList(point);
            if (preview == null)
            {
                if (Math.Abs(Settings.VerticalTabs ? location.Y - press.Y : location.X - press.X) < 6 || tabList.Children.Count < 2) return;
                preview = new(tabList, tab, press, systemColors.AnimationsEnabled);
                ToolTipService.SetToolTip(button, null);
            }
            preview.Move(location);
            if (ScrollStep() == 0) { scrollTimer?.Stop(); return; }
            if (scrollTimer == null)
            {
                scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                scrollTimer.Tick += (_, _) =>
                {
                    double step = ScrollStep();
                    if (preview == null || step == 0) { scrollTimer.Stop(); return; }
                    bool vertical = Settings.VerticalTabs;
                    tabScroll.ChangeView(vertical ? null : tabScroll.HorizontalOffset + step,
                        vertical ? tabScroll.VerticalOffset + step : null, null, true);
                    preview.Move(InList(viewportPoint));
                };
            }
            if (!scrollTimer.IsEnabled) scrollTimer.Start();
        }

        button.Click += (_, _) => { if (!pointerClick) choose(); };
        button.ManipulationMode = ManipulationModes.None;
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer.HasValue || !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            press = e.GetCurrentPoint(tabList).Position;
            pointerClick = true;
            button.CapturePointer(e.Pointer);
            pointer = e.Pointer.PointerId;
        }), true);
        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer == e.Pointer.PointerId) Update(e.GetCurrentPoint(tabScroll).Position);
        }), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            var point = e.GetCurrentPoint(tabScroll).Position;
            Update(point);
            if (preview is { } drag)
            {
                int from = sessions.IndexOf(session);
                if (Inside(point) && from >= 0 && from != drag.Destination)
                {
                    sessions.RemoveAt(from);
                    sessions.Insert(drag.Destination, session);
                    DispatcherQueue.TryEnqueue(DrawTabs);
                }
            }
            else
            {
                var local = e.GetCurrentPoint(button).Position;
                if (local.X >= 0 && local.Y >= 0 && local.X <= button.ActualWidth && local.Y <= button.ActualHeight) choose();
            }
            DispatcherQueue.TryEnqueue(Reset);
        }), true);
        button.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, e) =>
        {
            // Button releases capture during pointer-up, before the routed release arrives.
            uint id = e.Pointer.PointerId;
            DispatcherQueue.TryEnqueue(() => { if (pointer == id) Reset(); });
        }), true);
        button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Reset()), true);
        button.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape && preview != null) { Reset(); e.Handled = true; }
        };
        button.Unloaded += (_, _) => Reset();
    }
}

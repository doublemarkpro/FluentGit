using System.Numerics;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using static FluentGit.Chrome;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace FluentGit.Views;

internal sealed class RepositoryReplay : Grid
{
    private static readonly string[] LaneColors = ["#BFE7CC", "#79C8FF", "#F4BD74", "#D7AAF4", "#78DDCB"];
    private readonly FrameworkElement page;
    private readonly string? root;
    private readonly Canvas graph = new() { Width = 440, Height = 94 };
    private readonly TextBlock metadata = Label("", 12, "#C3D9CE");
    private readonly TextBlock subject = Label("", 15, "#F2FBF3", true);
    private readonly UISettings motion = new();
    private readonly DispatcherTimer timer = new();
    private CancellationTokenSource? loading;
    private IReadOnlyList<CommitReplayStep>? steps;
    private int index, maxLane;
    private bool playing;

    internal RepositoryReplay(FrameworkElement page, string? root)
    {
        this.page = page;
        this.root = root;
        Margin = new(12, 18, 28, 18);
        VerticalAlignment = VerticalAlignment.Center;
        RowSpacing = 3;
        for (int i = 0; i < 4; i++) RowDefinitions.Add(AutoRow());
        var heading = Row(8);
        heading.Children.Add(Icon(BranchGlyph, 16, "#BFE7CC"));
        var name = Label(root is null ? L.Text("提交回放") : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root)), 15, "#F2FBF3", true);
        ToolTipService.SetToolTip(name, root ?? name.Text);
        heading.Children.Add(name);
        Place(this, heading);
        Place(this, new Viewbox { Child = graph, Stretch = Stretch.Uniform, MaxHeight = graph.Height,
            HorizontalAlignment = HorizontalAlignment.Stretch }, 1);
        Place(this, metadata, 2); Place(this, subject, 3);
        timer.Tick += (_, _) => Advance();
        Loaded += (_, _) => { motion.AnimationsEnabledChanged += OnMotionChanged; UpdatePlayback(); };
        Unloaded += (_, _) => { motion.AnimationsEnabledChanged -= OnMotionChanged; StopPlayback(); };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdatePlayback());
        page.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdatePlayback());
    }

    private void OnMotionChanged(UISettings _, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        playing = false;
        UpdatePlayback();
    });

    private void StopPlayback()
    {
        timer.Stop();
        playing = false;
        loading?.Cancel();
        loading = null;
    }

    private async void UpdatePlayback()
    {
        if (!IsLoaded || page.Visibility != Visibility.Visible || Visibility != Visibility.Visible) { StopPlayback(); return; }
        if (root is null) { subject.Text = L.Text("打开仓库后可回放提交历史"); return; }
        if (playing || loading != null) return;
        if (steps is null)
        {
            using var request = new CancellationTokenSource();
            loading = request;
            try
            {
                var token = request.Token;
                var repo = await Task.Run(() => GitRepository.OpenAsync(root, token), token);
                token.ThrowIfCancellationRequested();
                var history = await repo.HistoryAsync(take: 12, includeStashes: false, cancellationToken: request.Token);
                request.Token.ThrowIfCancellationRequested();
                steps = CommitReplayStep.FromHistory(history);
                if (steps.Count == 0) subject.Text = L.Text("这个仓库还没有提交");
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (request.IsCancellationRequested) return;
                subject.Text = L.Text("暂时无法读取提交历史");
                ToolTipService.SetToolTip(subject, ex.Message);
                return;
            }
            finally { if (loading == request) loading = null; }
        }
        if (steps.Count == 0) return;
        maxLane = steps.Max(s => s.Lane);
        playing = true;
        timer.Stop();
        graph.Children.Clear();
        index = -1;
        if (motion.AnimationsEnabled && steps.Count > 1) Advance();
        else while (++index < steps.Count) DrawStep(index, false);
    }

    private void Advance()
    {
        if (steps is not { Count: > 0 }) return;
        if (++index == steps.Count) { graph.Children.Clear(); index = 0; }
        DrawStep(index, true);
        timer.Interval = TimeSpan.FromSeconds(index == steps.Count - 1 ? 3.4 : 1.6);
        timer.Start();
    }

    private Point Position(int i) => new(
        steps!.Count == 1 ? graph.Width / 2 : 14 + i * (graph.Width - 28) / (steps.Count - 1),
        maxLane == 0 ? graph.Height / 2 : 14 + (maxLane - steps[i].Lane) * (graph.Height - 28) / maxLane);

    private void DrawStep(int i, bool animate)
    {
        var step = steps![i]; var commit = step.Commit;
        var end = Position(i);
        var ink = Brush(LaneColors[step.Lane % LaneColors.Length]);
        foreach (int p in step.VisibleParents)
        {
            var start = Position(p);
            var midX = (start.X + end.X) / 2;
            var figure = new PathFigure { StartPoint = start, IsFilled = false };
            figure.Segments.Add(new BezierSegment { Point1 = new(midX, start.Y), Point2 = new(midX, end.Y), Point3 = end });
            var geometry = new PathGeometry(); geometry.Figures.Add(figure);
            var parent = steps[p];
            var edge = new ShapePath { Data = geometry, StrokeThickness = 2, IsHitTestVisible = false,
                Stroke = Brush(LaneColors[(commit.Parents[0] == parent.Commit.Hash ? step.Lane : parent.Lane) % LaneColors.Length]) };
            graph.Children.Add(edge);
            if (animate)
            {
                double length = (end.X - start.X + Math.Abs(end.Y - start.Y)) / edge.StrokeThickness + 1;
                edge.StrokeDashArray = [length, length];
                var travel = new DoubleAnimation { From = length, To = 0, Duration = TimeSpan.FromMilliseconds(450), EnableDependentAnimation = true };
                Storyboard.SetTarget(travel, edge); Storyboard.SetTargetProperty(travel, "StrokeDashOffset");
                var story = new Storyboard(); story.Children.Add(travel); story.Begin();
            }
        }
        bool merge = commit.Parents.Count > 1;
        double size = merge ? 16 : 12;
        var node = new Grid { Width = size, Height = size };
        node.Children.Add(new Ellipse { Fill = Brush("#123F36"), Stroke = ink, StrokeThickness = 2.5 });
        if (merge) node.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = ink });
        Canvas.SetLeft(node, end.X - size / 2); Canvas.SetTop(node, end.Y - size / 2); Canvas.SetZIndex(node, 1);
        graph.Children.Add(node);
        string action = merge ? L.Text("合并") : commit.Parents.Count == 0 ? L.Text("初始提交") : L.Text("提交");
        var details = $"{action}  {commit.ShortHash}  ·  {commit.Subject}";
        if (commit.Parents.Count > 0) details += "\n" + L.Text("父提交") + "  " + string.Join(", ", commit.Parents.Select(h => h[..Math.Min(9, h.Length)]));
        Chrome.Name(node, details); ToolTipService.SetToolTip(node, details);
        metadata.Text = $"{action}   {commit.ShortHash}" + (commit.Refs.Length > 0 ? "   ·   " + commit.Refs : "");
        subject.Text = commit.Subject; ToolTipService.SetToolTip(subject, details);
        if (animate)
        {
            var visual = ElementCompositionPreview.GetElementVisual(node);
            visual.CenterPoint = new((float)size / 2, (float)size / 2, 0);
            var pop = visual.Compositor.CreateVector3KeyFrameAnimation();
            pop.InsertKeyFrame(0, Vector3.Zero); pop.InsertKeyFrame(.55f, Vector3.Zero);
            pop.InsertKeyFrame(.84f, new(1.25f)); pop.InsertKeyFrame(1, Vector3.One);
            pop.Duration = TimeSpan.FromMilliseconds(650);
            visual.StartAnimation("Scale", pop);
        }
    }
}

using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ImportWizard
{
    private readonly MainWindow window;
    private readonly ContentDialog dialog;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Grid panel = H.Grid(new GridLength(182), H.Star());
    private readonly ContentControl host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel steps = new() { Padding = new(8, 12, 8, 12), Spacing = 6 };
    private readonly StackPanel body = new() { Spacing = 12, Padding = new(20, 16, 24, 16) };
    private readonly ScrollViewer scroll;
    private readonly TextBlock warning = Wrapped("", 13, "#913C38");
    private readonly ProgressBar progress = new() { Height = 3 };
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);
    private readonly string[] labels = [L.Text("选择工程"), L.Text("选择文件"), L.Text("源码编码"), L.Text("保存版本")];
    private ProjectImport? project;
    private GitRepository? existing, result;
    private int index;
    private bool busy, saving, closed, shareIgnore = true, allSources;
    private string folder, codec = "", note = "", name = "", email = "";
    private ImportTemplate? activeTemplate;
    private ImportOptions Options => new(selected.ToHashSet(StringComparer.Ordinal), shareIgnore, codec, allSources, activeTemplate);
    internal bool Created { get; private set; }

    internal ImportWizard(MainWindow window, XamlRoot root, ElementTheme theme, string initial)
    {
        this.window = window;
        folder = initial;
        var title = Row(9);
        title.Children.Add(Icon("\uE8BE", 19, Green));
        title.Children.Add(Label(L.Text("导入已有工程"), 20, Ink, true));
        title.Children.Add(Label(L.Text("简易模式"), 13, Green));
        host.Content = panel;
        dialog = new ContentDialog { XamlRoot = root, RequestedTheme = theme, Title = title, Content = host,
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"], CloseButtonText = L.Text("取消") };
        dialog.Resources["ContentDialogMaxWidth"] = 964d;
        panel.Background = Brush(Paper);
        panel.CornerRadius = new(8);
        panel.BorderBrush = Brush(Line);
        panel.BorderThickness = new(1);
        Place(panel, new Border { Background = Brush(CanvasColor), BorderBrush = Brush(Line),
            BorderThickness = new(0, 0, 1, 0), Child = new ScrollViewer { Content = steps } });
        var right = new Grid();
        H.Rows(right, H.Star(), H.Auto, H.Auto);
        scroll = new ScrollViewer { Content = body };
        Place(right, scroll);
        warning.Margin = new(20, 6, 20, 12);
        warning.MaxLines = 4;
        warning.IsTextSelectionEnabled = true;
        Place(right, warning, 1);
        Place(right, progress, 2);
        Place(panel, right, column: 1);
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            if (existing != null) { result = existing; dialog.Hide(); }
            else if (project == null) await RunAsync(ScanAsync);
            else await MoveAsync(index + 1);
        };
        dialog.SecondaryButtonClick += async (_, e) => { e.Cancel = true; await MoveAsync(index - 1); };
        dialog.Closing += (_, e) =>
        {
            if (saving && result == null) { e.Cancel = true; return; }
            closed = true;
            lifetime.Cancel();
        };
    }

    internal async Task<GitRepository?> ShowAsync()
    {
        var root = dialog.XamlRoot;
        void Size(XamlRoot sender, XamlRootChangedEventArgs? args)
        {
            panel.Width = Math.Clamp(root.Size.Width - 100, 256, 900);
            panel.Height = Math.Clamp(root.Size.Height - 222, 174, 518);
            panel.ColumnDefinitions[0].Width = new GridLength(panel.Width < 625 ? 0 : 182);
            panel.Children[0].Visibility = panel.Width < 625 ? Visibility.Collapsed : Visibility.Visible;
        }
        Size(root, null);
        root.Changed += Size;
        try
        {
            Render();
            await dialog.ShowAsync();
            return result;
        }
        finally
        {
            root.Changed -= Size;
            lifetime.Dispose();
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (closed || busy) return;
        busy = true;
        ShowWarning("");
        UpdateButtons();
        try { await action(); }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (closed) return;
            ShowWarning(ex.Message);
            if (ex is GitException { InnerException: System.ComponentModel.Win32Exception } && !body.Children.OfType<HyperlinkButton>().Any())
            {
                var link = new HyperlinkButton { Content = L.Text("下载 Git for Windows"), NavigateUri = new Uri("https://git-scm.com/download/win") };
                body.Children.Add(link);
            }
        }
        finally
        {
            busy = saving = false;
            if (!closed) UpdateButtons();
        }
    }

    private async Task MoveAsync(int step) => await RunAsync(async () =>
    {
        if (step > 0 && project == null) return;
        if (step >= 2 && selected.Count == 0) { ShowWarning(L.Text("请先勾选文件。")); return; }
        if (step == 3 && index < 3)
        {
            try { await project!.ValidateAsync(Options, lifetime.Token); }
            catch
            {
                if (!closed && index != 2) { index = 2; Render(); }
                throw;
            }
        }
        if (closed) return;
        if (step == 4)
        {
            saving = true;
            UpdateButtons();
            result = await project!.CreateAsync(Options, note, name, email, lifetime.Token);
            Created = true;
            dialog.Hide();
            return;
        }
        index = step;
        Render();
    });

    private async Task ScanAsync()
    {
        var path = folder.Trim().Trim('"');
        project = null;
        existing = null;
        Render();
        var found = await ProjectImport.ExistingAsync(path, lifetime.Token);
        if (closed) return;
        if (found == null)
        {
            var scan = await ProjectImport.ScanAsync(path, lifetime.Token);
            if (closed) return;
            project = scan;
            activeTemplate = null;
            selected.Clear();
            selected.UnionWith(scan.Files.Where(f => f.Suggested).Select(f => f.Path));
            name = scan.Name;
            email = scan.Email;
            note = L.Format($"保存 {Path.GetFileName(scan.Root)} 的第一个版本");
            codec = scan.SuggestedEncoding;
            allSources = codec == ProjectImport.Keep;
            shareIgnore = true;
        }
        else existing = found;
        folder = path;
        Render();
    }

    private void ShowWarning(string text)
    {
        warning.Text = text;
        warning.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(warning, text);
    }

    private void UpdateButtons()
    {
        host.IsEnabled = !busy;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = busy;
        dialog.CloseButtonText = saving ? "" : L.Text("取消");
        dialog.SecondaryButtonText = index == 0 ? "" : L.Text("上一步");
        dialog.IsSecondaryButtonEnabled = !busy;
        dialog.IsPrimaryButtonEnabled = !busy && index switch
        {
            0 => !string.IsNullOrWhiteSpace(folder),
            1 => selected.Count > 0,
            3 => !string.IsNullOrWhiteSpace(note) && !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(email),
            _ => true
        };
        dialog.PrimaryButtonText = busy ? saving ? L.Text("正在保存…") : L.Text("正在检查…") : index switch
        {
            0 when existing != null => L.Text("打开已有仓库"),
            0 when project == null => L.Text("扫描工程"),
            0 => L.Text("选择文件"),
            1 => L.Text("检查编码"),
            2 => L.Text("确认版本"),
            _ => L.Text("创建并保存")
        };
    }

    private void Render()
    {
        body.Children.Clear();
        ShowWarning("");
        DrawSteps();
        var title = H.Grid(H.Star(), H.Auto);
        title.ColumnSpacing = 10;
        Place(title, Wrapped(index switch
        {
            0 => L.Text("把现有工程交给 Git 管理"),
            1 => L.Text("哪些文件需要保存？"),
            2 => L.Text("确认中文源码的编码"),
            _ => L.Text("确认第一个版本")
        }, 19, Ink, true));
        Place(title, Label(L.Format($"第 {index + 1} 步，共 4 步"), 12, Muted), column: 1);
        body.Children.Add(title);
        switch (index)
        {
            case 0: ShowDirectory(); break;
            case 1: ShowFiles(); break;
            case 2: ShowEncoding(); break;
            case 3: ShowReview(); break;
        }
        scroll.ChangeView(null, 0, null, true);
        UpdateButtons();
    }

    private void DrawSteps()
    {
        steps.Children.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            int step = i;
            bool active = i == index;
            var row = H.Grid(H.Auto, H.Star());
            row.ColumnSpacing = 10;
            var number = Label((i + 1).ToString(), 13, active ? Green : Muted, active);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            Place(row, new Border { BorderBrush = Brush(active || i < index ? Green : Line), BorderThickness = new(1),
                Width = 24, Height = 24, CornerRadius = new(12), Child = i < index ? Icon("\uE73E", 12, Green) : number });
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Wrapped(labels[i], 14, active ? Green : Ink, true));
            if (project != null)
                text.Children.Add(Wrapped(i switch
                {
                    0 => ProjectType,
                    1 => L.Format($"已选 {selected.Count} 项"),
                    2 => codec.Length == 0 ? L.Text("保留原编码") : codec,
                    _ => L.Text("仅保存在本机")
                }, 12));
            Place(row, text, column: 1);
            var link = new Button { Content = row, Padding = new(8, 10, 6, 10), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brush(active ? Tint : CanvasColor),
                BorderThickness = new(0), IsEnabled = i == 0 || project != null };
            Chrome.Name(link, labels[i]);
            link.Click += async (_, _) => { if (step != index) await MoveAsync(step); };
            steps.Children.Add(link);
        }
    }

    private string ProjectType => project!.Project.Types.Count == 0 ? L.Text("普通工程") : string.Join(" / ", project.Project.Types);

    private static TextBlock Wrapped(string text, double size = 13, string color = Muted, bool bold = false)
    {
        var label = Label(text, size, color, bold);
        label.TextWrapping = TextWrapping.Wrap;
        label.TextTrimming = TextTrimming.None;
        return label;
    }

    private static Border Tip(string text)
    {
        var row = H.Grid(H.Auto, H.Star());
        row.ColumnSpacing = 8;
        Place(row, Icon("\uE946", 15, Green));
        Place(row, Wrapped(text, 13, Ink), column: 1);
        return new Border { Child = row, Background = Brush(Tint), CornerRadius = new(6), Padding = new(12, 9, 12, 9) };
    }

    private Grid Detail(string glyph, string title, string subtitle, int? target = null, string? action = null)
    {
        var row = H.Grid(H.Auto, H.Star(), H.Auto);
        row.ColumnSpacing = 10;
        row.Padding = new(12, 10, 12, 10);
        Place(row, Icon(glyph, 16, Green));
        var lines = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(Wrapped(title, 14, Ink, true));
        lines.Children.Add(Wrapped(subtitle, 12));
        Place(row, lines, column: 1);
        if (target is int step)
        {
            var link = new Button { Content = Label(action ?? L.Text("修改"), 13, Green), BorderThickness = new(0),
                Background = Brush(Paper), Padding = new(6, 2, 6, 2) };
            link.Click += async (_, _) => await MoveAsync(step);
            Place(row, link, column: 2);
        }
        return row;
    }

    private static Border Summary(params Grid[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count != 0) stack.Children.Add(new Border { Height = 1, Background = Brush(Line) });
            stack.Children.Add(row);
        }
        return H.Card(stack);
    }
}

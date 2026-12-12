using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentGit.Views;

internal sealed class ChangesConflictDialog : ContentDialog
{
    private readonly ChangesConflict _file;
    private readonly ComboBox _blocks = new() { MinWidth = 130 };
    private readonly TextBlock _progress = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _editor = new() { Spacing = 7 };
    private readonly TextBox _left = CodeBox(true), _right = CodeBox(true), _base = CodeBox(true);
    private readonly TextBox _result = CodeBox(false), _preview = CodeBox(true);
    private readonly Expander _basePanel = new() { Header = L.Text("共同基线"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _takeBase = new() { Content = L.Text("采用基线") };
    private readonly Button _next = new() { Content = L.Text("下一处未解决") };
    private readonly ProgressBar _bar = new();
    private readonly bool _simple;
    private bool _selecting;

    internal ChangesConflictDialog(XamlRoot root, string path, ChangesConflict file, bool simple = false)
    {
        XamlRoot = root;
        Title = L.Text("解决文件冲突");
        PrimaryButtonText = L.Text("保存并暂存");
        CloseButtonText = L.Text("取消");
        IsPrimaryButtonEnabled = false;
        Resources["ContentDialogMaxWidth"] = 820d;
        _file = file;
        _simple = simple;
        _bar.Maximum = file.Blocks.Count;
        var body = new StackPanel { Spacing = 10, Width = Math.Clamp(root.Size.Width - 120, 300, 730) };
        var name = new TextBlock { Text = path + "  ·  " + file.EncodingName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(name);
        if (simple)
        {
            body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = L.Text("先对照共同基线查看两侧改动，再逐段选择或编辑结果，最后预览完整文件并保存。") });
            body.Children.Add(_bar);
            _basePanel.IsExpanded = true;
        }
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        for (var i = 0; i < file.Blocks.Count; i++) _blocks.Items.Add(L.Format($"冲突区块 {i + 1}"));
        var previewButton = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = L.Text("预览整个文件") };
        nav.Children.Add(_blocks); nav.Children.Add(_progress); nav.Children.Add(previewButton);
        if (simple)
        {
            nav.Children.Add(_next);
            _next.Click += (_, _) =>
            {
                for (int i = 1; i <= _file.Blocks.Count; i++)
                {
                    int index = (_blocks.SelectedIndex + i) % _file.Blocks.Count;
                    if (_file.Blocks[index].Resolution != null) continue;
                    _blocks.SelectedIndex = index;
                    break;
                }
            };
        }
        body.Children.Add(nav);
        body.Children.Add(_editor);
        var sides = new Grid { ColumnSpacing = 8 };
        sides.ColumnDefinitions.Add(new()); sides.ColumnDefinitions.Add(new());
        var a = Labeled(simple ? L.Text("我的版本") : "ours", _left);
        var b = Labeled(simple ? L.Text("对方版本") : "theirs", _right);
        Grid.SetColumn(b, 1);
        sides.Children.Add(a); sides.Children.Add(b);
        _editor.Children.Add(sides);
        _basePanel.Content = _base;
        _editor.Children.Add(_basePanel);
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Add(simple ? L.Text("采用我的") : L.Text("采用 ours"), block => block.Ours);
        Add(simple ? L.Text("采用对方") : L.Text("采用 theirs"), block => block.Theirs);
        Add(L.Text("保留两侧"), block => block.Ours + block.Theirs);
        _takeBase.Click += (_, _) => Choose(Active.Ancestor ?? "");
        choices.Children.Add(_takeBase);
        _editor.Children.Add(choices);
        _editor.Children.Add(Labeled(simple ? L.Text("合并结果") : L.Text("区块结果"), _result));
        _result.PlaceholderText = L.Text("选择一个版本，或在此输入合并结果");
        _preview.Visibility = Visibility.Collapsed;
        _preview.Height = 280;
        body.Children.Add(_preview);
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        body.Children.Add(validation);
        PrimaryButtonClick += (_, e) =>
        {
            try { _file.ResolvedBytes(); }
            catch (InvalidOperationException error)
            {
                e.Cancel = true;
                validation.Text = error.Message;
                validation.Visibility = Visibility.Visible;
            }
        };
        Content = new ScrollViewer { MaxHeight = Math.Clamp(root.Size.Height - 260, 140, 520), Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _blocks.SelectionChanged += (_, _) => ShowBlock();
        _result.TextChanging += (_, _) =>
        {
            if (_selecting || _blocks.SelectedIndex < 0) return;
            var text = _result.Text.ReplaceLineEndings(file.Eol);
            if (text.Length > 0 && !text.EndsWith(file.Eol, StringComparison.Ordinal)) text += file.Eol;
            Active.Resolution = text;
            UpdateProgress();
        };
        previewButton.Click += (_, _) =>
        {
            var preview = previewButton.IsChecked == true;
            _editor.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
            _preview.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
            _blocks.IsEnabled = !preview;
            if (preview) _preview.Text = _file.Preview();
            UpdateProgress();
        };
        _blocks.SelectedIndex = 0;

        void Add(string title, Func<ConflictBlock, string> read)
        {
            var button = new Button { Content = title };
            button.Click += (_, _) => Choose(read(Active));
            choices.Children.Add(button);
        }
    }

    private ConflictBlock Active => _file.Blocks[_blocks.SelectedIndex];
    private static StackPanel Labeled(string label, UIElement element)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(UiText.AtSize(new TextBlock { Text = label, Foreground = ChangesPalette.Muted }, 12));
        stack.Children.Add(element);
        return stack;
    }
    private static TextBox CodeBox(bool readOnly)
    {
        var box = new TextBox { IsReadOnly = readOnly, AcceptsReturn = true, FontFamily = new FontFamily("Consolas"),
            FontSize = 12, Height = 84, TextWrapping = TextWrapping.NoWrap, IsSpellCheckEnabled = false };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }
    private void Choose(string result)
    {
        Active.Resolution = result;
        ShowBlock();
    }
    private void ShowBlock()
    {
        if (_blocks.SelectedIndex < 0) return;
        _selecting = true;
        _left.Text = Active.Ours;
        _right.Text = Active.Theirs;
        _basePanel.Visibility = _takeBase.Visibility = Active.Ancestor is null ? Visibility.Collapsed : Visibility.Visible;
        _base.Text = Active.Ancestor ?? "";
        _result.Text = Active.Resolution ?? "";
        _selecting = false;
        UpdateProgress();
    }
    private void UpdateProgress()
    {
        var resolved = _file.Blocks.Count(b => b.Resolution is not null);
        _progress.Text = L.Format($"已解决 {resolved} / {_file.Blocks.Count}");
        _bar.Value = resolved;
        bool complete = resolved == _file.Blocks.Count;
        bool preview = _preview.Visibility == Visibility.Visible;
        _next.IsEnabled = !complete && !preview;
        IsPrimaryButtonEnabled = complete && (!_simple || preview);
        if (_simple && complete && !preview) _progress.Text = L.Text("请预览后保存");
    }
}

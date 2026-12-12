using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private readonly record struct Chord(VirtualKey Key, VirtualKeyModifiers Modifiers)
    {
        public string Text => (Modifiers == CtrlShift ? "Ctrl+Shift+" : Modifiers == CtrlAlt ? "Ctrl+Alt+" :
            Modifiers == VirtualKeyModifiers.Control ? "Ctrl+" : "") +
            (Key == (VirtualKey)0xBE ? "." : Key is >= VirtualKey.Number0 and <= VirtualKey.Number9
                ? ((int)Key - (int)VirtualKey.Number0).ToString() : Key.ToString());
    }

    private static IEnumerable<Chord> AllowedChords()
    {
        for (var key = VirtualKey.F1; key <= VirtualKey.F12; key++) yield return new(key, VirtualKeyModifiers.None);
        foreach (var mod in new[] { VirtualKeyModifiers.Control, CtrlShift, CtrlAlt })
        {
            for (var key = VirtualKey.A; key <= VirtualKey.Z; key++)
                if (mod != VirtualKeyModifiers.Control || key is not (VirtualKey.A or VirtualKey.X or VirtualKey.C or VirtualKey.Y or VirtualKey.Z))
                    yield return new(key, mod);
            for (var key = VirtualKey.Number0; key <= VirtualKey.Number9; key++) yield return new(key, mod);
            foreach (var key in new[] { VirtualKey.PageUp, VirtualKey.PageDown, VirtualKey.Add, VirtualKey.Subtract, (VirtualKey)0xBE })
                yield return new(key, mod);
        }
    }

    private static readonly Dictionary<string, Chord> chords = AllowedChords().ToDictionary(c => c.Text, StringComparer.OrdinalIgnoreCase);
    private static string DefaultKey(ShellCommand cmd) => new Chord(cmd.Key, cmd.Modifiers).Text;
    private Chord Shortcut(ShellCommand cmd) =>
        Settings.Shortcuts.TryGetValue(DefaultKey(cmd), out var text) && chords.TryGetValue(text, out var chord)
            ? chord : new(cmd.Key, cmd.Modifiers);

    private string? ShortcutError(Dictionary<string, string> map)
    {
        var used = new Dictionary<Chord, string>();
        foreach (var cmd in Commands().Where(c => c.Key != VirtualKey.None))
        {
            var original = DefaultKey(cmd);
            var text = map.GetValueOrDefault(original, original);
            if (!chords.TryGetValue(text, out var chord) || chord.Text == "Ctrl+V" && original != "Ctrl+V")
                return L.Text("请输入 Ctrl 组合键或 F1 至 F12，避开文本编辑快捷键。");
            if (used.TryGetValue(chord, out var name))
                return L.Format($"{chord.Text} 冲突：{name} / {cmd.Text}");
            used.Add(chord, cmd.Text);
        }
        return null;
    }

    private async Task ShortcutsAsync()
    {
        var actions = Commands().Where(c => c.Key != VirtualKey.None).ToArray();
        var pending = new Dictionary<string, string>(Settings.Shortcuts);
        var list = new ComboBox { ItemsSource = actions.Select(c => $"{c.Group}  /  {c.Text}   ({DefaultKey(c)})").ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var field = new TextBox { Header = L.Text("快捷键"), PlaceholderText = "Ctrl+Shift+K" };
        var error = Label("", 12); error.TextWrapping = TextWrapping.Wrap;
        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(list); panel.Children.Add(field); panel.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Content = panel,
            Title = L.Text("自定义快捷键"), PrimaryButtonText = L.Text("应用"), SecondaryButtonText = L.Text("恢复默认设置"),
            CloseButtonText = L.Text("取消") };
        string Selected() => DefaultKey(actions[list.SelectedIndex]);
        void ShowCurrent() => field.Text = pending.GetValueOrDefault(Selected(), Selected());
        field.TextChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var text = field.Text.Trim().Replace(" ", "");
            pending[Selected()] = chords.TryGetValue(text, out var chord) ? chord.Text : text;
            var invalid = ShortcutError(pending);
            dialog.IsPrimaryButtonEnabled = invalid == null;
            error.Text = invalid ?? L.Text("支持 Ctrl、Ctrl+Shift、Ctrl+Alt 组合键和 F1 至 F12。");
        };
        dialog.SecondaryButtonClick += (_, e) => { e.Cancel = true; pending.Clear(); field.Text = ""; ShowCurrent(); };
        list.SelectionChanged += (_, _) => { if (list.SelectedIndex >= 0) ShowCurrent(); };
        ShowCurrent();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || ShortcutError(pending) != null) return;
        Settings.Shortcuts = pending.Where(p => p.Key != p.Value).ToDictionary();
        Settings.Save();
        SetKeys();
    }

    private async Task TemplatesAsync()
    {
        var templates = new Dictionary<string, string>(Settings.CommitTemplates);
        var list = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var name = new TextBox { PlaceholderText = L.Text("模板名称"), MaxLength = 80 };
        var content = new TextBox { AcceptsReturn = true, Height = 146, TextWrapping = TextWrapping.Wrap,
            PlaceholderText = L.Text("首行填写主题，空一行后填写正文。"), MaxLength = 8000 };
        var body = new StackPanel { Spacing = 8, MinWidth = 350 };
        body.Children.Add(list); body.Children.Add(name); body.Children.Add(content);
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Title = L.Text("提交模板"),
            PrimaryButtonText = L.Text("保存"), SecondaryButtonText = L.Text("删除"), CloseButtonText = L.Text("取消"), Content = body };
        void Validate()
        {
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(content.Text)
                && (!templates.ContainsKey(name.Text.Trim()) || list.SelectedIndex > 0 && (string)list.SelectedItem == name.Text.Trim());
            dialog.IsSecondaryButtonEnabled = list.SelectedIndex > 0;
        }
        list.SelectionChanged += (_, _) =>
        {
            name.Text = list.SelectedIndex > 0 ? (string)list.SelectedItem : "";
            content.Text = templates.GetValueOrDefault(name.Text, "");
            Validate();
        };
        name.TextChanged += (_, _) => Validate(); content.TextChanged += (_, _) => Validate();
        list.ItemsSource = templates.Keys.Order().Prepend(L.Text("新建模板")).ToArray();
        list.SelectedIndex = 0; Validate();
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return;
        if (list.SelectedIndex > 0) templates.Remove((string)list.SelectedItem);
        if (result == ContentDialogResult.Primary) templates[name.Text.Trim()] = content.Text.Trim();
        Settings.CommitTemplates = templates;
        Settings.Save();
    }
}

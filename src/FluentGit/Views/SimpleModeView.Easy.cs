using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private EasyLocalData Local => EasyLocalData.For(repo);
    private DispatcherTimer? draftTimer;
    private bool dirtyDraft;

    private void ScheduleDraft()
    {
        if (state == null || customNote == null) return;
        Local.Drafts[state.Branch] = customNote;
        dirtyDraft = true;
        if (draftTimer == null)
        {
            draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            draftTimer.Tick += (_, _) => FlushDraft();
        }
        draftTimer.Stop();
        draftTimer.Start();
    }

    internal void FlushDraft(bool clear = false)
    {
        draftTimer?.Stop();
        if (clear && state != null) dirtyDraft |= Local.Drafts.Remove(state.Branch);
        if (dirtyDraft) dirtyDraft = !Local.Save();
    }

    private Task IgnoreSuggestionsAsync() => window.RunAsync(L.Text("智能建议"), async () =>
    {
        var results = await repo.InspectProjectAsync();
        if (XamlRoot == null) return;
        if (results.SuggestedIgnores.Count > 0) await IgnoreAsync(results.SuggestedIgnores.ToArray());
        else await new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("智能建议"),
            Content = L.Text("未找到建议忽略的未跟踪文件。"), CloseButtonText = L.Text("关闭")
        }.ShowAsync();
    }, true);

    private ScrollViewer ConflictGuide(WorkingFile file, RepositorySnapshot snapshot)
    {
        var content = new StackPanel { Padding = new(14), Spacing = 8 };
        content.Children.Add(Label(file.Path, 14, Ink, true));
        int remaining = snapshot.Changes.Count(f => f.Conflict);
        content.Children.Add(Label(L.Format($"待解决的文件还有 {remaining} 个"), 13, Muted));
        if (snapshot.Operation is null or "merge")
        {
            content.Children.Add(Hint(L.Text("双方都修改了这个文件。逐段选择我的版本、对方版本，或直接编辑合并结果。保存前请预览整个文件。")));
            content.Children.Add(ActionButton(L.Text("解决文件冲突"), "\uE70F", () => mutate(L.Text("解决文件冲突"), async () =>
            {
                var original = await repo.ReadConflictTextAsync(file.Path);
                var doc = new ChangesConflict(original);
                var dialog = new ChangesConflictDialog(XamlRoot, file.Path, doc, simple: true) { RequestedTheme = ActualTheme };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    await repo.ResolveTextAsync(file.Path, original, doc.ResolvedBytes());
            }), true));
        }
        content.Children.Add(Hint(L.Text("二进制文件、删除冲突或变基请在专业模式处理。全部解决后，在专业模式的本地更改中完成当前操作。")));
        content.Children.Add(ActionButton(L.Text("切换到专业模式"), "\uE8A7", ProfessionalChangesAsync));
        return new ScrollViewer { Content = content };
    }

    private async Task ProfessionalChangesAsync()
    {
        await professional();
        if (Parent is RepositoryPage { IsSimple: false } session) await session.ShowAsync("changes");
    }

    private Task RecoverFileAsync(string hash, string path) => mutate(L.Text("找回此文件"), async () =>
    {
        var review = await repo.ReviewVersionFileAsync(hash, path);
        if (await ConfirmFileAsync(XamlRoot, ActualTheme, review, hash[..8]))
            await repo.RestoreDiscardAsync(review);
    });

    internal static async Task<bool> ConfirmFileAsync(XamlRoot root, ElementTheme theme, DiscardRestore review, string origin)
    {
        var stack = new StackPanel { Width = Math.Clamp(root.Size.Width - 120, 280, 700), Spacing = 9 };
        stack.Children.Add(Hint(review.Copy.Path + "  ·  " + origin));
        stack.Children.Add(Hint(review.Identical ? L.Text("文件内容相同，无需恢复。") :
            L.Text("只写入这个文件。已有内容会备份到丢弃记录，暂存区保持不变。")));
        var panels = H.Grid(H.Star(), H.Star());
        panels.ColumnSpacing = 12;
        void Add(int column, string title, DiscardPreview? preview)
        {
            var side = new StackPanel { Spacing = 6 };
            side.Children.Add(Label(title + (preview == null ? "" : $"  ·  {preview.Length:N0} B"), 13, Ink, true));
            var text = preview == null ? L.Text("文件不存在") : preview.Text ?? "SHA256\n" + preview.Sha256;
            if (preview?.Truncated == true) text += "\n…";
            var box = new TextBox { IsReadOnly = true, AcceptsReturn = true, Text = text,
                Height = Math.Clamp(root.Size.Height - 380, 110, 330), TextWrapping = TextWrapping.Wrap,
                FontFamily = CodeTypeface.FileTree.Family, FontSize = CodeTypeface.FileTree.Size };
            Chrome.Name(box, title);
            side.Children.Add(box);
            Place(panels, side, column: column);
        }
        Add(0, L.Text("本机当前内容"), review.Current);
        Add(1, L.Text("恢复后内容"), review.Saved);
        stack.Children.Add(panels);
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = theme, Title = L.Text("找回此文件"),
            Content = stack, IsPrimaryButtonEnabled = !review.Identical, PrimaryButtonText = L.Text("恢复文件"),
            CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = 780d;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static readonly string[] MarkColors = ["#2183CE", "#22845A", "#A45B22", "#9954C7", "#D04C62"];
    private static string MarkColor(EasyLocalData.Mark mark) => MarkColors[Math.Clamp(mark.Color, 0, MarkColors.Length - 1)];

    private Task EditMarkAsync(GitCommit version) => window.RunAsync(L.Text("收藏与备注"), async () =>
    {
        var old = Local.Marks.GetValueOrDefault(version.Hash);
        var body = DialogBody(version.ShortHash + "  ·  " + version.Subject);
        var star = new CheckBox { Content = L.Text("收藏此版本"), IsChecked = old?.Starred ?? true };
        var note = new TextBox { Header = L.Text("本地备注"), Text = old?.Note ?? "", MaxLength = 256 };
        var color = new ComboBox { Header = L.Text("标记颜色"), HorizontalAlignment = HorizontalAlignment.Stretch };
        string[] names = [L.Text("蓝色"), L.Text("绿色"), L.Text("橙色"), L.Text("紫色"), L.Text("红色")];
        for (int i = 0; i < names.Length; i++)
        {
            var line = Row();
            line.Children.Add(new Border { Width = 15, Height = 15, CornerRadius = new(3), Background = Brush(MarkColors[i]) });
            line.Children.Add(Label(names[i], 13));
            color.Items.Add(new ComboBoxItem { Content = line });
        }
        color.SelectedIndex = Math.Clamp(old?.Color ?? 0, 0, names.Length - 1);
        body.Children.Add(star);
        body.Children.Add(note);
        body.Children.Add(color);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("收藏与备注"),
            Content = body, PrimaryButtonText = L.Text("保存"), SecondaryButtonText = old == null ? "" : L.Text("移除标记"),
            CloseButtonText = L.Text("取消")
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None) return;
        if (choice == ContentDialogResult.Secondary) Local.Marks.Remove(version.Hash);
        else Local.Marks[version.Hash] = new(note.Text.Trim(), star.IsChecked == true, color.SelectedIndex);
        if (!Local.Save())
        {
            if (old == null) Local.Marks.Remove(version.Hash);
            else Local.Marks[version.Hash] = old;
            throw new IOException(Local.SaveError);
        }
        await NavigateAsync("history", version.Hash);
    });

    private Task OpenMarksAsync() => window.RunAsync(L.Text("收藏与备注"), async () =>
    {
        var entries = Local.Marks.Where(p => p.Key.Length is 40 or 64 && p.Key.All(char.IsAsciiHexDigit))
            .OrderByDescending(p => p.Value.Starred).ToArray();
        var list = new ListView { MaxHeight = Math.Clamp(XamlRoot.Size.Height - 300, 100, 380),
            Width = Math.Clamp(XamlRoot.Size.Width - 130, 265, 385) };
        foreach (var (hash, mark) in entries)
        {
            var line = new Border { BorderBrush = Brush(MarkColor(mark)), BorderThickness = new(3, 0, 0, 0),
                Padding = new(8, 0, 0, 0), Child = Label((mark.Starred ? "★  " : "") + hash[..8] + "  " + mark.Note, 13) };
            ToolTipService.SetToolTip(line, mark.Note + "\n" + hash);
            list.Items.Add(line);
        }
        if (entries.Length > 0) list.SelectedIndex = 0;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("收藏与备注"),
            Content = entries.Length == 0 ? L.Text("在版本记录中点击星标，即可收藏版本并添加本地备注。") : list,
            PrimaryButtonText = entries.Length > 0 ? L.Text("查看版本") : "", CloseButtonText = L.Text("关闭")
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedIndex >= 0)
            await NavigateAsync("history", entries[list.SelectedIndex].Key);
    });
}

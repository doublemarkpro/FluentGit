using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

public sealed record SyncRequest(bool Push, string LocalBranch, string Remote, string RemoteBranch, bool SetUpstream,
    string? ExpectedRemoteTip, bool FollowTags, PullStrategy Strategy)
{
    public Task ExecuteAsync(GitRepository repo, CancellationToken token) => Push
        ? repo.PushBranchAsync(LocalBranch, Remote, RemoteBranch, SetUpstream, ExpectedRemoteTip, FollowTags, token)
        : repo.PullBranchAsync(LocalBranch, Remote, RemoteBranch, Strategy, token);
}

public static class SyncDialog
{
    internal static AutoSuggestBox Search(string header, Func<IEnumerable<string>> choices)
    {
        var field = new AutoSuggestBox { Header = header, PlaceholderText = L.Text("输入名称筛选"), QueryIcon = new SymbolIcon(Symbol.Find) };
        void Filter() => field.ItemsSource = choices().Where(s => s.Contains(field.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        field.TextChanged += (_, _) => Filter();
        field.GotFocus += (_, _) => { field.ItemsSource = choices().ToArray(); };
        field.QuerySubmitted += (_, e) =>
        {
            if (e.ChosenSuggestion is string choice) field.Text = choice;
            else { Filter(); field.IsSuggestionListOpen = true; }
        };
        field.SuggestionChosen += (_, e) => field.Text = (string)e.SelectedItem;
        return field;
    }

    internal static ContentDialog Form(XamlRoot root, string title, StackPanel fields, string primary)
    {
        fields.Width = Math.Clamp(root.Size.Width - 96, 255, 430);
        return new ContentDialog { XamlRoot = root, RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            Title = title, PrimaryButtonText = primary, CloseButtonText = L.Text("取消"),
            Content = new ScrollViewer { Content = fields, MaxHeight = Math.Max(180, root.Size.Height - 220) }, DefaultButton = ContentDialogButton.Close };
    }

    public static async Task<SyncRequest?> ChooseAsync(XamlRoot root, GitRepository repo, bool push)
    {
        var state = await repo.SnapshotAsync();
        if (state.Remotes.Count == 0) throw new InvalidOperationException(L.Text("请先为仓库添加远程。"));
        if (!push && state.Detached) throw new InvalidOperationException(L.Text("请先切换到需要拉取的本地分支。"));
        var locals = state.Branches.Where(b => !b.Remote).ToList();
        if (push && locals.Count == 0) throw new InvalidOperationException(L.Text("请先创建提交和本地分支。"));
        var current = locals.FirstOrDefault(b => b.Current) ?? locals.FirstOrDefault();
        var local = Search(L.Text("本地分支"), () => locals.Select(b => b.Name));
        local.Text = push ? current!.Name : state.Branch;
        local.IsEnabled = push;
        var remote = new ComboBox { Header = L.Text("远程"), ItemsSource = state.Remotes, HorizontalAlignment = HorizontalAlignment.Stretch };
        remote.SelectedItem = state.Remotes.Contains(current?.UpstreamRemote ?? "") ? current!.UpstreamRemote :
            state.Remotes.Contains("origin") ? "origin" : state.Remotes[0];
        var target = Search(L.Text("远程分支"), () => RemoteBranches().Select(b => b.Name[(RemoteName().Length + 1)..]));
        var mode = new ComboBox { Header = L.Text("整合方式"), ItemsSource = new[] { L.Text("仅快进"), L.Text("合并"), L.Text("变基") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var track = new CheckBox { Content = L.Text("设置为本地分支的上游") };
        var tags = new CheckBox { Content = L.Text("同时推送可达的附注标签") };
        var lease = new CheckBox { Content = L.Text("带保护的强制推送") };
        var details = Label("", 12, Muted);
        details.TextWrapping = TextWrapping.Wrap; details.TextTrimming = TextTrimming.None;
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(local); fields.Children.Add(remote); fields.Children.Add(target);
        if (push) { fields.Children.Add(track); fields.Children.Add(tags); fields.Children.Add(lease); }
        else fields.Children.Add(mode);
        fields.Children.Add(details);
        var dialog = Form(root, push ? L.Text("推送分支") : L.Text("拉取到 ") + state.Branch, fields, push ? L.Text("推送") : L.Text("拉取"));
        string RemoteName() => remote.SelectedItem as string ?? "";
        IEnumerable<GitBranch> RemoteBranches() => state.Branches.Where(b => b.Remote && b.Name.StartsWith(RemoteName() + "/", StringComparison.Ordinal));
        GitBranch? LocalBranch() => locals.FirstOrDefault(b => b.Name == local.Text);
        GitBranch? RemoteTip() => RemoteBranches().FirstOrDefault(b => b.Name == RemoteName() + "/" + target.Text);
        (string Local, string Remote)? previous = null;
        void Defaults()
        {
            var choice = (local.Text, RemoteName());
            // WinUI may deliver initial TextChanged/SelectionChanged when the dialog is first displayed.
            if (previous == choice) return;
            previous = choice;
            var selected = LocalBranch();
            target.Text = selected?.UpstreamRemote == RemoteName() && selected.UpstreamBranch.Length > 0
                ? selected.UpstreamBranch : local.Text;
            track.IsChecked = selected is not null && selected.Upstream.Length == 0;
            lease.IsChecked = false;
        }
        void Validate()
        {
            var tip = RemoteTip();
            lease.IsEnabled = tip is not null;
            if (tip is null) lease.IsChecked = false;
            dialog.IsPrimaryButtonEnabled = (!push || LocalBranch() is not null) && !string.IsNullOrWhiteSpace(target.Text) && RemoteName().Length > 0;
            var branch = LocalBranch();
            details.Text = lease.IsChecked == true && tip is not null
                ? L.Text("仅当远程分支仍指向 ") + tip.Hash[..8] + L.Text(" 时覆盖其历史。")
                : branch?.UpstreamGone == true ? L.Text("此本地分支原先跟踪的上游已不存在。")
                : branch is { Upstream.Length: > 0 } ? L.Format($"相对 {branch.Upstream} 领先 {branch.Ahead} 条，落后 {branch.Behind} 条。") : "";
            details.Visibility = details.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        Defaults(); Validate();
        remote.SelectionChanged += (_, _) => { Defaults(); Validate(); };
        local.TextChanged += (_, _) => { Defaults(); Validate(); };
        target.TextChanged += (_, _) => Validate();
        lease.Checked += (_, _) => Validate(); lease.Unchecked += (_, _) => Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return new(push, local.Text, RemoteName(), target.Text.Trim(), track.IsChecked == true,
            push && lease.IsChecked == true ? RemoteTip()?.Hash : null, tags.IsChecked == true, (PullStrategy)mode.SelectedIndex);
    }

    public static async Task<bool> TrackAsync(XamlRoot root, GitRepository repo, string localBranch)
    {
        var state = await repo.SnapshotAsync();
        var local = state.Branches.Single(b => !b.Remote && b.Name == localBranch);
        var choices = state.Branches.Where(b => b.Remote || b.Name != localBranch).Select(b => (b.Remote ? "refs/remotes/" : "refs/heads/") + b.Name).ToArray();
        var upstream = Search(L.Text("上游分支"), () => choices);
        upstream.Text = choices.FirstOrDefault(n => n == "refs/remotes/" + local.Upstream || n == "refs/heads/" + local.Upstream) ?? "";
        var clear = new CheckBox { Content = L.Text("移除上游跟踪关系"), IsEnabled = local.Upstream.Length > 0 };
        var fields = new StackPanel { Spacing = 10 }; fields.Children.Add(upstream); fields.Children.Add(clear);
        var dialog = Form(root, L.Format($"设置 {localBranch} 的上游"), fields, L.Text("保存"));
        void Validate()
        {
            upstream.IsEnabled = clear.IsChecked != true;
            dialog.IsPrimaryButtonEnabled = clear.IsChecked == true || choices.Contains(upstream.Text, StringComparer.Ordinal);
        }
        clear.Checked += (_, _) => Validate(); clear.Unchecked += (_, _) => Validate(); upstream.TextChanged += (_, _) => Validate();
        Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        await repo.SetUpstreamAsync(localBranch, clear.IsChecked == true ? null : upstream.Text);
        return true;
    }
}

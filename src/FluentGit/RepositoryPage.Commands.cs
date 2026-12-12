using System.Diagnostics;
using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryPage
{
    private async Task MutateAsync(string title, Func<Task> work)
    {
        if (IsWorking) return;
        commandRunning = true; IsHitTestVisible = false;
        try
        {
            await window.RunAsync(title, async () =>
            {
                try { await work(); }
                finally { await RefreshAsync(); }
            });
        }
        finally { commandRunning = false; IsHitTestVisible = true; }
    }
    private Task ConfirmWriteAsync(string title, string text, Func<Task> action) => window.RunAsync(title, async () =>
    {
        if (await window.DialogAsync(title, text, title)) await MutateAsync(title, action);
    });
    private MenuFlyout BranchMenu(GitBranch b)
    {
        var menu = new MenuFlyout(); var fullRef = (b.Remote ? "refs/remotes/" : "refs/heads/") + b.Name;
        AddGraphVisibilityItem(menu, fullRef);
        menu.Items.Add(Item(pinned.Contains(fullRef) ? L.Text("取消固定") : L.Text("固定到侧栏"), () =>
        { if (!pinned.Remove(fullRef)) pinned.Add(fullRef); SaveSidebar(); BuildSidebar(); return Task.CompletedTask; }));
        menu.Items.Add(Item(L.Text("从此分支创建工作树…"), () => WorktreeFromAsync(fullRef)));
        if (!b.Remote) menu.Items.Add(Item(L.Text("设置上游分支…"), () => MutateAsync(L.Text("设置上游"), async () => { await SyncDialog.TrackAsync(XamlRoot, Repository, b.Name); })));
        if (!b.Current && !Repository.IsBare)
        {
            if (b.Remote) menu.Items.Add(Item(L.Text("检出为本地跟踪分支…"), () => window.RunAsync(L.Text("检出分支"), async () =>
            {
                var localName = await window.PromptAsync(L.Text("跟踪 ") + b.Name, L.Text("本地分支名"), L.Text("检出"), b.Name[(b.Name.IndexOf('/') + 1)..]);
                if (localName is not null) await MutateAsync(L.Text("检出分支"), () => Repository.CreateBranchAsync(localName, fullRef, true));
            })));
            else menu.Items.Add(Item(L.Text("切换到此分支"), () => MutateAsync(L.Text("切换分支"), () => Repository.CheckoutAsync(b.Name))));
            menu.Items.Add(Item(L.Text("合并到当前分支"), () => ConfirmWriteAsync(L.Text("合并"), b.Name + " → " + snapshot?.Branch, () => Repository.MergeAsync(fullRef))));
            menu.Items.Add(Item(L.Text("将当前分支变基到这里"), () => ConfirmWriteAsync(L.Text("变基"), snapshot?.Branch + " → " + b.Name, () => Repository.RebaseAsync(fullRef))));
        }
        menu.Items.Add(Item(L.Text("浏览分支文件树"), () => NavigateAsync("files", fullRef)));
        menu.Items.Add(Item(L.Text("与 HEAD 比较…"), () => CompareAsync(fullRef)));
        if (!b.Remote)
            menu.Items.Add(Item(L.Text("重命名分支…"), () => window.RunAsync(L.Text("重命名分支"), async () =>
            {
                if (await window.PromptAsync(L.Text("重命名 ") + b.Name, L.Text("新分支名"), L.Text("保存"), b.Name) is string name && name != b.Name)
                    await MutateAsync(L.Text("重命名分支"), () => Repository.RenameBranchAsync(b.Name, name));
            })));
        if (!b.Remote && !b.Current) menu.Items.Add(Item(L.Text("删除本地分支"), () => ConfirmWriteAsync(L.Text("删除分支"), b.Name, () => Repository.DeleteBranchAsync(b.Name))));
        return menu;
    }

    internal Task NewBranchAsync() => window.RunAsync(L.Text("新建分支"), async () =>
    {
        var input = new TextBox { Header = L.Text("分支名"), MinWidth = 320 };
        var checkout = new CheckBox { Content = L.Text("创建后切换到新分支"), IsChecked = !Repository.IsBare, IsEnabled = !Repository.IsBare };
        var form = new StackPanel { Spacing = 10 }; form.Children.Add(input); form.Children.Add(checkout);
        if (await window.DialogAsync(L.Text("从 HEAD 新建分支"), form, L.Text("创建")))
            await MutateAsync(L.Text("新建分支"), () => Repository.CreateBranchAsync(input.Text.Trim(), checkout: checkout.IsChecked == true));
    });
    internal Task NewTagAsync() => window.RunAsync(L.Text("新建标签"), async () =>
    {
        var tag = new TextBox { Header = L.Text("标签名"), MinWidth = 330 };
        var note = new TextBox { Header = L.Text("附注（留空创建轻量标签）"), AcceptsReturn = true };
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(tag); form.Children.Add(note);
        if (await window.DialogAsync(L.Text("为 HEAD 添加标签"), form, L.Text("创建")))
            await MutateAsync(L.Text("创建标签"), () => string.IsNullOrWhiteSpace(note.Text) ? Repository.CreateTagAsync(tag.Text.Trim()) : Repository.AnnotateTagAsync(tag.Text.Trim(), note.Text));
    });
    internal Task StashAsync() => window.RunAsync(L.Text("储藏更改"), async () =>
    {
        var message = new TextBox { Header = L.Text("说明（可选）"), MinWidth = 330 };
        var include = new CheckBox { Content = L.Text("包含未跟踪的文件"), IsChecked = true };
        var keep = new CheckBox { Content = L.Text("保留当前暂存区") };
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(message); form.Children.Add(include); form.Children.Add(keep);
        if (await window.DialogAsync(L.Text("储藏本地更改"), form, L.Text("储藏")))
            await MutateAsync(L.Text("储藏"), () => Repository.SaveStashAsync(message.Text.Trim(), include.IsChecked == true, keep.IsChecked == true));
    });
    private Task AddRemoteAsync() => window.RunAsync(L.Text("添加远程"), async () =>
    {
        var name = new TextBox { Header = L.Text("名称"), Text = snapshot?.Remotes.Count == 0 ? "origin" : "" };
        var url = new TextBox { Header = L.Text("远程地址"), MinWidth = 340 };
        var form = new StackPanel { Spacing = 10 }; form.Children.Add(name); form.Children.Add(url);
        if (await window.DialogAsync(L.Text("添加远程仓库"), form, L.Text("添加")))
        {
            if (string.IsNullOrWhiteSpace(url.Text)) throw new ArgumentException(L.Text("请输入远程地址。"));
            await MutateAsync(L.Text("添加远程"), () => Repository.AddRemoteAsync(name.Text.Trim(), url.Text.Trim()));
        }
    });
    internal Task SyncAsync(bool push) => window.RunAsync(push ? L.Text("推送设置") : L.Text("拉取设置"), async () =>
    {
        if (await SyncDialog.ChooseAsync(XamlRoot, Repository, push) is not { } request) return;
        var action = push ? L.Text("推送") : L.Text("拉取");
        await MutateAsync(action, () => window.NetworkAsync(action, token => request.ExecuteAsync(Repository, token)));
    });
    internal Task FetchSelectedAsync() => window.RunAsync(L.Text("获取设置"), async () =>
    {
        if (snapshot is not { Remotes.Count: > 0 } state) throw new InvalidOperationException(L.Text("请先添加远程仓库。"));
        var targets = new[] { L.Text("全部远程") }.Concat(state.Remotes).ToArray();
        var remote = new ComboBox { Header = L.Text("远程仓库"), ItemsSource = targets, SelectedIndex = 0, MinWidth = 270 };
        if (await window.DialogAsync(L.Text("获取远程更新"), remote, L.Text("获取")))
            await MutateAsync(L.Text("获取"), () => window.NetworkAsync(L.Text("获取"), token => Repository.FetchAsync(remote.SelectedIndex == 0 ? null : (string)remote.SelectedItem, token)));
    });
    internal Task ShowAsync(string target) => IsSimple ? simple!.NavigateAsync(target) : NavigateAsync(target);
    internal Task ToggleAuxiliaryViewAsync() => ShowAsync(view switch
    {
        "changes" => "ignored", "ignored" => "changes", "reflog" => "history", _ => "reflog"
    });
    internal Task CustomActionsAsync() => MutateAsync(L.Text("自定义操作"),
        () => CustomActionsDialog.RunAsync(XamlRoot, Repository, view == "changes" ? changes.SelectedChangePath : null, revision));
    internal Task ShowToolAsync(string tool) { browser.SelectTool(tool); return NavigateAsync("tools"); }
    internal Task ShowHeadAsync() => ShowCommitAsync("HEAD");
    internal async Task ShowCommitAsync(string revision)
    {
        if (IsSimple) await simple!.NavigateAsync("history", revision);
        else { await ShowAsync("history"); await history.JumpToAsync(revision); }
    }
    internal async Task GraphOptionsAsync() { if (view != "history") await ShowAsync("history"); history.ShowHistoryOptions(head); }
    internal async Task ToggleDetailsAsync() { if (view != "history") await ShowAsync("history"); history.ToggleInspector(); }
    internal async Task BisectAsync() { if (view != "history") await ShowAsync("history"); await history.BisectDialogAsync(); }
    internal async Task ApplyPatchAsync(bool paste)
    {
        if (view != "changes") await ShowAsync("changes");
        if (paste) await changes.ApplyPatchFromClipboardAsync(); else await changes.ApplyPatchFromFileAsync();
    }
    internal Task CompareHeadAsync() => CompareAsync(revision ?? snapshot?.Branches.FirstOrDefault(b => !b.Current)?.Name ?? "HEAD");
    internal Task RebaseAsync() => MutateAsync(L.Text("交互式变基"), async () => { await RebaseDialog.ShowAsync(XamlRoot, Repository); });
    internal Task WorktreesAsync() => window.RunAsync(L.Text("管理工作树"), async () =>
    {
        var path = await WorktreeDialog.ShowAsync(XamlRoot, Repository, InheritWorktreeAsync);
        await RefreshAsync();
        if (path is not null) await window.OpenAsync(path);
    });
    private Task WorktreeFromAsync(string start) => window.RunAsync(L.Text("创建工作树"), async () =>
    {
        if (await WorktreeDialog.CreateAsync(XamlRoot, Repository, start) is not string path) return;
        await InheritWorktreeAsync(path);
        await RefreshAsync();
        await window.OpenAsync(path);
    });
    private async Task InheritWorktreeAsync(string path)
    {
        var target = await GitRepository.OpenAsync(path);
        await Repository.CopyGraphDisplayToAsync(target);
        window.Settings.PinnedRefs[target.Root] = pinned.ToArray();
        window.Settings.Collapsed[target.Root] = folded.ToArray();
        window.Settings.Save();
    }
    private async Task PathHistoryAsync(string rev, string path, bool directory)
    {
        view = "history"; revision = rev; UpdateSidebarSelection(); panel.Content = history; await history.LoadPathAsync(Repository, rev, path, directory);
    }
    internal IEnumerable<(string Text, Func<Task> Run)> ReferenceCommands()
    {
        if (snapshot is not { } s) yield break;
        foreach (var b in s.Branches) yield return (b.Name, () => NavigateAsync("history", FullRef(b)));
        foreach (var t in s.Tags) yield return (t, () => NavigateAsync("history","refs/tags/"+t));
    }
    private void ExtraCommands(CommandBar bar)
    {
        void Add(string label, Func<Task> action)
        {
            var button = new AppBarButton { Label = label };
            button.Click += async (_, _) => await action();
            bar.SecondaryCommands.Add(button);
        }
        Add(L.Text("比较两个版本…"), CompareHeadAsync);
        if (!Repository.IsBare) Add(L.Text("交互式变基…"), RebaseAsync);
        bar.SecondaryCommands.Add(new AppBarSeparator());
        Add(L.Text("添加远程仓库…"), AddRemoteAsync);
        Add(L.Text("提交者身份…"), EditIdentityAsync);
        bar.SecondaryCommands.Add(new AppBarSeparator());
        Add(L.Text("在资源管理器中打开"), () => window.RunAsync(L.Text("打开目录"), () =>
        {
            Process.Start(new ProcessStartInfo(Repository.Root) { UseShellExecute = true }); return Task.CompletedTask;
        }));
    }
    private Task CompareAsync(string left) => window.RunAsync(L.Text("比较版本"), async () =>
        { await new CompareDialog(XamlRoot, Repository, left, "HEAD").ShowAsync(); });
    private Task EditRemoteAsync(string remote) => window.RunAsync(L.Text("修改远程地址"), async () =>
    {
        var currentUrl = await Repository.RemoteUrlAsync(remote);
        if (await window.PromptAsync(L.Text("修改 ") + remote, L.Text("远程地址"), L.Text("保存"), currentUrl) is string url && url != currentUrl)
            await MutateAsync(L.Text("修改远程地址"), () => Repository.SetRemoteUrlAsync(remote, url));
    });
    private Task EditIdentityAsync() => window.RunAsync(L.Text("设置提交者身份"), async () =>
    {
        var identity = await Repository.IdentityAsync();
        var name = new TextBox { Header = L.Text("姓名"), Text = identity.Name, MinWidth = 320 };
        var email = new TextBox { Header = L.Text("电子邮箱"), Text = identity.Email };
        var fields = new StackPanel { Spacing = 10 }; fields.Children.Add(name); fields.Children.Add(email);
        if (await window.DialogAsync(L.Text("当前仓库的提交者身份"), fields, L.Text("保存")))
            await MutateAsync(L.Text("保存身份"), () => Repository.SetIdentityAsync(name.Text.Trim(), email.Text.Trim()));
    });
}

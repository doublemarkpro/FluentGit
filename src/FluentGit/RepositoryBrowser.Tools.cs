using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryBrowser
{
    private async Task ToolsAsync(int id)
    {
        var body = new StackPanel { Spacing = 14 };
        string[] choices = repo.IsBare ? ["提交签名","GitHub 通知","GitHub 账户","托管访问令牌"] : ["子模块", "Git LFS", "Git-flow", "提交签名", "GitHub 通知","GitHub 账户","托管访问令牌"];
        if (!choices.Contains(tool)) tool = choices[0];
        var picker = new ComboBox { ItemsSource = choices.Select(L.Text).ToArray(), SelectedIndex = Array.IndexOf(choices, tool), MinWidth = 180 };
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0 || choices[picker.SelectedIndex] == tool) return;
            tool = choices[picker.SelectedIndex]; await window.RunAsync(L.Text("加载扩展"), () => LoadAsync("tools", null));
        };
        body.Children.Add(picker);
        var actions = Row(); var output = Code("");
        output.TextWrapping = TextWrapping.Wrap;
        void Act(string title, string glyph, Func<Task> work) =>
            actions.Children.Add(Button(title, glyph, async (_, _) => await window.RunAsync(title, work)));
        async Task ConfirmAsync(string label, string detail, Func<Task> work)
        {
            if (await window.DialogAsync(label, detail, label)) await mutate(label, work);
        }
        string info;
        switch (tool)
        {
            case "子模块":
                info = (await repo.SubmodulesAsync()).TrimEnd();
                if (info == "") info = L.Text("此仓库尚未配置子模块。");
                Act(L.Text("添加子模块"), "\uE710", async () =>
                {
                    var address = new TextBox { Header = L.Text("源仓库地址"), MinWidth = 330 };
                    var path = new TextBox { Header = L.Text("仓库内的相对路径") };
                    var fields = new StackPanel { Spacing = 9 }; fields.Children.Add(address); fields.Children.Add(path);
                    if (await window.DialogAsync(L.Text("添加子模块"), fields, L.Text("添加")))
                        await mutate(L.Text("添加子模块"), () => repo.AddSubmoduleAsync(address.Text.Trim(), path.Text.Trim()));
                });
                Act(L.Text("初始化并更新"), "\uE895", () => ConfirmAsync(L.Text("更新子模块"), L.Text("检出此仓库记录的子模块版本，包括嵌套子模块。"), () => repo.UpdateSubmodulesAsync()));
                break;
            case "Git LFS":
                try { info = (await repo.LfsFilesAsync()).TrimEnd(); if (info == "") info = L.Text("当前提交没有 Git LFS 文件。"); }
                catch (GitException e) { info = e.Message; break; }
                Act(L.Text("跟踪文件模式"), "\uE710", async () =>
                {
                    if (await window.PromptAsync(L.Text("使用 LFS 跟踪文件"), L.Text("文件模式"), L.Text("跟踪"), "*.psd") is string pattern)
                        await mutate(L.Text("配置 LFS"), () => repo.TrackLfsAsync(pattern));
                });
                Act(L.Text("拉取 LFS 对象"), "\uE896", () => mutate(L.Text("拉取 LFS"), () => repo.LfsPullAsync()));
                break;
            case "Git-flow":
                try { info = await repo.FlowVersionAsync(); }
                catch (GitException e) { info = L.Text("请先安装支持 git flow 命令的 Git-flow 扩展。\n\n") + e.Message; break; }
                Act(L.Text("初始化"), "\uE8F4", () => ConfirmAsync(L.Text("初始化 Git-flow"), L.Text("使用 Git-flow 默认分支配置。"), () => repo.InitFlowAsync()));
                async Task Flow(bool start)
                {
                    var kind = new ComboBox { Header = L.Text("类型"), ItemsSource = new[] { "feature", "release", "hotfix" }, SelectedIndex = 0 };
                    var name = new TextBox { Header = L.Text("名称"), MinWidth = 320 };
                    var form = new StackPanel { Spacing = 10 }; form.Children.Add(kind); form.Children.Add(name);
                    var action = start ? L.Text("开始分支") : L.Text("完成分支");
                    if (await window.DialogAsync(action, form, action)) await mutate(action, () => repo.RunFlowAsync((string)kind.SelectedItem, start, name.Text.Trim()));
                }
                Act(L.Text("开始分支"), BranchGlyph, () => Flow(true)); Act(L.Text("完成分支"), "\uE73E", () => Flow(false));
                break;
            case "提交签名":
                var signing = (await repo.SigningAsync()).ToLowerInvariant() is "true" or "1" or "yes" or "on";
                info = signing ? L.Text("此仓库已启用提交签名。") : L.Text("此仓库未启用提交签名。");
                Act(signing ? L.Text("关闭签名") : L.Text("启用签名"), "\uE72E", () => ConfirmAsync(signing ? L.Text("关闭签名") : L.Text("启用签名"),
                    L.Text("FluentGit 使用本机 Git 配置的签名密钥。此设置仅应用于当前仓库。"), () => repo.SetSigningAsync(!signing)));
                break;
            case "GitHub 账户":
                info = L.Text("使用本机 GitHub CLI 已保存的账户。");
                Act(L.Text("查看及切换账户"), "\uE77B", async () =>
                {
                    var accounts = await repo.GitHubAccountsAsync();
                    if (accounts.Count == 0) { output.Text = L.Text("当前没有已登录的 GitHub CLI 账户。"); return; }
                    var users = new ComboBox { Header = L.Text("GitHub 账户（* 为当前账户）"), ItemsSource = accounts, SelectedIndex = 0, MinWidth = 260 };
                    if (await window.DialogAsync(L.Text("切换 GitHub CLI 账户"),users,L.Text("切换")) && users.SelectedItem is string login)
                        await repo.SwitchGitHubAccountAsync(login.TrimEnd('*',' '));
                });
                Act(L.Text("登录 GitHub…"),"\uE8D7", () =>
                {
                    var start = new System.Diagnostics.ProcessStartInfo("gh.exe") { UseShellExecute = true, WorkingDirectory = repo.Root };
                    foreach (var arg in new[] {"auth","login","--hostname","github.com","--web"}) start.ArgumentList.Add(arg);
                    System.Diagnostics.Process.Start(start); return Task.CompletedTask;
                });
                break;
            case "托管访问令牌":
                info = L.Text("为 GitLab、Bitbucket Cloud 或 Azure DevOps 设置读取拉取请求的令牌。公开项目可先直接读取。");
                Act(L.Text("管理访问令牌…"), "\uE72E", () => HostedCredentialDialog.ShowAsync(XamlRoot,repo));
                break;
            default:
                info = L.Text("通过已登录的 GitHub CLI 查看此仓库最近的未读通知。");
                Act(L.Text("获取未读通知"), "\uEA8F", async () =>
                {
                    var notices = await repo.GitHubNotificationsAsync();
                    output.Text = notices.Count == 0 ? L.Text("当前没有未读通知。") : string.Join("\n\n", notices);
                });
                break;
        }
        if (version != id) return;
        output.Text = info.TrimEnd(); body.Children.Add(actions);
        body.Children.Add(new Border { Padding = new(16), Background = Brush(CanvasColor), CornerRadius = new(8), Child = output });
        Place(this, new ScrollViewer { Content = body }, 1);
    }
}

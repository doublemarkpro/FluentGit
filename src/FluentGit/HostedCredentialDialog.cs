using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal static class HostedCredentialDialog
{
    internal static async Task ShowAsync(XamlRoot root, GitRepository repo)
    {
        var state = await repo.SnapshotAsync();
        if (state.Remotes.Count == 0) throw new InvalidOperationException(L.Text("请先添加托管远程仓库。"));
        var endpoints = new Dictionary<string, (HostedProject Project, bool Register)>();
        foreach (var remote in state.Remotes)
        {
            var known = await repo.HostedProjectAsync(remote);
            var project = known ?? await repo.HostedProjectAsync(remote, true);
            if (project is not null) endpoints.Add(remote, (project, known is null));
        }
        if (endpoints.Count == 0) throw new InvalidOperationException(L.Text("请选择 GitLab、Bitbucket Cloud 或 Azure DevOps 的远程仓库。"));
        var repos = new ComboBox { Header = L.Text("远程仓库"), ItemsSource = endpoints.Keys.ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var scope = Label("", 13, Muted); scope.TextWrapping = TextWrapping.Wrap; scope.TextTrimming = TextTrimming.None;
        var custom = new CheckBox { Content = L.Text("此主机是自托管 GitLab") };
        var login = new TextBox { Header = L.Text("Atlassian 邮箱（仓库访问令牌可留空）") };
        var token = new PasswordBox { Header = L.Text("REST API 访问令牌") };
        var form = new StackPanel { Spacing = 10 }; form.Children.Add(repos); form.Children.Add(scope); form.Children.Add(custom); form.Children.Add(login); form.Children.Add(token);
        var dialog = SyncDialog.Form(root, L.Text("托管访问令牌"), form, L.Text("保存")); dialog.SecondaryButtonText = L.Text("删除令牌");
        (HostedProject Project, bool Register) Choice() => endpoints[(string)repos.SelectedItem];
        void Validate() => dialog.IsPrimaryButtonEnabled = (!Choice().Register || custom.IsChecked == true) &&
            (!string.IsNullOrWhiteSpace(token.Password) || (Choice().Register && custom.IsChecked == true));
        string? lastRemote = null;
        void Refresh()
        {
            if (repos.SelectedItem is not string name || name == lastRemote) return;
            lastRemote = name;
            var (project, register) = Choice(); custom.IsChecked = false;
            custom.Visibility = register ? Visibility.Visible : Visibility.Collapsed;
            login.Visibility = project.Service == HostingService.Bitbucket ? Visibility.Visible : Visibility.Collapsed;
            token.Password = ""; login.Text = "";
            scope.Text = L.Format($"{project.DisplayName} · {project.CredentialScope}\n令牌保存在 Windows 凭据管理器，用于读取请求列表。Git 获取使用远程仓库配置的身份。");
            Validate();
        }
        repos.SelectionChanged += (_, _) => Refresh();
        custom.Checked += (_, _) => Validate(); custom.Unchecked += (_, _) => Validate(); token.PasswordChanged += (_, _) => Validate(); Refresh();
        var result = await dialog.ShowAsync();
        var selected = Choice();
        if (result == ContentDialogResult.Primary)
        {
            if (selected.Register) await repo.RegisterGitLabAsync((string)repos.SelectedItem);
            if (token.Password.Length > 0) HostedCredentials.Save(selected.Project, new(login.Text.Trim(), token.Password));
        }
        if (result == ContentDialogResult.Secondary)
        {
            var confirm = new ContentDialog { XamlRoot = root, Title = L.Text("删除托管令牌"), Content = selected.Project.CredentialScope,
                PrimaryButtonText = L.Text("删除"), CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() == ContentDialogResult.Primary) HostedCredentials.Remove(selected.Project);
        }
        token.Password = "";
    }
}

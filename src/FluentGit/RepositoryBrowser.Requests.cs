using System.Collections.ObjectModel;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryBrowser
{
    private sealed record RequestRow(int Number, string Title, string Author, string Source, string Target, Uri Web,
        PullRequestInfo? GitHub, HostedRequest? Hosted)
    {
        public override string ToString() => $"#{Number}   {Title}   ·   {Author}";
    }

    private async Task RequestsAsync(int id)
    {
        var state = await repo.SnapshotAsync();
        if (version != id) return;
        if (state.Remotes.Count == 0) { Place(this, Empty(L.Text("请先添加托管远程仓库。")), 1); return; }
        var body = new Grid { RowSpacing = 10 };
        body.RowDefinitions.Add(AutoRow()); body.RowDefinitions.Add(StarRow()); body.RowDefinitions.Add(AutoRow());
        var toolbar = Row();
        var remotes = new ComboBox { ItemsSource = state.Remotes, SelectedItem = state.Remotes.Contains("origin") ? "origin" : state.Remotes[0], MinWidth = 130 };
        Chrome.Name(remotes, L.Text("托管远程仓库")); toolbar.Children.Add(remotes);
        var rows = new ObservableCollection<RequestRow>(); var list = new ListView { ItemsSource = rows };
        var footer = Row(); var detail = Label("", 13, Muted); var status = Label("", 13, Muted);
        Uri? next = null;
        int nextGitHubPage = 0;
        int sequence = 0;
        Button more = null!;
        more = Button(L.Text("加载更多"), "\uE70E", async (_, _) => await window.RunAsync(L.Text("读取下一页"), () => window.NetworkAsync(L.Text("拉取请求"), t => ReadAsync(true, t))));
        async Task ReadAsync(bool append, CancellationToken token)
        {
            if (remotes.SelectedItem is not string remote || (append && next is null && nextGitHubPage == 0)) return;
            var current = ++sequence;
            var project = await repo.HostedProjectAsync(remote, token: token);
            List<RequestRow> found;
            Uri? following = null;
            int followingGitHub = 0;
            if (project is null)
            {
                var page = append ? nextGitHubPage : 1;
                var items = await repo.PullRequestsAsync(remote, token, page);
                if (items.Count == 100) followingGitHub = page + 1;
                found = items.Select(p => new RequestRow(p.Number, p.Title, p.Author, p.Head, p.Base,
                    new Uri($"https://github.com/{p.Slug}/pull/{p.Number}"), p, null)).ToList();
            }
            else
            {
                var page = await new HostedRequests().PageAsync(project, HostedCredentials.Read(project), append ? next : null, token);
                found = page.Items.Select(p => new RequestRow(p.Number, p.Title, p.Author, p.Source, p.Target,
                    project.RequestUrl(p.Number), null, p)).ToList();
                following = page.Next;
            }
            if (version != id || current != sequence) return;
            if (!append) rows.Clear();
            var seen = rows.Select(r => r.Number).ToHashSet();
            foreach (var item in found) if (seen.Add(item.Number)) rows.Add(item);
            if (!append) list.SelectedIndex = rows.Count > 0 ? 0 : -1;
            next = following; nextGitHubPage = followingGitHub;
            more.Visibility = next is null && nextGitHubPage == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.Text = rows.Count == 0 ? L.Text("没有开放的拉取请求。") : L.Format($"{rows.Count} 条");
        }
        var fetch = Button(L.Text("读取拉取请求"), "\uE72C", async (_, _) => await window.RunAsync(L.Text("读取拉取请求"), () => window.NetworkAsync(L.Text("拉取请求"), t => ReadAsync(false, t))));
        var open = Button(L.Text("在浏览器中查看"), "\uE774", async (_, _) =>
        {
            if (list.SelectedItem is RequestRow row) await window.RunAsync(L.Text("打开拉取请求"), async () => { await Launcher.LaunchUriAsync(row.Web); });
        });
        var get = Button(L.Text("取到新分支"), "\uE896", async (_, _) =>
        {
            if (list.SelectedItem is not RequestRow row || remotes.SelectedItem is not string remote) return;
            await window.RunAsync(L.Text("获取拉取请求"), async () =>
            {
                if (await window.PromptAsync(L.Format($"获取 #{row.Number}"), L.Text("新建本地分支"), L.Text("获取"), $"pr-{row.Number}") is string branch)
                    await mutate(L.Text("获取拉取请求"), () => window.NetworkAsync(L.Text("获取"), t => row.Hosted is { } p ?
                        repo.FetchHostedRequestAsync(remote, p, branch, t) : repo.FetchPullRequestAsync(remote, row.GitHub!, branch, t)));
            });
        });
        list.SelectionChanged += (_, _) =>
        {
            var row = list.SelectedItem as RequestRow;
            open.IsEnabled = row is not null; get.IsEnabled = row is not null && row.Hosted?.SourceAvailable != false;
            detail.Text = row is null ? "" : row.Source + " → " + row.Target;
        };
        remotes.SelectionChanged += (_, _) => { sequence++; rows.Clear(); next = null; nextGitHubPage = 0; more.Visibility = Visibility.Collapsed; status.Text = ""; };
        more.Visibility = Visibility.Collapsed; open.IsEnabled = get.IsEnabled = false;
        toolbar.Children.Add(fetch); toolbar.Children.Add(more); toolbar.Children.Add(status);
        footer.Children.Add(open); footer.Children.Add(get); footer.Children.Add(detail);
        Place(body, toolbar); Place(body, list, 1); Place(body, footer, 2); Place(this, body, 1);
    }
}

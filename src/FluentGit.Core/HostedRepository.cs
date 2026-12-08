namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public async Task<HostedProject?> HostedProjectAsync(string remote, bool customGitLab = false, CancellationToken token = default)
    {
        if (!Lines(await ReadAsync(["remote"], token).ConfigureAwait(false)).Contains(remote, StringComparer.Ordinal))
            throw new ArgumentException(L.Text("请选择已配置的远程。"));
        var url = await ConfigAsync("remote." + remote + ".url", token).ConfigureAwait(false);
        var project = HostedProject.Parse(url, customGitLab);
        if (project is not null) return project;
        var candidate = HostedProject.Parse(url, customGitLab: true);
        return candidate is not null && candidate.Origin == await ConfigAsync("fluentgit." + remote + ".gitlaborigin", token).ConfigureAwait(false) ? candidate : null;
    }

    public async Task RegisterGitLabAsync(string remote, CancellationToken token = default)
    {
        var project = await HostedProjectAsync(remote, customGitLab: true, token).ConfigureAwait(false);
        if (project?.Service != HostingService.GitLab) throw new ArgumentException(L.Text("该远程不是受支持的 GitLab 地址。"));
        await CommandAsync(["config", "--local", "fluentgit." + remote + ".gitlaborigin", project.Origin], token).ConfigureAwait(false);
    }

    public Task FetchHostedRequestAsync(string remote, HostedRequest selection, string localBranch, CancellationToken token = default)
        => WriteAsync(async () =>
        {
            var project = await HostedProjectAsync(remote, selection.Project.Service == HostingService.GitLab, token).ConfigureAwait(false);
            if (project?.WebAddress != selection.Project.WebAddress || project.Service != selection.Project.Service || selection.Number <= 0)
                throw new InvalidOperationException(L.Text("远程仓库已改变。请重新读取拉取请求。"));
            if (!selection.SourceAvailable || (selection.Fork is not null && selection.Fork.Service != project.Service))
                throw new InvalidOperationException(L.Text("无法从此请求的来源仓库获取分支。"));
            var destination = "refs/heads/" + RefArgument(localBranch);
            await ReadAsync(["check-ref-format", destination], token).ConfigureAwait(false);
            var exists = await GitProcess.RunAsync(Root, ["show-ref", "--verify", "--quiet", destination], token).ConfigureAwait(false);
            if (exists.ExitCode == 0) throw new InvalidOperationException(L.Text("本地分支已存在，请选择新名称。"));
            if (exists.ExitCode != 1) exists.EnsureSuccess();
            var source = project.Service == HostingService.GitLab ? $"refs/merge-requests/{selection.Number}/head" : "refs/heads/" + RefArgument(selection.Source);
            await ReadAsync(["check-ref-format", source], token).ConfigureAwait(false);
            var from = selection.Fork is { } fork && fork.WebAddress != project.WebAddress ? fork.GitSource(project.UseSsh) : remote;
            var temporary = "refs/fluentgit/requests/" + Guid.NewGuid().ToString("N");
            try
            {
                await ReadAsync(["fetch", "--no-tags", "--no-write-fetch-head", "--", from, source + ":" + temporary], token).ConfigureAwait(false);
                var head = (await ReadAsync(["rev-parse", "--verify", temporary + "^{commit}"], token).ConfigureAwait(false)).Trim();
                if (selection.HeadHash.Length > 0 && (selection.HeadHash.Length < 7 || !head.StartsWith(selection.HeadHash, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(L.Text("来源提交已变更，请重新读取拉取请求。"));
                // An all-zero expected old value makes this an atomic create, including when another Git client races us.
                await ReadAsync(["update-ref", "-m", $"FluentGit: {project.DisplayName} #{selection.Number}", destination, head, new string('0', head.Length)], token).ConfigureAwait(false);
            }
            finally { await ReadAsync(["update-ref", "-d", temporary], CancellationToken.None).ConfigureAwait(false); }
        }, token, allowBare: true);
}

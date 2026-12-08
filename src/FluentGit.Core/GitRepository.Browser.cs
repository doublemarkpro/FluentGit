using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FluentGit.Core;

public sealed record TreeEntry(string Name, string Path, string Type)
{
    public override string ToString() => (Type == "tree" ? "▸   " : Type == "commit" ? "↗   " : "     ") + Name;
}
public sealed record ReflogEntry(string Selector, string Hash, string Message);
public sealed record RepoSummary(int Commits, IReadOnlyList<(string Name, int Count)> Authors);

public sealed partial class GitRepository
{
    public async Task<IReadOnlyList<TreeEntry>> TreeAsync(string revision, string directory, CancellationToken token = default)
    {
        var tree = RefArgument(revision) + (directory == "" ? "" : ":" + directory);
        var rows = Fields(await ReadAsync(["ls-tree", "-z", tree], token).ConfigureAwait(false));
        return rows.Select(row =>
        {
            var tab = row.IndexOf('\t');
            var name = row[(tab + 1)..];
            return new TreeEntry(name, directory == "" ? name : directory + "/" + name, row[..tab].Split(' ')[1]);
        }).OrderBy(e => e.Type != "tree").ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public async Task<IReadOnlyList<ReflogEntry>> ReflogAsync(CancellationToken token = default)
    {
        if (!(await StatusAsync(token).ConfigureAwait(false)).HasHead) return [];
        var rows = Fields(await ReadAsync(["reflog", "show", "-n", "500", "-z", "--format=%gD%x00%H%x00%gs", "HEAD"], token).ConfigureAwait(false));
        var result = new List<ReflogEntry>();
        for (int i = 0; i < rows.Length; i += 3) result.Add(new(rows[i], rows[i + 1], rows[i + 2]));
        return result;
    }
    public async Task<RepoSummary> SummaryAsync(CancellationToken token = default)
    {
        var total = ReadAsync(["rev-list", "--all", "--count"], token);
        var authors = ReadAsync(["shortlog", "-sn", "--all"], token);
        await Task.WhenAll(total, authors).ConfigureAwait(false);
        var counts = Lines(authors.Result).Select(line => line.Trim().Split('\t', 2)).Where(p => p.Length == 2)
            .Select(p => (p[1], int.Parse(p[0], CultureInfo.InvariantCulture))).ToList();
        return new(int.Parse(total.Result.Trim(), CultureInfo.InvariantCulture), counts);
    }
    private async Task<string> ConfigAsync(string key, CancellationToken token)
    {
        var result = await GitProcess.RunAsync(Root, ["config", "--get", key], token).ConfigureAwait(false);
        return result.ExitCode == 1 ? "" : result.EnsureSuccess().TrimEnd('\r', '\n');
    }
    public async Task<(string Name, string Email)> IdentityAsync(CancellationToken token = default)
        => (await ConfigAsync("user.name", token).ConfigureAwait(false), await ConfigAsync("user.email", token).ConfigureAwait(false));
    public Task SetIdentityAsync(string name, string email, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name); ArgumentException.ThrowIfNullOrWhiteSpace(email);
        return WriteAsync(async () =>
        {
            await ReadAsync(["config", "--local", "user.name", name], token).ConfigureAwait(false);
            await ReadAsync(["config", "--local", "user.email", email], token).ConfigureAwait(false);
        }, token, allowBare: true);
    }
    public Task<string> SubmodulesAsync(CancellationToken token = default) => ReadAsync(["submodule", "status", "--recursive"], token);
    public Task UpdateSubmodulesAsync(CancellationToken token = default) => CommandAsync(["submodule", "update", "--init", "--recursive"], token);
    public Task AddSubmoduleAsync(string url, string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url); ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return CommandAsync(["submodule", "add", "--", url, path], token);
    }
    public Task<string> LfsFilesAsync(CancellationToken token = default) => ReadAsync(["lfs", "ls-files"], token);
    // git-lfs uses its own magic pathspecs while checking out downloaded objects.
    public Task LfsPullAsync(CancellationToken token = default) => CommandAsync(["lfs", "pull"], token, literalPathspecs: false);
    public Task TrackLfsAsync(string pattern, CancellationToken token = default) => CommandAsync(["lfs", "track", "--", RefArgument(pattern)], token);
    public Task<string> FlowVersionAsync(CancellationToken token = default) => ReadAsync(["flow", "version"], token);
    public Task InitFlowAsync(CancellationToken token = default) => CommandAsync(["flow", "init", "-d"], token);
    public Task RunFlowAsync(string kind, bool start, string name, CancellationToken token = default)
    {
        if (kind is not ("feature" or "release" or "hotfix")) throw new ArgumentException(L.Text("请选择一个 Git-flow 分支类型。"));
        return CommandAsync(["flow", kind, start ? "start" : "finish", RefArgument(name)], token);
    }
    public Task<string> SigningAsync(CancellationToken token = default) => ConfigAsync("commit.gpgsign", token);
    public Task SetSigningAsync(bool enabled, CancellationToken token = default) => CommandAsync(["config", "--local", "commit.gpgsign", enabled ? "true" : "false"], token);

    private async Task<string> GitHubSlugAsync(string remote, CancellationToken token)
    {
        const string pattern = @"^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+?)(?:\.git)?/?$";
        var configured = await ConfigAsync("remote." + RefArgument(remote) + ".url", token).ConfigureAwait(false);
        var match = System.Text.RegularExpressions.Regex.Match(configured, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success)
            match = System.Text.RegularExpressions.Regex.Match(await RemoteUrlAsync(remote, token).ConfigureAwait(false), pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success || match.Groups[1].Value.Split('/').Any(p => p is "." or ".."))
            throw new InvalidOperationException(L.Text("请选择指向 github.com 的远程仓库。"));
        return match.Groups[1].Value;
    }
    private async Task<string> GitHubCliAsync(IEnumerable<string> args, CancellationToken token)
    {
        var start = new ProcessStartInfo("gh") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception e) { throw new InvalidOperationException(L.Text("请安装 GitHub CLI (gh)，并使用 gh auth login 登录。"), e); }
        var output = process.StandardOutput.ReadToEndAsync(token); var errors = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException(errors.Result.Trim());
        return output.Result;
    }
    public async Task<IReadOnlyList<string>> GitHubNotificationsAsync(CancellationToken token = default)
    {
        var slug = await GitHubSlugAsync("origin",token).ConfigureAwait(false);
        var json = await GitHubCliAsync(["api","--hostname","github.com","repos/"+slug+"/notifications?per_page=100"],token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(x => x.GetProperty("subject").GetProperty("title").GetString() ?? "").ToArray();
    }
    public async Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string remote, CancellationToken token = default, int page = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        var slug = await GitHubSlugAsync(remote, token).ConfigureAwait(false);
        var endpoint = $"repos/{slug}/pulls?state=open&per_page=100";
        if (page > 1) endpoint += "&page=" + page.ToString(CultureInfo.InvariantCulture);
        string json;
        try { json = await GitHubCliAsync(["api", "--hostname", "github.com", endpoint], token).ConfigureAwait(false); }
        catch (InvalidOperationException cliError)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + endpoint);
            request.Headers.UserAgent.ParseAdd("FluentGit/1.1");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await PublicApi.SendAsync(request, token).ConfigureAwait(false);
            if ((int)response.StatusCode is 403 or 429 && response.Headers.TryGetValues("X-RateLimit-Remaining", out var quota) && quota.Contains("0"))
            {
                var when = response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var seconds)
                    ? L.Format($"{DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime():HH:mm} 后重试") : L.Text("稍后重试");
                throw new InvalidOperationException(L.Format($"GitHub 的匿名 API 额度已用完。请{when}，或登录 GitHub CLI。"));
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(L.Format($"GitHub 返回 HTTP {(int)response.StatusCode}。私有仓库请先登录 GitHub CLI。\n{cliError.Message}"), cliError);
            json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(p => new PullRequestInfo(
            p.GetProperty("number").GetInt32(), p.GetProperty("title").GetString() ?? "",
            p.TryGetProperty("user", out var author) && author.ValueKind == JsonValueKind.Object ? author.GetProperty("login").GetString() ?? "" : "",
            p.GetProperty("base").GetProperty("ref").GetString()!, p.GetProperty("head").GetProperty("ref").GetString()!, slug)).ToArray();
    }
    private static readonly HttpClient PublicApi = new() { Timeout = TimeSpan.FromSeconds(30) };
    public async Task FetchPullRequestAsync(string remote, PullRequestInfo pr, string localName, CancellationToken token = default)
    {
        if (pr.Number < 1 || !string.Equals(await GitHubSlugAsync(remote,token).ConfigureAwait(false), pr.Slug, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(L.Text("远程仓库已改变。"));
        await WriteAsync(async () =>
        {
            var dest = "refs/heads/" + RefArgument(localName);
            await ReadAsync(["check-ref-format", dest], token).ConfigureAwait(false);
            if ((await GitProcess.RunAsync(Root, ["show-ref", "--verify", "--quiet", dest], token).ConfigureAwait(false)).ExitCode == 0)
                throw new InvalidOperationException(L.Text("本地分支已存在，请选择新名称。"));
            string temporary = "refs/fluentgit/pr-" + Guid.NewGuid().ToString("N");
            try
            {
                await ReadAsync(["fetch", "--no-tags", "--no-write-fetch-head", RefArgument(remote), $"refs/pull/{pr.Number}/head:{temporary}"], token).ConfigureAwait(false);
                await ReadAsync(["branch", "--no-track", localName, temporary], token).ConfigureAwait(false);
            }
            finally { await GitProcess.RunAsync(Root, ["update-ref", "-d", temporary], CancellationToken.None).ConfigureAwait(false); }
        }, token, allowBare:true).ConfigureAwait(false);
    }
    public async Task<IReadOnlyList<string>> GitHubAccountsAsync(CancellationToken token = default)
    {
        var result=await GitHubCliAsync(["auth","status","--hostname","github.com","--json","hosts","--jq",
            ".hosts[\"github.com\"][] | (.login + (if .active then \" *\" else \"\" end))"],token).ConfigureAwait(false);
        return Lines(result);
    }
    public Task SwitchGitHubAccountAsync(string username, CancellationToken token = default) =>
        GitHubCliAsync(["auth","switch","--hostname","github.com","--user",username],token);
}

public sealed record PullRequestInfo(int Number, string Title, string Author, string Base, string Head, string Slug)
{
    public override string ToString() => $"#{Number}   {Title}   ·   {Author}";
}

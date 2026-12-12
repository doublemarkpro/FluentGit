namespace FluentGit.Core;

public sealed class BatchFetchTarget
{
    internal BatchFetchTarget(string root, string remote, string? error, string common = "", string endpoint = "", string branch = "")
    {
        Root = root; Remote = remote; Error = error; Common = common; Endpoint = endpoint; Branch = branch;
    }

    public string Root { get; }
    public string Remote { get; }
    public string? Error { get; }
    public string Branch { get; }
    public int Worktrees { get; internal set; } = 1;
    internal string Common { get; }
    internal string Endpoint { get; }
    public string AddressHash => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Endpoint + "\0" + Branch)));

    // Do not expose credentials, access tokens or URL parameters in the dashboard.
    public string Address => Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) && !uri.IsFile
        ? uri.GetComponents(UriComponents.HostAndPort | UriComponents.Path, UriFormat.SafeUnescaped)
        : Endpoint.Split('?', '#')[0].Split('@')[^1];
}

public sealed record BatchFetchResult(BatchFetchTarget Target, string? Error, bool Canceled);

public sealed partial class GitRepository
{
    private static string UnavailableTarget => L.Text("无法读取仓库或远程设置。");
    private static string UnsafeTarget => L.Text("此远程使用特殊配置，请单独获取。");

    // Read local configuration only. No connection is made before the selection is confirmed.
    public static async Task<IReadOnlyList<BatchFetchTarget>> ReviewBatchFetchAsync(
        IEnumerable<string> roots, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var paths = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var reviews = new BatchFetchTarget[paths.Length][];
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token };
        await Parallel.ForEachAsync(Enumerable.Range(0, paths.Length), options, async (i, ct) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                // A disconnected drive may block in Directory.Exists before Git starts.
                reviews[i] = await Task.Run(() => ReadFetchTargetsAsync(paths[i], timeout.Token), timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                reviews[i] = [new(paths[i], "", L.Text("读取本地仓库超时，请检查目录是否可用。"))];
            }
            catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                reviews[i] = [new(paths[i], "", UnavailableTarget)];
            }
        }).ConfigureAwait(false);

        var merged = new List<BatchFetchTarget>();
        var shared = new Dictionary<(string, string), BatchFetchTarget>();
        foreach (var row in reviews.SelectMany(r => r))
        {
            if (row.Error == null)
            {
                var key = (row.Common.ToUpperInvariant(), row.Remote.ToUpperInvariant());
                if (shared.TryGetValue(key, out var first))
                {
                    if (first.Remote == row.Remote && first.Endpoint == row.Endpoint && first.Branch == row.Branch)
                        first.Worktrees++;
                    else
                        merged.Add(new(row.Root, row.Remote, L.Text("同一仓库的工作树远程设置不同，请单独获取。")));
                    continue;
                }
                shared[key] = row;
            }
            merged.Add(row);
        }
        return merged;
    }

    private static async Task<BatchFetchTarget[]> ReadFetchTargetsAsync(string root, CancellationToken token)
    {
        var repo = await OpenAsync(root, token).ConfigureAwait(false);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
            return [new(root, "", L.Text("此目录已不是仓库根目录。"))];

        var remotes = Lines(await repo.ReadAsync(["remote"], token).ConfigureAwait(false));
        if (remotes.Length == 0) return [new(root, "", L.Text("未配置远程仓库。"))];
        var config = await GitProcess.RunAsync(root, ["config", "--null", "--get-regexp",
            @"^remote\..*\.(url|mirror|fetch|vcs|uploadpack)$"], token).ConfigureAwait(false);
        if (config.ExitCode > 1) config.EnsureSuccess();
        var entries = Fields(config.Output).Select(line => line.Split('\n', 2))
            .ToLookup(pair => pair[0], pair => pair.ElementAtOrDefault(1) ?? "");
        var rows = new List<BatchFetchTarget>();
        foreach (var name in remotes)
        {
            string[] Values(string key) => entries[$"remote.{name}.{key}"].ToArray();
            string prefix = $"refs/remotes/{name}/";
            if (name.StartsWith('-') || name == "." || remotes.Any(r => r != name &&
                    (r.Equals(name, StringComparison.OrdinalIgnoreCase) || r.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))) ||
                Values("url") is not [var url] || string.IsNullOrWhiteSpace(url) || url.Any(char.IsControl) ||
                Values("mirror").Any(m => !m.Equals("false", StringComparison.OrdinalIgnoreCase)) ||
                Values("vcs").Length != 0 || Values("uploadpack").Length != 0 ||
                Values("fetch") is not [var spec] || !spec.TrimStart('+').StartsWith("refs/heads/", StringComparison.Ordinal) ||
                spec.TrimStart('+').Split(':') is not [var source, var destination] ||
                destination != prefix + source["refs/heads/".Length..])
            {
                rows.Add(new(root, name, UnsafeTarget));
                continue;
            }

            string branch = source["refs/heads/".Length..];
            var valid = await GitProcess.RunAsync(root, ["check-ref-format", prefix + (branch == "*" ? "main" : branch)], token).ConfigureAwait(false);
            if (valid.ExitCode != 0 || branch == "HEAD")
            {
                rows.Add(new(root, name, UnsafeTarget));
                continue;
            }
            var urlResult = await GitProcess.RunAsync(root, ["remote", "get-url", "--all", "--", name], token).ConfigureAwait(false);
            if (urlResult.ExitCode != 0 || Lines(urlResult.Output) is not [var endpoint] ||
                endpoint.Any(char.IsControl) || endpoint.StartsWith('-') || endpoint.Contains("::", StringComparison.Ordinal) ||
                (endpoint.Contains("://", StringComparison.Ordinal) && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("git" or "http" or "https" or "file" or "ssh"))))
            {
                rows.Add(new(root, name, UnsafeTarget));
                continue;
            }
            rows.Add(new(root, name, null, repo._commonDirectory, endpoint, branch));
        }
        return rows.ToArray();
    }

    public static async Task<IReadOnlyList<BatchFetchResult>> FetchBatchAsync(IEnumerable<BatchFetchTarget> selected,
        IProgress<BatchFetchResult>? progress = null, CancellationToken token = default)
    {
        var jobs = selected.Distinct().ToArray();
        var results = new BatchFetchResult[jobs.Length];
        // Never fetch two remotes of the same shared repository simultaneously.
        var groups = Enumerable.Range(0, jobs.Length).GroupBy(i => jobs[i].Common, StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (group, _) =>
        {
            foreach (int index in group)
            {
                var target = jobs[index];
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    if (target.Error == null)
                        await FetchReviewedTargetAsync(target, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                    results[index] = new(target, target.Error, false);
                }
                catch (OperationCanceledException)
                {
                    results[index] = token.IsCancellationRequested ? new(target, null, true)
                        : new(target, L.Text("获取超时，请检查网络后重试。"), false);
                }
                catch (InvalidOperationException ex)
                {
                    results[index] = new(target, ex.Message, false);
                }
                catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    results[index] = new(target, UnavailableTarget, false);
                }
                progress?.Report(results[index]);
            }
        }).ConfigureAwait(false);
        return results;
    }

    private static async Task FetchReviewedTargetAsync(BatchFetchTarget target, CancellationToken token)
    {
        var review = await ReadFetchTargetsAsync(target.Root, token).ConfigureAwait(false);
        if (!review.Any(t => t.Error == null && t.Remote == target.Remote && t.Common == target.Common &&
            t.Endpoint == target.Endpoint && t.Branch == target.Branch))
            throw new InvalidOperationException(L.Text("远程设置已更改，请重新选择。"));

        // Explicit refspec and empty refmap restrict writes to this remote's tracking branches.
        // Do not prune, update tags, touch FETCH_HEAD, prompt for credentials or recurse.
        var map = $"+refs/heads/{target.Branch}:refs/remotes/{target.Remote}/{target.Branch}";
        var result = await GitProcess.RunAsync(target.Root, ["-c", "credential.interactive=false",
            "-c", "core.askPass=", "fetch", "--atomic", "--no-recurse-submodules", "--no-tags",
            "--no-write-fetch-head", "--no-prune", "--no-prune-tags", "--no-auto-maintenance",
            "--refmap=", "--", target.Remote, map], token, environment: new Dictionary<string, string>
            {
                ["GIT_ASKPASS"] = "", ["GCM_INTERACTIVE"] = "Never",
                ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=15"
            }).ConfigureAwait(false);
        // Git's stderr can contain raw URLs with credentials.
        if (result.ExitCode != 0)
            throw new InvalidOperationException(L.Text("获取失败，请检查远程地址、网络或登录状态。"));
        var repo = await OpenAsync(target.Root, token).ConfigureAwait(false);
        if (repo._commonDirectory == target.Common) repo.RecordSuccessfulFetch();
    }
}

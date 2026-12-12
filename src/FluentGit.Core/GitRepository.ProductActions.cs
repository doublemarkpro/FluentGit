namespace FluentGit.Core;

public enum ProductResultKind { Applied, Skipped, Failed, Canceled }
public sealed record ProductActionResult(ProductActionPlan Plan, ProductResultKind Kind, string Message);

// Plans pin the repository identity, branch, exact commit and the reviewed endpoint.
// Public callers can choose a subset but cannot change the reviewed operation.
public sealed class ProductActionPlan
{
    internal ProductActionPlan(string root, string? tag, string? skip, string common = "", GitBranch? branch = null,
        BatchFetchTarget? target = null, string? tip = null, string? tracking = null)
    {
        Root = root; Tag = tag; Skip = skip; Common = common; Current = branch;
        Target = target; Tip = tip; Tracking = tracking;
    }
    internal string Common { get; }
    internal GitBranch? Current { get; }
    internal BatchFetchTarget? Target { get; }
    internal string? Tracking { get; }
    public string Root { get; }
    public string? Tag { get; }
    public string? Skip { get; }
    public string? Branch => Current?.Name;
    public string? Head => Current?.Hash;
    public string? Tip { get; }
    public string? Upstream => Current?.Upstream;
    public string? Address => Target?.Address;
}

public sealed partial class GitRepository
{
    private static string ProductChanged => L.Text("仓库或远程版本已变化，请重新预览。");
    private static string ProductUnavailable => L.Text("无法读取仓库或远程分支，请单独检查。");

    public static async Task<IReadOnlyList<ProductActionPlan>> ReviewProductAsync(IEnumerable<string> roots,
        string? tag = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (tag != null && (string.IsNullOrWhiteSpace(tag) || tag.StartsWith('-') || tag.Any(char.IsControl)))
            throw new ArgumentException(L.Text("请输入有效的标签名。"));
        var paths = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var plans = new ProductActionPlan[paths.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, paths.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (i, ct) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var repo = await OpenProductRootAsync(paths[i], timeout.Token).ConfigureAwait(false);
                plans[i] = await repo.InspectProductAsync(tag, null, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { plans[i] = new(paths[i], tag, L.Text("仓库检查超时。")); }
            catch (Exception ex) when (ProductReadFailure(ex))
            { plans[i] = new(paths[i], tag, ProductUnavailable); }
        }).ConfigureAwait(false);

        if (tag != null)
        {
            // A tag namespace is shared by linked worktrees. Do not silently choose a
            // release commit when two worktrees point to different branches.
            var shared = plans.Where(p => p.Skip == null).GroupBy(p => p.Common, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < plans.Length; i++)
                if (shared.Contains(plans[i].Common))
                    plans[i] = new(plans[i].Root, tag, L.Text("多个工作树共用标签，请仅选择其中一个。"));
        }
        return plans;
    }

    private static bool ProductReadFailure(Exception ex) =>
        ex is GitException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException;

    private static async Task<GitRepository> OpenProductRootAsync(string path, CancellationToken token)
    {
        var repo = await OpenAsync(path, token).ConfigureAwait(false);
        if (repo.IsBare || !Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Equals(
                Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(ProductUnavailable);
        return repo;
    }

    private async Task<ProductActionPlan> InspectProductAsync(string? tag, ProductActionPlan? expected, CancellationToken token)
    {
        var state = await SnapshotAsync(token).ConfigureAwait(false);
        var branch = state.Branches.SingleOrDefault(b => b.Current);
        ProductActionPlan Skip(string reason) => new(Root, tag, reason, _commonDirectory, branch);
        if (branch == null || state.Detached || !state.HasHead)
            return Skip(L.Text("需要已提交的本地分支。"));
        if (state.Operation != null || IsBisecting || Directory.Exists(Path.Combine(_gitDirectory, "sequencer")) ||
            state.Changes.Any(f => f.Conflict)) return Skip(L.Text("存在冲突或未完成的 Git 操作。"));
        if (state.Changes.Count > 0 || !await CleanProductTreeAsync(token).ConfigureAwait(false))
            return Skip(L.Text("工作区有本地修改。"));
        if (expected != null && (expected.Common != _commonDirectory || expected.Branch != branch.Name || expected.Head != branch.Hash))
            return Skip(ProductChanged);
        if (tag != null)
        {
            if ((await GitProcess.RunAsync(Root, ["check-ref-format", "refs/tags/" + tag], token).ConfigureAwait(false)).ExitCode != 0)
                return Skip(L.Text("请输入有效的标签名。"));
            if (state.Tags.Any(name => name.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) || name.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase)))
                return Skip(L.Text("标签已存在或名称冲突，保留原标签。"));
            return new(Root, tag, null, _commonDirectory, branch);
        }

        var remote = branch.UpstreamRemote;
        var dest = branch.UpstreamBranch;
        if (remote is "" or "." || dest is "" or "HEAD") return Skip(L.Text("未设置可更新的上游分支。"));
        var target = (await ReadFetchTargetsAsync(Root, token).ConfigureAwait(false)).SingleOrDefault(t => t.Remote == remote);
        if (target == null || target.Error != null || (target.Branch != "*" && target.Branch != dest)) return Skip(UnsafeTarget);
        var tracking = $"refs/remotes/{remote}/{dest}";
        if ((await GitProcess.RunAsync(Root, ["symbolic-ref", "-q", tracking], token).ConfigureAwait(false)).ExitCode != 1)
            return Skip(UnsafeTarget);
        var prior = state.Branches.FirstOrDefault(b => b.Remote && b.Name == remote + "/" + dest)?.Hash;
        if (expected != null && (expected.Target?.AddressHash != target.AddressHash ||
            expected.Current?.UpstreamRemote != remote || expected.Current?.UpstreamBranch != dest || expected.Tracking != prior))
            return Skip(ProductChanged);

        string source = "refs/heads/" + dest;
        var env = new Dictionary<string, string>
        {
            ["GIT_ASKPASS"] = "", ["GCM_INTERACTIVE"] = "Never",
            ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=15"
        };
        var remoteRefs = await GitProcess.RunAsync(Root, ["-c", "credential.interactive=false", "-c", "core.askPass=",
            "ls-remote", "--refs", "--", remote, source], token, environment: env).ConfigureAwait(false);
        var tip = Lines(remoteRefs.EnsureSuccess()).Select(r => r.Split('\t')).FirstOrDefault(r => r.Length == 2 && r[1] == source)?[0];
        if (tip == null || tip.Length != branch.Hash.Length || !tip.All(Uri.IsHexDigit)) return Skip(ProductUnavailable);
        if (expected != null && expected.Tip != tip) return Skip(ProductChanged);
        if (branch.Hash == tip) return Skip(L.Text("已经是最新版本。"));
        if (expected == null && prior != tip)
        {
            // Preview downloads objects only. No destination refspec, no FETCH_HEAD,
            // tags, submodules or pruning. Tracking refs remain untouched until approval.
            var fetch = await GitProcess.RunAsync(Root, ["-c", "credential.interactive=false", "-c", "core.askPass=",
                "fetch", "--no-tags", "--no-recurse-submodules", "--no-prune", "--no-prune-tags",
                "--no-write-fetch-head", "--no-auto-maintenance", "--refmap=", "--", remote, source],
                token, environment: env).ConfigureAwait(false);
            fetch.EnsureSuccess();
        }
        async Task<bool> Ancestor(string from, string to) =>
            (await GitProcess.RunAsync(Root, ["merge-base", "--is-ancestor", from, to], token).ConfigureAwait(false)).ExitCode == 0;
        if (!await Ancestor(branch.Hash, tip).ConfigureAwait(false))
            return Skip(await Ancestor(tip, branch.Hash).ConfigureAwait(false) ?
                L.Text("本地分支领先，无需更新。") : L.Text("分支已分叉，无法快进。"));
        if (prior != null && prior != tip && !await Ancestor(prior, tip).ConfigureAwait(false))
            return Skip(L.Text("上游历史已改写，请单独检查。"));
        // A non-recursive fast-forward would leave submodule checkouts at the old commit.
        string[] delta = Fields(await ReadAsync(["diff", "--raw", "-z", "--no-renames", "--ignore-submodules=none",
            branch.Hash, tip, "--"], token).ConfigureAwait(false));
        for (int i = 0; i < delta.Length; i += 2)
            if (delta[i].StartsWith(":160000 ", StringComparison.Ordinal) || delta[i].AsSpan(8).StartsWith("160000 "))
                return Skip(L.Text("子模块版本发生变化，请单独同步主工程和子模块。"));
        return new(Root, null, null, _commonDirectory, branch, target, tip, prior);
    }

    private async Task<bool> CleanProductTreeAsync(CancellationToken token) =>
        (await ReadAsync(["status", "--porcelain", "-z", "--untracked-files=normal", "--ignore-submodules=none"], token)
            .ConfigureAwait(false)).Length == 0;

    public static async Task<IReadOnlyList<ProductActionResult>> ApplyProductAsync(IEnumerable<ProductActionPlan> plans,
        CancellationToken token = default)
    {
        var results = new List<ProductActionResult>();
        foreach (var plan in plans)
        {
            if (plan.Skip != null) { results.Add(new(plan, ProductResultKind.Skipped, plan.Skip)); continue; }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var repo = await OpenProductRootAsync(plan.Root, timeout.Token).ConfigureAwait(false);
                var check = await repo.InspectProductAsync(plan.Tag, plan, timeout.Token).ConfigureAwait(false);
                if (check.Skip != null) { results.Add(new(plan, ProductResultKind.Skipped, check.Skip)); continue; }
                await repo.WriteAsync(() => repo.ApplyProductItemAsync(plan, timeout.Token), timeout.Token).ConfigureAwait(false);
                results.Add(new(plan, ProductResultKind.Applied, plan.Tag == null ? L.Text("已快进更新。") : L.Text("已创建本地标签。")));
            }
            catch (OperationCanceledException)
            {
                results.Add(token.IsCancellationRequested ? new(plan, ProductResultKind.Canceled, L.Text("已取消")) :
                    new(plan, ProductResultKind.Failed, L.Text("仓库检查超时。")));
            }
            catch (Exception ex) when (ProductReadFailure(ex))
            {
                results.Add(new(plan, ProductResultKind.Failed, L.Text("操作未完成，请检查仓库当前状态。")));
            }
        }
        return results;
    }

    private async Task ApplyProductItemAsync(ProductActionPlan plan, CancellationToken token)
    {
        if (!await CleanProductTreeAsync(token).ConfigureAwait(false) ||
            (await ReadAsync(["symbolic-ref", "-q", "HEAD"], token).ConfigureAwait(false)).TrimEnd() != "refs/heads/" + plan.Branch ||
            await ResolveCommitAsync("HEAD", token).ConfigureAwait(false) != plan.Head ||
            await CurrentOperationAsync(token).ConfigureAwait(false) != null || IsBisecting)
            throw new InvalidOperationException(ProductChanged);
        token.ThrowIfCancellationRequested();
        // A cancellation stops the next repository; never interrupt a checkout mid-write.
        if (plan.Tag != null)
        {
            await ReadAsync(["tag", "--no-sign", "--", plan.Tag, plan.Head!], CancellationToken.None).ConfigureAwait(false);
            return;
        }
        var tip = plan.Tip!;
        var tracking = $"refs/remotes/{plan.Current!.UpstreamRemote}/{plan.Current.UpstreamBranch}";
        if (plan.Tracking != tip)
        {
            await ReadAsync(["update-ref", "--no-deref", tracking, tip, plan.Tracking ?? new string('0', tip.Length)],
                CancellationToken.None).ConfigureAwait(false);
        }
        try
        {
            await ReadAsync(["-c", "submodule.recurse=false", "merge", "--ff-only", "--no-overwrite-ignore",
                "--no-squash", "--no-autostash", "--no-edit", tip], CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Compare-and-swap only the tracking ref that we just advanced.
            if (plan.Tracking != tip && await ResolveCommitAsync("HEAD").ConfigureAwait(false) == plan.Head)
                await ReadAsync(["update-ref", "--no-deref", tracking, plan.Tracking ?? new string('0', tip.Length), tip],
                    CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        if (await ResolveCommitAsync("HEAD").ConfigureAwait(false) != tip) throw new InvalidOperationException(ProductChanged);
        RecordSuccessfulFetch();
    }
}

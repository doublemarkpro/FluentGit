namespace FluentGit.Core;

public sealed partial class GitRepository
{
    private void RequireWorkingTree()
    {
        if (IsBare) throw new InvalidOperationException(L.Text("此操作需要工作树。请先打开或创建一个关联工作树。"));
    }

    private async Task<(string Branch, bool Detached, bool HasHead, IReadOnlyList<WorkingFile> Files)> BareStatusAsync(CancellationToken token)
    {
        var branchTask = GitProcess.RunAsync(Root, ["symbolic-ref", "-q", "--short", "HEAD"], token);
        var headTask = GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", "HEAD"], token);
        await Task.WhenAll(branchTask, headTask).ConfigureAwait(false);
        var branch = branchTask.Result;
        var head = headTask.Result;
        if (branch.ExitCode is not (0 or 1)) branch.EnsureSuccess();
        if (head.ExitCode is not (0 or 1)) head.EnsureSuccess();
        var id = head.Output.Trim();
        return (branch.ExitCode == 0 ? branch.Output.TrimEnd('\r', '\n') : id[..Math.Min(id.Length, 8)],
            branch.ExitCode != 0, head.ExitCode == 0, []);
    }

    private async Task<string> ReadStashLogAsync(string format, CancellationToken token)
    {
        if (!IsBare) return await ReadAsync(["stash", "list", "-z", "--format=" + format], token).ConfigureAwait(false);
        var found = await GitProcess.RunAsync(Root, ["show-ref", "--verify", "--quiet", "refs/stash"], token).ConfigureAwait(false);
        if (found.ExitCode == 1) return "";
        found.EnsureSuccess();
        return await ReadAsync(["log", "-g", "-z", "--format=" + format, "refs/stash", "--"], token).ConfigureAwait(false);
    }
}

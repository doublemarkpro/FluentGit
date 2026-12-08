using System.Text;

namespace FluentGit.Core;

public enum RebaseAction { Pick, Reword, Edit, Squash, Fixup, Drop }

public sealed record RebaseStep(string Hash, RebaseAction Action, string? Message = null);

public sealed partial class GitRepository
{
    public Task InteractiveRebaseAsync(string expectedBranch, string expectedHead, IReadOnlyList<RebaseStep> steps,
        CancellationToken cancellationToken = default, bool updateRefs = false)
        => WriteAsync(async () =>
        {
            if (steps.Count == 0) throw new ArgumentException(L.Text("请选择要变基的提交。"));
            var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
            if (await CurrentOperationAsync(cancellationToken).ConfigureAwait(false) is not null) throw new GitException(L.Text("请先完成正在进行的 Git 操作。"), -1);
            var current = await HistoryAsync("HEAD", take: steps.Count, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (current.Count != steps.Count || current[0].Hash != expectedHead || status.Branch != expectedBranch)
                throw new GitException(L.Text("当前分支或 HEAD 已改变。请重新打开变基计划。"), -1);
            var original = current.Select(c => c.Hash).ToHashSet(StringComparer.Ordinal);
            if (current.Any(c => c.Parents.Count > 1) || !original.SetEquals(steps.Select(s => s.Hash)))
                throw new GitException(L.Text("计划必须完整覆盖从 HEAD 到所选起点的线性提交。"), -1);
            var first = steps.FirstOrDefault(s => s.Action != RebaseAction.Drop);
            if (first is null || first.Action is RebaseAction.Fixup or RebaseAction.Squash)
                throw new ArgumentException(L.Text("请先保留一个独立提交，再合并后续提交。"));
            if (steps.Any(s => s.Action == RebaseAction.Reword && string.IsNullOrWhiteSpace(s.Message)))
                throw new ArgumentException(L.Text("请输入新的提交说明。"));

            var oldest = current[^1];
            if (oldest.Parents.Count == 0)
            {
                // A shallow boundary looks parentless to log, but rebasing it as a root would sever history.
                var raw = await ReadAsync(["cat-file", "-p", oldest.Hash], cancellationToken).ConfigureAwait(false);
                if (raw.Split("\n\n", 2)[0].Split('\n').Any(l => l.StartsWith("parent ", StringComparison.Ordinal)))
                    throw new GitException(L.Text("所选范围触及浅克隆边界。请缩短范围或先获取完整历史。"), -1);
            }
            // Our sequence editor replaces Git's generated todo. Preserve update-ref instructions
            // for local branches that are eligible to move, including after a reordered commit.
            var refs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (updateRefs)
            {
                var tips = await ReadAsync(["for-each-ref", "--format=%(objectname)%00%(refname)%00%(worktreepath)", "refs/heads/"], cancellationToken).ConfigureAwait(false);
                foreach (var line in Lines(tips))
                {
                    var fields = line.Split('\0');
                    if (fields.Length != 3 || fields[2].Length > 0 || !original.Contains(fields[0])) continue;
                    if (!refs.TryGetValue(fields[0], out var names)) refs[fields[0]] = names = [];
                    names.Add(fields[1]);
                }
            }
            var todo = new StringBuilder();
            foreach (var step in steps)
            {
                if (!Enum.IsDefined(step.Action)) throw new ArgumentException(L.Text("未知的变基操作。"));
                if (step.Action != RebaseAction.Reword)
                {
                    todo.Append(step.Action.ToString().ToLowerInvariant()).Append(' ').Append(step.Hash).Append('\n');
                }
                else
                {
                    // Messages remain Git blob data across a conflict, edit stop or application restart.
                    var messageBlob = (await ReadAsync(["hash-object", "-w", "--stdin"], cancellationToken, step.Message).ConfigureAwait(false)).Trim();
                    todo.Append("pick ").Append(step.Hash).Append('\n')
                        .Append("exec git cat-file blob ").Append(messageBlob)
                        .Append(" | git commit --amend --allow-empty -F -\n");
                }
                if (refs.TryGetValue(step.Hash, out var names))
                    foreach (var name in names) todo.Append("update-ref ").Append(name).Append('\n');
            }

            var temp = Directory.CreateTempSubdirectory("FluentGit-rebase-");
            var todoFile = Path.Combine(temp.FullName, "todo");
            try
            {
                await File.WriteAllTextAsync(todoFile, todo.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                var env = new Dictionary<string, string>
                {
                    ["GIT_SEQUENCE_EDITOR"] = "cp -- \"$FLUENTGIT_TODO_FILE\"",
                    ["FLUENTGIT_TODO_FILE"] = todoFile.Replace('\\', '/')
                };
                string[] args = ["rebase", "--interactive", updateRefs ? "--update-refs" : "--no-update-refs", "--no-autosquash", "--no-autostash",
                    "--no-rebase-merges", oldest.Parents.Count == 0 ? "--root" : oldest.Parents[0]];
                var result = await GitProcess.RunAsync(Root, args, cancellationToken, environment: env).ConfigureAwait(false);
                result.EnsureSuccess();
            }
            finally
            {
                File.Delete(todoFile);
                temp.Delete();
            }
        }, cancellationToken);
}

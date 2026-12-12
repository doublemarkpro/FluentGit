using System.Text;
using System.Text.Unicode;

namespace FluentGit.Core;

public sealed record ProjectHealth(SimpleProject Project, string Sync, int Files, int CheckedEncoding,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> SuggestedIgnores);

public sealed partial class GitRepository
{
    // Describe the last local view of the upstream. Checking health must never initiate a fetch.
    public static string DescribeSync(RepositorySnapshot state, string? remote)
    {
        if (state.Changes.Any(c => c.Conflict)) return L.Text("存在冲突");
        if (state.Operation != null) return L.Text("操作未完成");
        if (state.Detached) return L.Text("未在分支上");
        if (!state.HasHead) return L.Text("尚未保存版本");
        if (string.IsNullOrEmpty(remote)) return L.Text("仅保存在本机");
        var branch = state.Branches.FirstOrDefault(b => b.Current);
        if (branch == null || branch.UpstreamRemote != remote || branch.Upstream.Length == 0)
            return L.Text("未关联远程分支");
        if (branch.UpstreamGone) return L.Text("上游引用已消失");
        return (branch.Ahead, branch.Behind) switch
        {
            (0, 0) => L.Text("已同步"),
            (int a, 0) => L.Format($"待上传 {a}"),
            (0, int b) => L.Format($"待接收 {b}"),
            var (a, b) => L.Format($"待上传 {a} · 待接收 {b}")
        };
    }

    public async Task<ProjectHealth> InspectProjectAsync(CancellationToken token = default)
    {
        RequireWorkingTree();
        var state = await SnapshotAsync(token).ConfigureAwait(false);
        var branch = state.Branches.FirstOrDefault(b => b.Current);
        var active = state.Remotes.Contains(branch?.UpstreamRemote ?? "") ? branch!.UpstreamRemote : state.Remotes.FirstOrDefault();
        var sync = DescribeSync(state, active);
        var untracked = state.Changes.Where(c => c.IndexStatus == '?' && !c.Path.EndsWith('/')).Select(c => c.Path).ToHashSet();
        var paths = Fields(await ReadAsync(["ls-files", "-z", "--cached"], token).ConfigureAwait(false))
            .Concat(untracked).Distinct().Order(StringComparer.Ordinal).ToArray();
        var project = SimpleProject.Detect(paths);
        var messages = new List<string>();
        var ignores = new List<string>();
        if (state.Remotes.Count == 0) messages.Add(L.Text("没有远程备份地址，版本只保存在本机。"));
        else if (branch == null || branch.Upstream.Length == 0 || branch.UpstreamGone)
            messages.Add(L.Text("请检查当前分支的远程关联。"));
        if (state.Changes.Any(c => c.Conflict)) messages.Add(L.Text("请在「本次改动」中处理冲突。"));
        if (branch is { Ahead: > 0, Behind: > 0 }) messages.Add(L.Text("双方都有新版本，请先检查同步。"));
        var inspect = new List<string>();
        long budget = 64 * 1024 * 1024;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var kind = project.Classify(path);
            if (kind == SimpleFileKind.Sensitive) messages.Add(L.Text("可能包含凭据") + "  ·  " + path);
            if (kind == SimpleFileKind.Output && untracked.Contains(path)) ignores.Add(path);
            try
            {
                var full = new FileInfo(RegularWorkTreeFile(path, true));
                if (!full.Exists) continue;
                if (full.Length >= 10 * 1024 * 1024)
                    messages.Add(L.Format($"大文件 {full.Length / 1048576d:F1} MB") + "  ·  " + path);
                if (kind == SimpleFileKind.Project && inspect.Count < 1000 && full.Length <= Math.Min(1024 * 1024, budget))
                {
                    budget -= full.Length;
                    inspect.Add(path);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { messages.Add(L.Text("跳过链接、目录或不可读文件") + "  ·  " + path); }
        }

        int inspected = 0;
        if (inspect.Count != 0)
        {
            var attributes = await WorkingEncodingsAsync(string.Join('\0', inspect) + '\0', null, token).ConfigureAwait(false);
            foreach (var path in inspect)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var full = RegularWorkTreeFile(path, false);
                    await using var input = OpenDiscardFile(full);
                    if (input.Length > 1024 * 1024) continue;
                    var bytes = new byte[input.Length];
                    await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    if (bytes.Contains((byte)0)) continue;
                    inspected++;
                    var encoding = attributes.GetValueOrDefault(path, "UNSPECIFIED");
                    if (SourceEncodingTools.Legacy(encoding))
                    {
                        var decoder = encoding == "GB2312" ? CodePagesEncodingProvider.Instance.GetEncoding(20936,
                            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) ?? SourceEncodingTools.Gbk : SourceEncodingTools.Gbk;
                        try { _ = decoder.GetCharCount(bytes); }
                        catch (DecoderFallbackException) { messages.Add(L.Text("内容与编码规则不符") + "  ·  " + encoding + "  ·  " + path); }
                    }
                    else if (encoding is "UNSPECIFIED" or "UNSET" or "UTF-8" && !Utf8.IsValid(bytes))
                        messages.Add(L.Text("非 UTF-8 源码，请检查文件属性") + "  ·  " + path);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
                { messages.Add(L.Text("跳过链接、目录或不可读文件") + "  ·  " + path); }
            }
        }
        return new(project, sync, paths.Length, inspected, messages, ignores);
    }
}

using System.Text;

namespace FluentGit.Core;

public sealed record FirmwareNotesBase(string Commit, string? Tag);

public sealed class FirmwareReleaseNotes
{
    public const string FileName = "RELEASE_NOTES.md";
    public string Markdown { get; }
    public FirmwareNotesBase NotesBase { get; }
    internal GitRepository Owner { get; }
    internal FirmwareSource Source { get; }
    internal FirmwareSource Baseline { get; }

    internal FirmwareReleaseNotes(GitRepository owner, FirmwareSource baseline, FirmwareSource source,
        FirmwareNotesBase notesBase, string markdown)
    {
        Owner = owner;
        Source = source;
        Baseline = baseline;
        NotesBase = notesBase;
        Markdown = markdown;
    }
}

public sealed partial class GitRepository
{
    private async Task CheckFirmwareNotesBaseAsync(FirmwareNotesBase baseline, string commit, CancellationToken token)
    {
        await CheckFirmwareCommitAsync(baseline.Commit, token).ConfigureAwait(false);
        if (baseline.Tag != null)
        {
            var tag = "refs/tags/" + baseline.Tag;
            try
            {
                if ((await PinFirmwareSourceAsync(tag, token).ConfigureAwait(false)).Commit != baseline.Commit)
                    throw new InvalidOperationException(L.Text("发布说明的起始标签已改变或不存在，请核对本地标签。"));
            }
            catch (GitException ex)
            {
                throw new InvalidOperationException(L.Text("发布说明的起始标签已改变或不存在，请核对本地标签。"), ex);
            }
        }
        if (baseline.Commit == commit)
            throw new InvalidOperationException(L.Text("起始版本与源码提交相同，请选择更早的版本。"));
        var ancestor = await GitProcess.RunAsync(Root, ["merge-base", "--is-ancestor", baseline.Commit, commit], token).ConfigureAwait(false);
        if (ancestor.ExitCode == 1)
            throw new InvalidOperationException(L.Text("起始版本不在所选源码的提交历史中，请更换起点或补全本地历史。"));
        ancestor.EnsureSuccess();
    }

    public async Task<FirmwareReleaseNotes> PreviewFirmwareNotesAsync(FirmwareSource baseline, FirmwareSource source,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var start = new FirmwareNotesBase(baseline.Commit,
            baseline.Reference is string reference && reference.StartsWith("refs/tags/", StringComparison.Ordinal)
                ? reference["refs/tags/".Length..] : null);
        await CheckFirmwareCommitAsync(source.Commit, token).ConfigureAwait(false);
        await CheckFirmwareNotesBaseAsync(start, source.Commit, token).ConfigureAwait(false);
        // List each newly reachable commit once across merged branches. Diff the endpoints separately
        // so temporary changes and reverts are not counted as files changed in the delivered firmware.
        var rows = Fields(await ReadAsync(["log", "--no-show-signature", "--no-notes", "--topo-order", "-z",
            "--format=%H%x00%an%x00%s", $"{start.Commit}..{source.Commit}", "--"], token).ConfigureAwait(false));
        var delta = await CompareAsync(start.Commit, source.Commit, token).ConfigureAwait(false);
        await RecheckFirmwareSourceAsync(baseline, token).ConfigureAwait(false);
        await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
        var text = new StringBuilder();
        text.Append("# ").AppendLine(L.Text("固件发布说明")).AppendLine();
        text.Append("- ").Append(L.Text("起始版本（不含）")).Append(" · ");
        if (start.Tag != null) text.Append(EscapeNote(start.Tag)).Append(" · ");
        text.Append('`').Append(start.Commit).AppendLine("`");
        text.Append("- ").Append(L.Text("源码提交")).Append(" · `").Append(source.Commit).AppendLine("`");
        text.AppendLine().Append("## ").Append(L.Text("提交记录")).Append(" · ").AppendLine((rows.Length / 3).ToString()).AppendLine();
        for (var i = 0; i < rows.Length; i += 3)
        {
            token.ThrowIfCancellationRequested();
            text.Append("- `").Append(rows[i].AsSpan(0, 9)).Append("` · ").Append(EscapeNote(rows[i + 1]))
                .Append(" · ").AppendLine(EscapeNote(rows[i + 2]));
        }
        text.AppendLine().Append("## ").Append(L.Text("更改文件")).Append(" · ").AppendLine(delta.Files.Count.ToString()).AppendLine();
        foreach (var file in delta.Files)
        {
            token.ThrowIfCancellationRequested();
            text.Append("- `").Append(file.Status).Append("` ");
            if (file.OriginalPath != null) text.Append(EscapeNote(file.OriginalPath)).Append(" → ");
            text.AppendLine(EscapeNote(file.Path));
        }
        return new(this, baseline, source, start, text.ToString());
    }

    private static string EscapeNote(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var ch in text.ReplaceLineEndings(" "))
        {
            if ("\\`*_{}[]<>|~!&".Contains(ch)) result.Append('\\');
            result.Append(char.IsControl(ch) ? ' ' : ch);
        }
        return result.ToString();
    }
}

using System.Text;
using System.Text.RegularExpressions;
using FluentGit.Core;

namespace FluentGit.Views;

internal sealed class ConflictBlock(int start, int end, string ours, string theirs, string? ancestor)
{
    public int Start { get; } = start;
    public int End { get; } = end;
    public string Ours { get; } = ours;
    public string Theirs { get; } = theirs;
    public string? Ancestor { get; set; } = ancestor;
    public string? Resolution { get; set; }
}

internal sealed class ChangesConflict
{
    private static readonly Regex StartMarker = new(@"^(<{7,})(?: [^\r\n]*)?\r?$", RegexOptions.Multiline);
    private readonly GitConflictText _source;
    public string EncodingName => _source.EncodingName;
    private readonly string _text;
    public string Eol { get; }
    public List<ConflictBlock> Blocks { get; }

    public ChangesConflict(GitConflictText file)
    {
        _source = file;
        _text = file.Decode();
        if (_text.StartsWith('\uFEFF')) _text = _text[1..];
        Eol = _text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        Blocks = Parse(_text);
        if (Blocks.Count == 0)
            throw new InvalidOperationException(L.Text("文件中没有完整的冲突标记。请检查工作副本后标记为已解决，或选择整个文件版本。"));
        if (file.MergeWithBase is not { } diff3) return;
        var withBase = Parse(diff3);
        foreach (var block in Blocks.Where(b => b.Ancestor is null))
        {
            var matches = withBase.Where(a => a.Ours.ReplaceLineEndings("\n") == block.Ours.ReplaceLineEndings("\n") &&
                a.Theirs.ReplaceLineEndings("\n") == block.Theirs.ReplaceLineEndings("\n")).ToArray();
            if (matches.Length > 0 && matches.All(m => m.Ancestor == matches[0].Ancestor))
                block.Ancestor = matches[0].Ancestor?.ReplaceLineEndings(Eol);
        }
    }

    private static List<ConflictBlock> Parse(string text)
    {
        var blocks = new List<ConflictBlock>();
        var position = 0;
        while (position < text.Length && StartMarker.Match(text, position) is { Success: true } start)
        {
            var width = start.Groups[1].Length;
            var at = NextLine(text, start.Index);
            var oursAt = at;
            int? baseAt = null, splitAt = null;
            string? ours = null, ancestor = null;
            var closed = false;
            while (at < text.Length)
            {
                var next = NextLine(text, at);
                var line = text.AsSpan(at, next - at).TrimEnd("\r\n");
                if (IsMarker(line, '<', width)) break;
                if (baseAt is null && splitAt is null && IsMarker(line, '|', width))
                {
                    ours = text[oursAt..at];
                    baseAt = next;
                }
                else if (splitAt is null && line.Length == width && IsMarker(line, '=', width))
                {
                    if (baseAt is int b) ancestor = text[b..at];
                    else ours = text[oursAt..at];
                    splitAt = next;
                }
                else if (splitAt is int s && IsMarker(line, '>', width))
                {
                    blocks.Add(new(start.Index, next, ours ?? "", text[s..at], ancestor));
                    position = next;
                    closed = true;
                    break;
                }
                at = next;
            }
            if (!closed) throw new InvalidOperationException(L.Text("冲突标记不完整。请检查工作副本中的标记。"));
        }
        return blocks;
    }

    private static bool IsMarker(ReadOnlySpan<char> line, char symbol, int width)
    {
        if (line.Length < width || (line.Length > width && line[width] != ' ')) return false;
        foreach (var c in line[..width]) if (c != symbol) return false;
        return true;
    }

    private static int NextLine(string text, int offset)
    {
        var end = text.IndexOf('\n', offset);
        return end >= 0 ? end + 1 : text.Length;
    }

    public string Preview()
    {
        var result = new StringBuilder();
        var offset = 0;
        foreach (var block in Blocks)
        {
            result.Append(_text.AsSpan(offset, block.Start - offset));
            result.Append(block.Resolution ?? _text[block.Start..block.End]);
            offset = block.End;
        }
        return result.Append(_text.AsSpan(offset)).ToString();
    }

    public byte[] ResolvedBytes()
    {
        if (Blocks.Any(b => b.Resolution is null))
            throw new InvalidOperationException(L.Text("还有尚未解决的冲突区块。"));
        var body = _source.Encode(Preview());
        return _source.EncodingName == "UTF-8" && _source.Original.AsSpan().StartsWith(Encoding.UTF8.Preamble)
            ? [.. Encoding.UTF8.Preamble, .. body] : body;
    }
}

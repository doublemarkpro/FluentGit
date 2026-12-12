using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed record AttributeDocument(string Text, bool Exists, bool Bom, string NewLine)
{
    public const string FileName = ".gitattributes";

    internal static string QuotePattern(string escaped) => escaped.Contains(' ')
        ? "\"" + escaped.Replace("\\ ", " ").Replace("\\", "\\\\") + "\"" : escaped;

    private static string EncodingPattern(string value)
    {
        var path = value.Replace('\\', '/');
        bool wildcard = Path.GetFileName(path).StartsWith("*.", StringComparison.Ordinal);
        var literal = wildcard ? path.Replace("*.", "file.") : path;
        if (literal.Split('/').Any(part => part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase)) ||
            literal.IndexOfAny(['\r', '\n', '\0', ':', '"', '?', '<', '>', '|']) >= 0 ||
            path.Count(c => c == '*') != (wildcard ? 1 : 0) || Path.GetExtension(literal).Length < 2)
            throw new ArgumentException(L.Text("请输入文件类型，例如 *.c, *.h 或 Src/*.c。"));
        string pattern = GitRepository.SimpleIgnorePattern(literal, wildcard);
        if (wildcard && !path.StartsWith('#') && !path.StartsWith('!')) pattern = pattern[1..];
        return QuotePattern(pattern);
    }

    // Preserve rules for other attributes, including LFS filters. A later rule overrides
    // only the named attributes. Re-applying a preset replaces our own entry in place.
    public static string WithEncoding(string text, string patterns, string encoding)
    {
        if (encoding is not ("GB2312" or "GBK" or "UTF-8"))
            throw new ArgumentException(L.Text("不支持的编码。"));
        var names = Regex.Split(patterns.Trim(), @"[,，;；\t]+|(?<=\*\.[\w.+-]+) +")
            .Select(s => s.Trim()).Where(s => s.Length != 0).Select(EncodingPattern).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
            throw new ArgumentException(L.Text("请输入文件类型，例如 *.c, *.h 或 Src/*.c。"));

        const string marker = "# FluentGit: working-tree-encoding";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        foreach (var name in names)
        {
            for (int i = lines.Count - 1; i > 0; i--)
                if (lines[i - 1] == marker && lines[i].StartsWith(name + " text working-tree-encoding=", StringComparison.Ordinal))
                    lines.RemoveRange(i - 1, 2);
            lines.Add(marker);
            lines.Add(name + " text working-tree-encoding=" + encoding);
        }
        return string.Join('\n', lines) + "\n";
    }
}

public sealed record AttributeReview(AttributeDocument Original, string Text, IReadOnlyList<string> Affected,
    IReadOnlyList<string> CleanTracked);

public sealed partial class GitRepository
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private string AttributesPath => Path.Combine(Root, AttributeDocument.FileName);

    public AttributeDocument ReadAttributes()
    {
        RequireWorkingTree();
        var file = new FileInfo(AttributesPath);
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L.Text("不能编辑链接指向的 .gitattributes。"));
        if (!file.Exists) return new("", false, false, "\n");
        if (file.Length > 1024 * 1024) throw new IOException(L.Text("属性文件过大，请用外部编辑器打开。"));
        var bytes = File.ReadAllBytes(file.FullName);
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string text;
        try { text = StrictUtf8.GetString(bytes.AsSpan(bom ? 3 : 0)); }
        catch (DecoderFallbackException) { throw new IOException(L.Text("现有 .gitattributes 不是 UTF-8，请先用外部编辑器确认编码。")); }
        if (text.Contains('\0')) throw new IOException(L.Text("不能编辑二进制属性文件。"));
        return new(text, true, bom, text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
    }

    // Let Git interpret patterns and precedence in a disposable work tree. Reading the
    // proposed rules must not change the live file, index, or object database.
    internal async Task<Dictionary<string, string>> WorkingEncodingsAsync(
        string input, string? previewDirectory, CancellationToken token)
    {
        var args = new List<string>();
        if (previewDirectory != null) args.Add("--work-tree=" + previewDirectory);
        args.AddRange(["check-attr", "--stdin", "-z", "working-tree-encoding"]);
        var result = await GitProcess.RunAsync(Root, args, token, input).ConfigureAwait(false);
        var fields = Fields(result.EnsureSuccess());
        if (previewDirectory != null && !string.IsNullOrWhiteSpace(result.Error)) throw new InvalidOperationException(result.Error.Trim());
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < fields.Length; i += 3) values[fields[i]] = fields[i + 2].ToUpperInvariant();
        return values;
    }

    public async Task<AttributeReview> ReviewAttributesAsync(AttributeDocument original, string proposed, CancellationToken token = default)
    {
        if (ReadAttributes() != original) throw AttributeChanged();
        var text = proposed.ReplaceLineEndings(original.NewLine);
        if (text.Contains('\0') || StrictUtf8.GetByteCount(text) > 1024 * 1024 || text.Split('\n').Any(line => StrictUtf8.GetByteCount(line) >= 2048))
            throw new ArgumentException(L.Text("请检查属性文件大小、过长的行或无效字符。"));

        var status = await StatusAsync(token).ConfigureAwait(false);
        if (status.Files.Any(f => f.Path == AttributeDocument.FileName && f.Staged) || status.Files.Any(f => f.Conflict))
            throw new InvalidOperationException(L.Text("请先在专业模式中处理冲突或已暂存的属性文件。"));
        var tracked = Fields(await ReadAsync(["ls-files", "-z", "--cached"], token).ConfigureAwait(false));
        var names = tracked.Concat(status.Files.Where(f => f.IndexStatus == '?').Select(f => f.Path))
            .Append(AttributeDocument.FileName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var input = string.Join('\0', names) + '\0';
        var before = await WorkingEncodingsAsync(input, null, token).ConfigureAwait(false);
        var changes = status.Files.ToLookup(f => f.Path);
        var affected = new List<string>();
        var normalize = new List<string>();
        var preview = Directory.CreateTempSubdirectory("FluentGit-attributes-");
        var draft = Path.Combine(preview.FullName, AttributeDocument.FileName);
        try
        {
            await File.WriteAllTextAsync(draft, text, StrictUtf8, token).ConfigureAwait(false);
            // check-attr falls back to the index for missing nested files. Mirror the
            // current working copies too, so new or edited subdirectory rules take precedence.
            foreach (var entry in status.Files.Where(f => f.Path.Contains('/') && Path.GetFileName(f.Path) == AttributeDocument.FileName))
            {
                var nested = new FileInfo(Path.Combine(Root, entry.Path));
                if (!nested.Exists || nested.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (nested.Length > 1024 * 1024)
                    throw new IOException(L.Text("属性文件过大，请用外部编辑器打开。"));
                var target = Path.Combine(preview.FullName, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var bytes = await File.ReadAllBytesAsync(nested.FullName, token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(target, bytes, token).ConfigureAwait(false);
            }
            var after = await WorkingEncodingsAsync(input, preview.FullName, token).ConfigureAwait(false);
            var legacy = new List<(string Path, string CodePage)>();
            foreach (var path in names)
            {
                if (before[path] == after[path]) continue;
                if (path == AttributeDocument.FileName)
                    throw new InvalidOperationException(L.Text("请缩小匹配范围，不要给 .gitattributes 本身指定编码。"));
                var file = new FileInfo(Path.Combine(Root, path));
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (changes[path].Any(f => f.Staged))
                    throw new InvalidOperationException(L.Format($"文件已暂存，请先在专业模式中处理：{path}"));
                affected.Add(path);
                if (after[path] is "GB2312" or "GBK" or "CP936" or "UTF-8")
                {
                    await CheckFileEncodingAsync(file, path, after[path], token).ConfigureAwait(false);
                    if (after[path] != "UTF-8") legacy.Add((path, after[path]));
                    if (!changes.Contains(path)) normalize.Add(path);
                }
            }
            await VerifyLegacyFilesAsync(preview.FullName, legacy, token).ConfigureAwait(false);
        }
        finally
        {
            preview.Delete(recursive: true);
        }

        return new(original, text, affected, normalize);
    }

    internal async Task VerifyLegacyFilesAsync(string folder, List<(string Path, string CodePage)> legacy,
        CancellationToken token, string? sourceRoot = null)
    {
        var draft = Path.Combine(folder, AttributeDocument.FileName);
        foreach (var group in legacy.GroupBy(f => f.CodePage))
        {
            // .NET treats GB2312 as CP936 (a superset). Let the actual Git installation
            // verify the exact encoding without writing objects or invoking repository filters.
            await File.WriteAllTextAsync(draft, $"probe -filter -text working-tree-encoding={group.Key}\n", StrictUtf8, token).ConfigureAwait(false);
            var batch = new List<string>();
            int length = 0;
            foreach (var item in group)
            {
                if (length > 16000)
                {
                    await VerifyRoundTripAsync(folder, group.Key, batch, sourceRoot ?? Root, token).ConfigureAwait(false);
                    batch.Clear();
                    length = 0;
                }
                var full = Path.Combine(sourceRoot ?? Root, item.Path);
                batch.Add(full);
                length += full.Length + 3;
            }
            await VerifyRoundTripAsync(folder, group.Key, batch, sourceRoot ?? Root, token).ConfigureAwait(false);
        }
    }

    private async Task VerifyRoundTripAsync(string folder, string encoding, List<string> files, string source, CancellationToken token)
    {
        var result = await GitProcess.RunAsync(folder, ["--git-dir=" + _gitDirectory, "--work-tree=" + folder,
            "-c", "core.checkRoundtripEncoding=" + encoding, "hash-object", "--path=probe", "--", .. files], token).ConfigureAwait(false);
        // hash-object may print an encoding error on stderr yet still return success.
        if (result.ExitCode == 0 && string.IsNullOrWhiteSpace(result.Error)) return;
        if (files.Count == 1)
            throw new InvalidOperationException(L.Format($"文件与 {encoding} 不匹配，请先检查：{Path.GetRelativePath(source, files[0])}"));
        int mid = files.Count / 2;
        await VerifyRoundTripAsync(folder, encoding, files[..mid], source, token).ConfigureAwait(false);
        await VerifyRoundTripAsync(folder, encoding, files[mid..], source, token).ConfigureAwait(false);
    }

    internal static async Task CheckFileEncodingAsync(FileInfo file, string path, string encoding, CancellationToken token)
    {
        if (file.Length > 16 * 1024 * 1024)
            throw new InvalidOperationException(L.Format($"文件过大，无法安全检查编码：{path}"));
        var bytes = await File.ReadAllBytesAsync(file.FullName, token).ConfigureAwait(false);
        if (bytes.Contains((byte)0))
            throw new InvalidOperationException(L.Format($"匹配到二进制文件，请缩小范围：{path}"));
        bool utf8 = true;
        try { StrictUtf8.GetCharCount(bytes); }
        catch (DecoderFallbackException) { utf8 = false; }
        if (encoding == "UTF-8" && utf8) return;
        if (utf8 && bytes.Any(b => b > 127))
            throw new InvalidOperationException(L.Format($"文件可能已是 UTF-8，请缩小范围或单独设置：{path}"));
        if (encoding == "UTF-8")
            throw new InvalidOperationException(L.Format($"文件与 {encoding} 不匹配，请先检查：{path}"));
    }

    private static InvalidOperationException AttributeChanged() =>
        new(L.Text("属性文件或匹配范围已改变，请重新加载后检查。"));

    public Task ApplyAttributesAsync(AttributeReview review, bool renormalize, CancellationToken token = default) =>
        WriteAsync(async () =>
        {
            var current = await ReviewAttributesAsync(review.Original, review.Text, token).ConfigureAwait(false);
            if (!current.Affected.SequenceEqual(review.Affected) || !current.CleanTracked.SequenceEqual(review.CleanTracked))
                throw AttributeChanged();
            var temp = AttributesPath + ".lock";
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                await using (stream)
                await using (var writer = new StreamWriter(stream, new UTF8Encoding(current.Original.Bom, true), leaveOpen: true))
                    await writer.WriteAsync(current.Text.AsMemory(), token).ConfigureAwait(false);
                if (ReadAttributes() != current.Original) throw AttributeChanged();
                File.Move(temp, AttributesPath, current.Original.Exists);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
            if (!renormalize || current.CleanTracked.Count == 0) return;

            // Only the reviewed, previously clean paths. Git writes the index atomically.
            var result = await GitProcess.RunAsync(Root, ["-c", "core.checkRoundtripEncoding=GB2312,GBK,CP936,SHIFT-JIS",
                "add", "--renormalize", "--pathspec-from-file=-", "--pathspec-file-nul"], token,
                string.Join('\0', current.CleanTracked) + '\0').ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(L.Text("规则已写入，但重新规范化失败。请检查文件编码。") + "\n" + result.Error.Trim());
        }, token);
}

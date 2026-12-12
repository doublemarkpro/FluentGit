using System.Text;
using System.Text.Unicode;

namespace FluentGit.Core;

public enum SourceCodec { Ascii, Utf8, Utf8Bom, Gb2312Compatible, Gbk, Unknown, Skipped }

public sealed record SourceEncodingFinding(string Path, SourceCodec Codec, string? Declared, bool Mismatch, string? Rule);

public sealed partial class GitRepository
{
    public async Task<IReadOnlyList<SourceEncodingFinding>> InspectSourceEncodingsAsync(CancellationToken token = default)
    {
        var files = Fields(await ReadAsync(["ls-files", "-z", "--cached", "--others", "--exclude-standard"], token).ConfigureAwait(false));
        var project = SimpleProject.Detect(files);
        string[] paths = files.Distinct(StringComparer.Ordinal)
            .Where(p => !Path.GetFileName(p).Equals(".gitattributes", StringComparison.OrdinalIgnoreCase))
            .Where(p => FileGroup(p, project.Classify(p)) is SimpleGroup.Source or SimpleGroup.Header or SimpleGroup.Configuration)
            .Order(StringComparer.Ordinal).ToArray();
        var result = new List<SourceEncodingFinding>();
        long remaining = 512L << 20;
        foreach (var group in paths.Chunk(512))
        {
            token.ThrowIfCancellationRequested();
            var declared = await WorkingEncodingsAsync(string.Join('\0', group) + '\0', null, token).ConfigureAwait(false);
            foreach (var path in group)
            {
                token.ThrowIfCancellationRequested();
                string? value = declared.GetValueOrDefault(path) is null or "UNSPECIFIED" or "UNSET" ? null : declared[path];
                var codec = SourceCodec.Skipped;
                try
                {
                    var full = ConversionFile(path);
                    await using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, true);
                    if (file.Length <= 2 * 1024 * 1024 && file.Length <= remaining)
                    {
                        var bytes = new byte[file.Length];
                        remaining -= bytes.Length;
                        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                        codec = ClassifySource(bytes);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
                bool mismatch = value switch
                {
                    null => false,
                    "UTF8" or "UTF-8" => codec is SourceCodec.Gbk or SourceCodec.Gb2312Compatible,
                    "GB2312" or "GBK" or "CP936" => codec is SourceCodec.Utf8 or SourceCodec.Utf8Bom
                        || (value == "GB2312" && codec == SourceCodec.Gbk),
                    _ => false
                };
                string? rule = null;
                // Never override a declared codec or expand a path into a list of patterns.
                if (value == null && codec is (SourceCodec.Gb2312Compatible or SourceCodec.Gbk)
                    && path.IndexOfAny([',', '，', ';', '；', '\t', '\r', '\n']) < 0 && path == path.Trim())
                    rule = AttributeDocument.WithEncoding("", path, "GBK").TrimEnd();
                result.Add(new(path, codec, value, mismatch, rule));
            }
        }
        return result;
    }

    private static SourceCodec ClassifySource(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Contains((byte)0)) return SourceCodec.Unknown;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return Utf8.IsValid(bytes) ? SourceCodec.Utf8Bom : SourceCodec.Unknown;
        if (Ascii.IsValid(bytes)) return SourceCodec.Ascii;
        if (Utf8.IsValid(bytes)) return SourceCodec.Utf8;
        try
        {
            var text = SourceEncodingTools.Gbk.GetString(bytes);
            if (!bytes.SequenceEqual(SourceEncodingTools.Gbk.GetBytes(text))) return SourceCodec.Unknown;
        }
        catch (ArgumentException) { return SourceCodec.Unknown; }

        // GBK is a superset. Restrict the compatibility hint to GB2312 byte zones.
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 128) continue;
            if (bytes[i] is < 0xA1 or > 0xF7 or (>= 0xAA and <= 0xAF)
                || ++i >= bytes.Length || bytes[i] is < 0xA1 or > 0xFE) return SourceCodec.Gbk;
        }
        return SourceCodec.Gb2312Compatible;
    }
}

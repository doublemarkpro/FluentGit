using System.Text;
using System.Text.Unicode;

namespace FluentGit.Core;

public enum PreviewEncoding { Auto, Utf8, Gbk }

public sealed record TextPreview(string Text, bool IsUtf8);

internal static class SourceEncodingTools
{
    internal static readonly Encoding Gbk = CodePagesEncodingProvider.Instance.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
    internal static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
    internal static bool Legacy(string? codec) => codec is "GB2312" or "GBK" or "CP936";

    internal static string FileText(ReadOnlySpan<byte> bytes, PreviewEncoding mode)
    {
        if (mode == PreviewEncoding.Utf8 || mode == PreviewEncoding.Auto && Utf8.IsValid(bytes))
            return Encoding.UTF8.GetString(bytes);
        try { return Gbk.GetString(bytes); }
        catch (DecoderFallbackException) when (mode == PreviewEncoding.Auto) { return Encoding.UTF8.GetString(bytes); }
    }

    // A patch can contain UTF-8 Git headers, old raw GBK lines and new UTF-8 lines
    // at the same time. Never feed a transcoded preview back to git apply.
    internal static TextPreview GitOutput(ReadOnlySpan<byte> bytes, bool blame)
    {
        if (Utf8.IsValid(bytes)) return new(Encoding.UTF8.GetString(bytes), true);
        var text = new StringBuilder(bytes.Length);
        while (!bytes.IsEmpty)
        {
            int next = bytes.IndexOf((byte)'\n');
            var line = next < 0 ? bytes : bytes[..(next + 1)];
            bytes = bytes[line.Length..];
            int marker = blame ? line.IndexOf(") "u8) : -1;
            if (marker >= 0)
            {
                text.Append(Encoding.UTF8.GetString(line[..(marker + 2)]));
                line = line[(marker + 2)..];
            }
            text.Append(FileText(line, PreviewEncoding.Auto));
        }
        return new(text.ToString(), false);
    }
}

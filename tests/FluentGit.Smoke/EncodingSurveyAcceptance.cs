using FluentGit.Core;
using System.Text;

internal static partial class Program
{
    private static async Task EncodingSurveyAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "mixed encoding"));
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
        var gb = gbk.GetBytes("// 采样");
        await File.WriteAllBytesAsync(Path.Combine(repo.Root, "legacy one.c"), gb);
        await File.WriteAllBytesAsync(Path.Combine(repo.Root, "extended.h"), [0x81, 0x40]);
        await File.WriteAllBytesAsync(Path.Combine(repo.Root, "utf.c"), "// 入口"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(repo.Root, "unknown.c"), [0x00, 0x01]);
        await File.WriteAllBytesAsync(Path.Combine(repo.Root, "large.c"), new byte[2 * 1024 * 1024 + 1]);
        await File.WriteAllTextAsync(Path.Combine(repo.Root, ".gitattributes"), "utf.c text working-tree-encoding=GBK\n");
        var findings = (await repo.InspectSourceEncodingsAsync()).ToDictionary(f => f.Path);
        Check(findings["legacy one.c"] is { Codec: SourceCodec.Gb2312Compatible, Rule: not null }
            && findings["extended.h"].Codec == SourceCodec.Gbk, "separate GB-compatible byte zones from GBK-only pairs");
        Check(findings["utf.c"] is { Codec: SourceCodec.Utf8, Mismatch: true, Rule: null }, "declared encoding disagreements are not auto-fixed");
        Check(findings["unknown.c"].Codec == SourceCodec.Unknown && findings["large.c"].Codec == SourceCodec.Skipped,
            "binary and over-limit inputs receive no conversion suggestion");
        var unchanged = await File.ReadAllBytesAsync(Path.Combine(repo.Root, "legacy one.c"));
        Check(gb.SequenceEqual(unchanged)
            && !File.Exists(Path.Combine(repo.Root, ".git", "index")), "encoding inspection leaves files and index untouched");
    }
}

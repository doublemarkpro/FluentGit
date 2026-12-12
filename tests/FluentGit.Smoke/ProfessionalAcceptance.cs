using FluentGit.Core;
using System.Text;

internal static partial class Program
{
    private static async Task ProfessionalAsync(string scratch)
    {
        var folder = Path.Combine(scratch, "professional");
        var repo = await GitRepository.InitAsync(Path.Combine(folder, "甲"));
        var other = await GitRepository.InitAsync(Path.Combine(folder, "乙"));
        const string original = "温度 [1].c", renamed = "温度 [2].c";
        await CommitFileAsync(repo, original, "original");
        string root = await repo.ResolveCommitAsync("HEAD");
        await CliAsync(repo.Root, "branch", "side");
        await CliAsync(repo.Root, "mv", original, renamed);
        await repo.CommitAsync("rename sensor");
        File.AppendAllText(Path.Combine(repo.Root, renamed), "set_adc(12);\n");
        await repo.StageAsync([renamed]);
        await repo.CommitAsync("ADC init");
        await CommitFileAsync(other, "other.c", "ADC remote");
        var search = await GitRepository.SearchRepositoriesAsync([repo.Root, other.Root, other.Root, folder], "adc", SearchField.Commit);
        Check(search.Hits.Count == 2 && search.Failed.Single() == folder, "cross-repository search isolates missing repositories and repeated roots");
        var byPath = await GitRepository.SearchRepositoriesAsync([repo.Root], original, SearchField.Path);
        var byCode = await GitRepository.SearchRepositoriesAsync([repo.Root], "set_adc(12)", SearchField.ChangedLines);
        Check(byPath.Hits.Count == 2 && byCode.Hits.Single().Commit.Subject == "ADC init",
            "search old file names and literal changed code across repositories");
        await ExpectAsync<OperationCanceledException>(() => GitRepository.SearchRepositoriesAsync([repo.Root],
            "abc", SearchField.Commit, token: new(true)));
        var timeline = await repo.FileTimelineAsync("HEAD", renamed);
        Check(timeline.Count == 3 && timeline[1].File.OriginalPath == original && timeline[2].File.Path == original,
            "timeline follows an exact rename with a Unicode path");
        var patch = await repo.TimelineDiffAsync(timeline[^1], timeline[0]);
        Check(patch.Contains("+set_adc(12);") && !patch.Contains("-original"), "compare two file versions directly across a rename");
        var tip = await repo.ResolveCommitAsync("HEAD");
        await CliAsync(repo.Root, "switch", "side");
        await CommitFileAsync(repo, "branch.txt", "other side");
        var changes = await repo.BranchDifferenceAsync(tip, "side");
        Check(changes.Left.Count == 2 && changes.Right.Single().Subject == "other side" &&
            changes.Changes.Files.Any(f => f.Path == "branch.txt"), "branch comparison returns both independent histories and net files");
        var source = await repo.BinaryBlobAsync(tip, renamed);
        Check(source.SequenceEqual(Encoding.UTF8.GetBytes("original\nset_adc(12);\n")), "historical binary content is byte-exact");
        var hex = await BinaryDifference.CompareAsync(new byte[32], Enumerable.Range(0, 33).Select(i => (byte)(i == 2 ? 255 : 0)).ToArray());
        Check(hex.ChangedBytes == 2 && hex.FirstChange == 2 && hex.LastChange == 32 && hex.Move(0, true) == 2 &&
            hex.Move(2, false) == 0 && hex.Hex(0, true).StartsWith("00 00 FF") && hex.Mask(2).StartsWith("^^"),
            "hex comparison identifies changed and appended bytes and skips unchanged rows");
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
        var first = Path.Combine(other.Root, "src.c");
        var second = Path.Combine(other.Root, "src.h");
        var chinese = "// 单片机\r\n";
        await File.WriteAllBytesAsync(first, gbk.GetBytes(chinese));
        await File.WriteAllBytesAsync(second, gbk.GetBytes(chinese));
        var batch = await other.ReviewConversionsAsync([first, second], "GB2312", "UTF-8");
        await File.AppendAllTextAsync(second, "changed");
        await ExpectAsync<InvalidOperationException>(() => other.ApplyConversionsAsync(batch));
        Check(File.ReadAllBytes(first).SequenceEqual(gbk.GetBytes(chinese)), "stale conversion preview cannot touch any batch member");
        await File.WriteAllBytesAsync(second, gbk.GetBytes(chinese));
        await other.ApplyConversionsAsync(batch);
        Check(File.ReadAllBytes(first).SequenceEqual(Encoding.UTF8.GetBytes(chinese)) &&
            (await other.DiscardHistoryAsync()).Count == 2 && (await other.SnapshotAsync()).Changes.All(c => !c.Staged),
            "batch conversion preserves CRLF and local backups without staging");
        await File.WriteAllTextAsync(first, "emoji \U0001F30D");
        await ExpectAsync<InvalidDataException>(() => other.ReviewConversionsAsync([first], "UTF-8", "GBK"));
        await File.WriteAllTextAsync(first, new string('a', 4200) + "中文");
        await ExpectAsync<InvalidOperationException>(() => other.ReviewConversionsAsync([first], "GBK", "UTF-8"));
        await File.WriteAllBytesAsync(first, [0x81, 0x40]);
        await ExpectAsync<InvalidOperationException>(() => other.ReviewConversionsAsync([first], "GBK", "GB2312"));
        await ExpectAsync<ArgumentException>(() => other.ReviewConversionsAsync([Path.Combine(repo.Root, original)], "GBK", "UTF-8"));
        Check(File.ReadAllBytes(first).Length == 2, "lossy or out-of-repository conversions refused");
    }
}

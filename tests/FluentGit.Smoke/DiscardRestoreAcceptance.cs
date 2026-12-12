using FluentGit.Core;
using System.Text;

internal static partial class Program
{
    private static async Task DiscardRestoreAsync(string scratch)
    {
        var root = Path.Combine(scratch, "恢复测试");
        var repo = await GitRepository.InitAsync(root);
        const string name = "Src 甲/[代码].c";
        var file = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await CommitFileAsync(repo, name, "initial");
        File.WriteAllText(file, "staged\n");
        await repo.StageAsync([name]);
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes("// 电压\r\n");
        File.WriteAllBytes(file, gbk);
        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single()));
        var saved = (await repo.DiscardHistoryAsync()).Single();
        var review = await repo.ReviewRestoreAsync(saved);
        Check(saved.Path == name && review.Saved.Text!.Contains("电压") && review.Current!.Text!.Trim() == "staged",
            "preview original GBK and staged working copy without loss");
        var staged = await repo.WorkingPreviewAsync(name, true);
        File.WriteAllText(file, "edited\n");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(review));
        Check(File.ReadAllText(file) == "edited\n", "restore refuses a later edit");
        review = await repo.ReviewRestoreAsync(saved);
        await repo.RestoreDiscardAsync(review);
        var history = await repo.DiscardHistoryAsync();
        var second = (await repo.ReviewRestoreAsync(history[0])).Identical ? history[1] : history[0];
        Check(history.Count == 2 && File.ReadAllBytes(file).SequenceEqual(gbk) &&
            (await repo.WorkingPreviewAsync(name, true)).Text == staged.Text, "restore preserves original bytes and unrelated staged work");
        Check((await repo.ReviewRestoreAsync(saved)).Identical && (await repo.ReviewRestoreAsync(second)).Saved.Text == "edited\n",
            "replacement makes a recoverable local copy of the displaced file");
        review = await repo.ReviewRestoreAsync(second);
        await repo.StageAsync([name]);
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(review));
        Check(File.ReadAllBytes(file).SequenceEqual(gbk), "a changed index cancels restoration");
        review = await repo.ReviewRestoreAsync(second);
        var copyFile = Directory.EnumerateFiles(repo.DiscardFolder, "*.c", SearchOption.AllDirectories)
            .Single(path => File.ReadAllText(path) == "edited\n");
        File.WriteAllText(copyFile, "tamper\n");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(review));
        Check(File.ReadAllBytes(file).SequenceEqual(gbk) && !Directory.EnumerateFiles(repo.DiscardFolder, ".pending-*").Any(),
            "tampered copy rejected without leaving pending files");
        const string artifact = "Output/new.bin";
        var path = Path.Combine(root, artifact);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = [0, 255, 9, 4];
        File.WriteAllBytes(path, bytes);
        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single(x => x.Path == artifact)));
        var binary = (await repo.DiscardHistoryAsync()).Single(c => c.Path == artifact);
        var restoreNew = await repo.ReviewRestoreAsync(binary);
        File.WriteAllText(path, "another file");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(restoreNew));
        Check(restoreNew.Saved.Text == null && restoreNew.Current == null && File.ReadAllText(path) == "another file",
            "binary preview never overwrites newly created files");
        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path)!);
        await repo.RestoreDiscardAsync(restoreNew);
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "restore recreates missing parents and untracked binary bytes");
        var other = await GitRepository.InitAsync(Path.Combine(scratch, "other-restore"));
        await ExpectAsync<InvalidOperationException>(() => other.RestoreDiscardAsync(restoreNew));
        await GitRepository.InitAsync(Path.GetDirectoryName(path)!);
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewRestoreAsync(binary));
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "cross-repository and nested repository restores refused");
        var longFile = Path.Combine(root, "big.txt");
        File.WriteAllText(longFile, new string('a', 70000));
        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single(x => x.Path == "big.txt")));
        var big = (await repo.DiscardHistoryAsync()).Single(c => c.Path == "big.txt");
        var range = await repo.ReviewRestoreAsync(big);
        Check(range.Saved.Truncated && range.Saved.Text!.Length <= 32768, "long previews are bounded");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ExpectAsync<OperationCanceledException>(() => repo.RestoreDiscardAsync(range, cancelled.Token));
        Check(!File.Exists(longFile), "cancelled recovery has no side effects");
        await repo.RestoreDiscardAsync(range);
        Check(File.ReadAllText(longFile).Length == 70000, "restoring a truncated preview writes the complete file");

        File.Delete(longFile);
        var beforeSwitch = await repo.ReviewRestoreAsync(big);
        await CliAsync(root, "switch", "-c", "test-restore-branch");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(beforeSwitch));
        Check(!File.Exists(longFile), "switching branches invalidates an old preview even at the same commit");

        var forged = Path.Combine(repo.DiscardFolder, "20260101-000000-000-" + Guid.NewGuid().ToString("N"), ".git");
        Directory.CreateDirectory(forged);
        File.WriteAllText(Path.Combine(forged, "HEAD"), "invalid");
        var unsafeCopy = (await repo.DiscardHistoryAsync()).Single(c => c.Path == ".git/HEAD");
        await ExpectAsync<ArgumentException>(() => repo.ReviewRestoreAsync(unsafeCopy));
        Check((await repo.SnapshotAsync()).Branch == "test-restore-branch", "a malformed discard slot cannot target Git metadata");
    }
}

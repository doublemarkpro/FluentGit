using System.Text;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task AttributeRulesAsync(string scratch)
    {
        var ccs = SimpleProject.Detect(["motor/.ccsproject", "motor/.cproject", "motor/.project"]);
        Check(ccs.Types.SequenceEqual(["TI CCS"]) && !SimpleProject.Detect([".project", ".cproject"]).Types.Contains("TI CCS")
            && SimpleProject.Detect(["Motor.projectspec"]).Types.Contains("TI CCS"), "TI CCS recognition without matching generic Eclipse projects");
        Check(new[] { ".project", ".cproject", ".ccsproject", "cpu.cmd", "dev.syscfg", "cfg/F28335.ccxml", "task.cla", ".settings/build.prefs", "board.mk", "common.opt" }
            .All(p => ccs.Classify(p) == SimpleFileKind.Project) &&
            new[] { "Debug/motor.out", "Release/makefile", "Debug/src/a.d", "Debug/ccsObjs.opt", "Debug/src/subdir_rules.mk", "Debug/motor.map" }
            .All(p => ccs.Classify(p) == SimpleFileKind.Output) && ccs.Classify("Debug/motor.hex") == SimpleFileKind.Firmware,
            "CCS project, linker and debugger files stay distinct from build output and firmware");

        var dir = Path.Combine(scratch, "attributes 中文");
        var repo = await GitRepository.InitAsync(dir);
        var attributes = Path.Combine(dir, ".gitattributes");
        Directory.CreateDirectory(Path.Combine(dir, "Src"));
        string source = Path.Combine(dir, "Src", "中文.c");
        byte[] bytes = [0x2f, 0x2f, 0xd6, 0xd0, 0xce, 0xc4, 13, 10];
        File.WriteAllBytes(source, bytes);
        File.WriteAllText(Path.Combine(dir, "other.c"), "// 保留 UTF-8\n");
        File.WriteAllText(attributes, "# preserve\r\n*.png binary\r\n", new UTF8Encoding(true));
        var initial = repo.ReadAttributes();
        string draft = AttributeDocument.WithEncoding(initial.Text, "*.c, *.h", "GB2312");
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewAttributesAsync(initial, draft));
        Check(repo.ReadAttributes() == initial, "mixed UTF-8 and GB2312 rejected before writing");
        draft = AttributeDocument.WithEncoding(initial.Text, "Src/*.c, Src/*.h", "GB2312");
        Check(draft == AttributeDocument.WithEncoding(draft, "Src/*.c, Src/*.h", "GB2312"), "attribute preset update is idempotent");
        var review = await repo.ReviewAttributesAsync(initial, draft);
        Check(review.Affected.SequenceEqual(["Src/中文.c"]) && review.CleanTracked.Count == 0, "Git resolves folder-scoped attributes");
        File.AppendAllText(attributes, "# team edit\r\n");
        await ExpectAsync<InvalidOperationException>(() => repo.ApplyAttributesAsync(review, false));
        Check(File.ReadAllText(attributes).Contains("# team edit"), "external edits to .gitattributes are preserved");
        initial = repo.ReadAttributes();
        draft = AttributeDocument.WithEncoding(initial.Text, "Src/*.c, Src/*.h", "GB2312");
        await repo.ApplyAttributesAsync(await repo.ReviewAttributesAsync(initial, draft), false);
        var doc = repo.ReadAttributes();
        Check(doc.Bom && doc.Text.StartsWith(initial.Text) && doc.Text.EndsWith("\r\n") && File.ReadAllBytes(source).SequenceEqual(bytes),
            "existing attributes, BOM, CRLF and source bytes preserved");
        Check((await repo.WorkingDiffAsync("Src/中文.c", false)).Contains("//中文"), "GB2312 preview shows Chinese");
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), [".gitattributes", "Src/中文.c"], "Save encoded version");
        Check((await repo.FileTextAsync("HEAD", "Src/中文.c")).Contains("//中文") && (await repo.CommitDiffAsync("HEAD", "Src/中文.c")).Contains("//中文"),
            "encoded file and history diff are UTF-8 in Git");
        File.Delete(source);
        await CliAsync(dir, "restore", "--", "Src/中文.c");
        Check(File.ReadAllBytes(source).SequenceEqual(bytes), "GB2312 checkout restores Chinese bytes");
        var gbk = Path.Combine(dir, "extra.gbk");
        File.WriteAllBytes(gbk, [0x81, 0x40]); // GBK extension outside GB2312.
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewAttributesAsync(doc, AttributeDocument.WithEncoding(doc.Text, "*.gbk", "GB2312")));
        var gbkReview = await repo.ReviewAttributesAsync(doc, AttributeDocument.WithEncoding(doc.Text, "*.gbk", "GBK"));
        Check(gbkReview.Affected.SequenceEqual(["extra.gbk"]), "native Git distinguishes GBK-only codes from GB2312");
        var other = Path.Combine(dir, "notes.txt");
        File.WriteAllText(other, "staged work");
        await repo.StageAsync(["notes.txt"]);
        string legacy = Path.Combine(dir, "old.legacy");
        File.WriteAllBytes(legacy, bytes);
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["old.legacy"], "Raw legacy bytes");
        var migrate = await repo.ReviewAttributesAsync(doc, AttributeDocument.WithEncoding(doc.Text, "*.legacy", "GB2312"));
        Check(migrate.CleanTracked.SequenceEqual(["old.legacy"]), "renormalization scope contains only affected clean tracked files");
        await repo.ApplyAttributesAsync(migrate, true);
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["old.legacy", ".gitattributes"], "Normalize old source");
        Check((await repo.FileTextAsync("HEAD", "old.legacy")).Contains("//中文") && File.ReadAllBytes(legacy).SequenceEqual(bytes) &&
            (await repo.SnapshotAsync()).Changes.Single(f => f.Staged).Path == "notes.txt", "opt-in normalization retains source and unrelated staging");

        var sub = Directory.CreateDirectory(Path.Combine(dir, "Tests"));
        File.WriteAllText(Path.Combine(sub.FullName, ".gitattributes"), "*.inc text working-tree-encoding=UTF-8\n");
        File.WriteAllText(Path.Combine(sub.FullName, "fixture.inc"), "// 单元测试\n");
        File.WriteAllBytes(Path.Combine(dir, "driver.inc"), bytes);
        var existing = repo.ReadAttributes();
        var scoped = await repo.ReviewAttributesAsync(existing, AttributeDocument.WithEncoding(existing.Text, "*.inc", "GB2312"));
        Check(scoped.Affected.SequenceEqual(["driver.inc"]), "untracked nested attributes take priority over proposed root rules");
        File.WriteAllText(attributes + ".lock", "another editor");
        await ExpectAsync<IOException>(() => repo.ApplyAttributesAsync(scoped, false));
        Check(File.ReadAllText(attributes + ".lock") == "another editor" && repo.ReadAttributes() == existing,
            "attribute update never replaces another writer's lock or the original file on failure");
        File.Delete(attributes + ".lock");
        await repo.StageAsync(["driver.inc"]);
        await ExpectAsync<InvalidOperationException>(() => repo.ApplyAttributesAsync(scoped, true));
        Check(repo.ReadAttributes() == existing && (await repo.SnapshotAsync()).Changes.Any(c => c.Path == "driver.inc" && c.Staged),
            "staging changes between preview and confirmation cancel the write");
    }
}

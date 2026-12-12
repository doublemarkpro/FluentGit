using FluentGit.Core;
using FluentGit.Views;
using System.Text;

internal static partial class Program
{
    private static async Task LegacyFilesAsync(string scratch)
    {
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
        var project = Folder("selection");
        File.WriteAllText(Path.Combine(project, ".ccsproject"), "<project/>");
        File.WriteAllText(Path.Combine(project, "main.c"), "int main(){}\n");
        File.WriteAllBytes(Path.Combine(project, "skip.c"), [47, 47, 0x81, 0x40, 10]);
        File.WriteAllBytes(Path.Combine(project, "take.c"), gbk.GetBytes("// 中文\n"));
        var scan = await ProjectImport.ScanAsync(project);
        var options = new ImportOptions(new HashSet<string> { ".ccsproject", "main.c", "take.c" }, true, "GB2312", false);
        var rules = scan.Rules(options);
        Check(rules.Attributes.Length == 2 && rules.Attributes.All(r => !r.Contains('*') && !r.Contains("skip.c")),
            "legacy folder receives precise attributes when an adjacent file is unselected");
        await scan.ValidateAsync(options);
        var imported = await scan.CreateAsync(options, "new", "Developer", "test@example.invalid");
        Check((await imported.SnapshotAsync()).Changes.Single().Path == "skip.c" &&
            (await imported.FileTextAsync("HEAD", "take.c")).Contains("中文"), "unselected GBK-only file cannot block GB2312 import");

        var cpDir = Folder("existing-codec");
        File.WriteAllText(Path.Combine(cpDir, ".gitattributes"), "*.h text working-tree-encoding=CP936\n");
        File.WriteAllBytes(Path.Combine(cpDir, "a.h"), gbk.GetBytes("// 中文头文件\n"));
        var cp = await ProjectImport.ScanAsync(cpDir);
        var header = cp.Files.Single(f => f.Path == "a.h");
        Check(header.ExistingEncoding == "CP936" && cp.Preview(header, header.ExistingEncoding).Contains("中文头文件"),
            "wizard honors existing CP936 attributes");
        var ccs = SimpleProject.Detect([".ccsproject", "node_modules/module/tool.py", ".venv/board.ioc"]);
        Check(ccs.Types.SequenceEqual(["TI CCS"]) && ccs.Classify("Debug/syscfg/board.c") == SimpleFileKind.Output &&
            ccs.Classify("drivers/tables.inc") == SimpleFileKind.Project && ccs.Classify("debug/real.c") == SimpleFileKind.Project,
            "generated SysConfig sources and dependency caches do not affect project defaults");
        var node = Folder("web");
        File.WriteAllText(Path.Combine(node, "package.json"), "{}");
        File.WriteAllText(Path.Combine(node, "package-lock.json"), "{}");
        File.WriteAllText(Path.Combine(node, "tsconfig.json"), "{}");
        var dependency = Directory.CreateDirectory(Path.Combine(node, "node_modules", "pkg"));
        File.WriteAllText(Path.Combine(dependency.FullName, ".gitignore"), "*.obj");
        File.WriteAllText(Path.Combine(dependency.FullName, "extension.py"), "pass");
        var web = await ProjectImport.ScanAsync(node);
        Check(web.Project.Types.SequenceEqual(["Node.js"]) && web.Files.Count(f => f.Suggested) == 3 &&
            web.Files.Where(f => f.Suggested).All(f => !f.Path.StartsWith("node_modules/")),
            "include package lock and tsconfig but exclude dependency rules");

        var dir = Folder("raw");
        var file = "Old src/温度[1].c";
        var path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, gbk.GetBytes("// 初始中文\n"));
        var raw = await ProjectImport.ScanAsync(dir);
        var repo = await raw.CreateAsync(new ImportOptions(new HashSet<string> { file }, true, ProjectImport.Keep, false),
            "legacy", "开发者", "dev@example.invalid");
        Check((await repo.FileTextAsync("HEAD", file)).Contains("初始中文") &&
            (await repo.FileTextAsync("HEAD", file, encoding: PreviewEncoding.Gbk)).Contains("初始中文") &&
            (await repo.CommitDiffAsync("HEAD", file)).Contains("初始中文") &&
            (await repo.BlameAsync(file)).Contains("初始中文"), "preserved GBK in file tree, commit patch and blame");
        var original = repo.ReadAttributes();
        foreach (string pattern in new[] { "Old src/*.c", file })
        {
            var draft = AttributeDocument.WithEncoding("", pattern, "GBK");
            var preview = await repo.ReviewAttributesAsync(original, draft);
            Check(preview.Affected.SequenceEqual([file]) && draft == AttributeDocument.WithEncoding(draft, pattern, "GBK"),
                "Git matches and updates quoted attribute pattern " + pattern);
        }
        File.WriteAllBytes(path, gbk.GetBytes("// 最新中文\n"));
        var previewDiff = await repo.WorkingPreviewAsync(file, false);
        var diff = ChangesDiff.Parse(previewDiff.Text, previewDiff.IsUtf8);
        Check(previewDiff.Text.Contains("最新中文") && !diff.CanPatch(0) && !diff.CanPatchLines(0),
            "raw GBK preview is readable and cannot be accidentally staged as a UTF-8 patch");
        await repo.StageAsync([file]);
        await repo.CommitAsync("change");
        var comparison = await repo.CompareAsync("HEAD~", "HEAD");
        var compared = await repo.ComparisonDiffAsync(comparison, comparison.Files.Single());
        Check(compared.Contains("初始中文") && compared.Contains("最新中文"), "GBK commit comparison shows both sides");
        File.WriteAllText(path, "// UTF-8 内容\n");
        var migration = await repo.WorkingDiffAsync(file, false);
        Check(migration.Contains("最新中文") && migration.Contains("UTF-8 内容"), "a single diff may contain GBK and UTF-8 source");

        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single()));
        await repo.CreateBranchAsync("feature", checkout: true);
        File.WriteAllBytes(path, gbk.GetBytes("// 另一侧\n"));
        await repo.StageAsync([file]);
        await repo.CommitAsync("theirs");
        await repo.CheckoutAsync("main");
        File.WriteAllBytes(path, gbk.GetBytes("// 本地侧\n"));
        await repo.StageAsync([file]);
        await repo.CommitAsync("ours");
        await ExpectAsync<GitException>(() => repo.MergeAsync("feature"));
        var conflict = await repo.ReadConflictTextAsync(file);
        var editor = new ChangesConflict(conflict);
        var block = editor.Blocks.Single();
        Check(block.Ours.Contains("本地侧") && block.Theirs.Contains("另一侧"), "conflict editor reads GBK sides");
        if (conflict.MergeWithBase is not null)
            Check(block.Ancestor?.Contains("最新中文") == true, "conflict editor matches the GBK merge base");
        block.Resolution = "😀";
        await ExpectAsync<InvalidOperationException>(() => Task.FromResult(editor.ResolvedBytes()));
        block.Resolution = "// 合并后\n";
        await repo.ResolveTextAsync(file, conflict, editor.ResolvedBytes());
        Check(File.ReadAllBytes(path).SequenceEqual(gbk.GetBytes(block.Resolution)) &&
            (await repo.SnapshotAsync()).Changes.All(f => !f.Conflict), "conflict editor saves in the original code page");
    }
}

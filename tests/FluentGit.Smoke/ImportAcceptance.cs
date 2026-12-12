using FluentGit.Core;
using System.Text;

internal static partial class Program
{
    private static async Task ImportAsync(string scratch)
    {
        var root = Directory.CreateDirectory(Path.Combine(scratch, "DSP 控制器")).FullName;
        string FileAt(string path) => Path.Combine(root, path);
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileAt(path))!);
            File.WriteAllText(FileAt(path), text);
        }
        static ImportOptions Suggested(ProjectImport scan) => new(
            scan.Files.Where(f => f.Suggested).Select(f => f.Path).ToHashSet(), true, scan.SuggestedEncoding, false);
        const string legacy = "Old src/驱动[1].c";
        Write(".ccsproject", "<project/>");
        Write("Board.cmd", "MEMORY {}");
        Write("Old src/test.c", "// 测试\n");
        byte[] bytes = [47, 47, 0xd6, 0xd0, 0xce, 0xc4, 13, 10];
        File.WriteAllBytes(FileAt(legacy), bytes);
        Write("Debug/main.obj", "output");
        Write("Debug/second.obj", "output");
        Write("Debug/motor.hex", "firmware");
        Write("local.bin", "firmware");
        Write(".env.local", "SECRET");
        Write("credentials.c", "api_key=\"do-not-import-this\"");
        Write(".gitignore", "# project\r\n*.bak\r\n");
        Write("local.bak", "already ignored");
        File.WriteAllText(FileAt(".gitattributes"), "*.png binary\r\n", new UTF8Encoding(true));
        await GitRepository.InitAsync(FileAt("unrelated"));
        Write("unrelated/nested.c", "nested");
        var scan = await ProjectImport.ScanAsync(root);
        var options = Suggested(scan);
        var rules = scan.Rules(options);
        Check(scan.Project.Types.Contains("TI CCS") && options.Encoding == "GB2312" && options.Selected.Contains(legacy)
            && options.Selected.Contains("Board.cmd") && scan.Files.All(f => f.Path != "local.bak" && !f.Path.StartsWith("unrelated")),
            "import recognizes TI CCS and respects ignores and nested repositories");
        Check(rules.Shared.Contains("/Debug/*.obj") && rules.Shared.Contains("/Debug/motor.hex") &&
            rules.Local.Contains("/.env.local") && rules.Local.Contains("/credentials.c"), "project and private import rules are separate");
        Check(scan.Preview(scan.Files.Single(f => f.Path == legacy), "GB2312").Contains("中文"), "preview decodes legacy Chinese source");
        await ExpectAsync<InvalidOperationException>(() => scan.ValidateAsync(options with { AllSources = true }));
        await ExpectAsync<InvalidOperationException>(() => scan.ValidateAsync(options with { Selected = new HashSet<string>(options.Selected) { ".env.local" } }));
        await scan.ValidateAsync(options);
        Check(!Path.Exists(FileAt(".git")) && File.ReadAllText(FileAt(".gitattributes")) == "*.png binary\r\n" &&
            File.ReadAllText(FileAt(".gitignore")) == "# project\r\n*.bak\r\n", "preview, conflicts and cancellation leave project untouched");
        var repo = await scan.CreateAsync(options, "首次保存", "开发者", "test@example.invalid");
        var status = await repo.SnapshotAsync();
        Check(status.Branch == "main" && status.HasHead && status.Remotes.Count == 0 && status.Changes.All(c => c.Path == "unrelated/") &&
            (await repo.HistoryAsync()).Single().Subject == "首次保存", "first import creates one local main commit without a remote");
        Check((await repo.FileTextAsync("HEAD", legacy)).Contains("中文") && File.ReadAllBytes(FileAt(legacy)).SequenceEqual(bytes)
            && (await repo.FileTextAsync("HEAD", "Old src/test.c")).Contains("测试"), "precise attributes preserve UTF-8 neighbors, spaces and literal brackets");
        Check(File.ReadAllText(FileAt(".gitignore")).StartsWith("# project\r\n*.bak\r\n") &&
            File.ReadAllBytes(FileAt(".gitattributes")).AsSpan().StartsWith(Encoding.UTF8.Preamble) &&
            File.ReadAllText(FileAt(".gitattributes")).StartsWith("*.png binary\r\n") &&
            File.Exists(FileAt("Debug/main.obj")) && File.Exists(FileAt(".env.local")) &&
            repo.LocalIgnoreRules().Contains("/credentials.c"), "import appends shared rules and keeps secrets and outputs on disk");
        Check((await ProjectImport.ExistingAsync(FileAt("Old src")))?.Root == root &&
            (await ProjectImport.ExistingAsync(root))?.Root == root, "existing repository and parent worktree are recognized");
        await ExpectAsync<InvalidOperationException>(() => ProjectImport.ScanAsync(FileAt("Old src")));
        await ExpectAsync<InvalidOperationException>(() => scan.CreateAsync(options, "retry", scan.Name, scan.Email));
        Check((await repo.HistoryAsync()).Count == 1, "repeated import cannot overwrite history");

        root = Directory.CreateDirectory(Path.Combine(scratch, "New project")).FullName;
        Write("app.c", "// 新工程");
        Write("notes.txt", "not selected");
        Write("Debug/skip.obj", "output");
        Write("Debug/keep.obj", "output");
        scan = await ProjectImport.ScanAsync(root);
        options = new(new HashSet<string> { "app.c", "Debug/keep.obj" }, false, scan.SuggestedEncoding, false);
        Check(options.Encoding == "" && scan.Rules(options).Local.SequenceEqual(["/Debug/skip.obj"]), "local exclude never hides a selected peer");
        Write("app.c", "// edited after review\n");
        await ExpectAsync<InvalidOperationException>(() => scan.CreateAsync(options, "stale", scan.Name, scan.Email));
        Check(!Path.Exists(FileAt(".git")), "changed source blocks import before initialization");
        scan = await ProjectImport.ScanAsync(root);
        var hooks = Directory.CreateDirectory(Path.Combine(scratch, "reject-import"));
        var hook = Path.Combine(hooks.FullName, "pre-commit");
        File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        await CliAsync(scratch, "config", "--global", "core.hooksPath", hooks.FullName.Replace('\\','/'));
        try
        {
            await ExpectAsync<GitException>(() => scan.CreateAsync(options, "reject", scan.Name, scan.Email));
            Check(!Path.Exists(FileAt(".git")) && !Directory.EnumerateDirectories(root, ".fluentgit-import-*").Any(),
                "failed commit cleans up staging and leaves the project uninitialized");
        }
        finally { await CliAsync(scratch, "config", "--global", "core.hooksPath", Path.Combine(scratch, "empty").Replace('\\','/')); }
        repo = await scan.CreateAsync(options, "save", scan.Name, scan.Email);
        Check(!Path.Exists(FileAt(".gitignore")) && !Path.Exists(FileAt(".gitattributes")) &&
            (await repo.SnapshotAsync()).Changes.Single().Path == "notes.txt" && repo.LocalIgnoreRules().Contains("/Debug/skip.obj"),
            "local-only import respects individual file choices and generates no shared rules");

        root = Directory.CreateDirectory(Path.Combine(scratch, "GBK")).FullName;
        File.WriteAllBytes(FileAt("main.c"), [47, 47, 0x81, 0x40]);
        Write("Legacy/.gitattributes", "*.h text working-tree-encoding=UTF-8\n");
        Write("Legacy/utf8.h", "// 中文头文件\n");
        scan = await ProjectImport.ScanAsync(root);
        options = Suggested(scan) with { AllSources = true };
        await ExpectAsync<InvalidOperationException>(() => scan.ValidateAsync(options));
        options = options with { Encoding = "GBK" };
        await scan.ValidateAsync(options);
        Check(scan.Rules(options).Attributes.SequenceEqual(["/*.c text working-tree-encoding=GBK"]),
            "native GBK validation and nested team encoding override");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await ExpectAsync<OperationCanceledException>(() => scan.CreateAsync(options, "cancel", scan.Name, scan.Email, canceled.Token));
        Check(!Directory.Exists(FileAt(".git")) && !File.Exists(FileAt(".gitattributes")), "canceling import leaves no repository or rule file");
    }
}

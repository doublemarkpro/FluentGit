using FluentGit.Core;

internal static class CustomActionsAcceptance
{
    internal static async Task RunAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "custom action repo"));
        var file = "中文 ; literal.txt";
        var text = "x ; echo unintended $()";
        await File.WriteAllTextAsync(Path.Combine(repo.Root, file), "initial\n");
        var head = new CustomActionDefinition(Guid.NewGuid(), "范围状态", CustomActionKind.Git, "",
            ["-c", "core.quotepath=false", "status", "--short", "--", "${file:relative}"], true, repo.Root);
        var context = new CustomActionContext(file, "main", "HEAD", text, Path.Combine(repo.Root, file));
        var status = await repo.RunCustomActionAsync(head, context);
        Check(status.ExitCode == 0 && status.Output.Contains(file) && status.Error.Length == 0, "custom Git action receives literal file argument");
        var executable = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d.Trim('"'), "git.exe")).First(File.Exists);
        var externalGit = head with { Kind = CustomActionKind.Program, Program = executable, Arguments = ["rev-parse", "--show-toplevel"] };
        Check(Path.GetFullPath((await repo.RunCustomActionAsync(externalGit, context)).Output.Trim()) == repo.Root,
            "custom executable starts in selected repository");
        var paramsAction = head with { Arguments = ["${repo:path}", "${repo:name}", "${file:path}", "${branch}", "${sha}", "${input}", "${pick:file}"] };
        var prepared = await repo.PrepareCustomActionAsync(paramsAction, context);
        Check(prepared.Arguments.SequenceEqual(new[] { repo.Root, new DirectoryInfo(repo.Root).Name,
            Path.Combine(repo.Root, file), "main", "HEAD", text, Path.Combine(repo.Root, file) }), "custom context and user inputs expand into individual arguments");
        var nested = await repo.PrepareCustomActionAsync(head with { Arguments = ["${input}"] }, context with { Input = "${repo:path}" });
        Check(nested.Arguments.Single() == "${repo:path}", "custom input is expanded only once");
        try { await repo.PrepareCustomActionAsync(head, context with { File = "../outside" }); throw new Exception("unexpected path escape"); }
        catch (ArgumentException) { }
        try { await repo.PrepareCustomActionAsync(head with { RepositoryRoot = scratch }, context); throw new Exception("unexpected scope"); }
        catch (InvalidOperationException) { }
        var script = Path.Combine(scratch, "custom fixture.sh");
        await File.WriteAllTextAsync(script, "printf '%s\\n' \"$1\"\nprintf 'diagnostic\\n' >&2\nexit 7\n");
        var external = head with { Kind = CustomActionKind.BashScript, Program = script, Arguments = ["${input}"] };
        var outcome = await repo.RunCustomActionAsync(external, context);
        Check(outcome.ExitCode == 7 && outcome.Output.TrimEnd() == text && outcome.Error.TrimEnd() == "diagnostic",
            "script stdout, stderr and nonzero exit code");
        await File.WriteAllTextAsync(script, "sleep 15\n");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        try { await repo.RunCustomActionAsync(external, context, cancel.Token); throw new Exception("expected action cancellation"); }
        catch (OperationCanceledException) { }
        Check(timer.Elapsed < TimeSpan.FromSeconds(8) && (await repo.RunCustomActionAsync(head, context)).ExitCode == 0,
            "stopped action releases repository for subsequent commands");
        await TransferAsync(repo, head, context);
    }

    private static async Task TransferAsync(GitRepository repo, CustomActionDefinition local, CustomActionContext context)
    {
        var fork = CustomActionTransfer.Parse("""
            [{"version":2},{"name":"Z state","target":"repository","action":{"type":"process","path":"$git","args":"status --short -- \"中文 ; literal.txt\"","waitForExit":true}},
             {"name":"A report","target":"revision","ui":{"buttons":[{"title":"OK","action":{"type":"sh","script":"printf '%s|%s|%s' \"$1{text}\" \"$2{path}\" \"${sha}\"","waitForExit":true}},
              {"title":"Cancel","action":{"type":"cancel"}}],"controls":[{"type":"textBox","textBoxType":"generic","title":"Text","text":"4"},
              {"type":"textBox","textBoxType":"filepath","dialogType":"saveFile","title":"Destination","filename":"result.txt"}]}},
             {"name":"Unsupported","target":"revision","action":{"type":"unknown"}}]
            """u8.ToArray());
        Check(fork.Actions.Select(a => a.Name).SequenceEqual(new[] { "Z state", "A report" }) && fork.Skipped.Count == 1 &&
            fork.Actions[0].Arguments.SequenceEqual(new[] { "status", "--short", "--", "中文 ; literal.txt" }), "Fork v2 process argument quoting, button order and unsupported item reporting");
        var native = CustomActionTransfer.Parse(CustomActionTransfer.Export(fork.Actions, repo.Root));
        var translated = native.Actions[1];
        Check(native.Actions.Select(a => a.Id).SequenceEqual(fork.Actions.Select(a => a.Id)) && translated.SavePath &&
            translated.TextDefault == "4" && translated.PathDefault == "result.txt", "portable JSON retains order, identifiers and Fork form fields");
        var values = context with { Input = "value ; $(echo wrong)", PickedFile = "x y.zip", Commit = "deadbeef" };
        var output = await repo.RunCustomActionAsync(translated, values);
        var counted = await repo.RunCustomActionAsync(translated with { Program = translated.Program + "; printf ':%s:%s' \"$#\" \"$1\"", Arguments = ["only"] }, values);
        Check(output.ExitCode == 0 && output.Output == "value ; $(echo wrong)|x y.zip|deadbeef" && counted.Output == output.Output + ":1:only",
            "imported Bash retains literal form inputs and original positional argument order");
        var scriptPath = Path.Combine(repo.Root, "portable action.sh");
        await File.WriteAllTextAsync(scriptPath, "printf 'portable'");
        var packaged = CustomActionTransfer.Export([local with { Kind = CustomActionKind.BashScript, Program = scriptPath, Arguments = [] }], repo.Root);
        var script = CustomActionTransfer.Parse(packaged).Actions.Single();
        Check(script.Program == "${repo:path}/portable action.sh" && script.RepositoryRoot == null &&
            (await repo.RunCustomActionAsync(script, context)).Output == "portable", "shared script resolves under the importing worktree");
    }

    private static void Check(bool success, string title)
    {
        if (!success) throw new Exception("Failed: " + title);
        Console.WriteLine("PASS " + title);
    }
}

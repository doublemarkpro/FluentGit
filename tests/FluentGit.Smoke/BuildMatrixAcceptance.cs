using FluentGit.Core;

internal static partial class Program
{
    private static async Task BuildMatrixAsync(string scratch)
    {
        if (!OperatingSystem.IsWindows()) return;
        var suite = Directory.CreateDirectory(Path.Combine(scratch, "matrix tests"));
        var repo = await GitRepository.InitAsync(Path.Combine(suite.FullName, "project"));
        var output = suite.CreateSubdirectory("packages").FullName;
        var profile = suite.CreateSubdirectory("profile").FullName;
        var store = new BuildMatrixStore(profile);
        var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, "git.exe")).First(File.Exists);
        await CommitFileAsync(repo, ".gitignore", "build/");
        await CommitFileAsync(repo, "main.c", "initial");
        var commit = await repo.ResolveCommitAsync("HEAD");
        var build = Directory.CreateDirectory(Path.Combine(repo.Root, "build"));
        // Use the installed git.exe as a deterministic stand-in for an external
        // compiler. No scripts or vendor toolchains are loaded from the project.
        MatrixTarget Target(string hardware, string config, string version)
        {
            string arg = "build/" + hardware + ".bin";
            return new(config, new EngineeringBuildPlan("Git", git, ["archive", "--output=" + arg, "HEAD"],
                [arg], output, hardware), version, git);
        }
        var a = Target("Board A", "Debug", "v1.0-debug");
        var b = Target("Board B", "Release", "v1.0-release");
        await store.SaveTargetsAsync(repo, [a, b]);
        var selected = await store.TargetsAsync(repo);
        var review = await store.PrepareAsync(repo, selected);
        Check(review.Length == 2 && review[0].Arguments[1] == "--output=build/Board A.bin" &&
            review.All(x => x.Commit == commit && x.Tool.Sha256.Length == 64 && x.Tool == x.Compiler) &&
            !build.EnumerateFiles().Any() && !(await store.RecordsAsync()).Any(),
            "matrix restores two hardware profiles and inspects toolchain without launching either target");
        await ExpectAsync<ArgumentException>(() => store.PrepareAsync(repo, [a, a]));
        await ExpectAsync<InvalidOperationException>(() => store.PrepareAsync(repo, [a, b with { ArchiveVersion = a.ArchiveVersion }]));
        var local = Path.Combine(build.FullName, "local.exe");
        File.Copy(git, local);
        await ExpectAsync<ArgumentException>(() => store.PrepareAsync(repo, [a, b with { Plan = b.Plan with { Executable = local } }]));
        await ExpectAsync<ArgumentException>(() => store.PrepareAsync(repo, [a with { Plan = a.Plan with { Outputs = ["../outside"] } }]));
        await ExpectAsync<OperationCanceledException>(() => store.RunAsync(review[0], new CancellationToken(true)));
        Check((await store.RecordsAsync()).Length == 0, "preflight blocks duplicate targets and output collisions, local executables and path escapes");
        selected[0].Plan.Arguments[0] = "invalid-operation";
        foreach (var job in review)
        {
            var result = await store.RunAsync(job);
            Check(result.Package is { } package && package.Manifest.Origin == "build" && package.Manifest.Commit == commit && package.Manifest.Target == job.Hardware &&
                package.Manifest.Version == job.ArchiveVersion && File.Exists(Path.Combine(package.DirectoryPath, job.Hardware + ".bin")),
                "reviewed immutable invocation creates a matching firmware package for " + job.Hardware);
        }
        var records = await store.RecordsAsync();
        Check(records.Length == 2 && records.All(r => r.Success && r.Platform.Length > 0 && r.Root == repo.Root &&
            r.CompilerSha256 == r.ToolSha256 && r.ToolSha256.Length == 64 && r.Commit == commit && r.ExitCode == 0 &&
            r.Version != null && Directory.Exists(r.PackageDirectory)) && records[0].Configuration == "Release",
            "build records pin package directory, version, compiler digest, configuration and environment");
        var privateArgs = new[] { "-c", "matrix.token=sample-do-not-store", "rev-parse", "--verify", "missing" };
        var failure = a with { Plan = a.Plan with { Arguments = privateArgs }, ArchiveVersion = null };
        await ExpectAsync<InvalidOperationException>(() => store.SaveTargetsAsync(repo, [failure]));
        var failed = await store.RunAsync((await store.PrepareAsync(repo, [failure])).Single());
        var last = (await store.RecordsAsync()).First();
        Check(failed.Command.ExitCode != 0 && !last.Success && last.Version == null && last.PackageDirectory == null &&
            last.Arguments.SequenceEqual(["***"]) && Directory.EnumerateFiles(profile, "*.json", SearchOption.AllDirectories)
                .All(p => !File.ReadAllText(p).Contains("sample-do-not-store")),
            "failed and redacted command is recorded without output, credentials or a firmware association");
        var simple = a with { Plan = a.Plan with { Arguments = ["status", "--short"] }, ArchiveVersion = null };
        var stale = (await store.PrepareAsync(repo, [simple])).Single();
        await CommitFileAsync(repo, "main.c", "updated");
        await ExpectAsync<InvalidOperationException>(() => store.RunAsync(stale));
        var compilerPath = Path.Combine(suite.FullName, "version-only.exe");
        File.Copy(git, compilerPath);
        var changed = (await store.PrepareAsync(repo, [simple with { Compiler = compilerPath }])).Single();
        await File.AppendAllTextAsync(compilerPath, "updated");
        await ExpectAsync<InvalidOperationException>(() => store.RunAsync(changed));
        Check((await store.RecordsAsync()).Length == 3 && (await store.TargetsAsync(repo)).Length == 2,
            "changed HEAD and compiler invalidate review without executing commands or losing saved targets");
    }
}

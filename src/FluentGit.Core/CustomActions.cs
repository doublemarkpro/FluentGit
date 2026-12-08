using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public enum CustomActionKind { Git, Program, BashScript, BashText }
public sealed record CustomActionDefinition(Guid Id, string Name, CustomActionKind Kind, string Program,
    string[] Arguments, bool ForFile, string? RepositoryRoot)
{
    public Guid SourceId { get; init; }
    public string? TextLabel { get; init; }
    public string? TextDefault { get; init; }
    public string? PathLabel { get; init; }
    public string? PathDefault { get; init; }
    public bool SavePath { get; init; }
    public bool Uses(string token) => Arguments.Any(a => a.Contains(token, StringComparison.Ordinal)) ||
        Kind == CustomActionKind.BashText && Program.Contains(token, StringComparison.Ordinal);
}
public sealed record CustomActionContext(string? File = null, string? Branch = null, string? Commit = null,
    string? Input = null, string? PickedFile = null);
public sealed record CustomActionInvocation(string Executable, string Directory, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string>? ScriptVariables { get; init; }
}
public sealed record CustomActionResult(int ExitCode, string Output, string Error);

public sealed partial class GitRepository
{
    internal const string CustomRepoPrefix = "${repo:path}/";
    private static readonly Regex ActionVariable = new(@"\$\{(repo:path|repo:name|file:path|file:relative|branch|sha|input|pick:file)\}",
        RegexOptions.CultureInvariant);

    public static void ValidateCustomAction(CustomActionDefinition action, bool requireInstalled = true)
    {
        if (action.Id == Guid.Empty || string.IsNullOrWhiteSpace(action.Name)) throw new ArgumentException(L.Text("请输入操作名称。"));
        if (!Enum.IsDefined(action.Kind) || action.Arguments is null || action.Arguments.Any(a => a is null || a.Contains('\0')))
            throw new ArgumentException(L.Text("自定义操作的参数无效。"));
        if (action.Kind == CustomActionKind.Git) return;
        if (action.Kind == CustomActionKind.BashText)
        {
            if (string.IsNullOrWhiteSpace(action.Program) || action.Program.Contains('\0')) throw new ArgumentException(L.Text("请输入 Bash 命令。"));
            return;
        }
        var extension = action.Kind == CustomActionKind.Program ? ".exe" : ".sh";
        var portable = action.Program?.StartsWith(CustomRepoPrefix, StringComparison.Ordinal) == true;
        if (string.IsNullOrWhiteSpace(action.Program) || (!portable && !Path.IsPathFullyQualified(action.Program)) ||
            (portable && action.Program[CustomRepoPrefix.Length..].Split(['/', '\\']).Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) ||
            !Path.GetExtension(action.Program).Equals(extension, StringComparison.OrdinalIgnoreCase) || (requireInstalled && !portable && !File.Exists(action.Program)))
            throw new ArgumentException(L.Format($"请选择可用的 {extension} 文件。"));
    }

    public async Task<CustomActionInvocation> PrepareCustomActionAsync(CustomActionDefinition action, CustomActionContext context,
        CancellationToken token = default)
    {
        ValidateCustomAction(action);
        if (action.RepositoryRoot is not null && !string.Equals(action.RepositoryRoot, Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("此操作仅适用于保存时选择的仓库。"));
        if (action.ForFile && string.IsNullOrEmpty(context.File)) throw new ArgumentException(L.Text("请选择仓库文件。"));
        string? full = context.File is null ? null : Path.GetFullPath(context.File, Root);
        var relative = full is null ? null : Path.GetRelativePath(Root, full).Replace('\\', '/');
        if (relative is ".." || relative?.StartsWith("../", StringComparison.Ordinal) == true || relative != null && Path.IsPathRooted(relative))
            throw new ArgumentException(L.Text("所选文件必须位于仓库中。"));

        var values = new Dictionary<string, string?> {
            ["repo:path"] = Root, ["repo:name"] = new DirectoryInfo(Root).Name, ["file:path"] = full,
            ["file:relative"] = relative, ["branch"] = context.Branch, ["sha"] = context.Commit,
            ["input"] = context.Input, ["pick:file"] = context.PickedFile };
        var args = action.Arguments.Select(a => ActionVariable.Replace(a, match =>
            values[match.Groups[1].Value] ?? throw new ArgumentException(L.Format($"请提供参数 {match.Value}。")))).ToList();
        var program = action.Program;
        if (action.Kind is CustomActionKind.Program or CustomActionKind.BashScript && program.StartsWith(CustomRepoPrefix, StringComparison.Ordinal))
        {
            program = Path.GetFullPath(program[CustomRepoPrefix.Length..], Root);
            if (!File.Exists(program)) throw new FileNotFoundException(L.Text("找不到仓库中的程序或脚本。"), program);
        }
        var executable = action.Kind == CustomActionKind.Program ? program : "git";
        Dictionary<string, string>? variables = null;
        if (action.Kind is CustomActionKind.BashScript or CustomActionKind.BashText)
        {
            var path = (await ReadAsync(["--exec-path"], token).ConfigureAwait(false)).Trim();
            var candidate = new DirectoryInfo(path);
            while (candidate is not null && !File.Exists(Path.Combine(candidate.FullName, "bin", "bash.exe"))) candidate = candidate.Parent;
            if (candidate is null) throw new FileNotFoundException(L.Text("在 Git for Windows 安装目录中没有找到 Bash。"));
            executable = Path.Combine(candidate.FullName, "bin", "bash.exe");
            if (action.Kind == CustomActionKind.BashScript) args.InsertRange(0, ["--", program]);
            else
            {
                // Keep contextual data out of shell source and preserve the
                // original ordering and count of the script's $@ arguments.
                variables = new();
                var script = ActionVariable.Replace(action.Program, match =>
                {
                    var key = match.Groups[1].Value;
                    var name = "FLUENTGIT_ACTION_" + key.Replace(':', '_').ToUpperInvariant();
                    variables[name] = values[key] ?? throw new ArgumentException(L.Format($"请提供参数 {match.Value}。"));
                    return "${" + name + "}";
                });
                args.InsertRange(0, ["-c", script.ReplaceLineEndings("\n"), "FluentGit"]);
            }
        }
        return new(executable, Root, args) { ScriptVariables = variables };
    }

    public async Task<CustomActionResult> RunCustomActionAsync(CustomActionDefinition action, CustomActionContext context,
        CancellationToken cancellationToken = default)
    {
        CustomActionResult? result = null;
        await WriteAsync(async () =>
        {
            var invocation = await PrepareCustomActionAsync(action, context, cancellationToken).ConfigureAwait(false);
            var info = new ProcessStartInfo(invocation.Executable) { WorkingDirectory = Root, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            if (action.Kind != CustomActionKind.Program)
                info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
            foreach (var arg in invocation.Arguments) info.ArgumentList.Add(arg);
            if (invocation.ScriptVariables is { } variables)
                foreach (var (name, value) in variables) info.Environment[name] = value;
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GIT_PAGER"] = "cat";
            using var process = Process.Start(info) ?? throw new InvalidOperationException(L.Text("无法启动自定义操作。"));
            using var job = CustomActionJob.Attach(process);
            using var cancel = cancellationToken.Register(() =>
            {
                if (job != null) CustomActionJob.TerminateJobObject(job, 1);
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            });
            process.StandardInput.Close();
            var stdout = CaptureAsync(process.StandardOutput, cancellationToken);
            var stderr = CaptureAsync(process.StandardError, cancellationToken);
            try { await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(CancellationToken.None)).ConfigureAwait(false); }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
            cancellationToken.ThrowIfCancellationRequested();
            result = new(process.ExitCode, stdout.Result, stderr.Result);
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    private static async Task<string> CaptureAsync(StreamReader reader, CancellationToken token)
    {
        const int limit = 1024 * 1024;
        var text = new StringBuilder();
        var buffer = new char[8192];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            var keep = Math.Min(count, limit - text.Length);
            text.Append(buffer, 0, keep);
            if (keep != count) truncated = true;
        }
        return (truncated ? text.AppendLine().Append(L.Text("（仅显示前 1 Mi 个字符）")) : text).ToString();
    }
}

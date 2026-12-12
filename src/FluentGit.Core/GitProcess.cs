using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace FluentGit.Core;

internal sealed record GitResult(int ExitCode, string Output, string Error)
{
    public string EnsureSuccess()
    {
        if (ExitCode == 0) return Output;
        var message = string.IsNullOrWhiteSpace(Error) ? Output.Trim() : Error.Trim();
        throw new GitException(string.IsNullOrEmpty(message) ? L.Format($"Git 退出，代码 {ExitCode}。") : message, ExitCode);
    }
}

internal static class GitProcess
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    internal static async Task<GitResult> RunAsync(
        string directory, IEnumerable<string> arguments, CancellationToken cancellationToken, string? input = null,
        IReadOnlyDictionary<string, string>? environment = null, bool literalPathspecs = true)
    {
        var result = await RunCoreAsync(directory, arguments, cancellationToken, input, environment,
            p => p.StandardOutput.ReadToEndAsync(), literalPathspecs).ConfigureAwait(false);
        return new(result.Code, result.Output, result.Error);
    }

    // Use the same checkout conversions as Git, including working-tree-encoding and CRLF.
    internal static async Task<byte[]> FilteredBlobAsync(string directory, string objectId, string path, int limit,
        CancellationToken token)
    {
        var result = await RunCoreAsync(directory, ["cat-file", "--filters", "--path=" + path, objectId], token, null, null,
            async process =>
            {
                using var output = new MemoryStream();
                var buffer = new byte[65536];
                while (true)
                {
                    int count = await process.StandardOutput.BaseStream.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (count == 0) return output.ToArray();
                    if (output.Length + count > limit)
                    {
                        try { process.Kill(entireProcessTree: true); }
                        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                        throw new IOException(L.Text("单文件找回最多支持 32 MB，请改用独立目录找回版本。"));
                    }
                    output.Write(buffer, 0, count);
                }
            }).ConfigureAwait(false);
        if (result.Code != 0) throw new GitException(result.Error.Trim(), result.Code);
        return result.Output;
    }

    internal static async Task<byte[]> BlobAsync(string directory, string objectId, CancellationToken token)
    {
        var result = await RunCoreAsync(directory, ["cat-file", "blob", objectId], token, null, null, async process =>
        {
            using var stream = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(stream).ConfigureAwait(false);
            return stream.ToArray();
        }).ConfigureAwait(false);
        if (result.Code != 0) throw new GitException(result.Error.Trim(), result.Code);
        return result.Output;
    }

    internal static async Task<TextPreview> PreviewAsync(string directory, IEnumerable<string> args,
        CancellationToken token, bool noIndex = false, bool blame = false)
    {
        var result = await RunPreviewAsync(directory, args, token, blame).ConfigureAwait(false);
        if (result.Code != 0 && !(noIndex && result.Code == 1))
            new GitResult(result.Code, result.Output.Text, result.Error).EnsureSuccess();
        return result.Output;
    }

    internal static Task<(int Code, TextPreview Output, string Error)> RunPreviewAsync(
        string directory, IEnumerable<string> args, CancellationToken token, bool blame = false) =>
        RunCoreAsync(directory, args, token, null, null, async process =>
        {
            using var buffer = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(buffer).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return SourceEncodingTools.GitOutput(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), blame);
        });

    internal static async Task CopyBlobAsync(string directory, string objectId, string destination, CancellationToken token)
    {
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var result = await RunCoreAsync(directory, ["cat-file", "blob", objectId], token, null, null, async process =>
        {
            try { await process.StandardOutput.BaseStream.CopyToAsync(output, token).ConfigureAwait(false); }
            catch
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                throw;
            }
            return true;
        }).ConfigureAwait(false);
        if (result.Code != 0) throw new GitException(result.Error.Trim(), result.Code);
    }

    private static async Task<(int Code, T Output, string Error)> RunCoreAsync<T>(
        string directory, IEnumerable<string> arguments, CancellationToken cancellationToken, string? input,
        IReadOnlyDictionary<string, string>? environment, Func<Process, Task<T>> readOutput, bool literalPathspecs = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            CreateNoWindow = true
        };
        if (literalPathspecs) start.ArgumentList.Add("--literal-pathspecs");
        foreach (var option in new[] { "--no-pager", "-c", "color.ui=false", "-c", "core.quotepath=false", "-c", "i18n.logOutputEncoding=UTF-8" })
            start.ArgumentList.Add(option);
        string? commandName = null;
        foreach (var argument in arguments)
        {
            commandName ??= argument;
            start.ArgumentList.Add(argument);
        }
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_EDITOR"] = "true";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;
        using var process = new Process { StartInfo = start };
        var started = DateTimeOffset.Now;
        var measure = Stopwatch.GetTimestamp();
        try { process.Start(); }
        catch (Win32Exception ex)
        {
            throw new GitException(L.Text("无法启动 Git。请安装 Git for Windows 并检查 PATH。"), -1, ex);
        }

        // Closing stdin and reading both pipes concurrently also works for a large patch or a long diff.
        using var registration = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var output = readOutput(process);
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // A command rejecting its arguments may exit before consuming the input.
        }
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(output, error).ConfigureAwait(false);
        if (GitDiagnostics.Enabled)
            GitDiagnostics.Record(new(started, directory, commandName == "-c" ? "git" : "git " + commandName, process.ExitCode, Stopwatch.GetElapsedTime(measure)));
        cancellationToken.ThrowIfCancellationRequested();
        return (process.ExitCode, output.Result, error.Result);
    }
}

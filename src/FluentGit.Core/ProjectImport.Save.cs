using System.Text;

namespace FluentGit.Core;

public sealed partial class ProjectImport
{
    private sealed class ImportScratch(DirectoryInfo folder) : IDisposable
    {
        public async Task<GitRepository> InitAsync(CancellationToken token)
        {
            (await GitProcess.RunAsync(folder.FullName, ["init", "-b", "main", "."], token).ConfigureAwait(false)).EnsureSuccess();
            return await GitRepository.OpenAsync(folder.FullName, token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            // Only remove our new staging directory. Git marks loose objects read-only on Windows.
            foreach (var file in folder.EnumerateFiles("*", new EnumerationOptions
                     { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if (file.IsReadOnly) file.IsReadOnly = false;
            folder.Delete(true);
        }
    }

    private static InvalidOperationException Changed() =>
        new(L.Text("工程文件或规则已变化，请返回第一步重新扫描。"));

    private string CheckFile(ImportFile file)
    {
        var info = new FileInfo(Path.Combine(Root, file.Path));
        if (!info.Exists || info.Length != file.Size || info.LastWriteTimeUtc != file.Modified ||
            info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Changed();
        var dir = info.Directory;
        while (dir != null && !dir.FullName.Equals(Root, StringComparison.OrdinalIgnoreCase))
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || HasGit(dir.FullName)) throw Changed();
            dir = dir.Parent;
        }
        if (dir == null) throw Changed();
        return info.FullName;
    }

    private void CheckSelection(ImportOptions options)
    {
        var selected = options.Selected;
        if (selected.Count == 0) throw new InvalidOperationException(L.Text("请先勾选文件。"));
        if (Files.Count(f => selected.Contains(f.Path)) != selected.Count ||
            Files.Any(f => f.Kind == SimpleFileKind.Sensitive && selected.Contains(f.Path) || f.IsRule && !selected.Contains(f.Path)))
            throw new InvalidOperationException(L.Text("请保留已有规则文件，并排除可能含有凭据的文件。"));
    }

    private static void AppendRules(string path, string[] rules)
    {
        if (rules.Length == 0) return;
        var current = new FileInfo(path);
        if (current.Exists && current.Length > 1024 * 1024)
            throw new IOException(L.Text("属性文件过大，请用外部编辑器打开。"));
        var text = current.Exists ? Utf8.GetString(File.ReadAllBytes(path)) : "";
        if (text.Contains('\0')) throw new IOException(L.Text("请先确认规则文件使用 UTF-8 编码。"));
        string end = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string gap = text.Length > 0 && !text.EndsWith('\n') ? end : "";
        File.AppendAllText(path, gap + string.Join(end, rules) + end, Utf8);
    }

    private void PrepareRules(string directory, ImportRules rules, CancellationToken token)
    {
        foreach (var file in Files.Where(f => f.IsRule))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(CheckFile(file), path);
        }
        foreach (var name in new[] { ImportRules.IgnoreName, AttributeDocument.FileName })
        {
            if (Path.Exists(Path.Combine(Root, name)) && !File.Exists(Path.Combine(directory, name)))
                throw new IOException(L.Format($"无法安全合并被忽略或链接的规则文件：{name}"));
        }
        AppendRules(Path.Combine(directory, ImportRules.IgnoreName), rules.Shared);
        AppendRules(Path.Combine(directory, AttributeDocument.FileName), rules.Attributes);
    }

    private async Task CheckEncodingAsync(GitRepository scratch, IReadOnlySet<string> selected, CancellationToken token)
    {
        var paths = Files.Where(f => IsSource(f.Path)).Select(f => f.Path).ToArray();
        if (paths.Length == 0) return;
        var actual = await scratch.WorkingEncodingsAsync(string.Join('\0', paths) + '\0', null, token).ConfigureAwait(false);
        var legacy = new List<(string Path, string CodePage)>();
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            if (!actual.TryGetValue(file.Path, out var code)) continue;
            if (!selected.Contains(file.Path))
            {
                // A folder rule may also match an excluded sibling on case-insensitive filesystems.
                if (code is not ("UNSPECIFIED" or "UNSET") && code != file.ExistingEncoding)
                    throw new InvalidOperationException(L.Format($"编码规则会影响未勾选的文件：{file.Path}"));
                continue;
            }
            if (code is "UNSPECIFIED" or "UNSET") continue;
            if (file.ExistingEncoding != null && file.ExistingEncoding != code) throw Changed();
            if (code is not ("UTF-8" or "GBK" or "GB2312" or "CP936")) continue;
            await GitRepository.CheckFileEncodingAsync(new FileInfo(CheckFile(file)), file.Path, code, token).ConfigureAwait(false);
            if (code != "UTF-8") legacy.Add((file.Path, code));
        }
        if (legacy.Count != 0)
        {
            var probe = Directory.CreateTempSubdirectory("FluentGit-probe-");
            try { await scratch.VerifyLegacyFilesAsync(probe.FullName, legacy, token, Root).ConfigureAwait(false); }
            finally { probe.Delete(true); }
        }
    }

    public Task ValidateAsync(ImportOptions options, CancellationToken token = default) => Task.Run(() =>
        InspectAsync(Root, async repo =>
        {
            CheckSelection(options);
            PrepareRules(repo.Root, Rules(options), token);
            await CheckEncodingAsync(repo, options.Selected, token).ConfigureAwait(false);
            return true;
        }, token), token);

    public Task<GitRepository> CreateAsync(ImportOptions options, string message, string name, string email,
        CancellationToken token = default) => Task.Run(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        CheckSelection(options);
        var fresh = await ScanAsync(Root, token).ConfigureAwait(false);
        if (!fresh.Files.SequenceEqual(Files)) throw Changed();

        // Keep the real tree untouched until the reviewed files form a valid local commit.
        // Same-volume staging allows an atomic directory rename without reinitializing .git.
        var root = Directory.CreateDirectory(Path.Combine(Root, ".fluentgit-import-" + Guid.NewGuid().ToString("N")));
        using var scratch = new ImportScratch(root);
        var repo = await scratch.InitAsync(token).ConfigureAwait(false);
        var rules = Rules(options);
        PrepareRules(repo.Root, rules, token);
        await CheckEncodingAsync(repo, options.Selected, token).ConfigureAwait(false);
        var paths = options.Selected.ToHashSet(StringComparer.Ordinal);
        if (rules.Attributes.Length > 0) paths.Add(AttributeDocument.FileName);
        if (rules.Shared.Length > 0) paths.Add(ImportRules.IgnoreName);
        foreach (var file in Files.Where(f => paths.Contains(f.Path) && !f.IsRule))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(repo.Root, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(CheckFile(file), path);
        }
        await repo.SetIdentityAsync(name.Trim(), email.Trim(), token).ConfigureAwait(false);
        if (rules.Local.Length > 0) repo.AddImportExcludes(rules.Local);
        var snapshot = await repo.SnapshotAsync(token).ConfigureAwait(false);
        if (!paths.SetEquals(snapshot.Changes.Select(f => f.Path)))
            throw new InvalidOperationException(L.Text("所选文件与忽略规则冲突，请核对后再保存。"));
        await repo.SaveVersionAsync(snapshot, paths, message, token).ConfigureAwait(false);
        var committed = (await GitProcess.RunAsync(repo.Root, ["ls-tree", "-r", "--name-only", "-z", "HEAD"], token)
            .ConfigureAwait(false)).EnsureSuccess().Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (!paths.SetEquals(committed)) throw Changed();
        await RequireNewAsync(Root, token).ConfigureAwait(false);
        foreach (var file in Files) CheckFile(file);
        token.ThrowIfCancellationRequested();
        Publish(root.FullName, rules);
        return await GitRepository.OpenAsync(Root).ConfigureAwait(false);
    }, token);

    private void Publish(string working, ImportRules rules)
    {
        var replacements = new Stack<(string Path, string? Backup)>();
        void Put(string name, string[] entries)
        {
            if (entries.Length == 0) return;
            var staged = Path.Combine(working, name);
            var target = Path.Combine(Root, name);
            string? backup = null;
            if (Files.Any(f => f.Path == name))
            {
                backup = Path.Combine(working, Guid.NewGuid().ToString("N"));
                File.Replace(staged, target, backup);
            }
            else File.Move(staged, target);
            replacements.Push((target, backup));
        }
        try
        {
            Put(ImportRules.IgnoreName, rules.Shared);
            Put(AttributeDocument.FileName, rules.Attributes);
            Directory.Move(Path.Combine(working, ".git"), Path.Combine(Root, ".git"));
        }
        catch
        {
            foreach (var (path, backup) in replacements)
                if (backup == null) File.Delete(path);
                else File.Move(backup, path, overwrite: true);
            throw;
        }
    }
}

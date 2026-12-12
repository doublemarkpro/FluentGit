using System.Text;

namespace FluentGit.Core;

public sealed partial class GitRepository
{
    private const string SimpleRuleMarker = "# FluentGit: local exclude";
    private static readonly UTF8Encoding RuleEncoding = new(false, true);
    private string LocalExcludePath => Path.Combine(_commonDirectory, "info", "exclude");

    public static string SimpleIgnorePattern(string path, bool sameExtension)
    {
        if (string.IsNullOrEmpty(path) || path.IndexOfAny(['\n', '\r', '\0', '\\']) >= 0 ||
            path.Split('/').Any(s => s is "" or "." or ".."))
            throw new ArgumentException(L.Text("无效的文件路径。"));
        static string Escape(string value)
        {
            var result = new StringBuilder();
            foreach (char c in value)
            {
                if (c is '*' or '?' or '[' or ']' or ' ') result.Append('\\');
                result.Append(c);
            }
            return result.ToString();
        }
        string extension = Path.GetExtension(path);
        if (!sameExtension || extension.Length < 2 || Path.GetFileName(path) == extension)
            return "/" + Escape(path);
        return "/" + Escape(path[..(path.LastIndexOf('/') + 1)]) + "*" + Escape(extension);
    }

    private static string[] SimpleRuleLines(string content) =>
        content.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    public IReadOnlyList<string> LocalIgnoreRules()
    {
        if (!File.Exists(LocalExcludePath)) return [];
        var lines = SimpleRuleLines(File.ReadAllText(LocalExcludePath, RuleEncoding));
        var rules = new List<string>();
        for (int i = 1; i < lines.Length; i++)
            if (lines[i - 1] == SimpleRuleMarker && lines[i].StartsWith('/')) rules.Add(lines[i]);
        return rules;
    }

    public Task IgnoreLocalAsync(IReadOnlyCollection<string> paths, bool sameExtension, CancellationToken token = default)
        => WriteAsync(async () =>
        {
            if (paths.Count == 0) throw new ArgumentException(L.Text("请先勾选文件。"));
            var status = await StatusAsync(token).ConfigureAwait(false);
            var untracked = status.Files.Where(f => f.IndexStatus == '?' && !f.Path.EndsWith('/')).Select(f => f.Path).ToHashSet();
            if (!paths.All(untracked.Contains))
                throw new InvalidOperationException(L.Text("只能忽略尚未纳入版本的文件，已保存的文件不会停止跟踪。"));
            var rules = paths.Select(p => SimpleIgnorePattern(p, sameExtension)).Distinct().ToArray();
            EditLocalRules(rules, null);
        }, token);

    public Task RestoreLocalRuleAsync(string rule, CancellationToken token = default) =>
        WriteAsync(() => { EditLocalRules([], rule); return Task.CompletedTask; }, token);

    internal void AddImportExcludes(string[] patterns) => EditLocalRules(patterns, null);

    private void EditLocalRules(string[] add, string? remove)
    {
        var path = LocalExcludePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".lock";
        // Only remove our own tagged lines. Preserve existing comments, BOM and line endings.
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                var text = File.Exists(path) ? RuleEncoding.GetString(File.ReadAllBytes(path)) : "";
                string end = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var output = new StringBuilder();
                if (remove != null)
                {
                    int start = 0;
                    bool found = false;
                    while (start < text.Length)
                    {
                        int next = text.IndexOf('\n', start);
                        next = next == -1 ? text.Length : next + 1;
                        if (text[start..next].TrimEnd('\r', '\n') == SimpleRuleMarker && next < text.Length)
                        {
                            int stop = text.IndexOf('\n', next);
                            stop = stop == -1 ? text.Length : stop + 1;
                            if (text[next..stop].TrimEnd('\r', '\n') == remove)
                            {
                                start = stop;
                                found = true;
                                continue;
                            }
                        }
                        output.Append(text, start, next - start);
                        start = next;
                    }
                    if (!found) throw new InvalidOperationException(L.Text("规则已改变，请刷新。"));
                }
                else
                {
                    output.Append(text);
                    if (text.Length > 0 && !text.EndsWith('\n')) output.Append(end);
                    var existing = SimpleRuleLines(text).ToHashSet();
                    foreach (var pattern in add.Where(p => !existing.Contains(p)))
                        output.Append(SimpleRuleMarker).Append(end).Append(pattern).Append(end);
                }
                stream.Write(RuleEncoding.GetBytes(output.ToString()));
                stream.Flush(true);
                stream.Close();
                File.Move(temporary, path, true);
            }
            catch
            {
                stream.Close();
                File.Delete(temporary);
                throw;
            }
        }
    }
}

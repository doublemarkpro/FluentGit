using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed record CustomActionImport(List<CustomActionDefinition> Actions, List<string> Skipped);

public static class CustomActionTransfer
{
    private const string Format = "FluentGit.CustomActions";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }
    };
    private sealed record Archive(string Format, int Version, CustomActionDefinition[] Actions);

    public static byte[] Export(IEnumerable<CustomActionDefinition> actions, string? repository)
    {
        var portable = actions.Select(a =>
        {
            var program = a.Program;
            if (repository is not null && a.Kind is CustomActionKind.Program or CustomActionKind.BashScript && Path.IsPathFullyQualified(program))
            {
                var relative = Path.GetRelativePath(repository, program).Replace('\\', '/');
                if (relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                    program = GitRepository.CustomRepoPrefix + relative;
            }
            return a with { Id = a.SourceId == Guid.Empty ? a.Id : a.SourceId, SourceId = Guid.Empty, RepositoryRoot = null, Program = program };
        }).ToArray();
        // Two installed scopes may refer to the same source ID. Both commands
        // are still independently exportable in the user's chosen order.
        var ids = new HashSet<Guid>();
        for (var i = 0; i < portable.Length; i++)
        {
            var origin = portable[i].Id;
            for (var suffix = 1; !ids.Add(portable[i].Id); suffix++)
            {
                var derived = SHA256.HashData(Encoding.UTF8.GetBytes($"FluentGit duplicate {origin:D} {suffix}"));
                portable[i] = portable[i] with { Id = new Guid(derived[..16]) };
            }
        }
        return JsonSerializer.SerializeToUtf8Bytes(new Archive(Format, 1, portable), Options);
    }

    public static CustomActionImport Parse(byte[] bytes)
    {
        var data = bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0);
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("format", out var format))
        {
            if (format.GetString() != Format || !root.TryGetProperty("version", out var v) || v.GetInt32() != 1)
                throw new InvalidDataException(L.Text("无法识别此操作包的格式或版本。"));
            return Native(root.GetProperty("actions"));
        }
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 &&
            root[0].ValueKind == JsonValueKind.Object && (root[0].TryGetProperty("Id", out _) || root[0].TryGetProperty("id", out _)))
            return Native(root);
        if (root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)) throw new InvalidDataException(L.Text("操作包必须是 JSON 对象或数组。"));
        return Fork(root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root]);
    }

    private static CustomActionImport Native(JsonElement array)
    {
        var actions = array.Deserialize<List<CustomActionDefinition>>(Options) ?? throw new InvalidDataException(L.Text("操作列表为空。"));
        var ids = new HashSet<Guid>();
        foreach (var a in actions)
        {
            GitRepository.ValidateCustomAction(a, requireInstalled: false);
            if (!ids.Add(a.Id)) throw new InvalidDataException(L.Text("操作包包含重复的标识符。"));
        }
        return new(actions.Select(a => a with { RepositoryRoot = null }).ToList(), []);
    }

    private static string? S(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static CustomActionImport Fork(JsonElement[] entries)
    {
        var result = new CustomActionImport([], []);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException(L.Text("自定义操作条目必须是对象。"));
            if (entry.TryGetProperty("version", out var v) && !entry.TryGetProperty("name", out _))
            {
                if (v.GetInt32() is not (1 or 2)) throw new InvalidDataException(L.Text("不支持此 Fork 操作包版本。"));
                continue;
            }
            var name = S(entry, "name") ?? L.Text("未命名操作");
            var target = S(entry, "target") ?? "repository";
            try
            {
                if (target is not ("repository" or "revision" or "file" or "branch")) throw new InvalidDataException(L.Text("不支持此运行上下文：") + target);
                if (entry.TryGetProperty("action", out var direct)) Add(name, direct, default);
                else if (entry.TryGetProperty("ui", out var ui) && ui.TryGetProperty("buttons", out var buttons))
                {
                    var choices = buttons.EnumerateArray().Where(b => b.TryGetProperty("action", out var act) && S(act, "type") != "cancel").ToArray();
                    if (choices.Length == 0) throw new InvalidDataException(L.Text("没有可执行按钮。"));
                    foreach (var button in choices)
                    {
                        var label = choices.Length == 1 ? name : $"{name} · {S(button, "title")}";
                        try { Add(label, button.GetProperty("action"), ui); }
                        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { result.Skipped.Add(label + " — " + ex.Message); }
                    }
                }
                else throw new InvalidDataException(L.Text("没有可识别的 action 或 ui.buttons。"));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { result.Skipped.Add(name + " — " + ex.Message); }

            void Add(string label, JsonElement act, JsonElement ui)
            {
                var type = S(act, "type");
                if (act.TryGetProperty("waitForExit", out var wait) && wait.ValueKind == JsonValueKind.False)
                    throw new InvalidDataException(L.Text("该操作要求启动后立即返回。"));
                var program = S(act, "path") ?? "";
                var kind = type switch {
                    "process" when program is "$git" or "git" or "git.exe" => CustomActionKind.Git,
                    "process" => CustomActionKind.Program, "sh" => CustomActionKind.BashText,
                    _ => throw new InvalidDataException(L.Text("不支持的操作类型：") + type) };
                string? textLabel = null, textDefault = null, pathLabel = null, pathDefault = null;
                var savePath = false;
                var controls = new Dictionary<string, string>();
                if (ui.ValueKind == JsonValueKind.Object && ui.TryGetProperty("controls", out var fields))
                {
                    var i = 0;
                    foreach (var field in fields.EnumerateArray())
                    {
                        i++;
                        if (S(field, "type") == "textBox" && S(field, "textBoxType") == "generic" && textLabel is null)
                        {
                            textLabel = S(field, "title") ?? L.Text("输入文本"); textDefault = S(field, "text");
                            controls["$" + i + "{text}"] = "${input}";
                        }
                        else if (S(field, "type") == "textBox" && S(field, "textBoxType") == "filepath" && pathLabel is null &&
                            S(field, "dialogType") is "saveFile" or "openFile")
                        {
                            pathLabel = S(field, "title") ?? L.Text("文件参数"); pathDefault = S(field, "filename");
                            savePath = S(field, "dialogType") == "saveFile";
                            controls["$" + i + "{path}"] = "${pick:file}";
                        }
                        else throw new InvalidDataException(L.Text("包含无法转换的表单控件。"));
                    }
                }
                string Translate(string s)
                {
                    foreach (var (key, value) in controls) s = s.Replace(key, value, StringComparison.Ordinal);
                    if (Regex.IsMatch(s, @"\$\d+\{")) throw new InvalidDataException(L.Text("包含无法转换的表单参数。"));
                    return Regex.Replace(s, @"\$(SHA|sha)\b", _ => "${sha}");
                }
                string[] args = kind == CustomActionKind.BashText ? [] : WindowsArguments(S(act, "args") ?? "").Select(Translate).ToArray();
                program = kind switch { CustomActionKind.Git => "", CustomActionKind.BashText => Translate(S(act, "script") ?? ""), _ => program };
                var identity = target + "\n" + label;
                var occurrence = occurrences.GetValueOrDefault(identity);
                occurrences[identity] = occurrence + 1;
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("Fork\n" + identity + "\n" + occurrence))[..16]);
                var a = new CustomActionDefinition(id, label, kind, program, args, target == "file", null)
                    { TextLabel = textLabel, TextDefault = textDefault, PathLabel = pathLabel, PathDefault = pathDefault, SavePath = savePath };
                GitRepository.ValidateCustomAction(a, requireInstalled: false);
                result.Actions.Add(a);
            }
        }
        return result;
    }

    private static string[] WindowsArguments(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];
        var block = CommandLineToArgvW("program " + commandLine, out var count);
        if (block == IntPtr.Zero) throw new InvalidDataException(L.Text("无法解析 Windows 参数。"));
        try
        {
            return Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(block, i * IntPtr.Size))!).ToArray();
        }
        finally { LocalFree(block); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr data);
}

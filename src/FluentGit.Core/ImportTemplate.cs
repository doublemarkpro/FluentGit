using System.IO.Enumeration;
using System.Text.Json;

namespace FluentGit.Core;

public sealed record ImportTemplate(string Name, string Include, string Exclude, string Encoding = "auto", bool ShareIgnore = true)
{
    private static string[] Rules(string patterns) =>
        patterns.Split([';', '；', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Match(string path, string[] rules)
    {
        foreach (string rule in rules)
        {
            if (rule.EndsWith('/'))
            {
                if (path.Split('/').SkipLast(1).Any(dir => dir.Equals(rule[..^1], StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            else if (FileSystemName.MatchesSimpleExpression(rule, Path.GetFileName(path), true)) return true;
        }
        return false;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 60 || Name.Trim() != Name || Name.Any(char.IsControl) ||
            Include is null or { Length: > 1024 } || Exclude is null or { Length: > 1024 } ||
            Encoding is not ("auto" or "" or "UTF-8" or "GB2312" or "GBK"))
            throw new InvalidDataException(L.Text("请检查模板名称、规则长度和编码。"));
        var include = Rules(Include);
        var exclude = Rules(Exclude);
        if (include.Intersect(exclude, StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException(L.Text("同一规则不能同时用于勾选和忽略。"));
        foreach (var rule in include.Concat(exclude))
        {
            var value = rule.EndsWith('/') ? rule[..^1] : rule;
            if (value.Length > 100 || value.Trim('.', '?', '*', ' ').Length == 0 || value.Any(char.IsControl) ||
                value.IndexOfAny(['/', '\\', '!', ':', '"', '<', '>', '|']) >= 0 ||
                rule.EndsWith('/') && value.IndexOfAny(['?', '*']) >= 0)
                throw new InvalidDataException(L.Text("请填写文件名、*.扩展名或目录名/，用分号分隔。不支持绝对路径和多级目录。"));
        }
    }

    // A template only recommends changes. Explicit choices always take precedence.
    public ImportOptions Suggest(ProjectImport project)
    {
        Validate();
        var include = Rules(Include);
        var exclude = Rules(Exclude);
        bool Choose(ImportFile file) => file.IsRule ||
            file.Kind is SimpleFileKind.Project or SimpleFileKind.Other && !Match(file.Path, exclude) &&
            (file.Suggested || Match(file.Path, include));
        var selected = project.Files.Where(Choose).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var codec = Encoding == "auto" ? project.SuggestedEncoding : Encoding;
        return new(selected, ShareIgnore, codec, codec is "" or "UTF-8", this);
    }

    internal IEnumerable<string> IgnoredFiles(IEnumerable<ImportFile> files, IReadOnlySet<string> selected)
    {
        Validate();
        var patterns = Rules(Exclude);
        return files.Where(f => !selected.Contains(f.Path) && !f.IsRule &&
            f.Kind is SimpleFileKind.Project or SimpleFileKind.Other && Match(f.Path, patterns)).Select(f => f.Path);
    }
}

public sealed class ImportTemplateCatalog(string profile)
{
    private readonly string file = Path.Combine(profile, "project-templates.json");
    public static IReadOnlyList<ImportTemplate> Defaults { get; } = Array.AsReadOnly<ImportTemplate>([
        new("IAR", "*.ewp; *.eww; *.icf; *.ewt", "*.ewd; *.dep; *.pbi; *.pbd; *.pbt; *.d43"),
        new("Keil", "*.uvprojx; *.uvproj; *.uvmpw; *.sct", "*.uvguix.*; *.uvgui.*; *.build_log.htm; *.crf"),
        new("TI CCS", "*.ccxml; *.cmd; *.cla; *.syscfg; *.projectspec; .ccsproject", "*.d_raw; *.pp; *_linkInfo.xml; ccsObjs.opt"),
        new("STM32Cube", "*.ioc; *.ld; .mxproject; .project; .cproject", "*.su; *.cyclo; *.list; *.d"),
        new("Visual Studio", "*.props; *.targets; *.resx; *.csproj", "*.user; *.suo; *.cache"),
        new("CMake", "CMakeLists.txt; *.cmake; CMakePresets.json", "CMakeCache.txt; CMakeUserPresets.json")
    ]);

    public IReadOnlyList<ImportTemplate> Read()
    {
        if (!File.Exists(file)) return [];
        if (new FileInfo(file).Length > 2_000_000) throw InvalidCatalog();
        try
        {
            var rows = JsonSerializer.Deserialize<ImportTemplate[]>(File.ReadAllBytes(file)) ?? throw InvalidCatalog();
            var names = Defaults.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row == null || !names.Add(row.Name)) throw InvalidCatalog();
                row.Validate();
            }
            return rows;
        }
        catch (JsonException) { throw InvalidCatalog(); }
    }

    private static InvalidDataException InvalidCatalog() => new(L.Text("工程模板文件无效。请检查 project-templates.json。"));

    public void Save(ImportTemplate template, ImportTemplate? previous = null)
    {
        template.Validate();
        var list = Read().ToList();
        if (previous != null && !list.Remove(previous)) throw InvalidCatalog();
        if (Defaults.Concat(list).Any(t => StringComparer.OrdinalIgnoreCase.Equals(t.Name, template.Name)))
            throw new InvalidDataException(L.Text("模板名称已被使用，请换一个名称。"));
        list.Add(template);
        Write(list);
    }

    public void Delete(ImportTemplate template)
    {
        var list = Read().ToList();
        if (!list.Remove(template)) throw InvalidCatalog();
        Write(list);
    }

    private void Write(List<ImportTemplate> list)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(list);
        if (data.Length > 2_000_000) throw InvalidCatalog();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, data); File.Move(temp, file, true); }
        finally { File.Delete(temp); }
    }
}

using System.Text.Json;

namespace FluentGit;

internal sealed record ActivityRepository(string Alias, bool Selected, int Color, string? HighlightColor = null, string Group = "");
internal sealed record RecoveryOrigin(string RecoveryBranch, string OriginalBranch);

internal sealed class ClientSettings
{
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "系统";
    public string AccentColor { get; set; } = "system";
    public string InterfaceFontFamily { get; set; } = "Segoe UI Variable, Segoe UI";
    public double InterfaceFontSize { get; set; } = 14;
    public string TreeFontFamily { get; set; } = "Cascadia Mono, Consolas";
    public double TreeFontSize { get; set; } = 13;
    public string DiffFontFamily { get; set; } = "Consolas";
    public double DiffFontSize { get; set; } = 12;
    public bool VerticalTabs { get; set; }
    public HashSet<string> SimpleRepositories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RecoveryOrigin> RecoveryOrigins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int Zoom { get; set; } = 100;
    public bool PollNotifications { get; set; }
    public bool TraceGit { get; set; }
    public bool? IncludePreviewUpdates { get; set; }
    public Dictionary<string, ActivityRepository> ActivityRepositories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> HiddenActivityRepositories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DeduplicateActivity { get; set; } = true;
    public Dictionary<string, List<string>> Workspaces { get; set; } = [];
    public Dictionary<string, string[]> Collapsed { get; set; } = [];
    public Dictionary<string, string[]> PinnedRefs { get; set; } = [];

    internal static string Folder => Environment.GetEnvironmentVariable("FLUENTGIT_PROFILE") is { Length: > 0 } dir && Path.IsPathFullyQualified(dir)
        ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FluentGit");
    private static string FileName => Path.Combine(Folder, "preferences.json");
    internal static ClientSettings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FileName)) ?? new();
            s.ActivityRepositories = new(s.ActivityRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.HiddenActivityRepositories = new(s.HiddenActivityRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.SimpleRepositories = new(s.SimpleRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.RecoveryOrigins = new(s.RecoveryOrigins ?? [], StringComparer.OrdinalIgnoreCase);
            s.Zoom = Math.Clamp(s.Zoom, 70, 160); s.Workspaces ??= []; s.Collapsed ??= []; s.PinnedRefs ??= [];
            return s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal void Save()
    {
        Directory.CreateDirectory(Folder);
        var temp = Path.Combine(Folder, Path.GetRandomFileName());
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        try { File.Move(temp, FileName, true); } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void RemoveActivityRepository(string path)
    {
        ActivityRepositories.Remove(path);
        // Opening a tab or listing a recent repository must not reverse an explicit removal.
        HiddenActivityRepositories.Add(path);
    }

    internal void AddActivityRepository(string path)
    {
        HiddenActivityRepositories.Remove(path);
        ActivityRepositories[path] = ActivityRepositories.TryGetValue(path, out var item)
            ? item with { Selected = true } : new("", true, ActivityRepositories.Values.Select(r => r.Color).DefaultIfEmpty(-1).Max() + 1);
    }

    internal void RelinkActivityRepository(string path, string replacement)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(path, replacement)) return;
        if (ActivityRepositories.ContainsKey(replacement))
            throw new InvalidOperationException(L.Text("该仓库已在统计列表中，请选择其他目录。"));
        var next = ActivityRepositories.ToDictionary(p => ActivityRepositories.Comparer.Equals(p.Key, path) ? replacement : p.Key,
            p => p.Value, StringComparer.OrdinalIgnoreCase);
        HiddenActivityRepositories.Add(path);
        HiddenActivityRepositories.Remove(replacement);
        ActivityRepositories = next;
    }

    internal IEnumerable<IGrouping<string, KeyValuePair<string, ActivityRepository>>> ActivityGroups() =>
        ActivityRepositories.GroupBy(p => p.Value.Group ?? "", StringComparer.OrdinalIgnoreCase);

    internal void MoveActivityRepository(string source, string target, bool after)
    {
        if (ActivityRepositories.Comparer.Equals(source, target) || !ActivityRepositories.TryGetValue(source, out var item)
            || !ActivityRepositories.TryGetValue(target, out var other)) return;
        var order = ActivityGroups().SelectMany(g => g).Where(p => !ActivityRepositories.Comparer.Equals(source, p.Key)).ToList();
        int at = order.FindIndex(p => ActivityRepositories.Comparer.Equals(target, p.Key));
        order.Insert(at + (after ? 1 : 0), new(source, item with { Group = other.Group }));
        ActivityRepositories = order.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
    }
}

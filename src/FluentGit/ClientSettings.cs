using System.Text.Json;

namespace FluentGit;

internal sealed record ActivityRepository(string Alias, bool Selected, int Color, string? HighlightColor = null, string Group = "");
internal sealed record RecoveryOrigin(string RecoveryBranch, string OriginalBranch);

internal sealed class WorkspaceLayout
{
    public bool SidebarHidden { get; set; }
    public double SidebarWidth { get; set; } = 219;
    public double HistoryHeight { get; set; } = 1.05 / 2.05;
    public double HistoryWidth { get; set; } = .34;
    public double InspectorFiles { get; set; } = .30;
    public double? ChangesFiles { get; set; }
}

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
    public HashSet<string> PinnedTabs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TabColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, WorkspaceLayout> Layouts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal WorkspaceLayout LayoutFor(string path)
    {
        if (!Layouts.TryGetValue(path, out var layout) || layout == null) Layouts[path] = layout = new();
        layout.SidebarWidth = Math.Clamp(layout.SidebarWidth, 144, 460);
        layout.HistoryHeight = Math.Clamp(layout.HistoryHeight, .08, .92);
        layout.HistoryWidth = Math.Clamp(layout.HistoryWidth, .08, .92);
        layout.InspectorFiles = Math.Clamp(layout.InspectorFiles, .05, .95);
        if (layout.ChangesFiles.HasValue) layout.ChangesFiles = Math.Clamp(layout.ChangesFiles.Value, .05, .95);
        return layout;
    }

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
    // Local observations only. Do not transfer the age of a working copy in profile exports.
    public Dictionary<string, DateTimeOffset> DirtySince { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Workspaces { get; set; } = [];
    public Dictionary<string, string[]> Collapsed { get; set; } = [];
    public Dictionary<string, string[]> PinnedRefs { get; set; } = [];
    public HashSet<string> FavoriteProjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Shortcuts { get; set; } = [];
    public Dictionary<string, string> CommitTemplates { get; set; } = [];
    public string ReportTemplate { get; set; } = "";
    public int FetchMinutes { get; set; }
    public List<FetchSubscription> FetchSubscriptions { get; set; } = [];

    internal static string Folder => Environment.GetEnvironmentVariable("FLUENTGIT_PROFILE") is { Length: > 0 } dir && Path.IsPathFullyQualified(dir)
        ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FluentGit");
    private static string FileName => Path.Combine(Folder, "preferences.json");

    private const int BackupSchema = 1;
    private sealed record Profile(int Schema, string Language, string Theme, string Accent, bool Vertical, int Zoom,
        string Ui, double UiSize, string Tree, double TreeSize, string Diff, double DiffSize,
        Dictionary<string, ActivityRepository> Projects, Dictionary<string, List<string>> Workspaces, bool Deduplicate,
        HashSet<string> Favorites, HashSet<string> Hidden, Dictionary<string, string> Templates, string Report,
        Dictionary<string, string> Shortcuts, HashSet<string>? PinnedTabs = null,
        Dictionary<string, string>? TabColors = null, Dictionary<string, WorkspaceLayout>? Layouts = null);

    internal async Task ExportProfileAsync(string path)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(path).Equals(FileName, StringComparison.OrdinalIgnoreCase)) throw InvalidProfile();
        var snapshot = new Profile(BackupSchema, Language, Theme, AccentColor, VerticalTabs, Zoom,
            InterfaceFontFamily, InterfaceFontSize, TreeFontFamily, TreeFontSize, DiffFontFamily, DiffFontSize,
            ActivityRepositories, Workspaces, DeduplicateActivity, FavoriteProjects, HiddenActivityRepositories,
            CommitTemplates, ReportTemplate, Shortcuts, PinnedTabs, TabColors, Layouts);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(snapshot));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private static InvalidDataException InvalidProfile() => new(L.Text("配置文件无效或版本不受支持。"));
    internal static async Task<ClientSettings> ReadProfileAsync(string path)
    {
        if (new FileInfo(path).Length > 8_000_000) throw InvalidProfile();
        Profile data;
        try { data = JsonSerializer.Deserialize<Profile>(await File.ReadAllBytesAsync(path)) ?? throw InvalidProfile(); }
        catch (JsonException) { throw InvalidProfile(); }
        static bool BadPath(string? p) => string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p) || p.Any(char.IsControl);
        static bool BadFont(string? s) => string.IsNullOrWhiteSpace(s) || s.Length > 240 || s.IndexOfAny(['/', '\\', ':']) >= 0;
        if (data.Schema != BackupSchema || data.Language is not ("zh-CN" or "en-US") || data.Theme is not ("系统" or "浅色" or "深色") ||
            data.Accent == null || BadFont(data.Ui) || BadFont(data.Tree) || BadFont(data.Diff) ||
            data.Projects == null || data.Workspaces == null || data.Favorites == null || data.Hidden == null ||
            data.Templates == null || data.Report == null || data.Shortcuts == null ||
            data.Projects.Any(p => BadPath(p.Key) || p.Value?.Alias == null || p.Value.Group == null || p.Value.Color is < 0 or > 1000000) ||
            data.Workspaces.Any(p => p.Value == null || p.Value.Any(BadPath)) || data.Favorites.Any(BadPath) || data.Hidden.Any(BadPath) ||
            data.Templates.Any(p => p.Value == null) || data.Shortcuts.Any(p => p.Value == null)) throw InvalidProfile();
        return new ClientSettings
        {
            PinnedTabs = new(data.PinnedTabs ?? [], StringComparer.OrdinalIgnoreCase),
            TabColors = new(data.TabColors ?? [], StringComparer.OrdinalIgnoreCase),
            Layouts = new(data.Layouts ?? [], StringComparer.OrdinalIgnoreCase),
            Language = data.Language, Theme = data.Theme, AccentColor = data.Accent, VerticalTabs = data.Vertical,
            Zoom = Math.Clamp(data.Zoom, 70, 160), InterfaceFontFamily = data.Ui, InterfaceFontSize = Math.Clamp(data.UiSize, 10, 24),
            TreeFontFamily = data.Tree, TreeFontSize = Math.Clamp(data.TreeSize, 8, 48),
            DiffFontFamily = data.Diff, DiffFontSize = Math.Clamp(data.DiffSize, 8, 48),
            ActivityRepositories = new(data.Projects, StringComparer.OrdinalIgnoreCase), Workspaces = data.Workspaces,
            DeduplicateActivity = data.Deduplicate, FavoriteProjects = new(data.Favorites, StringComparer.OrdinalIgnoreCase),
            HiddenActivityRepositories = new(data.Hidden, StringComparer.OrdinalIgnoreCase),
            CommitTemplates = data.Templates, ReportTemplate = data.Report, Shortcuts = data.Shortcuts
        };
    }
    internal static ClientSettings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FileName)) ?? new();
            s.ActivityRepositories = new(s.ActivityRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.DirtySince = new(s.DirtySince ?? [], StringComparer.OrdinalIgnoreCase);
            s.HiddenActivityRepositories = new(s.HiddenActivityRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.SimpleRepositories = new(s.SimpleRepositories ?? [], StringComparer.OrdinalIgnoreCase);
            s.RecoveryOrigins = new(s.RecoveryOrigins ?? [], StringComparer.OrdinalIgnoreCase);
            s.FavoriteProjects = new(s.FavoriteProjects ?? [], StringComparer.OrdinalIgnoreCase);
            s.PinnedTabs = new(s.PinnedTabs ?? [], StringComparer.OrdinalIgnoreCase);
            s.TabColors = new(s.TabColors ?? [], StringComparer.OrdinalIgnoreCase);
            s.Layouts = new(s.Layouts ?? [], StringComparer.OrdinalIgnoreCase);
            s.FetchSubscriptions ??= [];
            s.CommitTemplates ??= []; s.Shortcuts ??= []; s.ReportTemplate ??= "";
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

    internal void ObserveDirty(FluentGit.Core.DashboardStatus status, DateTimeOffset now)
    {
        if (status.Error != null) return;
        bool changed = status.Changes + status.Conflicts == 0 || status.Bare
            ? DirtySince.Remove(status.Path) : DirtySince.TryAdd(status.Path, now);
        if (!changed) return;
        try { Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(ex); }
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
        if (FavoriteProjects.Remove(path)) FavoriteProjects.Add(replacement);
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

internal sealed record FetchSubscription(string Root, string Remote, string AddressHash);

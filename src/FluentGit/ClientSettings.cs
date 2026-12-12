using System.Text.Json;

namespace FluentGit;

internal sealed record ActivityRepository(string Alias, bool Selected, int Color, string? HighlightColor = null);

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
    public int Zoom { get; set; } = 100;
    public bool PollNotifications { get; set; }
    public bool TraceGit { get; set; }
    public bool? IncludePreviewUpdates { get; set; }
    public Dictionary<string, ActivityRepository> ActivityRepositories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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
            s.SimpleRepositories = new(s.SimpleRepositories ?? [], StringComparer.OrdinalIgnoreCase);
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
}

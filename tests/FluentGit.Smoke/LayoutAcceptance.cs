using FluentGit;

internal static partial class Program
{
    private static async Task LayoutAsync(string scratch)
    {
        var first = Path.Combine(scratch, "Board-A");
        var second = Path.Combine(scratch, "Board-B");
        var config = new ClientSettings();
        config.PinnedTabs.Add(first);
        config.TabColors[second] = "#139E86";
        var layout = config.LayoutFor(first);
        layout.SidebarWidth = 301;
        layout.SidebarHidden = true;
        layout.ChangesFiles = .42;
        layout.InspectorFiles = .47;
        layout.HistoryHeight = .63;
        layout.HistoryWidth = .55;
        var path = Path.Combine(scratch, "layout.json");
        await config.ExportProfileAsync(path);
        var saved = await ClientSettings.ReadProfileAsync(path);
        Check(saved.PinnedTabs.Contains(first.ToUpperInvariant()) && saved.TabColors[second.ToUpperInvariant()] == "#139E86",
            "tab pins and colors transfer with case-insensitive repository identity");
        Check(saved.LayoutFor(first.ToUpperInvariant()) is { SidebarWidth: 301, SidebarHidden: true, ChangesFiles: .42,
            InspectorFiles: .47, HistoryHeight: .63, HistoryWidth: .55 } && !saved.LayoutFor(second).SidebarHidden,
            "inspector, history, changes and sidebar layout are isolated per repository");
        saved.LayoutFor(second).HistoryHeight = 100;
        Check(saved.LayoutFor(second).HistoryHeight < 1, "invalid pane ratios cannot hide other panels");
        var old = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        foreach (var key in new[] { "PinnedTabs", "TabColors", "Layouts" }) old.Remove(key);
        await File.WriteAllTextAsync(path, old.ToJsonString());
        var upgraded = await ClientSettings.ReadProfileAsync(path);
        Check(upgraded.PinnedTabs.Count == 0 && upgraded.LayoutFor(first).SidebarWidth == 219, "legacy preference export loads with defaults");
    }
}

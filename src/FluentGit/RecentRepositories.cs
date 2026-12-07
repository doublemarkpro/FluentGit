using System.Text.Json;

namespace FluentGit;

internal sealed class RecentRepositories
{
    private static string Folder => ClientSettings.Folder;
    private readonly string storage = Path.Combine(Folder, "repositories.json");
    internal List<string> Paths { get; private set; } = [];

    internal RecentRepositories()
    {
        try
        {
            if (File.Exists(storage))
                Paths = (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(storage)) ?? [])
                    .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal void Visit(string path)
    {
        Paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Paths.Insert(0, path);
        if (Paths.Count > 30) Paths.RemoveRange(30, Paths.Count - 30);
        Save();
    }
    internal void Forget(string path)
    {
        Paths.RemoveAll(p => string.Equals(path, p, StringComparison.OrdinalIgnoreCase));
        Save();
    }
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = Path.Combine(Folder, Path.GetRandomFileName());
            File.WriteAllText(temp, JsonSerializer.Serialize(Paths));
            File.Move(temp, storage, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

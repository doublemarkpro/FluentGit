using System.Text.Json;
using FluentGit.Core;

namespace FluentGit.Views;

internal static class CustomActionsCatalog
{
    private static string FileName => Path.Combine(ClientSettings.Folder, "custom-actions.json");
    internal static List<CustomActionDefinition> Read(string? repository)
        => ReadAll().Where(a => a.RepositoryRoot == null || string.Equals(a.RepositoryRoot, repository, StringComparison.OrdinalIgnoreCase)).ToList();

    private static List<CustomActionDefinition> ReadAll()
    {
        if (!File.Exists(FileName)) return [];
        return JsonSerializer.Deserialize<List<CustomActionDefinition>>(File.ReadAllText(FileName))
            ?? throw new InvalidDataException(L.Text("无法读取自定义操作设置。"));
    }

    internal static void Update(CustomActionDefinition action, bool remove)
    {
        if (!remove) GitRepository.ValidateCustomAction(action);
        Change(list =>
        {
            var i = list.FindIndex(a => a.Id == action.Id);
            if (remove) { if (i >= 0) list.RemoveAt(i); }
            else if (i < 0) list.Add(action);
            else list[i] = action;
        });
    }

    internal static void Import(IReadOnlyList<CustomActionDefinition> incoming, string? scope)
    {
        foreach (var action in incoming) GitRepository.ValidateCustomAction(action, requireInstalled: false);
        Change(list =>
        {
            var replacements = new List<CustomActionDefinition>();
            var matched = new HashSet<Guid>();
            var position = list.Count;
            foreach (var a in incoming)
            {
                var found = list.FindIndex(x => string.Equals(x.RepositoryRoot, scope, StringComparison.OrdinalIgnoreCase) &&
                    (x.Id == a.Id || x.SourceId == a.Id));
                Guid id;
                if (found >= 0)
                {
                    id = list[found].Id;
                    matched.Add(id);
                    position = Math.Min(position, found);
                }
                else id = list.Any(x => x.Id == a.Id) ? Guid.NewGuid() : a.Id;
                replacements.Add(a with { Id = id, SourceId = a.Id, RepositoryRoot = scope });
            }
            list.RemoveAll(a => matched.Contains(a.Id));
            list.InsertRange(position, replacements);
        });
    }

    internal static void Move(Guid first, Guid second)
    {
        Change(list =>
        {
            var a = list.FindIndex(x => x.Id == first); var b = list.FindIndex(x => x.Id == second);
            if (a >= 0 && b >= 0) (list[a], list[b]) = (list[b], list[a]);
        });
    }

    private static void Change(Action<List<CustomActionDefinition>> mutate)
    {
        Directory.CreateDirectory(ClientSettings.Folder);
        using var gate = new FileStream(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var list = ReadAll();
        mutate(list);
        var temp = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(list, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FileName, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

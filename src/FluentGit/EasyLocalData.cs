using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentGit.Core;

namespace FluentGit;

// Keep per-worktree drafts and local marks outside the project and all remotes.
internal sealed class EasyLocalData
{
    internal sealed record Mark(string Note, bool Starred, int Color);
    private static readonly ConditionalWeakTable<GitRepository, EasyLocalData> Instances = new();
    private string file = "";
    public int SnapshotMinutes { get; set; }
    public Dictionary<string, Mark> Marks { get; set; } = [];
    public Dictionary<string, string> Drafts { get; set; } = [];
    internal string? SaveError { get; private set; }

    internal static EasyLocalData For(GitRepository repository) => Instances.GetValue(repository, repo =>
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repo.Root.ToUpperInvariant())));
        var file = Path.Combine(ClientSettings.Folder, "Easy", key + ".json");
        EasyLocalData value = new();
        try
        {
            if (File.Exists(file)) value = JsonSerializer.Deserialize<EasyLocalData>(File.ReadAllBytes(file)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { value.SaveError = e.Message; }
        value.Marks ??= [];
        value.Drafts ??= [];
        value.file = file;
        return value;
    });

    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
            SaveError = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { SaveError = e.Message; return false; }
    }
}

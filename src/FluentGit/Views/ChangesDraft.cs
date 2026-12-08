using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FluentGit.Views;

internal sealed record ChangesDraft(string Text, bool Amend, string BeforeAmend, string? AmendSeed = null)
{
    private static string FilePath(string root)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        return Path.Combine(ClientSettings.Folder, "drafts", key + ".json");
    }

    internal static ChangesDraft? Read(string root)
    {
        var file = FilePath(root);
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<ChangesDraft>(File.ReadAllBytes(file)); }
        catch (JsonException) { return null; }
    }

    internal void Save(string root)
    {
        var file = FilePath(root);
        if (!Amend && Text.Length == 0)
        {
            if (File.Exists(file)) File.Delete(file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

namespace FluentGit.Core;

/// <summary>Local recovery copy only. Does not transfer credentials, custom commands or build profiles.</summary>
public static class UpdateBackup
{
    private static IEnumerable<string> Files(string root)
    {
        foreach (string name in new[] { "preferences.json", "repositories.json" })
            if (File.Exists(Path.Combine(root, name))) yield return name;
        foreach (string folder in new[] { "drafts", "Easy" })
        {
            string path = Path.Combine(root, folder);
            if (!Directory.Exists(path)) continue;
            RejectLink(path);
            foreach (var file in Directory.EnumerateFiles(path, "*.json"))
                yield return Path.Combine(folder, Path.GetFileName(file));
        }
    }

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L.Text("无法安全备份或恢复链接目录。"));
    }

    private static int CopyMissing(string from, string to)
    {
        int copied = 0;
        foreach (var name in Files(from))
        {
            string source = Path.Combine(from, name);
            RejectLink(source);
            string destination = Path.Combine(to, name);
            string parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            RejectLink(parent);
            if (File.Exists(destination)) continue;
            string temp = Path.Combine(parent, Path.GetRandomFileName());
            File.Copy(source, temp);
            try { File.Move(temp, destination); }
            finally { File.Delete(temp); }
            copied++;
        }
        return copied;
    }

    public static void Create(string profile, string destination)
    {
        var temp = destination + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            CopyMissing(profile, temp);
            Directory.Move(temp, destination);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    public static int RestoreMissing(string backup, string profile) => CopyMissing(backup, profile);
}

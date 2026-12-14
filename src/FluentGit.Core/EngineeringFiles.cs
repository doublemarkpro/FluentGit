using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FluentGit.Core;

public sealed record LocalMap(string Path, DateTime Modified, string? Project, string? Device, string? Script);

public static class EngineeringFiles
{
    // Do not traverse the Git database or junctions, even with nested worktrees.
    public static IEnumerable<string> Walk(string root, CancellationToken token, bool skipArchives = false)
    {
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (skipArchives && File.Exists(Path.Combine(dir, "manifest.json")) && File.Exists(Path.Combine(dir, "SHA256SUMS"))) continue;
            FileSystemInfo[] items;
            try { items = new DirectoryInfo(dir).GetFileSystemInfos("*", options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in items)
            {
                token.ThrowIfCancellationRequested();
                if (f.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                if (f is DirectoryInfo) pending.Push(f.FullName);
                else yield return f.FullName;
            }
        }
    }

    public static Task<LocalMap[]> MapsAsync(string root, CancellationToken token = default) => Task.Run(() =>
    {
        var files = Walk(root, token).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".map" or ".ewp" or ".icf" or ".xcl").ToArray();
        var projects = files.Where(f => f.EndsWith(".ewp", StringComparison.OrdinalIgnoreCase)).ToLookup(
            Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase);
        var maps = new List<LocalMap>();
        foreach (var path in files.Where(f => f.EndsWith(".map", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            var project = projects[Path.GetFileNameWithoutExtension(path)].Where(f => path.StartsWith(
                Path.GetDirectoryName(f)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).MaxBy(f => f.Length);
            string? device = null, script = null;
            try
            {
                if (project != null && new FileInfo(project).Length < 4_000_000)
                {
                    // Only read the matching IAR configuration. Never follow paths supplied by a project.
                    var configs = XDocument.Load(project).Root?.Elements("configuration").ToArray() ?? [];
                    var config = configs.FirstOrDefault(c => path.Split(Path.DirectorySeparatorChar).Contains(
                        (string?)c.Element("name"), StringComparer.OrdinalIgnoreCase)) ?? (configs.Length == 1 ? configs[0] : null);
                    var states = config?.Descendants("state").Select(e => e.Value.Trim()).ToArray() ?? [];
                    device = states.FirstOrDefault(s => s.StartsWith("MSP430", StringComparison.OrdinalIgnoreCase))?.Split('\t')[0];
                    var name = states.FirstOrDefault(s => s.EndsWith(".icf", StringComparison.OrdinalIgnoreCase) ||
                        s.EndsWith(".xcl", StringComparison.OrdinalIgnoreCase));
                    if (name != null) script = files.FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(name),
                        StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(f) == Path.GetDirectoryName(project));
                }
                maps.Add(new(path, File.GetLastWriteTime(path), project, device, script));
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException or ArgumentException)
            { maps.Add(new(path, DateTime.MinValue, project, null, null)); }
        }
        return maps.OrderByDescending(m => m.Project != null).ThenByDescending(m => m.Modified).ToArray();
    }, token);
}

public sealed partial class LinkerMap
{
    // Prefer ranges recorded at link time. Use simple literal ICF definitions only for local maps.
    public void ReadProject(LocalMap local)
    {
        if (Device.Length == 0) Device = local.Device ?? "";
        if (local.Script is not { } path || (FlashCapacity != null && RamCapacity != null)) return;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 1_000_000 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var rules = Regex.Replace(File.ReadAllText(path), @"/\*[\s\S]*?\*/|//[^\r\n]*", "", RegexOptions.None, TimeSpan.FromMilliseconds(300));
        if (path.EndsWith(".xcl", StringComparison.OrdinalIgnoreCase) && Format.StartsWith("IAR XLINK") &&
            FlashCapacity == null && RamCapacity == null) ReadRanges(rules);
        else if (path.EndsWith(".icf", StringComparison.OrdinalIgnoreCase))
        {
            long? RegionLength(string name)
            {
                long? Find(string key) => Regex.Match(rules, @"\b__ICFEDIT_region_" + name + "_" + key +
                    @"__\s*=\s*0x([a-fA-F0-9]{1,8})\s*;") is { Success: true } match ? Hex(match.Groups[1].Value) : null;
                return Find("start") is long a && Find("end") is long b && b >= a ? b - a + 1 : null;
            }
            FlashCapacity ??= RegionLength("ROM");
            RamCapacity ??= RegionLength("RAM");
        }
    }
}

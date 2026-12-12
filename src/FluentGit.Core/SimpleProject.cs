namespace FluentGit.Core;

public enum SimpleFileKind { Project, Output, Firmware, Sensitive, Other }

public sealed record SimpleProject(IReadOnlyList<string> Types)
{
    private static bool DependencyOrCache(string path) => path.Split('/').SkipLast(1).Any(d =>
        d.ToLowerInvariant() is "node_modules" or "__pycache__" or ".venv" or ".vs" or "cmakefiles" or ".metadata");

    public static SimpleProject Detect(IEnumerable<string> paths)
    {
        var types = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (DependencyOrCache(path)) continue;
            string? type = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".ewp" or ".eww" => "IAR",
                ".uvprojx" or ".uvproj" or ".uvmpw" => "Keil",
                ".ioc" or ".mxproject" => "STM32Cube",
                ".ccsproject" or ".projectspec" or ".ccxml" => "TI CCS",
                ".csproj" or ".slnx" or ".sln" or ".vcxproj" or ".fsproj" or ".vbproj" => "Visual Studio",
                ".py" or ".pyw" => "Python",
                _ => Path.GetFileName(path).ToLowerInvariant() switch
                {
                    "package.json" => "Node.js",
                    "pyproject.toml" or "requirements.txt" => "Python",
                    "cmakelists.txt" => "CMake",
                    _ => null
                }
            };
            if (type != null) types.Add(type);
        }
        return new(types.ToArray());
    }

    public SimpleFileKind Classify(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        var dirs = path.ToLowerInvariant().Split('/').SkipLast(1).ToHashSet();
        if (name is ".env" or "id_rsa" or "id_ed25519" or ".npmrc" or ".pypirc" or "credentials" or "credentials.json" or "secrets.json" ||
            name.StartsWith(".env.", StringComparison.Ordinal) || ext is ".pem" or ".key" or ".p12" or ".pfx" or ".jks" or ".keystore" ||
            dirs.Contains(".ssh")) return SimpleFileKind.Sensitive;
        if (ext is ".bin" or ".hex" or ".s19" or ".srec" or ".uf2") return SimpleFileKind.Firmware;
        if (DependencyOrCache(path)) return SimpleFileKind.Output;
        // .project and .cproject alone are also used by non-TI Eclipse projects.
        if (Types.Contains("TI CCS"))
        {
            if (dirs.Contains("syscfg") && dirs.Overlaps(["debug", "release"]) ||
                name is "ccsobjs.opt" or "subdir_rules.mk" or "subdir_vars.mk" ||
                ext == ".d_raw" || name.EndsWith("_linkinfo.xml", StringComparison.Ordinal))
                return SimpleFileKind.Output;
            if (!dirs.Overlaps(["debug", "release"]) && ext is ".mk" or ".opt") return SimpleFileKind.Project;
            if (name is ".ccsproject" or ".project" or ".cproject" or "makefile.defs" or "makefile.init" or "makefile.targets"
                || ext is ".ccxml" or ".projectspec" or ".cmd" or ".gel" or ".syscfg" or ".cfg" or ".cla"
                || (dirs.Contains(".settings") && ext == ".prefs"))
                return SimpleFileKind.Project;
        }
        if (ext is ".o" or ".obj" or ".lst" or ".map" or ".axf" or ".elf" or ".out" or ".pdb" or ".pyc" or ".ilk" or ".log" or ".tmp" or ".bak" or ".suo" ||
            (Types.Contains("Visual Studio") && dirs.Overlaps(["bin", "obj"])) ||
            (Types.Contains("Node.js") && dirs.Contains("dist")) ||
            (Types.Contains("Keil") && dirs.Overlaps(["objects", "listings"])) ||
            (Types.Any(t => t is "IAR" or "Keil" or "STM32Cube" or "CMake" or "TI CCS") && dirs.Overlaps(["debug", "release"]) &&
             !IsSource(ext))) return SimpleFileKind.Output;
        if (IsSource(ext) || name is "cmakelists.txt" or "makefile" or "package.json" or "package-lock.json" or
            "tsconfig.json" or "pnpm-lock.yaml" or "yarn.lock" or "pyproject.toml" or "requirements.txt")
            return SimpleFileKind.Project;
        return SimpleFileKind.Other;
    }

    private static bool IsSource(string extension) => extension is
        ".c" or ".cpp" or ".cc" or ".h" or ".hpp" or ".s" or ".asm" or ".inc" or ".icf" or ".ld" or ".ewp" or ".eww" or ".uvproj" or
        ".uvprojx" or ".uvmpw" or ".ioc" or ".cs" or ".xaml" or ".csproj" or ".sln" or ".slnx" or ".vcxproj" or
        ".py" or ".pyw" or ".js" or ".ts" or ".jsx" or ".tsx" or ".vue" or ".html" or ".css" or ".rs" or ".java" or ".go";
}

using System.Globalization;

namespace FluentGit.Core;

public sealed record GitImageVersion(byte[]? Bytes, bool Missing);
public sealed record GitImageComparison(GitImageVersion Before, GitImageVersion After);

public sealed partial class GitRepository
{
    private const int ImageLimit = 12 * 1024 * 1024;

    public async Task<GitImageComparison> WorkingImagesAsync(WorkingFile file, bool staged,
        CancellationToken cancellationToken = default)
    {
        string beforeSpec;
        Task<GitImageVersion> after;
        if (file.Conflict)
        {
            beforeSpec = $":2:{file.Path}";
            after = ReadImageObjectAsync($":3:{file.Path}", cancellationToken);
        }
        else if (staged)
        {
            var oldPath = file.IndexStatus is 'R' or 'C' ? file.OriginalPath ?? file.Path : file.Path;
            beforeSpec = $"HEAD:{oldPath}";
            after = ReadImageObjectAsync($":0:{file.Path}", cancellationToken);
        }
        else
        {
            var oldPath = file.WorkTreeStatus is 'R' or 'C' ? file.OriginalPath ?? file.Path : file.Path;
            beforeSpec = $":0:{oldPath}";
            after = ReadDiskImageAsync(file.Path, cancellationToken);
        }

        var before = ReadImageObjectAsync(beforeSpec, cancellationToken);
        await Task.WhenAll(before, after).ConfigureAwait(false);
        return new(before.Result, after.Result);
    }

    private async Task<GitImageVersion> ReadImageObjectAsync(string spec, CancellationToken token)
    {
        var id = await GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", spec], token).ConfigureAwait(false);
        if (id.ExitCode == 1) return new(null, true);
        var objectId = id.EnsureSuccess().Trim();
        var size = await ReadAsync(["cat-file", "-s", objectId], token).ConfigureAwait(false);
        if (long.Parse(size.Trim(), CultureInfo.InvariantCulture) > ImageLimit) return new(null, false);
        return new(await GitProcess.BlobAsync(Root, objectId, token).ConfigureAwait(false), false);
    }

    private async Task<GitImageVersion> ReadDiskImageAsync(string path, CancellationToken token)
    {
        var fullPath = RegularWorkTreeFile(path, allowMissing: true);
        try
        {
            await using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 8192, true);
            if (input.Length > ImageLimit) return new(null, false);
            var bytes = new byte[(int)input.Length];
            await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return new(bytes, false);
        }
        catch (FileNotFoundException) { return new(null, true); }
        catch (DirectoryNotFoundException) { return new(null, true); }
    }
}

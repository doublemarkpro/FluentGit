using System.Globalization;

namespace FluentGit.Core;

public sealed record DashboardStatus(string Path)
{
    public string? Error { get; init; }
    public string Branch { get; init; } = "";
    public bool Detached { get; init; }
    public bool Bare { get; init; }
    public bool HasHead { get; init; }
    public string? Upstream { get; init; }
    public bool UpstreamMissing { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public int Changes { get; init; }
    public int Conflicts { get; init; }
    public DateTimeOffset? LastFetch { get; init; }
}

public sealed partial class GitRepository
{
    public static async Task<DashboardStatus> ReadDashboardAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var request = timeout.Token;
        try
        {
            // Opening a disconnected drive can block before Git even starts.
            return await Task.Run(async () =>
            {
                var repo = await OpenAsync(path, request).ConfigureAwait(false);
                if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
                    Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
                    return new DashboardStatus(path) { Error = L.Text("此目录已不是仓库根目录。") };
                return await repo.DashboardAsync(request).ConfigureAwait(false);
            }, request).WaitAsync(request).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(path) { Error = L.Text("读取本地仓库超时，请检查目录是否可用。") };
        }
        catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(path) { Error = ex.Message };
        }
    }

    private async Task<DashboardStatus> DashboardAsync(CancellationToken token)
    {
        if (IsBare)
        {
            var status = await BareStatusAsync(token).ConfigureAwait(false);
            return new(Root) { Branch = status.Branch, Bare = true, HasHead = status.HasHead,
                Detached = status.Detached, LastFetch = LastSuccessfulFetch() };
        }

        // One status command per worktree. Do not enumerate whole untracked folders,
        // walk every branch, or lazily fetch missing objects on the home screen.
        var result = await GitProcess.RunAsync(Root,
            ["status", "--porcelain=v2", "--branch", "--ahead-behind", "--renames", "-z", "--untracked-files=normal"],
            token, environment: new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1" }).ConfigureAwait(false);
        var records = Fields(result.EnsureSuccess());
        int changes = 0, conflicts = 0, ahead = 0, behind = 0;
        string branch = "", oid = "";
        string? upstream = null;
        bool haveCounts = false;
        for (int i = 0; i < records.Length; i++)
        {
            string record = records[i];
            if (record.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = record[14..];
            else if (record.StartsWith("# branch.oid ", StringComparison.Ordinal)) oid = record[13..];
            else if (record.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = record[18..];
            else if (record.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                haveCounts = record[12..].Split(' ') is [var local, var remote] &&
                    int.TryParse(local, CultureInfo.InvariantCulture, out ahead) &&
                    int.TryParse(remote, CultureInfo.InvariantCulture, out behind);
            }
            else if (record[0] == 'u') conflicts++;
            else if (record[0] is '?' or '1' or '2')
            {
                changes++;
                if (record[0] == '2') i++; // Renames carry a second NUL-delimited path.
            }
        }
        bool detached = branch == "(detached)";
        return new(Root)
        {
            Branch = detached ? oid[..Math.Min(8, oid.Length)] : branch,
            Detached = detached, HasHead = oid.Length > 0 && oid != "(initial)",
            Upstream = upstream, UpstreamMissing = upstream != null && !haveCounts,
            Ahead = ahead, Behind = -behind, Changes = changes, Conflicts = conflicts, LastFetch = LastSuccessfulFetch()
        };
    }

    // FETCH_HEAD may be touched by a failed fetch and may not be written at all.
    // Keep a separate receipt of successful FluentGit fetches, shared by worktrees.
    private string FetchReceipt => Path.Combine(_commonDirectory, "fluentgit-last-fetch");

    internal void RecordSuccessfulFetch()
    {
        string temp = FetchReceipt + "-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            File.Move(temp, FetchReceipt, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An optional status indicator must not turn successful Git operations into failures.
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private DateTimeOffset? LastSuccessfulFetch()
    {
        try
        {
            var info = new FileInfo(FetchReceipt);
            if (info is { Exists: true, Length: > 0 and <= 64, LinkTarget: null } &&
                DateTimeOffset.TryParseExact(File.ReadAllText(FetchReceipt), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var when)) return when;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

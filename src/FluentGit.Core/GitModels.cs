namespace FluentGit.Core;

public sealed record GitCommit(
    string Hash,
    IReadOnlyList<string> Parents,
    string Subject,
    string Author,
    string Email,
    DateTimeOffset Date,
    string Refs,
    string Body)
{
    public string ShortHash => Hash[..Math.Min(Hash.Length, 9)];
    public string Committer { get; init; } = "";
    public string CommitterEmail { get; init; } = "";
    public DateTimeOffset CommitterDate { get; init; }
}

public sealed record WorkingFile(string Path, char IndexStatus, char WorkTreeStatus, string? OriginalPath)
{
    public bool Conflict => (IndexStatus, WorkTreeStatus) is
        ('D', 'D') or ('A', 'U') or ('U', 'D') or ('U', 'A') or ('D', 'U') or ('A', 'A') or ('U', 'U');
    public bool Staged => !Conflict && IndexStatus is not (' ' or '?' or '!');
    public bool Unstaged => Conflict || WorkTreeStatus is not (' ' or '!');
}

public sealed record CommitFile(string Path, string Status, string? OriginalPath);
public sealed record GitBranch(string Name, bool Remote, bool Current, string Upstream, string Hash)
{
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool UpstreamGone { get; init; }
    public string UpstreamRemote { get; init; } = "";
    public string UpstreamBranch { get; init; } = "";
}
public sealed record GitStash(string Name, string Message);
public sealed record RepositorySnapshot(
    string Branch,
    bool Detached,
    bool HasHead,
    IReadOnlyList<GitBranch> Branches,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Remotes,
    IReadOnlyList<GitStash> Stashes,
    IReadOnlyList<WorkingFile> Changes,
    string? Operation)
{
    public bool RebaseEdit { get; init; }
}

public sealed class GitException : Exception
{
    public int ExitCode { get; }

    internal GitException(string message, int exitCode, Exception? inner = null) : base(message, inner)
    {
        ExitCode = exitCode;
    }
}

namespace FluentGit.Core;

public sealed record GitInvocation(DateTimeOffset Started, string Directory, string Command, int ExitCode, TimeSpan Duration);

public static class GitDiagnostics
{
    private static readonly Queue<GitInvocation> Entries = new();
    private static readonly object Gate = new();
    public static volatile bool Enabled;

    internal static void Record(GitInvocation entry)
    {
        lock (Gate)
        {
            if (Entries.Count == 300) Entries.Dequeue();
            Entries.Enqueue(entry);
        }
    }
    public static IReadOnlyList<GitInvocation> Snapshot()
    {
        lock (Gate) return Entries.Reverse().ToArray();
    }
}

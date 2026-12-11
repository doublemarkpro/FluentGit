using System.Text.Json;

namespace FluentGit.Core;

public sealed record GraphDisplaySettings
{
    public bool IncludeTags { get; init; } = true;
    public bool IncludeStashes { get; init; } = true;
    public bool IncludeReflog { get; init; }
    public bool FirstParent { get; init; }
    public bool ActiveBranchOnly { get; init; }
    public bool DetailsCollapsed { get; init; }
    public bool VerticalHistory { get; init; }
    public bool FoldMerges { get; init; }
    public string[] FoldExceptions { get; init; } = [];
}

public sealed partial class GitRepository
{
    // A linked worktree has a distinct administrative directory even when its refs and local gitconfig are shared.
    private string GraphDisplayPath => Path.Combine(_gitDirectory, "fluentgit-graph.json");

    public async Task<GraphDisplaySettings> ReadGraphDisplayAsync(CancellationToken token = default)
    {
        try
        {
            await using var stream = new FileStream(GraphDisplayPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
            return await JsonSerializer.DeserializeAsync<GraphDisplaySettings>(stream, cancellationToken: token).ConfigureAwait(false) ?? new();
        }
        catch (FileNotFoundException) { return new(); }
        catch (JsonException) { return new(); }
    }

    public Task SaveGraphDisplayAsync(GraphDisplaySettings settings, CancellationToken token = default) => WriteAsync(async () =>
    {
        var temp = Path.Combine(_gitDirectory, "fluentgit-graph-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(stream, settings, cancellationToken: token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, GraphDisplayPath, true);
        }
        finally { File.Delete(temp); }
    }, token, allowBare: true);

    public async Task CopyGraphDisplayToAsync(GitRepository destination, CancellationToken token = default)
    {
        var display = ReadGraphDisplayAsync(token);
        var sourceRules = HiddenGraphRefsAsync(token);
        var destinationRules = destination.HiddenGraphRefsAsync(token);
        await Task.WhenAll(display, sourceRules, destinationRules).ConfigureAwait(false);
        await destination.SaveGraphDisplayAsync(display.Result, token).ConfigureAwait(false);
        var changes = sourceRules.Result.Except(destinationRules.Result).ToDictionary(r => r, _ => false, StringComparer.Ordinal);
        foreach (var extra in destinationRules.Result.Except(sourceRules.Result)) changes[extra] = true;
        if (changes.Count > 0) await destination.SetGraphVisibilityAsync(changes, token).ConfigureAwait(false);
    }
}

using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace FluentGit.Views;

internal readonly record struct SyntaxColors(string? Light, string? Dark);
internal readonly record struct SourceSpan(int Start, int Length, SyntaxColors Colors);

internal sealed class SourceHighlighting
{
    private static readonly Lazy<SourceHighlighting> Shared = new(() => new());
    private static readonly SemaphoreSlim ParserGate = new(1, 1);
    private readonly RegistryOptions options = new(ThemeName.LightPlus);
    private readonly Registry registry;
    private readonly Theme light, dark;

    private SourceHighlighting()
    {
        registry = new(options);
        light = registry.GetTheme();
        dark = Theme.CreateFromRawTheme(options.LoadTheme(ThemeName.DarkPlus), options);
    }

    internal static async Task<List<SourceSpan>> ReadAsync(string path, string text, CancellationToken token)
    {
        // Registry and grammar caches are shared across repository tabs.
        await ParserGate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Shared.Value.Tokenize(path, text, token), token).ConfigureAwait(false); }
        finally { ParserGate.Release(); }
    }

    private List<SourceSpan> Tokenize(string path, string text, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var language = Path.GetFileName(path).ToLowerInvariant() switch
        {
            "dockerfile" => "dockerfile",
            "makefile" or "gnumakefile" => "makefile",
            _ => extension switch
            {
                ".cpp" or ".cc" or ".cxx" or ".hpp" or ".hxx" or ".hh" or ".inl" => "cpp",
                ".ewp" or ".eww" or ".ewd" or ".csproj" or ".vcxproj" or ".props" or ".targets" => "xml",
                _ => null
            }
        };
        var scope = language == null ? options.GetScopeByExtension(extension) : options.GetScopeByLanguageId(language);
        var spans = new List<SourceSpan>();
        if (scope == null || registry.LoadGrammar(scope) is not { } grammar) return spans;
        IStateStack? state = null;
        for (int start = 0; start < text.Length;)
        {
            token.ThrowIfCancellationRequested();
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var line = text.AsMemory(start, end - start);
            // A minified/generated line can be megabytes long. Keep it readable as plain text.
            if (line.Length <= 20_000)
            {
                var result = grammar.TokenizeLine(line, state, TimeSpan.FromMilliseconds(100));
                state = result.RuleStack;
                foreach (var item in result.Tokens)
                {
                    int length = Math.Min(item.EndIndex, line.Length) - item.StartIndex;
                    if (length <= 0) continue;
                    var colors = new SyntaxColors(Foreground(light, item.Scopes), Foreground(dark, item.Scopes));
                    if (colors == default) continue;
                    int offset = start + item.StartIndex;
                    var last = spans.LastOrDefault();
                    if (last.Colors == colors && last.Start + last.Length == offset)
                        spans[^1] = last with { Length = last.Length + length };
                    else spans.Add(new(offset, length, colors));
                }
            }
            else state = null;
            start = end + 1;
        }
        return spans;
    }

    private static string? Foreground(Theme theme, IList<string> scopes)
    {
        foreach (var rule in theme.Match(scopes))
            if (rule.foreground > 0) return theme.GetColor(rule.foreground);
        return null;
    }
}

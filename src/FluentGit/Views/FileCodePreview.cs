using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FluentGit.Views;

internal sealed class FileCodePreview : UserControl
{
    private Dictionary<SyntaxColors, TextHighlighter> paints = [];

    internal FileCodePreview()
    {
        ActualThemeChanged += (_, _) => ApplyTheme(paints);
    }

    internal async Task ShowAsync(string source, string? path, CancellationToken token)
    {
        // Use a single UTF-16 line separator so WinUI and grammar offsets agree on CRLF files.
        var text = source.Replace("\r\n", "\n").Replace('\r', '\n');
        List<SourceSpan> spans = path == null || text.Length == 0 ? [] : await SourceHighlighting.ReadAsync(path, text, token);
        token.ThrowIfCancellationRequested();
        var next = new TextBlock { Text = text, IsTextSelectionEnabled = true, Foreground = Chrome.Brush(Chrome.Ink) };
        CodeTypeface.FileTree.BindTo(next);
        var nextPaints = new Dictionary<SyntaxColors, TextHighlighter>();
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (int i = 0; i < spans.Count; i++)
        {
            if (i > 0 && i % 1024 == 0) { await Task.Yield(); token.ThrowIfCancellationRequested(); }
            var span = spans[i];
            if (!nextPaints.TryGetValue(span.Colors, out var paint))
                nextPaints.Add(span.Colors, paint = new TextHighlighter { Background = transparent, Foreground = new SolidColorBrush() });
            paint.Ranges.Add(new TextRange { StartIndex = span.Start, Length = span.Length });
        }
        ApplyTheme(nextPaints);
        foreach (var paint in nextPaints.Values) next.TextHighlighters.Add(paint);
        paints = nextPaints;
        Content = next;
    }

    private void ApplyTheme(Dictionary<SyntaxColors, TextHighlighter> colorsByStyle)
    {
        foreach (var (colors, paint) in colorsByStyle)
        {
            var color = ActualTheme == ElementTheme.Dark ? colors.Dark : colors.Light;
            ((SolidColorBrush)paint.Foreground).Color = color == null ? Chrome.Brush(Chrome.Ink).Color : Chrome.Color(color);
        }
    }
}

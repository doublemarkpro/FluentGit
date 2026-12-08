using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentGit.Views;

internal static class ChangesPalette
{
    public static readonly SolidColorBrush Ink = Brush(0x23, 0x39, 0x32);
    public static readonly SolidColorBrush Muted = Brush(0x5C, 0x70, 0x68);
    public static readonly SolidColorBrush Green = Brush(0x15, 0x61, 0x47);
    public static readonly SolidColorBrush Red = Brush(0x91, 0x3C, 0x38);
    public static readonly SolidColorBrush Blue = Brush(0x35, 0x5E, 0x86);
    public static readonly SolidColorBrush GreenWash = Brush(0xE6, 0xF5, 0xEA);
    public static readonly SolidColorBrush RedWash = Brush(0xFC, 0xEC, 0xEA);
    public static readonly SolidColorBrush BlueWash = Brush(0xE9, 0xF0, 0xF6);
    public static readonly SolidColorBrush Soft = Brush(0xF2, 0xF5, 0xF3);
    public static readonly SolidColorBrush Clear = new(Color.FromArgb(0, 0, 0, 0));
    private static SolidColorBrush Brush(byte r, byte g, byte b) => Chrome.Brush($"#{r:X2}{g:X2}{b:X2}");
}

public sealed partial class ChangesFileRow
{
    internal WorkingFile File { get; }
    internal bool Staged { get; }
    public string Name => Path.GetFileName(File.Path);
    public string Directory { get; }
    public Visibility DirectoryVisibility => Directory.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Status { get; }
    public string Description { get; }
    public SolidColorBrush BadgeBackground { get; }
    public SolidColorBrush BadgeInk { get; }

    internal ChangesFileRow(WorkingFile file, bool staged)
    {
        File = file;
        Staged = staged;
        Directory = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? "";
        var status = file.Conflict ? '!' : staged ? file.IndexStatus : file.WorkTreeStatus;
        Status = status.ToString();
        var (description, ink, fill) = status switch
        {
            '?' => (L.Text("未跟踪"), ChangesPalette.Green, ChangesPalette.GreenWash),
            'A' => (L.Text("新增"), ChangesPalette.Green, ChangesPalette.GreenWash),
            'D' => (L.Text("删除"), ChangesPalette.Red, ChangesPalette.RedWash),
            '!' => (L.Text("合并冲突"), ChangesPalette.Red, ChangesPalette.RedWash),
            'R' => (L.Text("重命名"), ChangesPalette.Blue, ChangesPalette.BlueWash),
            'C' => (L.Text("复制"), ChangesPalette.Blue, ChangesPalette.BlueWash),
            'T' => (L.Text("类型变更"), ChangesPalette.Blue, ChangesPalette.BlueWash),
            _ => (L.Text("修改"), ChangesPalette.Blue, ChangesPalette.BlueWash)
        };
        BadgeInk = ink;
        BadgeBackground = fill;
        Description = description + " · " + (file.OriginalPath is null ? file.Path : $"{file.OriginalPath} → {file.Path}");
    }
}

public sealed partial class ChangesCell
{
    internal DiffLine? Line { get; }
    public string Text => Line?.Text ?? "";
    public string Prefix { get; }
    public string Difference { get; }
    public string Suffix { get; }
    public string Symbol { get; }
    public SolidColorBrush Fill { get; }
    public SolidColorBrush Ink { get; }

    internal ChangesCell(DiffLine? line, string? other = null)
    {
        Line = line;
        var text = Text;
        var start = text.Length;
        var end = text.Length;
        if (other is not null)
        {
            start = 0;
            var common = Math.Min(text.Length, other.Length);
            while (start < common && text[start] == other[start]) start++;
            if (start > 0 && char.IsHighSurrogate(text[start - 1])) start--;
            var tail = 0;
            while (tail < common - start && text[^(tail + 1)] == other[^(tail + 1)]) tail++;
            end -= tail;
            if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        }
        Prefix = text[..start];
        Difference = text[start..end];
        Suffix = text[end..];
        (Symbol, Fill, Ink) = line?.Kind switch
        {
            DiffKind.Add => ("+", ChangesPalette.GreenWash, ChangesPalette.Green),
            DiffKind.Delete => ("−", ChangesPalette.RedWash, ChangesPalette.Red),
            DiffKind.Header => ("", ChangesPalette.BlueWash, ChangesPalette.Blue),
            DiffKind.Note => ("", ChangesPalette.Soft, ChangesPalette.Muted),
            null => ("", ChangesPalette.Soft, ChangesPalette.Muted),
            _ => ("", ChangesPalette.Clear, ChangesPalette.Ink)
        };
    }
}

public sealed partial class ChangesPreviewRow
{
    public ChangesCell First { get; }
    public ChangesCell Second { get; }
    public string OldNumber { get; }
    public string NewNumber { get; }
    internal int Hunk => First.Line?.Hunk ?? Second.Line?.Hunk ?? -1;

    internal HashSet<int> ChangedOffsets()
    {
        var offsets = new HashSet<int>();
        if (First.Line?.Kind is DiffKind.Add or DiffKind.Delete)
            offsets.Add(First.Line.Offset);
        if (Second.Line?.Kind is DiffKind.Add or DiffKind.Delete)
            offsets.Add(Second.Line.Offset);
        return offsets;
    }

    private ChangesPreviewRow(DiffLine? first, DiffLine? second, bool split)
    {
        var paired = split && first?.Kind == DiffKind.Delete && second?.Kind == DiffKind.Add;
        First = new(first, paired ? second!.Text : null);
        Second = first == second ? First : new(second, paired ? first!.Text : null);
        OldNumber = first?.OldLine?.ToString() ?? "";
        NewNumber = (split ? second : first)?.NewLine?.ToString() ?? "";
    }

    internal static List<ChangesPreviewRow> Build(ChangesDiff diff, bool split)
    {
        if (!split)
            return diff.Lines.Select(line => new ChangesPreviewRow(line, line, false)).ToList();

        var rows = new List<ChangesPreviewRow>();
        for (var i = 0; i < diff.Lines.Count;)
        {
            var line = diff.Lines[i];
            if (line.Kind is not (DiffKind.Add or DiffKind.Delete))
            {
                rows.Add(new(line, line, true));
                i++;
                continue;
            }
            var left = i;
            while (i < diff.Lines.Count && diff.Lines[i].Kind == DiffKind.Delete) i++;
            var right = i;
            while (i < diff.Lines.Count && diff.Lines[i].Kind == DiffKind.Add) i++;
            var count = Math.Max(right - left, i - right);
            for (var n = 0; n < count; n++)
                rows.Add(new(left + n < right ? diff.Lines[left + n] : null,
                    right + n < i ? diff.Lines[right + n] : null, true));
        }
        return rows;
    }
}

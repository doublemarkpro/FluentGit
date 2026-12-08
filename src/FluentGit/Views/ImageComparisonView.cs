using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal static class ImageComparisonView
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".webp", ".tif", ".tiff" };

    internal static bool Supports(string? path) => path != null && Extensions.Contains(Path.GetExtension(path));

    internal static async Task<Grid> CreateAsync(GitImageComparison versions, string leftLabel, string rightLabel, CancellationToken token)
    {
        var pair = Grid(Star(), Star());
        pair.ColumnSpacing = 1;
        pair.Background = Stroke;
        var left = await PanelAsync(leftLabel, versions.Before);
        token.ThrowIfCancellationRequested();
        var right = await PanelAsync(rightLabel, versions.After);
        token.ThrowIfCancellationRequested();
        Put(pair, left);
        Put(pair, right, col: 1);
        return pair;
    }

    private static async Task<Grid> PanelAsync(string label, GitImageVersion version)
    {
        var panel = new Grid { Background = HistoryVisuals.Canvas, Padding = new Thickness(8, 5, 8, 8), RowSpacing = 4 };
        Rows(panel, Auto, Star());
        Put(panel, Text(label, 11, true, Muted));
        if (version.Bytes is { Length: > 0 } bytes)
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            var bitmap = new BitmapImage { DecodePixelWidth = 1280 };
            try
            {
                await bitmap.SetSourceAsync(stream);
                Put(panel, new Image { Source = bitmap, Stretch = Stretch.Uniform }, row: 1);
                return panel;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // A renamed, damaged, or unsupported image need not hide its valid counterpart.
            }
        }
        var message = Text(version.Missing ? L.Text("无此文件") : L.Text("图像无法预览"), 12, foreground: Muted);
        message.HorizontalAlignment = HorizontalAlignment.Center;
        Put(panel, message, row: 1);
        return panel;
    }
}

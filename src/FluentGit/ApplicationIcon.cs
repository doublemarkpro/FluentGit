using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace FluentGit;

internal static class ApplicationIcon
{
    private static readonly string Original = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentGit.ico");
    private static readonly HashSet<Window> Windows = [];
    private static string active = Original;
    private static string? requested;

    internal static void Attach(Window window)
    {
        Windows.Add(window);
        window.Closed += (_, _) => Windows.Remove(window);
        window.AppWindow.SetIcon(active);
    }

    internal static async Task ApplyAsync(Color accent, Color ink)
    {
        string folder = Path.Combine(ClientSettings.Folder, "Icons");
        string path = Path.Combine(folder, $"brand-v1-{accent.R:X2}{accent.G:X2}{accent.B:X2}.ico");
        if (requested == path) return;
        requested = path;
        try
        {
            if (!File.Exists(path))
                await Task.Run(() => WriteIconAsync(path, accent, ink));
            if (requested != path) return;
            foreach (var window in Windows) window.AppWindow.SetIcon(path);
            active = path;
            UpdateShortcuts(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            // A read-only profile can still use the icon embedded with the application.
            if (requested == path) requested = null;
        }
    }

    private static async Task WriteIconAsync(string path, Color accent, Color ink)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var input = File.OpenRead(Original);
        using var source = input.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.IcoDecoderId, source);
        var frames = new List<(int Size, byte[] Png)>();
        for (uint index = 0; index < decoder.FrameCount; index++)
        {
            var frame = await decoder.GetFrameAsync(index);
            var data = await frame.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();
            for (int i = 0; i < pixels.Length; i += 4)
            {
                // The master ranges from #117560 (tile) to #F0FBEE (branch). The tip is 75% ink.
                double coverage = Math.Clamp((pixels[i] - 17) / 223d, 0, 1);
                pixels[i] = Blend(accent.R, ink.R, coverage);
                pixels[i + 1] = Blend(accent.G, ink.G, coverage);
                pixels[i + 2] = Blend(accent.B, ink.B, coverage);
            }
            using var png = new MemoryStream();
            using var output = png.AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight, frame.PixelWidth, frame.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            frames.Add(((int)frame.PixelWidth, png.ToArray()));
        }

        // ICO stores a directory of sizes followed by the individual PNG images.
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)frames.Count);
                int offset = 6 + 16 * frames.Count;
                foreach (var (size, png) in frames)
                {
                    byte dimension = size == 256 ? (byte)0 : checked((byte)size);
                    writer.Write(dimension); writer.Write(dimension); writer.Write((ushort)0);
                    writer.Write((ushort)1); writer.Write((ushort)32);
                    writer.Write(png.Length); writer.Write(offset);
                    offset += png.Length;
                }
                foreach (var frame in frames) writer.Write(frame.Png);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private static byte Blend(byte from, byte to, double amount) => (byte)Math.Round(from + (to - from) * amount);

    private static void UpdateShortcuts(string icon)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            string shortcut = Path.Combine(Environment.GetFolderPath(folder), "FluentGit.lnk");
            if (!File.Exists(shortcut)) continue;
            try
            {
                if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic link = shell.CreateShortcut(shortcut);
                if (!string.Equals((string)link.TargetPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                string location = icon + ",0";
                if (string.Equals(((string)link.IconLocation).Replace(", ", ","), location, StringComparison.OrdinalIgnoreCase)) continue;
                link.IconLocation = location;
                link.Save();
                SHChangeNotify(0x2000, 5, shortcut, IntPtr.Zero); // SHCNE_UPDATEITEM, SHCNF_PATHW
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException) { }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int eventId, uint flags, string item, IntPtr unused);
}

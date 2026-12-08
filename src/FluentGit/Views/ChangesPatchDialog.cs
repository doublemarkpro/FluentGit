using System.Text;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace FluentGit.Views;

internal sealed class ChangesPatchDialog : ContentDialog
{
    private const string ClipboardFormat = "FluentGit.Patch.v1";
    private readonly CheckBox _stage = new() { Content = L.Text("同时加入暂存区") };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _details = new()
    {
        AcceptsReturn = true, IsReadOnly = true, MinHeight = 95, MaxHeight = 250,
        TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12
    };
    private readonly GitRepository _repo;
    private readonly byte[] _patch;
    private CancellationTokenSource? _check;
    public bool Stage => _stage.IsChecked == true;

    internal ChangesPatchDialog(XamlRoot root, GitRepository repo, byte[] patch, string source)
    {
        XamlRoot = root; _repo = repo; _patch = patch;
        Title = L.Text("应用补丁"); PrimaryButtonText = L.Text("应用"); CloseButtonText = L.Text("取消");
        IsPrimaryButtonEnabled = false;
        var body = new StackPanel { Spacing = 10, MinWidth = Math.Min(380, root.Size.Width * .56) };
        body.Children.Add(new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(_stage); body.Children.Add(_status); body.Children.Add(_details);
        Content = body;
        _stage.Checked += async (_, _) => await CheckAsync();
        _stage.Unchecked += async (_, _) => await CheckAsync();
        Opened += async (_, _) => await CheckAsync();
        Closed += (_, _) => _check?.Cancel();
    }

    private async Task CheckAsync()
    {
        _check?.Cancel();
        using var request = new CancellationTokenSource();
        _check = request;
        _status.Text = L.Text("正在检查补丁…");
        IsPrimaryButtonEnabled = false;
        try
        {
            var check = await _repo.CheckPatchAsync(_patch, Stage, request.Token);
            request.Token.ThrowIfCancellationRequested();
            _status.Text = check.CanApply ? L.Text("可以应用此补丁") : L.Text("此补丁暂时无法应用");
            _details.Text = string.Join("\n\n", new[] { check.Summary, check.Diagnostic }.Where(x => x.Length > 0));
            IsPrimaryButtonEnabled = check.CanApply;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) { _status.Text = L.Text("检查失败"); _details.Text = ex.Message; } }
        finally { if (_check == request) _check = null; }
    }

    internal static async Task SaveAsync(XamlRoot root, byte[] patch, string suggestedName)
    {
        if (patch.Length == 0) throw new InvalidOperationException(L.Text("此选择没有可导出的差异。"));
        var picker = new FileSavePicker(root.ContentIslandEnvironment.AppWindowId) {
            SuggestedFileName = suggestedName, DefaultFileExtension = ".patch", SettingsIdentifier = "patch-export" };
        picker.FileTypeChoices.Add(L.Text("Git 补丁"), [".patch", ".diff"]);
        var result = await picker.PickSaveFileAsync();
        if (result is null) return;
        var directory = Path.GetDirectoryName(result.Path)!;
        var temp = Path.Combine(directory, $".fluentgit-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, patch);
            File.Move(temp, result.Path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal static async Task<(byte[] Patch, string Source)?> PickAsync(XamlRoot root)
    {
        var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId) { SettingsIdentifier = "patch-import" };
        picker.FileTypeFilter.Add(".patch"); picker.FileTypeFilter.Add(".diff"); picker.FileTypeFilter.Add("*");
        var result = await picker.PickSingleFileAsync();
        return result is null ? null : (await File.ReadAllBytesAsync(result.Path), Path.GetFileName(result.Path));
    }

    internal static async Task CopyAsync(byte[] patch)
    {
        var package = new DataPackage();
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(patch); await writer.StoreAsync(); writer.DetachStream();
        }
        stream.Seek(0);
        package.SetData(ClipboardFormat, RandomAccessStreamReference.CreateFromStream(stream));
        try { package.SetText(new UTF8Encoding(false, true).GetString(patch)); }
        catch (DecoderFallbackException) { /* The custom format retains raw bytes. */ }
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    internal static async Task<byte[]?> ReadClipboardAsync()
    {
        var data = Clipboard.GetContent();
        if (data.Contains(ClipboardFormat) && await data.GetDataAsync(ClipboardFormat) is RandomAccessStreamReference reference)
        {
            using var stream = await reference.OpenReadAsync();
            using var input = stream.AsStreamForRead();
            using var output = new MemoryStream();
            await input.CopyToAsync(output);
            return output.ToArray();
        }
        if (!data.Contains(StandardDataFormats.Text)) return null;
        var text = await data.GetTextAsync();
        return string.IsNullOrWhiteSpace(text) ? null : Encoding.UTF8.GetBytes(text);
    }
}

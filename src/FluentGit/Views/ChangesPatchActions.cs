using System.Text;
using FluentGit.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace FluentGit.Views;

public sealed partial class ChangesView
{
    private bool _patchDialogOpen;
    private readonly List<int> _matches = [];
    private int _match;

    private async void CopySelectionClicked(object sender, RoutedEventArgs e) => await ExportSelectionAsync(true);
    private async void SaveSelectionClicked(object sender, RoutedEventArgs e) => await ExportSelectionAsync(false);
    private async Task ExportSelectionAsync(bool copy)
    {
        if (_repository is not { } repo || _selectedFile is not { } primary) return;
        var files = SelectedFiles().Select(f => f.File).ToList();
        if (files.Count == 0) return;
        try
        {
            var patch = await repo.ExportWorkingPatchAsync(files, primary.Staged);
            if (_repository != repo || XamlRoot is null) return;
            if (copy) await ChangesPatchDialog.CopyAsync(patch);
            else await ChangesPatchDialog.SaveAsync(XamlRoot, patch, primary.Staged ? "staged.patch" : "working.patch");
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
    }

    private async void CopyHunkClicked(object sender, RoutedEventArgs e)
    {
        var (hunk, _) = SelectedLines();
        if (_diff?.CanPatch(hunk) != true) return;
        try { await ChangesPatchDialog.CopyAsync(Encoding.UTF8.GetBytes(_diff.BuildPatch(hunk, null, false))); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ImportFileClicked(object sender, RoutedEventArgs e) => await ApplyPatchFromFileAsync();
    private async void ImportClipboardClicked(object sender, RoutedEventArgs e) => await ApplyPatchFromClipboardAsync();
    public Task ApplyPatchFromFileAsync() => ImportAsync(false);
    public Task ApplyPatchFromClipboardAsync() => ImportAsync(true);

    private async Task ImportAsync(bool clipboard)
    {
        if (_repository is not { } repo || XamlRoot is null || _writing || _patchDialogOpen) return;
        _patchDialogOpen = true;
        try
        {
            (byte[] Patch, string Source)? source;
            if (clipboard)
            {
                var bytes = await ChangesPatchDialog.ReadClipboardAsync();
                if (bytes is not { Length: > 0 }) throw new InvalidOperationException(L.Text("剪贴板中没有补丁文本。"));
                source = (bytes, L.Text("剪贴板"));
            }
            else source = await ChangesPatchDialog.PickAsync(XamlRoot);
            if (source is null || _repository != repo) return;
            var dialog = new ChangesPatchDialog(XamlRoot, repo, source.Value.Patch, source.Value.Source);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && _repository == repo)
                await WriteAsync(r => r.ApplyPatchAsync(source.Value.Patch, dialog.Stage));
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
        finally { _patchDialogOpen = false; }
    }

    private async void ChangesKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
        for (var element = e.OriginalSource as DependencyObject; element != null && element != this; element = VisualTreeHelper.GetParent(element))
            if (element is TextBox or RichEditBox or PasswordBox) return;
        switch (e.Key)
        {
            case VirtualKey.V:
                e.Handled = true; await ApplyPatchFromClipboardAsync(); break;
            case VirtualKey.F:
                e.Handled = true; FocusDiffSearch(); break;
            case VirtualKey.Up:
            case VirtualKey.Down:
                if (_diff is not null) { e.Handled = true; JumpHunk(e.Key == VirtualKey.Down ? 1 : -1); }
                break;
        }
    }

    private void PreviousHunkClicked(object sender, RoutedEventArgs e) => JumpHunk(-1);
    private void NextHunkClicked(object sender, RoutedEventArgs e) => JumpHunk(1);
    private void JumpHunk(int direction)
    {
        var rows = Preview.Items.OfType<ChangesPreviewRow>().ToList();
        var headers = rows.Select((r, i) => (r, i)).Where(x => x.r.First.Line?.Kind == DiffKind.Header).ToArray();
        if (headers.Length == 0) return;
        var current = Preview.SelectedItem as ChangesPreviewRow;
        var hunk = current is null ? (direction > 0 ? 0 : headers.Length - 1)
            : Math.Clamp(current.Hunk + direction, 0, headers.Length - 1);
        SelectPreviewRow(headers[hunk].i);
    }

    private void SelectPreviewRow(int i)
    {
        if (i < 0 || i >= Preview.Items.Count) return;
        Preview.SelectedIndex = i;
        Preview.ScrollIntoView(Preview.Items[i], ScrollIntoViewAlignment.Leading);
    }

    public void FocusDiffSearch()
    {
        SearchBar.Visibility = Visibility.Visible;
        DiffQuery.Focus(FocusState.Programmatic);
        DiffQuery.SelectAll();
        UpdateMatches();
    }
    private void FindClicked(object sender, RoutedEventArgs e) => FocusDiffSearch();
    private void CloseSearchClicked(object sender, RoutedEventArgs e) => CloseSearch();
    private void CloseSearch()
    {
        SearchBar.Visibility = Visibility.Collapsed;
        Preview.Focus(FocusState.Programmatic);
    }
    private void DiffQueryChanged(object sender, TextChangedEventArgs e) => UpdateMatches();
    private void UpdateMatches()
    {
        if (!_ready || SearchBar.Visibility != Visibility.Visible) return;
        _matches.Clear();
        _match = 0;
        var query = DiffQuery.Text;
        if (query.Length > 0)
            for (var i = 0; i < Preview.Items.Count; i++)
                if (Preview.Items[i] is ChangesPreviewRow r && (r.First.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    r.Second.Text.Contains(query, StringComparison.OrdinalIgnoreCase))) _matches.Add(i);
        ShowMatch();
    }
    private void NextMatchClicked(object sender, RoutedEventArgs e) => MoveMatch(1);
    private void DiffQueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseSearch(); }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            MoveMatch(InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) ? -1 : 1);
        }
    }
    private void MoveMatch(int direction)
    {
        if (_matches.Count == 0) return;
        _match = (_match + direction + _matches.Count) % _matches.Count;
        ShowMatch();
    }
    private void ShowMatch()
    {
        FindCount.Text = DiffQuery.Text.Length == 0 ? "" : _matches.Count == 0 ? L.Text("0 项") : $"{_match + 1}/{_matches.Count}";
        if (_matches.Count > 0) SelectPreviewRow(_matches[_match]);
    }
}

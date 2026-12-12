using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class DevelopmentActivityPage
{
    private void ConfigureProjectActions(Grid row, MenuFlyout menu, string path, string? above, string? below)
    {
        var settings = window.Settings;
        void Add(string title, Func<Task> action) => menu.Items.Add(Item(title, () => window.RunAsync(title, action)));
        Task MoveAsync(string from, string to, bool after)
        {
            settings.MoveActivityRepository(from, to, after);
            settings.Save();
            DrawChoices();
            ApplyFilters();
            Render();
            return Task.CompletedTask;
        }
        Add(L.Text("编辑名称、颜色和分组"), () => EditProjectAsync(path));
        if (above != null) Add(L.Text("上移"), () => MoveAsync(path, above, false));
        if (below != null) Add(L.Text("下移"), () => MoveAsync(path, below, true));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(L.Text("重新关联目录…"), async () =>
        {
            if (await window.PickFolderAsync() is not string directory) return;
            var repo = await GitRepository.OpenAsync(directory);
            if (Projects.Comparer.Equals(repo.Root, path) || !Projects.ContainsKey(path)) return;
            if (!await window.DialogAsync(L.Text("重新关联目录"), path + "\n→ " + repo.Root + "\n\n" +
                L.Text("保留此项的备注、颜色、分组和勾选状态，不移动任何文件。"), L.Text("重新关联"))) return;
            settings.RelinkActivityRepository(path, repo.Root);
            badges.Remove(path);
            settings.Save();
            DrawChoices();
            await ReloadAsync();
        });
        Add(L.Text("从统计中移除…"), async () =>
        {
            if (!await window.DialogAsync(L.Text("从统计中移除仓库？"), path + "\n\n" +
                L.Text("仅移除统计列表中的记录，保留本地文件、Git 历史和已打开的标签页。可随时重新添加。"), L.Text("移除"))) return;
            settings.RemoveActivityRepository(path);
            badges.Remove(path);
            settings.Save();
            DrawChoices();
            await ReloadAsync();
        });

        row.AllowDrop = true;
        row.BorderThickness = new(0, 1, 0, 1);
        void Reset()
        {
            row.BorderBrush = null;
            row.BorderThickness = new(0, 1, 0, 1);
        }
        row.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(MainWindow.ActivityRepositoryFormat)) return;
            e.Handled = true;
            e.AcceptedOperation = DataPackageOperation.Link;
            bool after = e.GetPosition(row).Y >= row.ActualHeight / 2;
            row.BorderThickness = after ? new(0, 0, 0, 2) : new(0, 2, 0, 0);
            row.BorderBrush = Brush(Green);
            e.DragUIOverride.Caption = after ? L.Text("移到下方") : L.Text("移到上方");
        };
        row.DragLeave += (_, _) => Reset();
        row.Drop += async (_, e) =>
        {
            Reset();
            if (!e.DataView.Contains(MainWindow.ActivityRepositoryFormat)) return;
            bool after = e.GetPosition(row).Y >= row.ActualHeight / 2;
            e.Handled = true;
            e.AcceptedOperation = DataPackageOperation.Link;
            var deferral = e.GetDeferral();
            await window.RunAsync(L.Text("仓库排序"), async () =>
            {
                string? source;
                try { source = await e.DataView.GetDataAsync(MainWindow.ActivityRepositoryFormat) as string; }
                finally { deferral.Complete(); }
                if (source != null && Projects.ContainsKey(source) && !Projects.Comparer.Equals(path, source))
                    await MoveAsync(source, path, after);
            });
        };
    }

    private void ApplyFilters()
    {
        duplicates = 0;
        commits = activity?.Filter(window.Settings.ActivityGroups().SelectMany(g => g.Select(p => p.Key)),
            window.Settings.DeduplicateActivity, authors, out duplicates) ?? [];
        days = commits.ToLookup(c => c.Day);
        totals = commits.CountBy(c => c.Root, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private async void FiltersClicked(object sender, RoutedEventArgs e) => await window.RunAsync(L.Text("统计筛选"), async () =>
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        ReportPeriod[] periods =
        [
            new(L.Text("保持当前日期"), default, default), new(L.Text("今天"), today, today),
            ..ReportPeriod.Presets(today), new(L.Text("今年"), new(today.Year, 1, 1), today)
        ];
        var dates = new ComboBox { Header = L.Text("快捷日期"), ItemsSource = periods.Select(p => p.Title).ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dedup = new CheckBox { Content = L.Text("按完整提交哈希跨仓库去重"), IsChecked = window.Settings.DeduplicateActivity };
        var panel = new StackPanel { Spacing = 8, Width = Math.Clamp(ActualWidth - 125, 190, 412), Margin = new(0, 0, 12, 0) };
        panel.Children.Add(dates);
        panel.Children.Add(dedup);
        var note = Label(L.Text("同一提交只计入列表中最靠前的已选仓库，增删行数也只统计一次。"), 12, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(note);
        var emails = (activity?.Commits ?? []).Select(c => c.AuthorEmail).Concat(authors)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true,
            MaxHeight = 188, ItemsSource = emails };
        if (emails.Length > 0)
        {
            var heading = Row();
            heading.Children.Add(Label(L.Text("作者邮箱（可多选）"), 13, Ink, true));
            var clear = new Button { Content = L.Text("所有作者"), Padding = new(8, 3, 8, 3) };
            clear.Click += (_, _) => list.SelectedItems.Clear();
            heading.Children.Add(clear);
            panel.Children.Add(heading);
            panel.Children.Add(list);
            foreach (string email in emails.Where(authors.Contains)) list.SelectedItems.Add(email);
            panel.Children.Add(Label(L.Text("不勾选时显示所有作者。"), 12, Muted));
        }
        if (!await window.DialogAsync(L.Text("统计筛选"), panel, L.Text("应用"))) return;
        window.Settings.DeduplicateActivity = dedup.IsChecked == true;
        window.Settings.Save();
        authors = list.SelectedItems.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (dates.SelectedIndex > 0)
        {
            var range = periods[dates.SelectedIndex];
            await SetRangeAsync(range.Start, range.End);
        }
        else { ApplyFilters(); Render(); }
    });
}

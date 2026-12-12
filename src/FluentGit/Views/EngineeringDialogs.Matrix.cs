using System.Text;
using System.Text.Json;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class EngineeringDialogs
{
    internal async Task MatrixAsync(GitRepository repo)
    {
        var store = new BuildMatrixStore(ClientSettings.Folder);
        var targets = (await store.TargetsAsync(repo)).ToList();
        var active = new HashSet<MatrixTarget>();
        var profile = store.ProjectFile(repo);
        static string VersionText(string? value) => string.IsNullOrWhiteSpace(value) ? L.Text("未声明版本") : value;
        dialog.Title = L.Text("多目标构建");
        dialog.PrimaryButtonText = "";
        body.Width = Math.Clamp(root.Size.Width - 145, 320, 740);
        dialog.Resources["ContentDialogMaxWidth"] = 820d;

        void Clear()
        {
            fields.Children.Clear();
            ShowResult("");
        }
        Button Command(string label, string glyph, Func<CancellationToken, Task> run, bool accent = false) =>
            Button(label, glyph, async (_, _) => await RunAsync("", run), accent);

        void Targets()
        {
            Clear();
            fields.Children.Add(Wrapped(repo.Root, 13, Ink));
            fields.Children.Add(Wrapped(L.Text("勾选要依次运行的目标。仅在核对程序、参数和归档位置后启动构建。")));
            var actions = Row();
            actions.Children.Add(Button(L.Text("添加目标"), "\uE710", (_, _) => Edit(null, -1)));
            if (File.Exists(profile))
                actions.Children.Add(Command(L.Text("复用工程配置"), "\uE8B7", async token =>
                {
                    var saved = JsonSerializer.Deserialize<EngineeringBuildPlan>(await File.ReadAllBytesAsync(profile, token));
                    if (saved is not { Arguments: not null, Outputs: not null, Executable: not null, Hardware: not null })
                        throw new InvalidDataException(L.Text("构建目标配置无效。"));
                    Edit(new MatrixTarget("Release", saved), -1);
                }));
            actions.Children.Add(Command(L.Text("构建记录"), "\uE81C", async token =>
                History((await store.RecordsAsync(token)).Where(r => string.Equals(r.Root, repo.Root, StringComparison.OrdinalIgnoreCase)).ToArray())));
            fields.Children.Add(actions);

            var check = Command(L.Text("检查所选目标"), "\uE946", async token =>
            {
                var reviews = await store.PrepareAsync(repo, targets.Where(active.Contains).ToArray(), token);
                Review(reviews);
            }, true);
            check.IsEnabled = active.Count > 0;
            foreach (var target in targets)
            {
                var row = H.Grid(H.Star(), H.Auto, H.Auto, H.Auto);
                row.ColumnSpacing = 4;
                var lines = new StackPanel { Spacing = 2 };
                lines.Children.Add(Label(target.Plan.Hardware + "   ·   " + target.Configuration, 14, Ink, true));
                lines.Children.Add(Label(Path.GetFileName(target.Plan.Executable) + "   " + target.ArchiveVersion, 12, Muted));
                var selected = new CheckBox { Content = lines, IsChecked = active.Contains(target),
                    HorizontalAlignment = HorizontalAlignment.Stretch };
                Name(selected, target.Plan.Hardware + " " + target.Configuration);
                selected.Click += (_, _) =>
                {
                    if (selected.IsChecked == true) active.Add(target); else active.Remove(target);
                    check.IsEnabled = active.Count > 0;
                };
                Place(row, selected);
                Place(row, IconButton(L.Text("编辑"), "\uE70F", (_, _) => Edit(target, targets.IndexOf(target))), column: 1);
                Place(row, IconButton(L.Text("复制目标"), "\uE8C8", (_, _) => Edit(target, -1)), column: 2);
                Place(row, IconButton(L.Text("移除"), "\uE74D", (_, _) =>
                {
                    active.Remove(target);
                    targets.Remove(target);
                    Targets();
                }), column: 3);
                fields.Children.Add(H.Card(row));
            }
            var footer = Row();
            footer.Children.Add(check);
            footer.Children.Add(Command(L.Text("保存目标列表"), "\uE74E", async token =>
            {
                await store.SaveTargetsAsync(repo, targets.ToArray(), token);
                ShowResult(L.Text("目标已保存到本机。"));
            }));
            fields.Children.Add(footer);
            fields.Children.Add(Wrapped(L.Text("目标列表仅在点击保存后写入本机，请勿填写密钥。")));
        }

        void Edit(MatrixTarget? current, int index)
        {
            Clear();
            var prior = current?.Plan;
            var hardware = new TextBox { Header = L.Text("硬件型号"), Text = prior?.Hardware ?? "", MaxLength = 128 };
            var configuration = new TextBox { Header = L.Text("构建配置"), Text = current?.Configuration ?? "Release", MaxLength = 128 };
            var pair = H.Grid(H.Star(), H.Star());
            pair.ColumnSpacing = 10;
            Place(pair, hardware);
            Place(pair, configuration, column: 1);
            fields.Children.Add(pair);
            var tool = new TextBox { Header = L.Text("构建程序"), Text = prior?.Executable ?? "" };
            fields.Children.Add(Pick(tool, L.Text("选择本机构建程序"), () => PickFileAsync("matrix-tool", ".exe")));
            var compiler = new TextBox { Header = L.Text("编译器（可选，仅记录文件版本与摘要）"), Text = current?.Compiler ?? "" };
            fields.Children.Add(Pick(compiler, L.Text("选择编译器"), () => PickFileAsync("matrix-compiler", ".exe")));
            fields.Children.Add(Wrapped(L.Text("型号和配置用于标识目标。请在参数中写明构建工具需要的实际选项。")));
            var arguments = LinesBox(L.Text("命令参数（每行一个，路径含空格时也无需引号）"), L.Text("可留空"),
                string.Join("\r\n", prior?.Arguments ?? []));
            fields.Children.Add(arguments);
            var archive = new CheckBox { Content = L.Text("构建成功后自动归档到固件版本库"), IsChecked = current?.ArchiveVersion != null };
            fields.Children.Add(archive);
            var extra = new StackPanel { Spacing = 8, Visibility = archive.IsChecked == true ? Visibility.Visible : Visibility.Collapsed };
            archive.Click += (_, _) => extra.Visibility = archive.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            var version = new TextBox { Header = L.Text("版本标签"), Text = current?.ArchiveVersion ?? "" };
            var paths = LinesBox(L.Text("产物相对路径（每行一个）"), "build/board.bin", string.Join("\r\n", prior?.Outputs ?? []));
            var output = new TextBox { Text = prior?.Destination ?? "" };
            extra.Children.Add(version);
            extra.Children.Add(paths);
            extra.Children.Add(Pick(output, L.Text("选择输出目录"), window.PickFolderAsync));
            fields.Children.Add(extra);
            var buttons = Row();
            buttons.Children.Add(Button(L.Text("应用"), "\uE73E", (_, _) =>
            {
                var plan = new EngineeringBuildPlan(L.Text("多目标构建"), tool.Text.Trim(), LinesOf(arguments), LinesOf(paths),
                    output.Text.Trim(), hardware.Text.Trim());
                var updated = new MatrixTarget(configuration.Text.Trim(), plan,
                    archive.IsChecked == true ? version.Text.Trim() : null, compiler.Text.Trim());
                if (plan.Hardware.Length == 0 || updated.Configuration.Length == 0 || plan.Executable.Length == 0 ||
                    updated.ArchiveVersion == "" || targets.Where((_, i) => i != index).Any(t =>
                        t.Plan.Hardware.Equals(plan.Hardware, StringComparison.OrdinalIgnoreCase) &&
                        t.Configuration.Equals(updated.Configuration, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowResult(L.Text("请填写程序和唯一的型号、配置组合。启用归档后还需填写版本。"));
                    return;
                }
                if (index < 0) targets.Add(updated);
                else { active.Remove(targets[index]); targets[index] = updated; }
                active.Add(updated);
                Targets();
            }, true));
            buttons.Children.Add(Button(L.Text("返回"), "\uE72B", (_, _) => Targets()));
            fields.Children.Add(buttons);
        }

        void Review(MatrixReview[] reviews)
        {
            Clear();
            fields.Children.Add(Wrapped(L.Text("仅运行可信工程与程序。工作目录为当前仓库，构建工具可能执行工程内的脚本。")));
            fields.Children.Add(Wrapped(repo.Root + "   " + reviews[0].Commit, 13, Ink));
            foreach (var item in reviews)
            {
                var plan = new StackPanel { Padding = new(12), Spacing = 5 };
                plan.Children.Add(Label(item.Hardware + "   ·   " + item.Configuration, 14, Green, true));
                plan.Children.Add(Wrapped(item.Tool.File + "   " + VersionText(item.Tool.Version), 13, Ink));
                if (item.Compiler is { } compiler) plan.Children.Add(Wrapped(compiler.File + "   " + VersionText(compiler.Version)));
                plan.Children.Add(Wrapped(JsonSerializer.Serialize(item.Arguments, new JsonSerializerOptions
                    { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), 13, Ink));
                if (item.ArchiveVersion != null)
                    plan.Children.Add(Wrapped(item.ArchiveVersion + "   " + string.Join(", ", item.Outputs) + " → " + item.Destination));
                fields.Children.Add(H.Card(plan));
            }
            var stop = new CheckBox { Content = L.Text("遇到失败后停止"), IsChecked = true };
            fields.Children.Add(stop);
            var buttons = Row();
            buttons.Children.Add(Command(L.Text("确认运行构建"), "\uE768", async token =>
            {
                var log = new StringBuilder();
                int count = 0;
                foreach (var item in reviews)
                {
                    token.ThrowIfCancellationRequested();
                    string caption = $"{++count}/{reviews.Length}   " + item.Hardware + "   ·   " + item.Configuration;
                    ShowResult(caption + "   " + L.Text("正在构建…"));
                    log.AppendLine(caption);
                    bool success = false;
                    try
                    {
                        var result = await store.RunAsync(item, token);
                        success = result.Command.ExitCode == 0 && result.ArchiveError == null;
                        log.AppendLine(success ? L.Text("构建完成。") :
                            result.ArchiveError ?? L.Format($"构建失败，退出码 {result.Command.ExitCode}。未归档产物。"));
                        if (result.Package is { } package)
                        {
                            log.AppendLine(package.DirectoryPath);
                            await catalog.ImportAsync(repo, package.DirectoryPath, token);
                        }
                        string output = result.Command.Output + "\n" + result.Command.Error;
                        if (output.Trim().Length > 0) log.AppendLine(output.Length > 4096 ? output[^4096..] : output);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        success = false;
                        log.AppendLine(error.Message);
                    }
                    if (!success && stop.IsChecked == true) break;
                }
                Targets();
                ShowResult(log.ToString());
            }, true));
            buttons.Children.Add(Button(L.Text("返回"), "\uE72B", (_, _) => Targets()));
            fields.Children.Add(buttons);
        }

        void History(MatrixBuildRecord[] records)
        {
            Clear();
            fields.Children.Add(Button(L.Text("返回"), "\uE72B", (_, _) => Targets()));
            if (records.Length == 0) { fields.Children.Add(Wrapped(L.Text("本仓库还没有构建记录。"))); return; }
            var list = new ListView
            {
                MaxHeight = 185,
                ItemsSource = records.Select(r => r.Started.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") + "   " + r.Hardware +
                    "   " + r.Configuration + "   " + (r.Success ? L.Text("完成") : L.Text("失败"))).ToArray()
            };
            Name(list, L.Text("构建记录"));
            var detail = LinesBox(L.Text("工具链与构建参数"), "");
            detail.IsReadOnly = true;
            detail.TextWrapping = TextWrapping.Wrap;
            detail.MaxHeight = 280;
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex < 0) return;
                var item = records[list.SelectedIndex];
                detail.Text = string.Join("\r\n", new[]
                {
                    item.Commit + "   " + L.Format($"{item.LocalChanges} 项本机改动"), item.Tool + "   " + VersionText(item.ToolVersion),
                    "SHA256   " + item.ToolSha256, item.Compiler == null ? "" : item.Compiler + "   " + VersionText(item.CompilerVersion),
                    item.CompilerSha256 == null ? "" : "SHA256   " + item.CompilerSha256, item.Platform,
                    string.Join("\r\n", item.Arguments), item.DurationMs + " ms   ·   " + L.Text("退出码") + " " + (item.ExitCode?.ToString() ?? "—"),
                    item.Version, item.PackageDirectory
                }.Where(line => !string.IsNullOrWhiteSpace(line)));
            };
            fields.Children.Add(list);
            fields.Children.Add(detail);
            list.SelectedIndex = 0;
        }

        Targets();
        await dialog.ShowAsync();
    }
}

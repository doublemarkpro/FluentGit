using System.Text.Json;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class EngineeringDialogs
{
    private static async Task SavePlanAsync(string path, EngineeringBuildPlan plan, CancellationToken token)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = Path.Combine(dir.FullName, Path.GetRandomFileName());
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(plan), token);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal async Task BuildAsync(GitRepository repo)
    {
        var store = new BuildMatrixStore(ClientSettings.Folder);
        var profile = store.ProjectFile(repo);
        EngineeringBuildPlan? saved = null;
        if (File.Exists(profile))
        {
            try
            {
                var plan = JsonSerializer.Deserialize<EngineeringBuildPlan>(await File.ReadAllBytesAsync(profile));
                if (plan is { Executable: not null, Arguments: not null, Outputs: not null, Destination: not null, Hardware: not null })
                    saved = plan;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { ShowResult(e.Message); }
        }

        var examples = new Dictionary<string, string>
        {
            ["CMake"] = "--build\r\nbuild\r\n--config\r\nRelease",
            ["IAR · IarBuild.exe"] = "Board.ewp\r\n-build\r\nRelease",
            ["Keil · UV4.exe"] = "-r\r\nBoard.uvprojx\r\n-t\r\nRelease",
            ["TI CCS · eclipsec.exe"] = "-noSplash\r\n-data\r\nC:\\CCSWorkspace\r\n-application\r\ncom.ti.ccstudio.apps.projectBuild\r\n-ccs.projects\r\nBoard",
            [L.Text("自定义程序")] = ""
        };
        string tool = saved == null ? examples.Keys.First() : saved.Tool != null && examples.ContainsKey(saved.Tool)
            ? saved.Tool : examples.Keys.Last();
        var choice = new ComboBox { ItemsSource = examples.Keys.ToArray(), SelectedItem = tool, HorizontalAlignment = HorizontalAlignment.Stretch };
        Name(choice, L.Text("构建工具"));
        var program = new TextBox { Text = saved?.Executable ?? "" };
        var arguments = LinesBox(L.Text("命令参数（每行一个，路径含空格时也无需引号）"),
            L.Text("可留空"), saved == null ? examples[tool] : string.Join("\r\n", saved.Arguments));
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedItem is not string next) return;
            if (arguments.Text.Length == 0 || arguments.Text.ReplaceLineEndings() == examples[tool].ReplaceLineEndings())
                arguments.Text = examples[next];
            tool = next;
        };
        var paths = LinesBox(L.Text("产物相对路径（每行一个）"), "build/board.bin\r\nbuild/board.map",
            saved == null ? "" : string.Join("\r\n", saved.Outputs));
        var version = new TextBox { Header = L.Text("版本标签"), PlaceholderText = "v1.0.0", MaxLength = 160 };
        var target = new TextBox { Header = L.Text("硬件型号（可选）"), Text = saved?.Hardware ?? "", MaxLength = 160 };
        var output = new TextBox { Text = saved?.Destination ?? "" };
        var remember = new CheckBox { Content = L.Text("在本机记住此工程的配置（请勿填写密钥）"), IsChecked = saved != null };
        var archive = new CheckBox { Content = L.Text("构建成功后自动归档到固件版本库") };
        var options = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var pair = new Grid { ColumnSpacing = 8 };
        pair.ColumnDefinitions.Add(StarCol()); pair.ColumnDefinitions.Add(StarCol());
        Place(pair, version); Place(pair, target, column: 1);
        options.Children.Add(pair);
        options.Children.Add(paths);
        options.Children.Add(Pick(output, L.Text("选择输出目录"), window.PickFolderAsync));
        options.Children.Add(Wrapped(L.Text("归档要求构建前后工作区干净、提交不变、每份产物均已更新。请自行核对产物来源。")));
        archive.Checked += (_, _) =>
        {
            options.Visibility = Visibility.Visible;
            options.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        };
        archive.Unchecked += (_, _) => options.Visibility = Visibility.Collapsed;
        var log = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220,
            FontFamily = CodeTypeface.FileTree.Family, FontSize = CodeTypeface.FileTree.Size,
            Visibility = Visibility.Collapsed
        };
        Name(log, L.Text("构建日志"));
        fields.Children.Add(Wrapped(L.Text("仅运行可信工程与程序。工作目录为当前仓库，构建工具可能执行工程内的脚本。")));
        fields.Children.Add(Wrapped(repo.Root, 12, Ink));
        fields.Children.Add(choice);
        fields.Children.Add(Pick(program, L.Text("选择本机构建程序"), () => PickFileAsync("engineering-tool", ".exe")));
        fields.Children.Add(arguments);
        fields.Children.Add(archive);
        fields.Children.Add(options);
        fields.Children.Add(remember);
        fields.Children.Add(log);
        dialog.Title = L.Text("工程构建");
        dialog.PrimaryButtonText = L.Text("运行构建");
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await RunAsync(L.Text("正在构建…"), async token =>
            {
                log.Visibility = Visibility.Collapsed;
                var plan = new EngineeringBuildPlan(tool, program.Text.Trim(), LinesOf(arguments), LinesOf(paths),
                    output.Text.Trim(), target.Text.Trim());
                if (remember.IsChecked == true && BuildMatrixStore.Sensitive(plan.Arguments))
                    throw new InvalidOperationException(L.Text("参数疑似包含密钥，未保存目标配置。"));
                if (remember.IsChecked == true) await SavePlanAsync(profile, plan, token);
                else if (File.Exists(profile)) File.Delete(profile);
                var review = await store.PrepareAsync(repo,
                    [new MatrixTarget(L.Text("工程构建"), plan, archive.IsChecked == true ? version.Text.Trim() : null)], token);
                var result = await store.RunAsync(review[0], token);
                var text = string.Join("\n", new[] { result.Command.Output.Trim(), result.Command.Error.Trim() }.Where(s => s.Length > 0));
                if (text.Length > 0)
                {
                    log.Text = text.Length > 64000 ? text[^64000..] : text;
                    log.Visibility = Visibility.Visible;
                }
                if (result.Command.ExitCode != 0)
                {
                    ShowResult(L.Format($"构建失败，退出码 {result.Command.ExitCode}。未归档产物。"));
                    return;
                }
                if (result.Package is not { } package)
                {
                    ShowResult(result.ArchiveError == null ? L.Text("构建完成。") :
                        L.Text("构建完成，未归档产物。") + " " + result.ArchiveError);
                    return;
                }
                string summary = L.Text("构建与归档完成。") + "\n" + package.DirectoryPath;
                try { await catalog.ImportAsync(repo, package.DirectoryPath, token); }
                catch (Exception ex) { summary += "\n" + L.Text("未能加入固件版本库。") + " " + ex.Message; }
                ShowResult(summary, package.DirectoryPath);
            });
        };
        await dialog.ShowAsync();
    }
}

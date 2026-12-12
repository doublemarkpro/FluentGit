using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private async Task SyncAsync(RepositorySnapshot snapshot, string target)
    {
        bool switchMode = false;
        await mutate(L.Text("同步版本"), async () =>
        {
            if (Blocked(snapshot))
            {
                switchMode = await window.DialogAsync(L.Text("当前无法同步"),
                    L.Text("请先在专业模式中处理未完成的操作、解决冲突，或切换到本地分支。"), L.Text("切换到专业模式"));
                return;
            }
            SimpleSyncPlan? result = null;
            await window.NetworkAsync(L.Text("检查远程"), async token =>
                result = await repo.PlanSyncAsync(snapshot, target, token));
            if (result is not { } plan) return;
            var review = plan.Review;
            var panel = DialogBody(review.Branch + "   ↔   " + review.Remote + "/" + review.Destination);
            var (hint, primary) = plan.Advice switch
            {
                SyncAdvice.Receive => (L.Text("只有远程有新版本。接收将更新当前目录，不会上传文件。"), L.Text("接收版本")),
                SyncAdvice.Upload => (review.NewRemoteBranch
                    ? L.Text("远程还没有这个分支。上传将创建分支，下一步可核对上传地址。")
                    : L.Text("只有本机有新版本。下一步可核对上传地址和版本。"), L.Text("核对上传")),
                SyncAdvice.Integrate => (plan.Unrelated
                    ? L.Text("没有找到共同版本。请核对远程地址，切勿覆盖对方的版本。")
                    : L.Text("两边都有新版本。为保留双方的改动，请在专业模式中检查并合并。"), L.Text("切换到专业模式")),
                SyncAdvice.ReviewLocal => (review.Incoming.Count > 0
                    ? L.Text("请先保存或处理本机改动，再接收远程版本。")
                    : L.Text("本机还有未保存的改动，保存为版本后才能上传。"), L.Text("查看本次改动")),
                SyncAdvice.NoVersions => (L.Text("暂无版本，请先在本机保存。"), L.Text("查看本次改动")),
                _ => (L.Text("本机和远程版本一致"), L.Text("查看版本记录"))
            };
            panel.Children.Add(new Border { Background = Brush(Tint), CornerRadius = new(6), Child = Hint(hint) });
            panel.Children.Add(Label(L.Format($"待接收 {review.Incoming.Count}  ·  待上传 {review.Outgoing.Count}  ·  未保存 {plan.Unsaved.Count}"), 13, Ink, true));
            if (plan.Overlap.Count > 0)
                panel.Children.Add(Hint(L.Format($"双方涉及 {plan.Overlap.Count} 个相同路径，请重点核对。")));
            if (review.Upload != null && plan.Unsaved.Count > 0)
                panel.Children.Add(Hint(L.Text("这次只上传已保存的版本，未保存的改动会留在本机。")));

            var sections = new Dictionary<string, IEnumerable<string>>();
            if (plan.Overlap.Count > 0) sections[L.Text("双方涉及的路径")] = plan.Overlap;
            if (plan.Unsaved.Count > 0) sections[L.Text("未保存的文件")] = plan.Unsaved;
            void AddSide(string title, IReadOnlyList<SimpleVersion> versions, IReadOnlyList<CommitFile> files)
            {
                if (versions.Count == 0) return;
                sections[title + "  ·  " + L.Text("版本记录")] = versions.Select(v => v.Hash[..9] + "   " + v.Subject);
                if (files.Count > 0) sections[title + "  ·  " + L.Format($"{files.Count} 个文件")] = files.Select(FileSummary);
            }
            AddSide(L.Text("待接收"), review.Incoming, plan.ToReceive);
            AddSide(L.Text("待上传"), review.Outgoing, plan.ToSend);
            if (sections.Count > 0)
            {
                var view = new ComboBox { ItemsSource = sections.Keys.ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                Chrome.Name(view, L.Text("检查同步内容"));
                var list = SummaryList(sections.First().Value);
                list.MaxHeight = 184;
                view.SelectionChanged += (_, _) =>
                {
                    if (view.SelectedItem is string key) list.ItemsSource = sections[key].ToArray();
                };
                panel.Children.Add(view);
                panel.Children.Add(list);
            }

            bool alternative = plan.Advice is SyncAdvice.Upload or SyncAdvice.Integrate or SyncAdvice.Receive;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("智能同步向导"), Content = panel,
                PrimaryButtonText = primary, CloseButtonText = L.Text("取消"),
                SecondaryButtonText = !alternative ? "" : plan.Unsaved.Count > 0 ? L.Text("查看本次改动") : L.Text("查看版本记录")
            };
            var action = await dialog.ShowAsync();
            if (action == ContentDialogResult.None) return;
            if (action == ContentDialogResult.Secondary)
            {
                tab = plan.Unsaved.Count > 0 ? "changes" : "history";
                return;
            }
            switch (plan.Advice)
            {
                case SyncAdvice.Receive:
                    await window.NetworkAsync(L.Text("接收版本"), token => repo.ReceiveVersionsAsync(review, token));
                    selectedVersion = null;
                    receipt = L.Format($"已接收 {review.Incoming.Count} 个版本");
                    tab = "history";
                    break;
                case SyncAdvice.Upload:
                    await ConfirmUploadAsync(review.Upload!);
                    break;
                case SyncAdvice.Integrate:
                    switchMode = true;
                    break;
                case SyncAdvice.Current:
                    receipt = hint;
                    tab = "history";
                    break;
                default:
                    tab = "changes";
                    break;
            }
        });
        if (switchMode) await professional();
    }

    private static string FileSummary(CommitFile file)
    {
        var action = file.Status[0] switch
        {
            'A' => L.Text("新增"),
            'D' => L.Text("删除"),
            'R' => L.Text("重命名"),
            _ => L.Text("修改")
        };
        return action + "   " + (file.OriginalPath == null ? "" : file.OriginalPath + " → ") + file.Path;
    }
}

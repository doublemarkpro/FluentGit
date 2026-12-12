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

            SimpleSyncReview? result = null;
            await window.NetworkAsync(L.Text("检查远程"), async token =>
                result = await repo.CheckSyncAsync(snapshot, target, token));
            if (result is not { } review) return;
            if (review.Upload is { } upload)
            {
                await ConfirmUploadAsync(upload);
                return;
            }

            var panel = DialogBody(review.Remote + "/" + review.Destination + "   →   " + review.Branch);
            if (review.Incoming.Count == 0)
            {
                receipt = snapshot.HasHead ? L.Text("本机和远程版本一致") : L.Text("暂无版本，请先在本机保存。");
                tab = snapshot.HasHead ? "history" : "changes";
                if (!snapshot.HasHead)
                    await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                        Title = L.Text("同步版本"), Content = receipt, CloseButtonText = L.Text("关闭") }.ShowAsync();
                return;
            }

            void AddList(string label, IReadOnlyList<SimpleVersion> versions)
            {
                panel.Children.Add(Label(label + "  ·  " + versions.Count, 14, Ink, true));
                var list = SummaryList(versions.Select(v => v.Hash[..9] + "   " + v.Subject));
                list.MaxHeight = review.Diverged ? 120 : 224;
                panel.Children.Add(list);
            }
            AddList(L.Text("待接收"), review.Incoming);
            if (review.Diverged)
            {
                AddList(L.Text("待上传"), review.Outgoing);
                panel.Children.Add(Hint(L.Text("两边都有新版本。为保留双方的改动，请在专业模式中检查并合并。")));
                switchMode = await window.DialogAsync(L.Text("版本已分叉"), panel, L.Text("切换到专业模式"));
            }
            else if (review.Dirty)
            {
                panel.Children.Add(Hint(L.Text("请先保存或处理本机改动，再接收远程版本。")));
                if (await window.DialogAsync(L.Text("还有本机改动"), panel, L.Text("查看本次改动")))
                    tab = "changes";
            }
            else
            {
                panel.Children.Add(Hint(L.Text("接收后，当前目录将更新到上面列出的最新版本。不会上传任何文件。")));
                if (!await window.DialogAsync(L.Text("接收远程版本"), panel, L.Text("接收版本"))) return;
                await window.NetworkAsync(L.Text("接收版本"), token => repo.ReceiveVersionsAsync(review, token));
                selectedVersion = null;
                receipt = L.Format($"已接收 {review.Incoming.Count} 个版本");
                tab = "history";
            }
        });
        if (switchMode) await professional();
    }
}

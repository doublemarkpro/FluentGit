using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace FluentGit;

internal sealed partial class RepositoryPage
{
    internal Task SettingsAsync() => window.RunAsync(L.Text("仓库设置"), async () =>
    {
        var identity = await Repository.IdentityAsync(); var oldKey = await Repository.SigningKeyAsync();
        var oldSigned = (await Repository.SigningAsync()).ToLowerInvariant() is "true" or "yes" or "on" or "1";
        var name = new TextBox { Header = L.Text("提交者姓名"), Text = identity.Name }; var mail = new TextBox { Header = L.Text("提交者邮箱"), Text = identity.Email };
        var sign = new CheckBox { Content = L.Text("为提交签名"), IsChecked = oldSigned }; var key = new TextBox { Header = L.Text("签名密钥 ID"), Text = oldKey };
        var ssh = Chrome.Label(string.IsNullOrEmpty(await Repository.SshCommandAsync()) ? L.Text("使用默认 SSH 配置") : L.Text("已配置 SSH 命令"), 12, Chrome.Muted);
        string? newIdentity = null;
        var pick = Chrome.Button(L.Text("选择 SSH 密钥…"), "\uE8D7", async (_, _) =>
        {
            var picker = new FileOpenPicker(window.AppWindow.Id) { SettingsIdentifier = "ssh-identity" };
            try { if (await picker.PickSingleFileAsync() is { } f) { newIdentity = f.Path; ssh.Text = f.Path; } }
            catch (Exception ex) { ssh.Text = ex.Message; }
        });
        var clear = Chrome.Button(L.Text("恢复默认 SSH"), "\uE72C", (_, _) => { newIdentity = ""; ssh.Text = L.Text("保存后使用默认 SSH 配置"); });
        var buttons = Chrome.Row(); buttons.Children.Add(pick); buttons.Children.Add(clear);
        var fields = new StackPanel { Spacing = 9, MinWidth = 330 };
        foreach (var e in new Microsoft.UI.Xaml.FrameworkElement[] { name, mail, sign, key, buttons, ssh }) fields.Children.Add(e);
        if (!await window.DialogAsync(L.Text("当前仓库设置"), new ScrollViewer { Content = fields, MaxHeight = 430 }, L.Text("保存"))) return;
        await MutateAsync(L.Text("保存仓库设置"), async () =>
        {
            if (name.Text != identity.Name || mail.Text != identity.Email) await Repository.SetIdentityAsync(name.Text.Trim(), mail.Text.Trim());
            if (key.Text != oldKey) await Repository.SetSigningKeyAsync(key.Text.Trim());
            if ((sign.IsChecked == true) != oldSigned) await Repository.SetSigningAsync(sign.IsChecked == true);
            if (newIdentity != null) await Repository.SetSshIdentityAsync(newIdentity);
        });
    });
}

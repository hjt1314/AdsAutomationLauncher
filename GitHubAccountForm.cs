using System.Diagnostics;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

public sealed class GitHubAccountForm : Form
{
    private readonly GitHubAccountStore _store;
    private readonly ListBox _accounts = new() { Dock = DockStyle.Fill };
    private readonly TextBox _clientId = new() { PlaceholderText = "GitHub App 的 Client ID（不是 App ID 或 Client Secret）" };
    private readonly TextBox _status = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
    private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Fill, AutoSize = true };
    private CancellationTokenSource? _authorization;
    private bool _closeRequested;

    public GitHubAccountForm(GitHubAccountStore? store = null)
    {
        _store = store ?? new();
        GitHubUi.Setup(this, "GitHub 授权", new Size(760, 510));
        var table = GitHubUi.Table();
        GitHubUi.Row(table, "准备工作", new Label { AutoSize = true, Text = "创建 GitHub App，启用 Device flow；授予 Actions 读写、Contents 只读权限，\n并安装到要发布的仓库。登录时只在 github.com 输入授权码。" });
        GitHubUi.Row(table, "Client ID", _clientId);
        GitHubUi.Row(table, "已授权账号", _accounts, 130);
        GitHubUi.Row(table, "", _buttons);
        var authorize = GitHubUi.Button("请求 GitHub 授权", async () => await AuthorizeAsync());
        var forget = GitHubUi.Button("移除本地授权", () =>
        {
            if (_accounts.SelectedItem is not GitHubAccount account) return;
            if (MessageBox.Show(this, "移除后相关服务需重新选择授权账号。此操作不会撤销 GitHub 网站上的授权。继续？", "移除本地授权", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { _store.Forget(account.Id); Reload(); }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        });
        var cancel = GitHubUi.Button("取消授权", () => _authorization?.Cancel());
        _buttons.Controls.AddRange(new Control[] { authorize, forget });
        GitHubUi.Row(table, "授权状态", _status, 140);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 3, 12, 3) };
        bottom.Controls.Add(cancel);
        Controls.Add(table);
        Controls.Add(bottom);
        _accounts.SelectedIndexChanged += (_, _) =>
        {
            if (_accounts.SelectedItem is GitHubAccount account)
            {
                _clientId.Text = account.ClientId;
                if (_authorization == null) _status.Text = "账号：" + account.Login + "\r\n有效期：" + (account.ExpiresAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "以 GitHub 授权状态为准") + "\r\n到期后使用原 Client ID 重新授权，可保留服务绑定。";
            }
        };
        Shown += (_, _) => { try { Reload(); } catch (Exception ex) { GitHubUi.Error(this, ex); } };
        FormClosing += (_, e) => { if (_authorization != null) { _closeRequested = true; _authorization.Cancel(); e.Cancel = true; } };
    }
    private void Reload()
    {
        _accounts.Items.Clear();
        _accounts.Items.AddRange(_store.Load().Cast<object>().ToArray());
        if (_accounts.Items.Count > 0) _accounts.SelectedIndex = 0;
    }
    private async Task AuthorizeAsync()
    {
        if (_authorization != null) return;
        using var cancel = new CancellationTokenSource();
        _authorization = cancel;
        _buttons.Enabled = _clientId.Enabled = _accounts.Enabled = false;
        try
        {
            var clientId = _clientId.Text.Trim();
            using var api = new GitHubApiClient();
            var code = await api.StartAuthorizationAsync(clientId, cancel.Token);
            _status.Text = $"请在 https://github.com/login/device 输入授权码：\r\n\r\n{code.UserCode}\r\n\r\n请核对网站显示的 App 名称与权限；有效期 {code.ExpiresIn / 60} 分钟。";
            GitHubUi.Open("https://github.com/login/device");
            var token = await api.WaitAuthorizationAsync(clientId, code, cancel.Token);
            var login = await api.LoginAsync(token.AccessToken, cancel.Token);
            var saved = _store.Save(login, clientId, token.AccessToken, token.ExpiresIn.HasValue ? DateTimeOffset.UtcNow.AddSeconds(token.ExpiresIn.Value) : null);
            Reload();
            _status.Text = $"已授权：{saved.Login}\r\n凭据已按当前 Windows 用户加密。可在服务配置中选择此账号。\r\n授权过期后需重新授权；本机不保存刷新令牌。";
        }
        catch (OperationCanceledException) { _status.Text = "授权已取消或请求超时，可重新发起。"; }
        catch (Exception ex) { _status.Text = "授权未完成。"; GitHubUi.Error(this, ex); }
        finally { _authorization = null; _buttons.Enabled = _clientId.Enabled = _accounts.Enabled = true; if (_closeRequested) Close(); }
    }
}

internal static class GitHubUi
{
    public static void Setup(Form form, string title, Size size)
    {
        form.Text = title; form.Font = new Font("Microsoft YaHei UI", 9F); form.ClientSize = size;
        form.MinimumSize = new Size(size.Width - 40, size.Height - 40); form.StartPosition = FormStartPosition.CenterParent;
        form.ShowInTaskbar = false; form.MinimizeBox = false;
    }
    public static TableLayoutPanel Table()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), AutoScroll = true, ColumnCount = 2 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return table;
    }
    public static void Row(TableLayoutPanel table, string title, Control control, int height = 0)
    {
        var row = table.RowCount++; table.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 9, 3, 9) }, 0, row);
        control.Dock = DockStyle.Fill; control.Margin = new Padding(3, 6, 3, 6); table.Controls.Add(control, 1, row);
    }
    public static Button Button(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(90, 32) }; button.Click += (_, _) => action(); return button;
    }
    public static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    public static void Error(IWin32Window owner, Exception ex) => MessageBox.Show(owner,
        ex is System.Net.Http.HttpRequestException ? "GitHub 网络请求失败，请检查网络后重试只读查询。" : ex is OperationCanceledException ? "操作已取消或超时。" : ex is System.Text.Json.JsonException ? "JSON 格式或 GitHub 响应格式无效，请检查配置。" : ex.Message,
        "GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}

using System.Diagnostics;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

public sealed class GitHubAccountForm : Form
{
    private readonly GitHubAccountStore _store;
    private readonly GitHubAppSettingsStore _appSettings;
    private readonly ListBox _accounts = new() { Dock = DockStyle.Fill };
    private readonly TextBox _clientId = new() { PlaceholderText = "GitHub App 的 Client ID（不是 App ID 或 Client Secret）" };
    private readonly TextBox _status = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
    private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Fill, AutoSize = true };
    private CancellationTokenSource? _authorization;
    private bool _closeRequested;

    public GitHubAccountForm(GitHubAccountStore? store = null, GitHubAppSettingsStore? appSettings = null)
    {
        _store = store ?? new();
        _appSettings = appSettings ?? new();
        GitHubUi.Setup(this, "GitHub 授权", new Size(760, 510));
        var table = GitHubUi.Table();
        GitHubUi.Row(table, "准备工作", new Label { AutoSize = true, Text = "自用：首次配置自己的 GitHub App，之后点击网页授权，在浏览器同意即可。\nApp 需有 Actions 读写、Contents 只读权限，并安装到所需仓库；无需域名。" });
        GitHubUi.Row(table, "Client ID", _clientId);
        GitHubUi.Row(table, "已授权账号", _accounts, 130);
        GitHubUi.Row(table, "", _buttons);
        var authorize = GitHubUi.Button("GitHub 网页授权", async () => await AuthorizeInBrowserAsync());
        var configure = GitHubUi.Button("首次配置 / 更换 App", () => ConfigureApp());
        var device = GitHubUi.Button("设备码授权（备用）", async () => await AuthorizeAsync());
        var forget = GitHubUi.Button("移除本地授权", () =>
        {
            if (_accounts.SelectedItem is not GitHubAccount account) return;
            if (MessageBox.Show(this, "移除后相关服务需重新选择授权账号。此操作不会撤销 GitHub 网站上的授权。继续？", "移除本地授权", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { _store.Forget(account.Id); Reload(); }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        });
        var cancel = GitHubUi.Button("取消授权", () => _authorization?.Cancel());
        _buttons.Controls.AddRange(new Control[] { authorize, configure, device, forget });
        GitHubUi.Row(table, "授权状态", _status, 140);
        table.AutoScroll = false;
        table.RowStyles[table.RowStyles.Count - 1].SizeType = SizeType.Percent;
        table.RowStyles[table.RowStyles.Count - 1].Height = 100;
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
        Shown += (_, _) =>
        {
            try { Reload(); if (string.IsNullOrWhiteSpace(_clientId.Text)) _clientId.Text = _appSettings.Load().ClientId; }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        };
        FormClosing += (_, e) => { if (_authorization != null) { _closeRequested = true; _authorization.Cancel(); e.Cancel = true; } };
    }
    private void Reload(string? selectedId = null)
    {
        selectedId ??= (_accounts.SelectedItem as GitHubAccount)?.Id;
        _accounts.Items.Clear();
        _accounts.Items.AddRange(_store.Load().Cast<object>().ToArray());
        if (_accounts.Items.Count > 0) _accounts.SelectedItem = _accounts.Items.Cast<GitHubAccount>().FirstOrDefault(a => a.Id == selectedId) ?? _accounts.Items[0];
    }
    private bool ConfigureApp()
    {
        try
        {
            using var form = new GitHubAppSettingsForm(_appSettings, _clientId.Text.Trim());
            if (form.ShowDialog(this) != DialogResult.OK) return false;
            if (form.Result == null) { _status.Text = "已清除该 App 的本机配置；已授权账号仍保留。"; return false; }
            _clientId.Text = form.Result.ClientId;
            _status.Text = "App 配置已加密保存。请确认 GitHub App 中的 Callback URL 为：\r\n" + form.Result.CallbackUrl + "\r\n然后点击 GitHub 网页授权。";
            return true;
        }
        catch (Exception ex) { GitHubUi.Error(this, ex); return false; }
    }
    private async Task AuthorizeInBrowserAsync()
    {
        if (_authorization != null) return;
        using var cancel = new CancellationTokenSource();
        try
        {
            if (string.IsNullOrWhiteSpace(_appSettings.Load(_clientId.Text.Trim()).ProtectedClientSecret) && !ConfigureApp()) return;
            var settings = _appSettings.Load(_clientId.Text.Trim());
            var secret = _appSettings.Secret(settings.ClientId);
            _authorization = cancel;
            _buttons.Enabled = _clientId.Enabled = _accounts.Enabled = false;
            _status.Text = "正在打开 GitHub 网页，请登录并核对 App 后同意授权。\r\n无需输入设备码，授权后自动返回本机。\r\n等待时限 5 分钟；本机回调：" + settings.CallbackUrl;
            using var api = new GitHubApiClient();
            var token = await GitHubLoopbackAuthorization.AuthorizeAsync(settings, secret, api, GitHubUi.Open, cancel.Token);
            var login = await api.LoginAsync(token.AccessToken, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            var saved = _store.Save(login, settings.ClientId, token.AccessToken, token.ExpiresIn.HasValue ? DateTimeOffset.UtcNow.AddSeconds(token.ExpiresIn.Value) : null);
            Reload(saved.Id);
            _status.Text = $"网页授权完成：{saved.Login}\r\n令牌已按当前 Windows 用户加密，本机回调已关闭。\r\n原 Client ID 下的服务绑定可继续使用；授权过期后再次点击网页授权。";
        }
        catch (OperationCanceledException) { _status.Text = "授权已取消或请求超时，本机回调已关闭。"; }
        catch (Exception ex) { _status.Text = "网页授权未完成，本机回调已关闭。"; GitHubUi.Error(this, ex); }
        finally { _authorization = null; _buttons.Enabled = _clientId.Enabled = _accounts.Enabled = true; if (_closeRequested) Close(); }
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
            Reload(saved.Id);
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

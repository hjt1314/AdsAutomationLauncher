using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

public sealed class GitHubAppSettingsForm : Form
{
    private readonly GitHubAppSettingsStore _store;
    private readonly TextBox _clientId = new();
    private readonly TextBox _secret = new() { UseSystemPasswordChar = true, PlaceholderText = "首次填写；已保存的同一 App 留空则保留原密钥" };
    private readonly NumericUpDown _port = new() { Minimum = 1024, Maximum = 65535, Value = 43821 };
    private readonly TextBox _callback = new() { ReadOnly = true };
    public GitHubAppSettings? Result { get; private set; }

    public GitHubAppSettingsForm(GitHubAppSettingsStore store, string? clientId = null)
    {
        _store = store;
        GitHubUi.Setup(this, "自用 GitHub App · 首次配置", new Size(790, 410));
        var settings = store.Load(string.IsNullOrWhiteSpace(clientId) ? null : clientId);
        var table = GitHubUi.Table();
        GitHubUi.Row(table, "用途", new Label { AutoSize = true, Text = "填写你自己的 GitHub App 信息，只需配置一次。\n在 GitHub App 设置中将下方地址登记为 Callback URL，并将 App 安装到所需仓库。" });
        GitHubUi.Row(table, "Client ID", _clientId);
        GitHubUi.Row(table, "Client Secret", _secret);
        GitHubUi.Row(table, "本机回调端口", _port);
        GitHubUi.Row(table, "Callback URL", _callback);
        GitHubUi.Row(table, "", GitHubUi.Button("复制回调地址", () => { try { Clipboard.SetText(_callback.Text); } catch (Exception ex) { GitHubUi.Error(this, ex); } }));
        GitHubUi.Row(table, "保存说明", new Label { AutoSize = true, Text = "密钥按当前 Windows 用户加密保存，不随服务导出，也不打包进 EXE。\n修改端口后需同步修改 GitHub 的 Callback URL；网页授权不要求启用 Device flow。" });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 3, 12, 3) };
        buttons.Controls.Add(GitHubUi.Button("保存配置", () =>
        {
            try { Result = _store.Save(_clientId.Text, _secret.Text, (int)_port.Value); DialogResult = DialogResult.OK; }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        buttons.Controls.Add(GitHubUi.Button("清除该 App 配置", () =>
        {
            if (MessageBox.Show(this, "仅清除当前 Client ID 的本机 App 密钥和设置，保留已授权账号。不会撤销 GitHub 网站上的密钥。继续？", "清除 App 配置", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { _store.Forget(_clientId.Text.Trim()); _secret.Clear(); DialogResult = DialogResult.OK; }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        var cancel = new Button { Text = "取消", AutoSize = true, Height = 32, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(cancel); CancelButton = cancel;
        Controls.Add(table); Controls.Add(buttons);
        _clientId.Text = settings.ClientId; _port.Value = Math.Clamp(settings.CallbackPort, 1024, 65535);
        void UpdateCallback() => _callback.Text = new GitHubAppSettings(CallbackPort: (int)_port.Value).CallbackUrl;
        _port.ValueChanged += (_, _) => UpdateCallback(); UpdateCallback();
        _clientId.TextChanged += (_, _) => _secret.Clear();
        FormClosed += (_, _) => _secret.Clear();
    }
}

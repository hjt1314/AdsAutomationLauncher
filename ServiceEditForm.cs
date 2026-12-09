using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>本机服务设置与前后端远程发布配置，保存前不改变原配置对象。</summary>
public class ServiceEditForm : Form
{
    private readonly ServiceConfig _source;
    private GitHubPublishSettings _gitHub;
    private RemotePublishSettings _connectionBaseline;
    private readonly bool _connectionOnly;
    private readonly SftpProfileStore _profileStore;
    private readonly Action<ServiceConfig>? _saveConnection;
    private readonly ComboBox _profileBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = 580 };
    private bool _applyingProfile;
    private readonly TextBox _nameBox = new();
    private readonly ComboBox _kindBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _dirBox = new();
    private readonly TextBox _commandBox = new();
    private readonly TextBox _localSrcBox = new();
    private readonly TextBox _projectBox = new();
    private readonly TextBox _skipBox = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    private readonly CheckBox _defaultSkipCheck = new() { AutoSize = true };
    private readonly TextBox _publishDirBox = new();
    private readonly ComboBox _buildModeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _frontendCommandBox = new() { PlaceholderText = "留空自动识别；例如 pnpm run build:pro 或 npm run build" };
    private readonly TextBox _frontendOutputBox = new() { PlaceholderText = "相对源码目录，例如 dist；不要填写源码目录本身" };
    private readonly Control _sourceDirectoryRow;
    private readonly Control _projectRow;
    private readonly Control _existingDirectoryRow;
    private readonly TextBox _hostBox = new();
    private readonly NumericUpDown _portBox = new() { Minimum = 1, Maximum = 65535, Value = 22 };
    private readonly TextBox _userBox = new();
    private readonly ComboBox _authenticationBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _secretBox = new() { UseSystemPasswordChar = true };
    private readonly TextBox _keyBox = new();
    private readonly TextBox _fingerprintBox = new() { PlaceholderText = "留空时，首次连接会显示服务器 SHA256 指纹供确认" };
    private readonly TextBox _sftpParentBox = new() { PlaceholderText = "Windows OpenSSH 留空；自定义 SFTP 映射时填写目标父目录对应路径" };
    private readonly TextBox _remoteDirBox = new() { PlaceholderText = @"例如 D:\Services\Ads.Api 或 D:\Sites\web" };
    private readonly TextBox _dotnetBox = new();
    private readonly TextBox _dllBox = new() { PlaceholderText = "例如 Ads.Automation.Api.dll" };
    private readonly TextBox _processNameBox = new() { PlaceholderText = "留空跟随服务名称；填写可覆盖，不含 .exe" };
    private readonly Label _processNameHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly TextBox _argumentsBox = new() { PlaceholderText = "例如 --environment=Production" };
    private readonly TextBox _healthBox = new() { PlaceholderText = "可选；按服务器视角访问，留空检查进程持续运行 10 秒" };
    private readonly TextBox _processBox = new() { ReadOnly = true };
    private readonly Label _connectionStatus = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly List<Control> _backendControls = new();
    private readonly List<Button> _connectionButtons = new();
    private readonly Button _saveButton = new() { Text = "保存", Width = 96, Height = 32 };
    private readonly TabPage _localPage;
    private bool _clearSecret;
    private bool _busy;
    private int _connectionRevision;
    private readonly Font _connectionSuccessFont;
    private int _initialProcessId;
    private string _initialProcessCreatedUtc = "";
    private string _initialExecutablePath = "";

    public ServiceConfig? Result { get; private set; }

    public ServiceEditForm(ServiceConfig source, bool connectionOnly = false, SftpProfileStore? profileStore = null,
        Action<ServiceConfig>? saveConnection = null)
    {
        _source = source;
        _gitHub = source.GitHub?.Copy() ?? new();
        var remote = source.Publish ?? new RemotePublishSettings();
        _connectionBaseline = remote.Copy();
        _connectionOnly = connectionOnly;
        _profileStore = profileStore ?? new SftpProfileStore();
        _saveConnection = saveConnection;
        Text = connectionOnly ? "SFTP 连接配置" : "服务与发布配置";
        Font = new Font("Microsoft YaHei UI", 9F);
        _connectionSuccessFont = new Font(Font, FontStyle.Bold);
        Disposed += (_, _) => _connectionSuccessFont.Dispose();
        ClientSize = new Size(850, 610);
        MinimumSize = new Size(740, 560);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 4, 12, 0) };
        SetupTable(header);
        _kindBox.Items.AddRange(new object[] { ".NET 后端程序", "前端静态文件" });
        AddRow(header, connectionOnly ? "配置名称" : "服务名称", _nameBox);
        AddRow(header, "发布类型", _kindBox);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        _localPage = new TabPage("本机启动");
        var localTable = AddPage(tabs, _localPage);
        AddRow(localTable, "本机工作目录", FolderRow(_dirBox, "选择本机程序工作目录"));
        AddRow(localTable, "本机启动命令", _commandBox);
        AddTip(localTable, "本页配置本机启动。源码目录、构建命令和已有产物目录在“本地构建”页配置。");

        var buildTable = AddPage(tabs, new TabPage("本地构建"));
        _buildModeBox.Items.AddRange(new object[] { "直接打包已有文件", "先构建源码再发布" });
        AddRow(buildTable, "发布方式", _buildModeBox);
        _sourceDirectoryRow = FolderRow(_localSrcBox, "选择源码根目录：后端包含项目文件，前端包含 package.json");
        AddRow(buildTable, "本地源码目录", _sourceDirectoryRow);
        _projectRow = ButtonRow(_projectBox, "选择项目", () =>
        {
            using var picker = new OpenFileDialog { Title = "选择后端启动项目", Filter = "C# 项目 (*.csproj)|*.csproj",
                InitialDirectory = Directory.Exists(_localSrcBox.Text) ? _localSrcBox.Text : "" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            _projectBox.Text = Directory.Exists(_localSrcBox.Text)
                ? Path.GetRelativePath(Path.GetFullPath(_localSrcBox.Text), picker.FileName) : picker.FileName;
        });
        _projectBox.PlaceholderText = "相对源码目录；留空仅在只有一个 .csproj 时自动选择";
        AddRow(buildTable, "后端项目文件", _projectRow);
        AddRow(buildTable, "前端构建命令", _frontendCommandBox);
        AddRow(buildTable, "前端产物目录", _frontendOutputBox);
        _existingDirectoryRow = FolderRow(_publishDirBox, "选择已构建的后端 publish 或前端 dist 目录");
        AddRow(buildTable, "已有文件目录", _existingDirectoryRow);
        AddTip(buildTable, "源码模式：后端执行 dotnet publish；前端在源码目录执行构建命令，产物目录填写相对路径（通常为 dist）。命令留空自动识别包管理器和 build / build:pro。\n后端会先只读检查连接及 WMI 查询权限；构建失败不上传。旧前端产物先保留备份。本机需先安装 SDK 或 Node.js、包管理器及项目依赖。", 100);

        var connectionPage = new TabPage("远程连接");
        var connectionTable = AddPage(tabs, connectionPage);
        if (!connectionOnly)
        {
            var profileRow = ButtonRow(_profileBox, "管理配置", OpenProfiles, 100);
            _connectionButtons.Add((Button)profileRow.Controls[1]);
            AddRow(connectionTable, "已保存 SFTP 配置", profileRow);
            var saveProfile = new Button { Text = "将当前连接保存为新配置", AutoSize = true };
            saveProfile.Click += (_, _) => SaveCurrentProfile();
            _connectionButtons.Add(saveProfile);
            AddRow(connectionTable, "", saveProfile);
            AddTip(connectionTable, "下拉选择即可填入连接。切换服务器后请核对“发布设置”的目标目录，并重新选择首次接管进程。", 52);
            _profileBox.SelectionChangeCommitted += (_, _) =>
            {
                if (_profileBox.SelectedItem is SftpConnectionProfile profile) ApplyProfile(profile);
            };
        }
        AddRow(connectionTable, "服务器地址", _hostBox);
        AddRow(connectionTable, "SSH / SFTP 端口", _portBox);
        AddRow(connectionTable, "登录账号", _userBox);
        _authenticationBox.Items.AddRange(new object[] { "密码", "私钥文件" });
        AddRow(connectionTable, "登录方式", _authenticationBox);
        var secretRow = ButtonRow(_secretBox, "清除已存", () =>
        {
            _clearSecret = true;
            _secretBox.Clear();
            _secretBox.PlaceholderText = "密码已清除；保存后生效";
            ConnectionSettingsChanged(this, EventArgs.Empty);
        });
        AddRow(connectionTable, "密码 / 私钥口令", secretRow);
        AddRow(connectionTable, "私钥文件", ButtonRow(_keyBox, "浏览", () =>
        {
            using var picker = new OpenFileDialog { Title = "选择 SSH 私钥文件", Filter = "所有文件 (*.*)|*.*" };
            if (picker.ShowDialog(this) == DialogResult.OK) _keyBox.Text = picker.FileName;
        }));
        AddRow(connectionTable, "服务器指纹", _fingerprintBox);
        AddRow(connectionTable, "SFTP 父目录映射", _sftpParentBox);
        var testButton = new Button { Text = "测试 SFTP / SSH 连接", AutoSize = true };
        testButton.Click += async (_, _) => await WithConnectionAsync(async settings =>
        {
            var message = await Task.Run(() => RemotePublishManager.TestConnection(settings, TrustHost));
            SetConnectionStatus("✓ 连接测试成功\n" + message, success: true);
        });
        _connectionButtons.Add(testButton);
        AddRow(connectionTable, "", testButton);
        AddRow(connectionTable, "", _connectionStatus, 76);
        AddTip(connectionTable, connectionOnly
            ? "此处保存通用连接，测试检查 SFTP、SSH 和 Windows PowerShell；后端 WMI 权限在服务页按发布类型检查。密码按当前 Windows 用户加密，换机器后请重新填写。"
            : "账号需有目标目录读写、SSH 命令权限；前端无需 WMI，后端需查询、停止和创建目标进程。密码加密保存在当前 Windows 用户下，换机器后请重新填写。");

        var publishTable = AddPage(tabs, new TabPage("发布设置"));
        AddTip(publishTable, "本地构建成功或已有产物打包完成后，才会上传并更新下方目录。发布方式和源码目录在“本地构建”页设置。", 52);
        AddRow(publishTable, "远程目标目录", _remoteDirBox);
        AddRow(publishTable, "目标 DLL 相对路径", _dllBox);
        AddRow(publishTable, "自定义进程名称", _processNameBox);
        AddRow(publishTable, "", _processNameHint, 52);
        AddRow(publishTable, "远程 dotnet 路径", _dotnetBox);
        AddRow(publishTable, "远程启动参数", _argumentsBox);
        AddRow(publishTable, "HTTP 健康检查", _healthBox);
        var processRow = ButtonRow(_processBox, "选择现有进程", async () => await SelectProcessAsync(), 130);
        var clearProcess = new Button { Text = "清除选择", AutoSize = true };
        clearProcess.Click += (_, _) =>
        {
            _initialProcessId = 0; _initialProcessCreatedUtc = ""; _initialExecutablePath = ""; ShowProcessSelection();
        };
        AddRow(publishTable, "当前 / 首次进程", processRow);
        AddRow(publishTable, "", clearProcess);
        _backendControls.AddRange(new Control[] { _dllBox, _processNameBox, _processNameHint, _dotnetBox, _argumentsBox, _healthBox, processRow, clearProcess });
        AddTip(publishTable, "后端：先准备本地发布包，上传并校验后停止指定程序、备份更新、后台启动。首次接管相对 DLL 启动的程序时选择现有进程；发布成功会自动保存新进程 ID 和创建时间。\n前端：构建或打包后上传并更新文件，不执行 .NET 启停。旧文件、失败文件和发布记录保留在目标目录旁的 .ads-publish 目录中。", 76);

        var skipTable = AddPage(tabs, new TabPage("跳过规则"));
        AddRow(skipTable, "默认过滤", _defaultSkipCheck, 64);
        AddRow(skipTable, "自定义跳过规则", _skipBox, 160);
        AddTip(skipTable, "每行一条，支持 * 和 ?，匹配文件名或相对路径。后端默认保留 appsettings、web.config 等；前端默认保留服务器 web.config，robots.txt、JSON 和站点资源正常打包。");

        if (!connectionOnly)
        {
            var githubTable = AddPage(tabs, new TabPage("GitHub 发布"));
            var summary = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
            void ShowBinding() => summary.Text = _gitHub.IsConfigured
                ? $"仓库：{_gitHub.Repository}\r\n固定分支：{_gitHub.Branch}\r\n工作流：{_gitHub.Workflow}\r\n项目：{_gitHub.ProjectPath}" : "尚未配置 GitHub 发布。";
            ShowBinding();
            AddRow(githubTable, "服务绑定", summary, 130);
            AddRow(githubTable, "", GitHubUi.Button("配置 GitHub 发布", () =>
            {
                try
                {
                    using var editor = new GitHubServiceForm(_gitHub);
                    if (editor.ShowDialog(this) == DialogResult.OK) { _gitHub = editor.Result!; ShowBinding(); }
                }
                catch (Exception ex) { GitHubUi.Error(this, ex); }
            }));
            AddTip(githubTable, "保存服务后，在主界面选中服务并点击“GitHub 发布”。实际构建、服务器凭据及部署步骤由仓库的 Actions 工作流负责；SFTP 配置不会传给 GitHub。", 80);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(8) };
        var cancel = new Button { Text = "取消", Width = 96, Height = 32, DialogResult = DialogResult.Cancel };
        _saveButton.Click += (_, _) => TrySave();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_saveButton);
        Controls.Add(tabs);
        Controls.Add(header);
        Controls.Add(buttons);
        AcceptButton = _saveButton;
        CancelButton = cancel;
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };

        _nameBox.Text = source.Name;
        _dirBox.Text = source.WorkingDirectory;
        _commandBox.Text = source.Command;
        _localSrcBox.Text = source.LocalSourceDir;
        _projectBox.Text = source.ProjectPath;
        _skipBox.Text = string.Join(Environment.NewLine, source.UpdateSkipPatterns ?? new());
        _defaultSkipCheck.Checked = source.SkipDefaultConfigs;
        _kindBox.SelectedIndex = connectionOnly || remote.Kind == PublishKind.StaticFiles ? 1 : 0;
        _publishDirBox.Text = remote.LocalDirectory;
        _buildModeBox.SelectedIndex = remote.BuildBeforePublish ? 1 : 0;
        _frontendCommandBox.Text = remote.FrontendBuildCommand;
        _frontendOutputBox.Text = remote.FrontendOutputDirectory;
        _hostBox.Text = remote.Host;
        _portBox.Value = Math.Clamp(remote.Port, 1, 65535);
        _userBox.Text = remote.Username;
        _authenticationBox.SelectedIndex = remote.Authentication == SshAuthenticationKind.PrivateKey ? 1 : 0;
        _secretBox.PlaceholderText = string.IsNullOrEmpty(remote.ProtectedSecret) ? "填写密码或私钥口令" : "已加密保存；留空保留，换机器后重新输入";
        _keyBox.Text = remote.PrivateKeyPath;
        _fingerprintBox.Text = remote.HostKeyFingerprint;
        _sftpParentBox.Text = remote.SftpParentDirectory;
        _remoteDirBox.Text = remote.RemoteDirectory;
        _dotnetBox.Text = remote.DotNetPath;
        _dllBox.Text = remote.DllPath;
        _processNameBox.Text = remote.ProcessName;
        _nameBox.TextChanged += (_, _) => UpdateProcessNameHint();
        _processNameBox.TextChanged += (_, _) => UpdateProcessNameHint();
        UpdateProcessNameHint();
        _argumentsBox.Text = remote.Arguments;
        _healthBox.Text = remote.HealthCheckUrl;
        _initialProcessId = remote.InitialProcessId;
        _initialProcessCreatedUtc = remote.InitialProcessCreatedUtc;
        _initialExecutablePath = remote.InitialExecutablePath;
        ShowProcessSelection();
        _kindBox.SelectedIndexChanged += (_, _) => UpdateMode();
        _buildModeBox.SelectedIndexChanged += (_, _) => UpdateMode();
        _authenticationBox.SelectedIndexChanged += (_, _) => _keyBox.Enabled = _authenticationBox.SelectedIndex == 1;
        _keyBox.Enabled = _authenticationBox.SelectedIndex == 1;
        foreach (var input in new TextBox[] { _hostBox, _userBox, _secretBox, _keyBox, _fingerprintBox, _sftpParentBox })
            input.TextChanged += ConnectionSettingsChanged;
        _portBox.ValueChanged += ConnectionSettingsChanged;
        _kindBox.SelectedIndexChanged += ConnectionSettingsChanged;
        _authenticationBox.SelectedIndexChanged += ConnectionSettingsChanged;
        UpdateMode();
        if (connectionOnly)
        {
            SetRowVisible(_kindBox, false);
            var hiddenPages = tabs.TabPages.Cast<TabPage>().Where(page => page != connectionPage).ToArray();
            foreach (var page in hiddenPages) tabs.TabPages.Remove(page);
            Disposed += (_, _) => { foreach (var page in hiddenPages) page.Dispose(); };
        }
        else ReloadProfiles();
    }

    private void UpdateProcessNameHint()
    {
        var automatic = string.IsNullOrWhiteSpace(_processNameBox.Text);
        var name = RemotePublishManager.ResolveSettings(new ServiceConfig {
            Name = _nameBox.Text.Trim(), Publish = new() { ProcessName = _processNameBox.Text.Trim() }
        }).ProcessName;
        var valid = !string.IsNullOrWhiteSpace(name) && RemotePublishManager.IsValidProcessName(name);
        _processNameHint.ForeColor = valid ? SystemColors.GrayText : Color.Firebrick;
        _processNameHint.Text = valid
            ? (automatic ? "自动跟随服务名：" : "使用自定义名称：") + name + ".exe；下次发布生效。"
            : "当前名称不能作为进程名，请调整服务名称或填写自定义名称。";
    }

    private static void SetupTable(TableLayoutPanel table)
    {
        table.ColumnCount = 2;
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    private static TableLayoutPanel AddPage(TabControl tabs, TabPage page)
    {
        page.Padding = new Padding(10);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 2, 12, 10) };
        SetupTable(table);
        scroll.Controls.Add(table);
        page.Controls.Add(scroll);
        tabs.TabPages.Add(page);
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string label, Control input, int height = 38)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 4, 0, 4);
        table.Controls.Add(input, 1, row);
    }

    private static void AddTip(TableLayoutPanel table, string text, int height = 66)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        var label = new Label { Text = text, Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0) };
        table.Controls.Add(label, 0, row);
        table.SetColumnSpan(label, 2);
    }

    private static Control ButtonRow(Control input, string caption, Action action, int width = 96)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        input.Dock = DockStyle.Fill;
        var button = new Button { Text = caption, Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
        button.Click += (_, _) => action();
        row.Controls.Add(input, 0, 0);
        row.Controls.Add(button, 1, 0);
        return row;
    }

    private Control FolderRow(TextBox input, string description) => ButtonRow(input, "浏览", () =>
    {
        using var picker = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(input.Text) ? input.Text : "" };
        if (picker.ShowDialog(this) == DialogResult.OK) input.Text = picker.SelectedPath;
    });

    private static void SetRowVisible(Control control, bool visible)
    {
        control.Enabled = visible;
        control.Visible = visible;
        if (control.Parent is TableLayoutPanel table)
        {
            var row = table.GetPositionFromControl(control).Row;
            table.RowStyles[row].Height = visible ? 38 : 0;
            var label = table.GetControlFromPosition(0, row);
            if (label != null) label.Visible = visible;
        }
    }


    private void UpdateMode()
    {
        var backend = _kindBox.SelectedIndex == 0;
        _localPage.Enabled = backend;
        var build = _buildModeBox.SelectedIndex == 1;
        foreach (var control in _backendControls) SetRowVisible(control, backend);
        SetRowVisible(_sourceDirectoryRow, backend || build);
        SetRowVisible(_projectRow, backend);
        SetRowVisible(_frontendCommandBox, !backend && build);
        SetRowVisible(_frontendOutputBox, !backend && build);
        SetRowVisible(_existingDirectoryRow, !build);
        _defaultSkipCheck.Text = backend
            ? "启用后端默认过滤（appsettings、web.config、日志、PDB 等）"
            : "启用前端默认过滤（web.config、日志、备份；保留 txt / JSON / 站点资源）";
    }

    private void ShowProcessSelection()
    {
        _processBox.Text = _initialProcessId > 0 ? $"PID {_initialProcessId}（同时核对创建时间）" : "未选择；按目标 DLL 的完整路径自动识别";
    }

    private void ReloadProfiles(string? selectedId = null)
    {
        _profileBox.BeginUpdate();
        try
        {
            _profileBox.Items.Clear();
            _profileBox.Items.Add("自定义连接");
            _profileBox.SelectedIndex = 0;
            var settings = ReadRemoteSettings();
            foreach (var profile in _profileStore.Load())
            {
                var index = _profileBox.Items.Add(profile);
                if (selectedId == profile.Id || selectedId == null && profile.Matches(settings)) _profileBox.SelectedIndex = index;
            }
        }
        catch (Exception ex) { SetConnectionStatus("SFTP 配置读取失败：" + ex.Message); }
        finally { _profileBox.EndUpdate(); }
    }

    private void ApplyProfile(SftpConnectionProfile profile)
    {
        _applyingProfile = true;
        try
        {
            _connectionBaseline = profile.ToSettings();
            _clearSecret = false;
            _secretBox.Clear();
            _hostBox.Text = profile.Host;
            _portBox.Value = Math.Clamp(profile.Port, 1, 65535);
            _userBox.Text = profile.Username;
            _authenticationBox.SelectedIndex = profile.Authentication == SshAuthenticationKind.PrivateKey ? 1 : 0;
            _secretBox.PlaceholderText = string.IsNullOrEmpty(profile.ProtectedSecret)
                ? "填写密码或私钥口令" : "已套用加密凭据；留空保留，换机器后重新输入";
            _keyBox.Text = profile.PrivateKeyPath;
            _fingerprintBox.Text = profile.HostKeyFingerprint;
            _sftpParentBox.Text = profile.SftpParentDirectory;
            // 首次接管的 PID 与创建时间只对原服务器有效，不随连接方案复制。
            _initialProcessId = 0;
            _initialProcessCreatedUtc = "";
            _initialExecutablePath = "";
            ShowProcessSelection();
            ConnectionSettingsChanged(this, EventArgs.Empty);
            SetConnectionStatus("已套用“" + profile.Name + "”，请测试连接并核对发布目标目录；保存服务后生效。");
        }
        finally { _applyingProfile = false; }
    }

    private void OpenProfiles()
    {
        try
        {
            using var manager = new SftpProfilesForm(_profileStore, allowSelection: true);
            var result = manager.ShowDialog(this);
            ReloadProfiles(result == DialogResult.OK ? manager.SelectedProfile?.Id : null);
            if (result == DialogResult.OK && manager.SelectedProfile is { } profile) ApplyProfile(profile);
        }
        catch (Exception ex) { MessageBox.Show(this, "SFTP 配置读取失败：" + ex.Message, "SFTP 配置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void SaveCurrentProfile()
    {
        try
        {
            var draft = new ServiceConfig { Id = Guid.NewGuid().ToString("N"), Name = _nameBox.Text.Trim() + " - SFTP", Publish = ReadRemoteSettings() };
            SftpConnectionProfile? saved = null;
            using var editor = new ServiceEditForm(draft, connectionOnly: true, profileStore: _profileStore, saveConnection: result =>
            {
                saved = SftpConnectionProfile.FromSettings(result.Name, result.Publish, result.Id);
                _profileStore.Save(saved);
            });
            if (editor.ShowDialog(this) != DialogResult.OK || saved == null) return;
            ReloadProfiles(saved.Id);
            ApplyProfile(saved);
        }
        catch (Exception ex) { MessageBox.Show(this, "SFTP 配置保存失败：" + ex.Message, "SFTP 配置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private RemotePublishSettings ReadRemoteSettings()
    {
        var original = _connectionBaseline;
        var authentication = (SshAuthenticationKind)_authenticationBox.SelectedIndex;
        var secret = !string.IsNullOrEmpty(_secretBox.Text) ? RemotePublishManager.ProtectSecret(_secretBox.Text) :
            _clearSecret || authentication != original.Authentication ? "" : original.ProtectedSecret;
        return new RemotePublishSettings
        {
            Kind = (PublishKind)_kindBox.SelectedIndex, LocalDirectory = _publishDirBox.Text.Trim(),
            BuildBeforePublish = _buildModeBox.SelectedIndex == 1,
            FrontendBuildCommand = _frontendCommandBox.Text.Trim(), FrontendOutputDirectory = _frontendOutputBox.Text.Trim(),
            Host = _hostBox.Text.Trim(), Port = (int)_portBox.Value, Username = _userBox.Text.Trim(),
            Authentication = authentication, ProtectedSecret = secret, PrivateKeyPath = _keyBox.Text.Trim(),
            HostKeyFingerprint = _fingerprintBox.Text.Trim(), SftpParentDirectory = _sftpParentBox.Text.Trim(),
            RemoteDirectory = _remoteDirBox.Text.Trim(), DotNetPath = _dotnetBox.Text.Trim(),
            DllPath = _dllBox.Text.Trim(), Arguments = _argumentsBox.Text.Trim(), HealthCheckUrl = _healthBox.Text.Trim(),
            ProcessName = _processNameBox.Text.Trim(),
            InitialProcessId = _initialProcessId, InitialProcessCreatedUtc = _initialProcessCreatedUtc, InitialExecutablePath = _initialExecutablePath
        };
    }

    private bool TrustHost(string fingerprint)
    {
        if (InvokeRequired) return (bool)Invoke(() => TrustHost(fingerprint));
        return MessageBox.Show(this, $"首次连接 {_hostBox.Text}:{_portBox.Value}\n服务器指纹：\n{fingerprint}\n\n请与服务器提供的指纹核对。信任并保存此指纹？",
            "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
    }

    private void SetConnectionStatus(string message, bool success = false)
    {
        _connectionStatus.ForeColor = success ? Color.Red : SystemColors.GrayText;
        _connectionStatus.Font = success ? _connectionSuccessFont : Font;
        _connectionStatus.Text = message;
        if (success && _connectionStatus.Parent?.Parent is ScrollableControl scroll)
            scroll.ScrollControlIntoView(_connectionStatus);
    }

    private void ConnectionSettingsChanged(object? sender, EventArgs e)
    {
        _connectionRevision++;
        if (!_applyingProfile && !_connectionOnly && sender != _kindBox && _profileBox.Items.Count > 0)
            _profileBox.SelectedIndex = 0;
        SetConnectionStatus("连接信息已变更，请重新测试。");
    }

    private async Task WithConnectionAsync(Func<RemotePublishSettings, Task> action)
    {
        if (_busy) return;
        var revision = _connectionRevision;
        try
        {
            var settings = ReadRemoteSettings();
            var errors = RemotePublishManager.Validate(new ServiceConfig { Publish = settings }, forPublish: false);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
            _busy = true;
            _saveButton.Enabled = false;
            foreach (var button in _connectionButtons) button.Enabled = false;
            _profileBox.Enabled = false;
            SetConnectionStatus("正在连接服务器…");
            UseWaitCursor = true;
            await action(settings);
            if (revision == _connectionRevision)
            {
                _fingerprintBox.TextChanged -= ConnectionSettingsChanged;
                try { _fingerprintBox.Text = settings.HostKeyFingerprint; }
                finally { _fingerprintBox.TextChanged += ConnectionSettingsChanged; }
            }
            else SetConnectionStatus("连接信息已变更，请重新测试。");
        }
        catch (Exception ex)
        {
            SetConnectionStatus("✕ 连接或查询未完成");
            MessageBox.Show(this, ex.Message, "远程连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            _saveButton.Enabled = true;
            foreach (var button in _connectionButtons) button.Enabled = true;
            _profileBox.Enabled = true;
            UseWaitCursor = false;
        }
    }

    private async Task SelectProcessAsync()
    {
        await WithConnectionAsync(async settings =>
        {
            var processes = await Task.Run(() => RemotePublishManager.GetProcesses(settings, TrustHost));
            processes = processes.Where(process => process.Name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                || process.Name.Equals(Path.GetFileName(RemotePublishManager.ExecutableRelativePath(RemotePublishManager.ResolveSettings(new ServiceConfig { Name = _nameBox.Text.Trim(), Publish = settings }))), StringComparison.OrdinalIgnoreCase)
                || process.Name.Equals(Path.GetFileName(Path.ChangeExtension(settings.DllPath, ".exe")), StringComparison.OrdinalIgnoreCase)
                || process.Name.Equals(Path.GetFileName(settings.InitialExecutablePath), StringComparison.OrdinalIgnoreCase)).ToList();
            SetConnectionStatus($"已查询到 {processes.Count} 个候选进程");
            if (processes.Count == 0) { MessageBox.Show(this, "服务器没有符合当前设置的候选进程。"); return; }
            using var picker = new Form { Text = "选择首次接管的 .NET 进程", Size = new Size(900, 360), StartPosition = FormStartPosition.CenterParent };
            var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
            foreach (var process in processes) list.Items.Add(process);
            var choose = new Button { Text = "使用选中进程", Dock = DockStyle.Bottom, Height = 36 };
            choose.Click += (_, _) =>
            {
                if (list.SelectedItem is not RemoteProcessInfo selected) return;
                if (string.IsNullOrWhiteSpace(selected.CommandLine)) { MessageBox.Show(picker, "无权读取此进程命令行，请更换有权限的账号。"); return; }
                _initialProcessId = selected.ProcessId;
                _initialProcessCreatedUtc = selected.CreatedUtc;
                _initialExecutablePath = selected.ExecutablePath;
                ShowProcessSelection();
                picker.DialogResult = DialogResult.OK;
            };
            picker.Controls.Add(list);
            picker.Controls.Add(choose);
            picker.ShowDialog(this);
        });
    }

    private void TrySave()
    {
        if (string.IsNullOrWhiteSpace(_nameBox.Text))
        {
            MessageBox.Show(this, _connectionOnly ? "配置名称不能为空" : "服务名称不能为空", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            Result = new ServiceConfig
            {
                Id = _source.Id, Name = _nameBox.Text.Trim(), WorkingDirectory = _dirBox.Text.Trim(),
                Command = _commandBox.Text.Trim(), LocalSourceDir = _localSrcBox.Text.Trim(), ProjectPath = _projectBox.Text.Trim(),
                SkipDefaultConfigs = _defaultSkipCheck.Checked,
                UpdateSkipPatterns = _skipBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim()).Where(s => s.Length > 0).ToList(),
                Publish = ReadRemoteSettings(), GitHub = _gitHub.Copy()
            };
            if (!_connectionOnly && Result.Publish.Kind == PublishKind.DotNet &&
                (!string.IsNullOrWhiteSpace(Result.Publish.Host) || !string.IsNullOrWhiteSpace(Result.Publish.ProcessName)) &&
                !RemotePublishManager.IsValidProcessName(RemotePublishManager.ResolveSettings(Result).ProcessName))
                throw new InvalidOperationException(RemotePublishManager.ProcessNameError);
            if (_connectionOnly)
            {
                var errors = RemotePublishManager.Validate(Result, forPublish: false);
                if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
                _saveConnection?.Invoke(Result);
            }
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { MessageBox.Show(this, "保存失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}

using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>预览并更新服务器上的 SQL 及配套文件；只传输文件，不执行 SQL 或启停程序。</summary>
public sealed class RemoteScriptUpdateForm : Form
{
    private readonly SftpProfileStore _profileStore;
    private readonly ComboBox _profiles = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _remoteDirectory = new() { Dock = DockStyle.Fill, PlaceholderText = @"服务器上的 Windows 目标目录，例如 D:\Scripts\Updates" };
    private readonly TextBox _sftpParent = new() { Dock = DockStyle.Fill, PlaceholderText = "目标父目录的 SFTP 路径；留空使用 Windows OpenSSH 默认映射" };
    private readonly Label _mapping = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _source = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "尚未选择文件。" };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "请选择连接、填写目标目录，并预览要更新的文件。" };
    private readonly DataGridView _files = new();
    private readonly TextBox _log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9F) };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Button _manageProfiles = new() { Text = "管理连接", Dock = DockStyle.Fill };
    private readonly Button _chooseFiles = new() { Text = "选择 SQL 文件…", AutoSize = true };
    private readonly Button _chooseFolder = new() { Text = "选择整个文件夹…", AutoSize = true };
    private readonly Button _cancelPreview = new() { Text = "取消预览", AutoSize = true, Enabled = false };
    private readonly Button _upload = new() { Text = "更新到服务器", AutoSize = true, Enabled = false };
    private readonly Button _acknowledge = new() { Text = "已核查服务器结果", AutoSize = true, Visible = false };
    private readonly Button _close = new() { Text = "关闭", AutoSize = true };
    private readonly Dictionary<string, string> _trustedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _workDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "ScriptUpdates");
    private ScriptUpdatePlan? _plan;
    private CancellationTokenSource? _previewCancellation;
    private int _previewVersion;
    private bool _previewBusy, _uploadBusy, _loadingProfiles;
    private string _pendingTarget = "";

    /// <summary>结果未知时保留限制，调用方应阻止后续发布，直到用户核查服务器后明确解除。</summary>
    public bool HasPendingResult { get; private set; }

    /// <param name="profileStore">可指定独立连接存储；不指定时读取当前用户已保存的 SFTP 方案。</param>
    public RemoteScriptUpdateForm(SftpProfileStore? profileStore = null)
    {
        _profileStore = profileStore ?? new SftpProfileStore();
        Text = "SQL 脚本更新";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1000, 680);
        MinimumSize = new Size(800, 600);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 10 };
        foreach (var height in new[] { 42F, 38F, 38F, 38F, 46F, 38F, 32F })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.Controls.Add(new Label {
            Dock = DockStyle.Fill, Text = "集中选择 SQL 脚本并更新到 Windows 服务器，覆盖前保留备份并校验文件。\n本窗口只上传文件，不连接数据库执行 SQL；执行期间请保持窗口和网络连接。"
        }, 0, 0);
        layout.Controls.Add(FieldRow("SFTP 连接", _profiles, _manageProfiles), 0, 1);
        layout.Controls.Add(FieldRow("服务器目标目录", _remoteDirectory), 0, 2);
        layout.Controls.Add(FieldRow("SFTP 父目录映射", _sftpParent), 0, 3);
        layout.Controls.Add(_mapping, 0, 4);
        var selectors = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        selectors.Controls.AddRange(new Control[] { _chooseFiles, _chooseFolder, _cancelPreview });
        layout.Controls.Add(selectors, 0, 5);
        layout.Controls.Add(_source, 0, 6);
        ConfigureFileGrid();
        var preview = new TabPage("待更新文件（相对路径直接置于目标目录）");
        preview.Controls.Add(_files);
        var logPage = new TabPage("更新日志");
        logPage.Controls.Add(_log);
        _tabs.TabPages.AddRange(new[] { preview, logPage });
        layout.Controls.Add(_tabs, 0, 7);
        layout.Controls.Add(_status, 0, 8);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        footer.Controls.AddRange(new Control[] { _close, _upload, _acknowledge });
        layout.Controls.Add(footer, 0, 9);
        Controls.Add(layout);
        CancelButton = _close;
        _chooseFiles.Click += async (_, _) => await ChooseFilesAsync();
        _chooseFolder.Click += async (_, _) => await ChooseFolderAsync();
        _cancelPreview.Click += (_, _) => { CancelPreview(); SetStatus("预览已取消，请重新选择文件或文件夹。"); };
        _manageProfiles.Click += (_, _) => ManageProfiles();
        _profiles.SelectedIndexChanged += (_, _) => {
            if (_loadingProfiles) return;
            _sftpParent.Text = (_profiles.SelectedItem as SftpConnectionProfile)?.SftpParentDirectory ?? "";
            UpdateMapping(); UpdateButtons();
        };
        _remoteDirectory.TextChanged += (_, _) => { UpdateMapping(); _files.Invalidate(); UpdateButtons(); };
        _sftpParent.TextChanged += (_, _) => UpdateMapping();
        _upload.Click += async (_, _) => await UploadAsync();
        _acknowledge.Click += (_, _) => AcknowledgePending();
        _close.Click += (_, _) => Close();
        VisibleChanged += (_, _) => {
            // 主窗复用同一个模态实例，关闭后仍保留日志和未知结果；重新打开只刷新连接列表。
            if (Visible && !_uploadBusy && !HasPendingResult) ReloadProfiles();
        };
        FormClosing += (_, e) => {
            if (_uploadBusy)
            {
                e.Cancel = true;
                SetStatus("正在更新服务器，关闭窗口不会可靠停止远端操作。请等待最终结果。", Color.DarkOrange);
                return;
            }
            if (_previewBusy) { CancelPreview(); SetStatus("预览已取消，请重新选择文件或文件夹。"); }
        };
        UpdateMapping();
    }

    private static TableLayoutPanel FieldRow(string title, Control editor, Control? action = null)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = action == null ? 2 : 3, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (action != null) row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        row.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        row.Controls.Add(editor, 1, 0);
        if (action != null) row.Controls.Add(action, 2, 0);
        return row;
    }

    private void ConfigureFileGrid()
    {
        _files.Dock = DockStyle.Fill;
        _files.ReadOnly = true;
        _files.VirtualMode = true;
        _files.AllowUserToAddRows = false;
        _files.AllowUserToDeleteRows = false;
        _files.RowHeadersVisible = false;
        _files.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _files.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _files.BackgroundColor = SystemColors.Window;
        _files.BorderStyle = BorderStyle.FixedSingle;
        foreach (var column in new[] {
            new DataGridViewTextBoxColumn { HeaderText = "相对路径", FillWeight = 26, MinimumWidth = 170 },
            new DataGridViewTextBoxColumn { HeaderText = "大小", FillWeight = 10, MinimumWidth = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "服务器文件路径", FillWeight = 32, MinimumWidth = 240 },
            new DataGridViewTextBoxColumn { HeaderText = "本地源文件", FillWeight = 32, MinimumWidth = 240 }
        }) { column.SortMode = DataGridViewColumnSortMode.NotSortable; _files.Columns.Add(column); }
        _files.CellValueNeeded += (_, e) => {
            if (_plan == null || e.RowIndex < 0 || e.RowIndex >= _plan.Files.Count) return;
            var file = _plan.Files[e.RowIndex];
            e.Value = e.ColumnIndex switch {
                0 => file.RelativePath,
                1 => FormatSize(file.Length),
                2 => string.IsNullOrWhiteSpace(_remoteDirectory.Text) ? "请填写服务器目标目录" : _remoteDirectory.Text.Trim().TrimEnd('\\', '/') + "\\" + file.RelativePath.Replace('/', '\\'),
                3 => file.SourcePath,
                _ => ""
            };
        };
    }

    private void ReloadProfiles(string? selectedId = null)
    {
        selectedId ??= (_profiles.SelectedItem as SftpConnectionProfile)?.Id;
        var previousMapping = _sftpParent.Text;
        try
        {
            var profiles = _profileStore.Load();
            _loadingProfiles = true;
            _profiles.DataSource = profiles;
            _profiles.SelectedItem = profiles.FirstOrDefault(p => p.Id == selectedId) ?? profiles.FirstOrDefault();
            var selected = _profiles.SelectedItem as SftpConnectionProfile;
            _sftpParent.Text = selected != null && selected.Id == selectedId ? previousMapping : selected?.SftpParentDirectory ?? "";
            if (profiles.Count == 0) SetStatus("尚无已保存连接，请先通过“管理连接”新增 SFTP 配置。");
        }
        catch (Exception ex)
        {
            _profiles.DataSource = null;
            SetStatus("读取 SFTP 配置失败：" + ex.Message, Color.DarkRed);
            AppendLog(_status.Text);
        }
        finally { _loadingProfiles = false; UpdateMapping(); UpdateButtons(); }
    }

    private void ManageProfiles()
    {
        if (_uploadBusy || HasPendingResult) return;
        try
        {
            using var dialog = new SftpProfilesForm(_profileStore, allowSelection: true);
            var previousId = (_profiles.SelectedItem as SftpConnectionProfile)?.Id;
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedProfile is { } selected)
            {
                ReloadProfiles(selected.Id);
                _sftpParent.Text = selected.SftpParentDirectory;
            }
            else ReloadProfiles(previousId);
        }
        catch (Exception ex)
        {
            SetStatus("打开 SFTP 配置失败：" + ex.Message, Color.DarkRed);
            AppendLog(_status.Text);
        }
    }

    private async Task ChooseFilesAsync()
    {
        using var dialog = new OpenFileDialog {
            Title = "选择需要上传更新的 SQL 文件", Multiselect = true, CheckFileExists = true,
            Filter = "SQL 脚本 (*.sql)|*.sql|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var paths = dialog.FileNames;
        await PreviewAsync(token => RemoteScriptUpdateManager.SelectFiles(paths, token));
    }

    private async Task ChooseFolderAsync()
    {
        using var dialog = new FolderBrowserDialog {
            Description = "选择脚本文件夹：包含其中所有配套文件，保留内部目录结构，不额外增加顶层文件夹。",
            UseDescriptionForTitle = true, ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var directory = dialog.SelectedPath;
        await PreviewAsync(token => RemoteScriptUpdateManager.SelectFolder(directory, token));
    }

    private async Task PreviewAsync(Func<CancellationToken, ScriptUpdatePlan> select)
    {
        if (_uploadBusy || HasPendingResult) return;
        CancelPreview();
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var version = _previewVersion;
        _previewBusy = true;
        _plan = null;
        _files.RowCount = 0;
        _source.Text = "正在读取文件并计算校验值…";
        SetStatus("正在生成预览；文件夹包含全部配套文件。可重新选择，或取消预览。");
        UpdateButtons();
        try
        {
            var plan = await Task.Run(() => select(cancellation.Token), cancellation.Token);
            if (version != _previewVersion || IsDisposed) return;
            _plan = plan;
            _files.RowCount = plan.Files.Count;
            _source.Text = $"{plan.SourceDescription}  ·  {plan.Files.Count:N0} 个文件 / {FormatSize(plan.Files.Sum(f => f.Length))}";
            _tabs.SelectedIndex = 0;
            SetStatus("请核对清单：单独选择只上传所选文件；选择文件夹包含全部配套文件并保留内部结构。");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (version != _previewVersion || IsDisposed) return;
            _source.Text = "预览失败，请重新选择。";
            SetStatus("预览失败：" + ex.Message, Color.DarkRed);
            AppendLog(_status.Text);
        }
        finally
        {
            if (version == _previewVersion && !IsDisposed)
            {
                _previewCancellation = null;
                _previewBusy = false;
                UpdateButtons();
            }
            cancellation.Dispose();
        }
    }

    private void CancelPreview()
    {
        _previewVersion++;
        _previewCancellation?.Cancel();
        _previewCancellation = null;
        if (_previewBusy) { _plan = null; _files.RowCount = 0; _source.Text = "预览已取消。"; }
        _previewBusy = false;
        UpdateButtons();
    }

    private void UpdateMapping()
    {
        try
        {
            var target = _remoteDirectory.Text.Trim();
            if (target.Length < 3 || !char.IsAsciiLetter(target[0]) || target[1] != ':' || target[2] is not ('\\' or '/'))
                throw new ArgumentException();
            target = Path.GetFullPath(target).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(parent)) throw new ArgumentException();
            var sftp = string.IsNullOrWhiteSpace(_sftpParent.Text) ? "/" + parent.Replace('\\', '/').TrimEnd('/') : _sftpParent.Text.Trim().Replace('\\', '/').TrimEnd('/');
            _mapping.Text = $"映射核对：服务器父目录 {parent}  ↔  SFTP {(sftp.Length == 0 ? "/" : sftp)}\n映射用于上传临时包；切换目标目录后请核对它仍对应目标的父目录。";
            _mapping.ForeColor = SystemColors.ControlText;
        }
        catch
        {
            _mapping.Text = "请填写具体 Windows 目标目录；SFTP 映射应对应它的父目录。\n留空采用 Windows OpenSSH 默认映射；已保存方案的映射请按当前目标核对。";
            _mapping.ForeColor = SystemColors.GrayText;
        }
    }

    private async Task UploadAsync()
    {
        if (_uploadBusy || _previewBusy || HasPendingResult || _plan == null || _profiles.SelectedItem is not SftpConnectionProfile profile) return;
        var plan = _plan;
        var settings = profile.ToSettings();
        settings.RemoteDirectory = _remoteDirectory.Text.Trim();
        settings.SftpParentDirectory = _sftpParent.Text.Trim();
        // 只沿用本窗口会话中人工确认的指纹；不会保存或覆盖用户的连接方案。
        var hostKey = settings.Host.Trim() + ":" + settings.Port;
        if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint) && _trustedHosts.TryGetValue(hostKey, out var trusted))
            settings.HostKeyFingerprint = trusted;
        var validationSettings = settings.Copy();
        validationSettings.LocalDirectory = Path.GetDirectoryName(plan.Files[0].SourcePath)!;
        var connectionErrors = RemotePublishManager.Validate(new ServiceConfig { Publish = validationSettings });
        if (string.IsNullOrWhiteSpace(settings.RemoteDirectory)) connectionErrors.Add("请填写服务器目标目录。");
        if (connectionErrors.Count > 0) { SetStatus(string.Join(" ", connectionErrors), Color.DarkRed); return; }
        var target = $"{settings.Username}@{settings.Host}:{settings.Port}\n服务器目录：{settings.RemoteDirectory}";
        var confirmation = $"连接：{profile.Name}\n{target}\nSFTP 父目录映射：{(string.IsNullOrWhiteSpace(settings.SftpParentDirectory) ? "自动（请核对窗口中的映射说明）" : settings.SftpParentDirectory)}\n\n更新 {plan.Files.Count:N0} 个文件，共 {FormatSize(plan.Files.Sum(f => f.Length))}。\n同名文件覆盖前备份并校验；其他服务器文件保留。\n只更新文件，不执行 SQL。确认开始？";
        if (MessageBox.Show(this, confirmation, "确认更新脚本文件", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _uploadBusy = true;
        UpdateButtons();
        _tabs.SelectedIndex = 1;
        AppendLog("—— 开始更新脚本文件 ——");
        AppendLog(target.Replace("\n", "；"));
        SetStatus("正在更新服务器，请保持网络连接并等待最终结果。", Color.DarkBlue);
        try
        {
            var result = await Task.Run(() => RemoteScriptUpdateManager.Update(plan, settings, _workDirectory,
                fingerprint => TrustHost(settings, fingerprint), AppendLog));
            if (result.Pending)
            {
                HasPendingResult = true;
                _pendingTarget = target;
                SetStatus("结果待确认：" + result.Message + " 请核查服务器结果后再解除限制。", Color.DarkOrange);
            }
            else if (result.Success) SetStatus("更新成功：" + result.Message + " SQL 未执行。", Color.DarkGreen);
            else SetStatus("更新失败：" + result.Message + " 日志已保留，请核查后重试。", Color.DarkRed);
            AppendLog(_status.Text);
            if (!string.IsNullOrWhiteSpace(result.LocalPackagePath)) AppendLog("本地更新包：" + result.LocalPackagePath);
            if (!string.IsNullOrWhiteSpace(result.RemoteRunDirectory)) AppendLog("服务器记录与备份目录：" + result.RemoteRunDirectory);
        }
        catch (Exception ex)
        {
            HasPendingResult = true;
            _pendingTarget = target;
            SetStatus("结果待确认：更新过程异常，无法确认服务器最终状态。" + ex.Message + " 请先核查服务器。", Color.DarkOrange);
            AppendLog(_status.Text);
        }
        finally { _uploadBusy = false; UpdateButtons(); }
    }

    private bool TrustHost(RemotePublishSettings settings, string fingerprint)
    {
        if (IsDisposed || !IsHandleCreated) return false;
        if (InvokeRequired) return (bool)Invoke(new Func<bool>(() => TrustHost(settings, fingerprint)));
        var accepted = MessageBox.Show(this,
            $"首次连接 {settings.Host}:{settings.Port}\n账号：{settings.Username}\n\n服务器指纹：\n{fingerprint}\n\n请与服务器管理员提供的指纹核对。仅在一致时继续，本窗口记住本次确认。",
            "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        if (accepted) _trustedHosts[settings.Host.Trim() + ":" + settings.Port] = fingerprint;
        return accepted;
    }

    private void AcknowledgePending()
    {
        if (!HasPendingResult || _uploadBusy) return;
        if (MessageBox.Show(this,
            $"{_pendingTarget}\n\n请先通过服务器记录和实际文件核查本次更新已结束及最终结果。\n确认已经核查后，将解除后续更新限制；不会重发本次任务。\n\n已完成核查并解除限制？",
            "解除结果待确认限制", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        HasPendingResult = false;
        AppendLog("用户已核查服务器结果并解除后续更新限制；原未知结果记录保留，未自动重发。");
        SetStatus("已由用户核查并解除限制。原结果待确认记录保留在日志中。");
        ReloadProfiles();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var editable = !_uploadBusy && !HasPendingResult;
        _profiles.Enabled = editable;
        _manageProfiles.Enabled = editable;
        _remoteDirectory.Enabled = editable;
        _sftpParent.Enabled = editable;
        _chooseFiles.Enabled = editable;
        _chooseFolder.Enabled = editable;
        _cancelPreview.Enabled = editable && _previewBusy;
        _upload.Enabled = editable && !_previewBusy && _plan?.Files.Count > 0 && _profiles.SelectedItem is SftpConnectionProfile && !string.IsNullOrWhiteSpace(_remoteDirectory.Text);
        _upload.Text = _uploadBusy ? "正在更新…" : "更新到服务器";
        _acknowledge.Visible = HasPendingResult;
        _close.Enabled = !_uploadBusy;
    }

    private void SetStatus(string text, Color? color = null)
    {
        _status.Text = text;
        _status.ForeColor = color ?? SystemColors.ControlText;
    }

    private void AppendLog(string text)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { Invoke(new Action(() => AppendLog(text))); }
            catch (InvalidOperationException) { }
            return;
        }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024D * 1024):N2} MiB" : bytes >= 1024 ? $"{bytes / 1024D:N1} KiB" : $"{bytes:N0} B";

    protected override void Dispose(bool disposing)
    {
        if (disposing) CancelPreview();
        base.Dispose(disposing);
    }
}

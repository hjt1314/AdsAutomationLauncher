using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>上传文件并按确认顺序在服务器执行 SQL；数据库连接信息只由服务器独立配置文件提供。</summary>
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
    private readonly string _workDirectory;
    private ScriptUpdatePlan? _plan;
    private CancellationTokenSource? _previewCancellation;
    private int _previewVersion;
    private bool _previewBusy, _uploadBusy, _loadingProfiles;
    private string _pendingTarget = "";

    private readonly TextBox _configurationPath = new() { Dock = DockStyle.Fill, PlaceholderText = @"服务器配置文件完整路径，例如 D:\SqlRunner\sql-runner.json" };
    private readonly ComboBox _pendingRequests = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(PendingChoice.Label) };
    private readonly Label _pendingInfo = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Label _sqlInfo = new() { AutoSize = true, Margin = new Padding(12, 8, 0, 0) };
    private readonly Label _resultInfo = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Text = "尚无执行结果。" };
    private readonly Button _refreshPending = new() { Text = "刷新记录", Dock = DockStyle.Fill };
    private readonly Button _query = new() { Text = "查询原任务结果", AutoSize = true, Enabled = false };
    private readonly Button _moveUp = new() { Text = "上移", AutoSize = true, Enabled = false };
    private readonly Button _moveDown = new() { Text = "下移", AutoSize = true, Enabled = false };
    private readonly DataGridView _sqlFiles = new();
    private readonly DataGridView _results = new();
    private readonly List<SqlChoice> _sqlChoices = new();
    private List<RemoteSqlExecutionTicket> _pendingTickets = new();
    private IReadOnlyList<RemoteSqlExecutionFileResult> _fileResults = Array.Empty<RemoteSqlExecutionFileResult>();
    private bool _loadingPending, _pendingLoadFailed, _untrackedPending;

    private sealed class SqlChoice(ScriptUpdateFile file)
    {
        public ScriptUpdateFile File { get; } = file;
        public bool Execute { get; set; } = true;
        public int Order { get; set; }
    }

    private sealed record PendingChoice(RemoteSqlExecutionTicket? Ticket)
    {
        public string Id => Ticket?.RequestId ?? "session-upload";
        public string Label => Ticket == null ? "本次上传结果待确认（尚无 SQL 请求记录）" : $"{Ticket.RequestId} · {Ticket.Username}@{Ticket.Host}:{Ticket.Port}";
    }
    /// <summary>包含持久化未完成请求、记录读取失败和本窗口尚无 SQL 请求记录的上传未知结果。</summary>
    public bool HasPendingResult => _pendingTickets.Count > 0 || _pendingLoadFailed || _untrackedPending;

    /// <param name="profileStore">可指定独立连接存储；不指定时读取当前用户已保存的 SFTP 方案。</param>
    /// <param name="workDirectory">指定隔离的请求记录目录；不保存数据库连接信息。</param>
    public RemoteScriptUpdateForm(SftpProfileStore? profileStore = null, string? workDirectory = null)
    {
        _profileStore = profileStore ?? new SftpProfileStore();
        _workDirectory = Path.GetFullPath(workDirectory ?? RemoteSqlExecutionManager.DefaultWorkDirectory);
        Text = "SQL 脚本更新与执行"; Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1000, 680); MinimumSize = new Size(800, 600);
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MinimizeBox = false;
        _upload.Text = "上传并执行 SQL";
        _status.Text = "请选择连接和文件，填写服务器配置路径，再核对 SQL 执行顺序。";
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 6 };
        foreach (var height in new[] { 46F, 38F, 48F }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.Controls.Add(new Label { Dock = DockStyle.Fill,
            Text = "上传文件后，按确认顺序执行勾选的 SQL，遇错停止；已经提交的变更不会自动回滚。\n数据库连接信息只保存在服务器独立 sql-runner.json 中，本窗口仅填写该文件的服务器路径。" }, 0, 0);
        layout.Controls.Add(FieldRow("未完成请求", _pendingRequests, _refreshPending), 0, 1);
        layout.Controls.Add(_pendingInfo, 0, 2); BuildTabs(); layout.Controls.Add(_tabs, 0, 3);
        layout.Controls.Add(_status, 0, 4);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        footer.Controls.AddRange(new Control[] { _close, _upload, _query, _acknowledge });
        layout.Controls.Add(footer, 0, 5); Controls.Add(layout); CancelButton = _close;
        _chooseFiles.Click += async (_, _) => await ChooseFilesAsync();
        _chooseFolder.Click += async (_, _) => await ChooseFolderAsync();
        _cancelPreview.Click += (_, _) => { CancelPreview(); SetStatus("预览已取消，请重新选择文件或文件夹。"); };
        _manageProfiles.Click += (_, _) => ManageProfiles();
        _profiles.SelectedIndexChanged += (_, _) => {
            if (_loadingProfiles) return;
            if (!HasPendingResult) _sftpParent.Text = (_profiles.SelectedItem as SftpConnectionProfile)?.SftpParentDirectory ?? "";
            UpdateMapping(); UpdatePendingInfo(); UpdateButtons();
        };
        _remoteDirectory.TextChanged += (_, _) => { UpdateMapping(); _files.Invalidate(); UpdateButtons(); };
        _sftpParent.TextChanged += (_, _) => UpdateMapping(); _configurationPath.TextChanged += (_, _) => UpdateButtons();
        _pendingRequests.SelectedIndexChanged += (_, _) => { if (!_loadingPending) SelectPending(); };
        _refreshPending.Click += (_, _) => { ReloadProfiles(); ReloadPending(); };
        _moveUp.Click += (_, _) => MoveSql(-1); _moveDown.Click += (_, _) => MoveSql(1);
        _upload.Click += async (_, _) => await UploadAsync();
        _query.Click += async (_, _) => await QueryPendingAsync(false);
        _acknowledge.Click += async (_, _) => await QueryPendingAsync(true);
        _close.Click += (_, _) => Close();
        VisibleChanged += (_, _) => {
            // 重开时重读持久记录；关闭窗口不会解除未知任务限制。
            if (Visible && !_uploadBusy) { ReloadProfiles(); ReloadPending(); }
        };
        FormClosing += (_, e) => {
            if (_uploadBusy) { e.Cancel = true; SetStatus("任务仍在进行。关闭窗口无法可靠停止服务器执行，请等待最终结果。", Color.DarkOrange); return; }
            if (_previewBusy) { CancelPreview(); SetStatus("预览已取消，请重新选择文件或文件夹。"); }
        };
        UpdateMapping(); ReloadPending();
    }

    private void BuildTabs()
    {
        var connectionPage = new TabPage("连接与目录");
        var scrolling = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var connection = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new Padding(8), ColumnCount = 1, RowCount = 6, Height = 316 };
        foreach (var height in new[] { 40F, 40F, 40F, 46F, 58F, 70F }) connection.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        connection.Controls.Add(FieldRow("SFTP 连接", _profiles, _manageProfiles), 0, 0);
        connection.Controls.Add(FieldRow("服务器目标目录", _remoteDirectory), 0, 1);
        connection.Controls.Add(FieldRow("SFTP 父目录映射", _sftpParent), 0, 2);
        connection.Controls.Add(FieldRow("服务器 SQL 配置", _configurationPath), 0, 3);
        connection.Controls.Add(_mapping, 0, 4);
        connection.Controls.Add(new Label { Dock = DockStyle.Fill,
            Text = "请先在服务器准备独立 sql-runner.json，再填写其完整路径；该文件应位于上传目录和发布暂存目录之外。\n配置只在服务器读取；客户端不提供数据库地址、账号、密码或连接串输入。\n默认 UTF-8，BOM 自动识别；其他编码由服务器 InputCodePage 指定。逐文件状态在“执行结果”页查看。" }, 0, 5);
        scrolling.Controls.Add(connection); connectionPage.Controls.Add(scrolling);
        var filePage = new TabPage("上传文件清单");
        var filesLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), ColumnCount = 1, RowCount = 3 };
        filesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); filesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); filesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var selectors = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        selectors.Controls.AddRange(new Control[] { _chooseFiles, _chooseFolder, _cancelPreview });
        filesLayout.Controls.Add(selectors, 0, 0); filesLayout.Controls.Add(_source, 0, 1);
        ConfigureFileGrid(); filesLayout.Controls.Add(_files, 0, 2); filePage.Controls.Add(filesLayout);
        var sqlPage = new TabPage("SQL 执行顺序");
        var sqlLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), ColumnCount = 1, RowCount = 3 };
        sqlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44)); sqlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); sqlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        sqlLayout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "仅 .sql 文件可执行，默认按相对文件名顺序勾选；取消勾选的 SQL 及其他附件只上传。\n仅支持纯 T-SQL + GO，不支持 :r、:connect、!! 等 SQLCMD 指令；执行前可核对顺序。" }, 0, 0);
        ConfigureSqlGrid(); sqlLayout.Controls.Add(_sqlFiles, 0, 1);
        var ordering = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        ordering.Controls.AddRange(new Control[] { _moveUp, _moveDown, _sqlInfo }); sqlLayout.Controls.Add(ordering, 0, 2); sqlPage.Controls.Add(sqlLayout);
        var resultPage = new TabPage("执行结果");
        var resultLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), ColumnCount = 1, RowCount = 2 };
        resultLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58)); resultLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        ConfigureResultGrid(); resultLayout.Controls.Add(_resultInfo, 0, 0); resultLayout.Controls.Add(_results, 0, 1); resultPage.Controls.Add(resultLayout);
        var logPage = new TabPage("更新与执行日志"); logPage.Controls.Add(_log);
        _tabs.TabPages.AddRange(new[] { connectionPage, filePage, sqlPage, resultPage, logPage });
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

    private static void ConfigureGrid(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill; grid.ReadOnly = true; grid.VirtualMode = true;
        grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false; grid.RowHeadersVisible = false;
        grid.MultiSelect = false; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.BackgroundColor = SystemColors.Window; grid.BorderStyle = BorderStyle.FixedSingle;
    }

    private void ConfigureSqlGrid()
    {
        ConfigureGrid(_sqlFiles); _sqlFiles.ReadOnly = false;
        _sqlFiles.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "执行", Width = 64, MinimumWidth = 64, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable });
        _sqlFiles.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "执行顺序", ReadOnly = true, Width = 90, MinimumWidth = 90, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable });
        _sqlFiles.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SQL 相对路径", ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _sqlFiles.CellValueNeeded += (_, e) => {
            if (e.RowIndex < 0 || e.RowIndex >= _sqlChoices.Count) return;
            var item = _sqlChoices[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => (object)item.Execute, 1 => item.Execute ? item.Order.ToString() : "仅上传", 2 => item.File.RelativePath, _ => "" };
        };
        _sqlFiles.CellValuePushed += (_, e) => {
            if (_uploadBusy || HasPendingResult || e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= _sqlChoices.Count) return;
            _sqlChoices[e.RowIndex].Execute = e.Value is true; UpdateSqlOrder();
        };
        _sqlFiles.CurrentCellDirtyStateChanged += (_, _) => { if (_sqlFiles.IsCurrentCellDirty) _sqlFiles.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _sqlFiles.SelectionChanged += (_, _) => UpdateButtons();
    }

    private void ConfigureResultGrid()
    {
        ConfigureGrid(_results);
        foreach (var column in new[] {
            new DataGridViewTextBoxColumn { HeaderText = "SQL 相对路径", FillWeight = 35, MinimumWidth = 180 },
            new DataGridViewTextBoxColumn { HeaderText = "状态", FillWeight = 15, MinimumWidth = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "退出码", FillWeight = 10, MinimumWidth = 70 },
            new DataGridViewTextBoxColumn { HeaderText = "结果说明", FillWeight = 40, MinimumWidth = 220 }
        }) { column.SortMode = DataGridViewColumnSortMode.NotSortable; _results.Columns.Add(column); }
        _results.CellValueNeeded += (_, e) => {
            if (e.RowIndex < 0 || e.RowIndex >= _fileResults.Count) return;
            var file = _fileResults[e.RowIndex];
            e.Value = e.ColumnIndex switch { 0 => file.RelativePath, 1 => file.State, 2 => file.ExitCode?.ToString() ?? "", 3 => file.Message, _ => "" };
        };
    }

    private void UpdateSqlOrder()
    {
        var order = 0;
        foreach (var item in _sqlChoices) item.Order = item.Execute ? ++order : 0;
        _sqlInfo.Text = $"勾选执行 {order} 个 SQL；按上方顺序执行";
        _sqlFiles.Invalidate(); UpdateButtons();
    }

    private void MoveSql(int offset)
    {
        if (_uploadBusy || HasPendingResult || _sqlFiles.CurrentCell == null) return;
        _sqlFiles.EndEdit();
        var index = _sqlFiles.CurrentCell.RowIndex; var destination = index + offset;
        if (index < 0 || destination < 0 || destination >= _sqlChoices.Count) return;
        (_sqlChoices[index], _sqlChoices[destination]) = (_sqlChoices[destination], _sqlChoices[index]);
        _sqlFiles.CurrentCell = _sqlFiles.Rows[destination].Cells[2]; UpdateSqlOrder();
    }

    private void ReloadPending(string? requestId = null)
    {
        requestId ??= (_pendingRequests.SelectedItem as PendingChoice)?.Id;
        try
        {
            _pendingTickets = RemoteSqlExecutionManager.LoadPending(_workDirectory); _pendingLoadFailed = false;
            var choices = _pendingTickets.Select(ticket => new PendingChoice(ticket)).ToList();
            if (_untrackedPending) choices.Add(new PendingChoice(null));
            _loadingPending = true; _pendingRequests.DataSource = choices;
            _pendingRequests.SelectedItem = choices.FirstOrDefault(item => item.Id == requestId) ?? choices.FirstOrDefault();
        }
        catch (Exception ex)
        {
            // 读取失败不能被当成“没有任务”，否则重开启动器会绕过未知执行保护。
            _pendingLoadFailed = true;
            SetStatus("无法读取未完成请求，已阻止新执行。请检查本地记录后刷新：" + ex.Message, Color.DarkRed);
            AppendLog(_status.Text);
        }
        finally { _loadingPending = false; SelectPending(); UpdateButtons(); }
    }

    private void SelectPending()
    {
        if (_pendingRequests.SelectedItem is PendingChoice { Ticket: { } ticket })
        {
            _remoteDirectory.Text = ticket.RemoteDirectory; _sftpParent.Text = ticket.SftpParentDirectory; _configurationPath.Text = ticket.ConfigurationPath;
            var match = _profiles.Items.Cast<SftpConnectionProfile>().FirstOrDefault(profile => MatchesTicket(profile, ticket));
            if (_profiles.SelectedItem is not SftpConnectionProfile selected || !MatchesTicket(selected, ticket)) _profiles.SelectedItem = match;
        }
        UpdateMapping(); UpdatePendingInfo(); UpdateButtons();
    }

    private void UpdatePendingInfo()
    {
        if (_pendingRequests.SelectedItem is PendingChoice { Ticket: { } ticket })
        {
            var matched = _profiles.SelectedItem is SftpConnectionProfile profile && MatchesTicket(profile, ticket);
            _pendingInfo.Text = $"原任务：{ticket.RemoteDirectory}\n{(matched ? "可查询原任务结果，不重新上传或执行 SQL。" : "没有匹配的连接方案，请在“连接与目录”选择或管理对应 SFTP 连接。")}";
            _pendingInfo.ForeColor = matched ? Color.DarkOrange : Color.DarkRed;
        }
        else if (_untrackedPending) { _pendingInfo.Text = "本次上传结果未知，请先核查服务器。没有 SQL 请求记录，不会自动再次执行。"; _pendingInfo.ForeColor = Color.DarkOrange; }
        else if (_pendingLoadFailed) { _pendingInfo.Text = "本地未完成请求读取失败，后续执行保持阻断。记录不会自动删除或忽略。"; _pendingInfo.ForeColor = Color.DarkRed; }
        else { _pendingInfo.Text = "没有未完成请求。服务器 SQL 配置应独立于上传目录保存。"; _pendingInfo.ForeColor = SystemColors.ControlText; }
    }

    private static bool MatchesTicket(SftpConnectionProfile profile, RemoteSqlExecutionTicket ticket) =>
        profile.Host.Trim().Equals(ticket.Host.Trim(), StringComparison.OrdinalIgnoreCase) && profile.Port == ticket.Port &&
        profile.Username == ticket.Username && (string.IsNullOrWhiteSpace(profile.HostKeyFingerprint) ||
            profile.HostKeyFingerprint.Trim().TrimEnd('=') == ticket.HostKeyFingerprint.Trim().TrimEnd('='));

    private static bool ValidConfigurationPath(string path, string remoteDirectory)
    {
        try
        {
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
                !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !RemotePublishManager.IsSafeRelativePath(path[3..])) return false;
            var full = Path.GetFullPath(path); var target = Path.GetFullPath(remoteDirectory).TrimEnd('\\', '/');
            var stage = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-publish");
            return !full.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase) && !full.StartsWith(stage + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void ShowResult(RemoteSqlExecutionResult result)
    {
        _fileResults = result.Files ?? new(); _results.RowCount = _fileResults.Count;
        _resultInfo.Text = $"请求：{(string.IsNullOrEmpty(result.RequestId) ? "尚未建立 SQL 请求" : result.RequestId)}\n服务器执行记录：{result.RemoteRunDirectory}";
        _tabs.SelectedIndex = 3;
        SetStatus((result.Pending ? "结果待确认：" : result.Success ? "执行完成：" : "执行未成功：") + result.Message,
            result.Pending ? Color.DarkOrange : result.Success ? Color.DarkGreen : Color.DarkRed);
        AppendLog(_status.Text);
        if (!string.IsNullOrEmpty(result.RequestId)) AppendLog("原请求编号：" + result.RequestId);
        if (!string.IsNullOrEmpty(result.RemoteRunDirectory)) AppendLog("服务器执行记录：" + result.RemoteRunDirectory);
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
            if (!HasPendingResult) _sftpParent.Text = selected != null && selected.Id == selectedId ? previousMapping : selected?.SftpParentDirectory ?? "";
            if (profiles.Count == 0) SetStatus("尚无已保存连接，请先通过“管理连接”新增 SFTP 配置。");
        }
        catch (Exception ex)
        {
            _profiles.DataSource = null;
            SetStatus("读取 SFTP 配置失败：" + ex.Message, Color.DarkRed);
            AppendLog(_status.Text);
        }
        finally { _loadingProfiles = false; UpdateMapping(); UpdatePendingInfo(); UpdateButtons(); }
    }

    private void ManageProfiles()
    {
        if (_uploadBusy) return;
        try
        {
            using var dialog = new SftpProfilesForm(_profileStore, allowSelection: true);
            var previousId = (_profiles.SelectedItem as SftpConnectionProfile)?.Id;
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedProfile is { } selected)
            {
                ReloadProfiles(selected.Id);
                if (!HasPendingResult) _sftpParent.Text = selected.SftpParentDirectory;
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
        _files.RowCount = 0; _sqlChoices.Clear(); _sqlFiles.RowCount = 0; UpdateSqlOrder();
        _source.Text = "正在读取文件并计算校验值…";
        SetStatus("正在生成预览；文件夹包含全部配套文件。可重新选择，或取消预览。");
        UpdateButtons();
        try
        {
            var plan = await Task.Run(() => select(cancellation.Token), cancellation.Token);
            if (version != _previewVersion || IsDisposed) return;
            _plan = plan;
            _files.RowCount = plan.Files.Count;
            _sqlChoices.Clear();
            _sqlChoices.AddRange(plan.Files.Where(file => file.RelativePath.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)).Select(file => new SqlChoice(file)));
            _sqlFiles.RowCount = _sqlChoices.Count; UpdateSqlOrder();
            _source.Text = $"{plan.SourceDescription}  ·  {plan.Files.Count:N0} 个文件 / {FormatSize(plan.Files.Sum(f => f.Length))}";
            _tabs.SelectedIndex = 2;
            SetStatus(_sqlChoices.Count == 0 ? "选择中没有 .sql 文件，请重新选择需要执行的 SQL。" : "请核对勾选和执行顺序。未勾选 SQL 及其他附件只上传。");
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
        if (_previewBusy) { _plan = null; _files.RowCount = 0; _sqlChoices.Clear(); _sqlFiles.RowCount = 0; _source.Text = "预览已取消。"; }
        _previewBusy = false;
        UpdateSqlOrder();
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
        if (_uploadBusy || _previewBusy) return;
        ReloadPending();
        if (HasPendingResult || _plan == null || _profiles.SelectedItem is not SftpConnectionProfile profile) return;
        _sqlFiles.EndEdit();
        var orderedSql = _sqlChoices.Where(item => item.Execute).Select(item => item.File.RelativePath).ToArray();
        if (orderedSql.Length == 0) { SetStatus("请至少勾选一个 SQL 文件。", Color.DarkRed); _tabs.SelectedIndex = 2; return; }
        var plan = _plan; var configurationPath = _configurationPath.Text.Trim();
        var settings = profile.ToSettings(); settings.RemoteDirectory = _remoteDirectory.Text.Trim(); settings.SftpParentDirectory = _sftpParent.Text.Trim();
        var hostKey = settings.Host.Trim() + ":" + settings.Port;
        if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint) && _trustedHosts.TryGetValue(hostKey, out var trusted)) settings.HostKeyFingerprint = trusted;
        var validationSettings = settings.Copy(); validationSettings.LocalDirectory = Path.GetDirectoryName(plan.Files[0].SourcePath)!;
        var errors = RemotePublishManager.Validate(new ServiceConfig { Publish = validationSettings });
        if (!ValidConfigurationPath(configurationPath, settings.RemoteDirectory)) errors.Add("服务器 SQL 配置必须是上传目录和发布暂存目录之外的完整 Windows .json 文件路径。");
        if (errors.Count > 0) { SetStatus(string.Join(" ", errors), Color.DarkRed); _tabs.SelectedIndex = 0; return; }
        var target = $"{settings.Username}@{settings.Host}:{settings.Port}\n服务器目录：{settings.RemoteDirectory}";
        if (!ConfirmExecution(profile.Name, settings, configurationPath, plan.Files.Count, orderedSql)) return;
        _uploadBusy = true; UpdateButtons(); _tabs.SelectedIndex = 4;
        AppendLog("—— 开始上传并执行 SQL ——"); AppendLog(target.Replace("\n", "；"));
        SetStatus("正在上传并执行 SQL。请保持连接并等待最终结果，未知状态不会自动重发。", Color.DarkBlue);
        try
        {
            var result = await Task.Run(() => RemoteScriptUpdateManager.UpdateAndExecute(plan, orderedSql, settings, configurationPath, _workDirectory,
                fingerprint => TrustHost(settings, fingerprint), AppendLog));
            ShowResult(result);
            if (result.Pending && string.IsNullOrEmpty(result.RequestId)) { _untrackedPending = true; _pendingTarget = target; }
            ReloadPending(result.RequestId);
        }
        catch
        {
            ReloadPending();
            if (_pendingTickets.Count == 0) { _untrackedPending = true; _pendingTarget = target; }
            SetStatus("结果待确认：更新或执行过程异常，无法确认服务器最终状态。请查询原任务或核查服务器，不要重复执行。", Color.DarkOrange);
            AppendLog(_status.Text); ReloadPending();
        }
        finally { _uploadBusy = false; UpdateButtons(); }
    }

    private bool ConfirmExecution(string profileName, RemotePublishSettings settings, string configurationPath, int fileCount, IReadOnlyList<string> orderedSql)
    {
        using var dialog = new Form { Text = "确认上传并执行 SQL", Font = Font, ClientSize = new Size(850, 530), MinimumSize = new Size(720, 460), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 138)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.Controls.Add(new Label { Dock = DockStyle.Fill,
            Text = $"连接：{profileName}  ·  {settings.Username}@{settings.Host}:{settings.Port}\n服务器目录：{settings.RemoteDirectory}\n服务器 SQL 配置：{configurationPath}\nSFTP 父目录映射：{(string.IsNullOrWhiteSpace(settings.SftpParentDirectory) ? "使用窗口中显示的默认映射" : settings.SftpParentDirectory)}\n上传 {fileCount:N0} 个文件，按以下顺序执行 {orderedSql.Count:N0} 个 SQL；其他文件只上传。" }, 0, 0);
        layout.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, WordWrap = false, ScrollBars = ScrollBars.Both,
            Text = string.Join(Environment.NewLine, orderedSql.Select((path, index) => $"{index + 1}、{path}")) }, 0, 1);
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Color.DarkRed,
            Text = "文件覆盖前备份并校验。SQL 报错时停止后续脚本，已经提交的数据库变更不会自动回滚。\n断线或超时后请查询原任务，不要直接再次执行。确认已核对服务器配置及 SQL 顺序后继续。" }, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        var execute = new Button { Name = "confirmSqlExecution", Text = "确认执行", AutoSize = true, DialogResult = DialogResult.OK };
        actions.Controls.AddRange(new Control[] { cancel, execute }); layout.Controls.Add(actions, 0, 3); dialog.Controls.Add(layout);
        dialog.CancelButton = cancel; dialog.AcceptButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK;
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

    private async Task QueryPendingAsync(bool acknowledge)
    {
        if (_uploadBusy || _pendingRequests.SelectedItem is not PendingChoice choice) return;
        if (choice.Ticket == null)
        {
            if (!acknowledge) return;
            if (MessageBox.Show(this, $"{_pendingTarget}\n\n本次上传尚无可查询的 SQL 请求。请先核查服务器文件与任务记录，确认上传或执行已经结束。\n解除限制不会重新上传或执行。确认已核查并解除限制？", "核查未关联请求的上传结果", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _untrackedPending = false; AppendLog("用户已核查未关联请求的上传结果，解除本次会话限制；未自动重发。"); ReloadPending(); return;
        }
        var ticket = choice.Ticket;
        if (_profiles.SelectedItem is not SftpConnectionProfile profile || !MatchesTicket(profile, ticket)) { SetStatus("请选择与原请求服务器、端口、账号和指纹匹配的 SFTP 连接。", Color.DarkRed); _tabs.SelectedIndex = 0; return; }
        if (acknowledge && MessageBox.Show(this,
            $"原请求：{ticket.RequestId}\n{ticket.Username}@{ticket.Host}:{ticket.Port}\n服务器目录：{ticket.RemoteDirectory}\n\n确认已核查服务器最终结果后，将检查原任务是否仍在运行。只有任务已经结束才可解除限制；不会重新执行 SQL。\n确认继续核查并解除限制？",
            "核查原任务并解除限制", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var settings = profile.ToSettings(); settings.RemoteDirectory = ticket.RemoteDirectory; settings.SftpParentDirectory = ticket.SftpParentDirectory;
        if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint)) settings.HostKeyFingerprint = ticket.HostKeyFingerprint;
        _uploadBusy = true; UpdateButtons(); SetStatus(acknowledge ? "正在核查原任务是否可解除限制…" : "正在查询原任务结果，不会重新执行 SQL…", Color.DarkBlue);
        try
        {
            var result = await Task.Run(() => acknowledge
                ? RemoteSqlExecutionManager.Acknowledge(ticket, settings, _workDirectory, fingerprint => TrustHost(settings, fingerprint), AppendLog)
                : RemoteSqlExecutionManager.Query(ticket, settings, _workDirectory, fingerprint => TrustHost(settings, fingerprint), AppendLog));
            ShowResult(result); ReloadPending(ticket.RequestId);
        }
        catch { SetStatus("查询或核查失败，原任务仍保留，后续执行继续阻断。请检查服务器连接与任务记录后重试查询。", Color.DarkRed); AppendLog(_status.Text); ReloadPending(ticket.RequestId); }
        finally { _uploadBusy = false; UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        var editable = !_uploadBusy && !HasPendingResult;
        _profiles.Enabled = !_uploadBusy; _manageProfiles.Enabled = !_uploadBusy;
        _remoteDirectory.Enabled = editable; _sftpParent.Enabled = editable; _configurationPath.Enabled = editable;
        _chooseFiles.Enabled = editable; _chooseFolder.Enabled = editable; _sqlFiles.ReadOnly = !editable;
        if (_sqlFiles.Columns.Count > 2) { _sqlFiles.Columns[1].ReadOnly = true; _sqlFiles.Columns[2].ReadOnly = true; }
        _cancelPreview.Enabled = editable && _previewBusy;
        var row = _sqlFiles.CurrentCell?.RowIndex ?? -1;
        _moveUp.Enabled = editable && row > 0; _moveDown.Enabled = editable && row >= 0 && row < _sqlChoices.Count - 1;
        _upload.Enabled = editable && !_previewBusy && _plan?.Files.Count > 0 && _sqlChoices.Any(item => item.Execute) && _profiles.SelectedItem is SftpConnectionProfile && !string.IsNullOrWhiteSpace(_remoteDirectory.Text) && !string.IsNullOrWhiteSpace(_configurationPath.Text);
        _upload.Text = _uploadBusy ? "任务进行中…" : "上传并执行 SQL";
        var choice = _pendingRequests.SelectedItem as PendingChoice;
        var matched = choice?.Ticket != null && _profiles.SelectedItem is SftpConnectionProfile profile && MatchesTicket(profile, choice.Ticket);
        _query.Enabled = !_uploadBusy && matched;
        _acknowledge.Visible = HasPendingResult;
        _acknowledge.Enabled = !_uploadBusy && choice != null && (choice.Ticket == null || matched);
        _pendingRequests.Enabled = !_uploadBusy && _pendingRequests.Items.Count > 0; _refreshPending.Enabled = !_uploadBusy;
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

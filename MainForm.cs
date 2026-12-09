using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>
/// 主窗体：按 SFTP 连接分组展示服务，提供远程发布、重启、停止、运行日志、历史发布归档和 SQL 更新执行入口，
/// 定时刷新运行状态（未运行 / 运行中 / 多开）。
/// </summary>
public class MainForm : Form
{
    private readonly List<ServiceConfig> _services;
    private DataGridView _grid = null!;
    private ToolStrip _toolbar = null!;
    private TabControl _serviceTabs = null!;
    private bool _rebuildingTabs;
    private readonly record struct SftpGroupKey(string Host, int Port, string Username);
    private System.Windows.Forms.Timer _refreshTimer = null!;
    private ToolStripStatusLabel _statusLabel = null!;
    private readonly Dictionary<string, (string Key, RemoteRuntimeStatus Status)> _remoteStatuses = new();
    private bool _remoteStatusBusy;
    private DateTime _nextRemoteStatusCheck = DateTime.MinValue;
    private readonly HashSet<string> _checkedServices = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PublishTaskState> _publishTasks = new();
    private readonly SemaphoreSlim _hostTrustGate = new(1, 1);
    private ToolStripButton _publishSelectedButton = null!;
    private ToolStripDropDownButton _tasksButton = null!;
    private ToolStripLabel _taskSummary = null!;
    private bool _schedulingPublishTasks;
    private bool _exitAfterPublishTasks;
    private RemoteScriptUpdateForm? _scriptUpdateForm;
    private readonly RemoteSshSelfCheckManager _sshSelfCheck = new();
    private readonly RemoteResourceMonitor _resources = new();
    private ResourceMonitorForm? _resourceForm;
    private const int MaximumPublishTasks = 2;

    private sealed class PublishTaskState
    {
        public required ServiceConfig Snapshot { get; init; }
        public required string PackageDirectory { get; init; }
        public required bool RestartOnly { get; init; }
        public bool StopOnly { get; init; }
        public bool ControlOnly => RestartOnly || StopOnly;
        public required PublishProgressForm Form { get; set; }
        public List<string> Log { get; } = new();
        public string Operation => StopOnly ? "停止" : RestartOnly ? "重启" : "发布";
        public string Status { get; set; } = "排队中";
        public string Message { get; set; } = "";
        public bool Running { get; set; }
        public bool Finished { get; set; }
        public bool Success { get; set; }
        public bool Pending { get; set; }
        public bool HasWarning { get; set; }
        public bool PendingAcknowledged { get; set; }
    }

    public MainForm()
    {
        _services = ConfigStore.Load();
        BuildUi();
        RefreshGrid();
        StartRefreshTimer();
        Disposed += (_, _) => { _scriptUpdateForm?.Dispose(); _sshSelfCheck.Dispose(); _resourceForm?.Close(); _resources.Dispose(); };
        var scriptBlock = GetScriptUpdateBlockReason();
        if (scriptBlock.Length > 0) _statusLabel.Text = scriptBlock;
    }

    private void ShowSftpProfiles()
    {
        try
        {
            using var manager = new SftpProfilesForm();
            manager.ShowDialog(this);
        }
        catch (Exception ex) { MessageBox.Show(this, "SFTP 配置读取失败：" + ex.Message, "SFTP 配置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void ShowScriptUpdate()
    {
        if (_publishTasks.Any(task => !task.Finished))
        {
            MessageBox.Show(this, "请先等待发布和重启任务结束，再更新并执行 SQL 脚本。", "任务进行中", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_publishTasks.Any(task => task.Pending && !task.PendingAcknowledged))
        {
            MessageBox.Show(this, "有发布任务结果待确认，请先从任务菜单核查服务器结果并解除等待限制。", "结果待确认", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            // 保留同一窗口的选择和待确认结果，关闭后重开不会绕过未知结果保护。
            if (_scriptUpdateForm == null || _scriptUpdateForm.IsDisposed) _scriptUpdateForm = new RemoteScriptUpdateForm();
            _scriptUpdateForm.ShowDialog(this);
        }
        catch (Exception ex) { MessageBox.Show(this, "脚本更新窗口打开失败：" + ex.Message, "SQL 脚本更新", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void ShowPublishCleanup()
    {
        if (_publishTasks.Any(task => !task.Finished || task.Pending && !task.PendingAcknowledged))
        {
            MessageBox.Show(this, "请先等待发布、重启完成并核查待确认结果，再清理历史发布。", "历史发布清理");
            return;
        }
        var block = GetScriptUpdateBlockReason();
        if (block.Length > 0) { MessageBox.Show(this, block, "历史发布清理"); return; }
        using var form = new PublishCleanupForm(_services);
        form.ShowDialog(this);
    }
    // ---------- UI ----------

    private void BuildUi()
    {
        Text = "Ads Automation 启动器";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1160, 480);
        MinimumSize = new Size(760, 360);
        StartPosition = FormStartPosition.CenterScreen;

        // 工具栏
        _toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        _toolbar.Items.Add(new ToolStripButton("SFTP 配置", null, (_, _) => ShowSftpProfiles()));
        _toolbar.Items.Add(new ToolStripButton("SQL 脚本更新", null, (_, _) => ShowScriptUpdate()));
        _toolbar.Items.Add(new ToolStripButton("历史发布清理", null, (_, _) => ShowPublishCleanup()));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(new ToolStripButton("➕ 添加服务", null, (_, _) => AddService()));
        _toolbar.Items.Add(new ToolStripButton("✏️ 编辑服务", null, (_, _) => EditService()));
        _toolbar.Items.Add(new ToolStripButton("复制服务", null, (_, _) => CopyService()));
        _toolbar.Items.Add(new ToolStripButton("🗑️ 删除服务", null, (_, _) => DeleteService()));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(new ToolStripButton("🔄 刷新", null, (_, _) => RefreshGrid()));
        _toolbar.Items.Add(new ToolStripButton("🔍 检测诊断", null, (_, _) => ShowDiagnostics()));
        _toolbar.Items.Add(new ToolStripButton("资源监控", null, (_, _) => ShowResourceMonitor()));
        _toolbar.Items.Add(new ToolStripButton("GitHub 授权", null, (_, _) => ShowGitHubAccounts()));
        _toolbar.Items.Add(new ToolStripButton("GitHub 发布", null, (_, _) => ShowGitHubPublish()));
        _toolbar.Items.Add(new ToolStripButton("GitHub 任务", null, (_, _) => ShowGitHubTasks()));
        _toolbar.Items.Add(new ToolStripButton("📂 打开配置目录", null, (_, _) => OpenConfigDir()));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(new ToolStripButton("📤 导出配置", null, (_, _) => ExportConfig()));
        _toolbar.Items.Add(new ToolStripButton("📥 导入配置", null, (_, _) => ImportConfig()));
        _toolbar.Items.Add(new ToolStripButton("⚙️ 设置", null, (_, _) => ShowSettings()));

        // 数据表格
        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        };

        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = "colSelected", HeaderText = "选择", Width = 48,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colName",
            HeaderText = "服务名", MinimumWidth = 120,
            FillWeight = 18,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colDir",
            HeaderText = "工作目录", MinimumWidth = 120,
            FillWeight = 28,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colCmd",
            HeaderText = "命令", MinimumWidth = 140,
            FillWeight = 32,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colStatus",
            HeaderText = "服务器状态", MinimumWidth = 150,
            FillWeight = 12,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colPublishKind", HeaderText = "发布类型", MinimumWidth = 66, FillWeight = 10, ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colPublish", HeaderText = "远程发布", Text = "↑ 发布", MinimumWidth = 75,
            UseColumnTextForButtonValue = true, FillWeight = 10,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colRestartRemote", HeaderText = "远程重启", Text = "重启远端 .NET",
            UseColumnTextForButtonValue = true, MinimumWidth = 115, FillWeight = 12,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colStopRemote", HeaderText = "远程停止", Text = "停止服务",
            UseColumnTextForButtonValue = true, MinimumWidth = 90, FillWeight = 10,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colLogs", HeaderText = "远程日志", Text = "运行日志",
            UseColumnTextForButtonValue = true, MinimumWidth = 85, FillWeight = 10,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colTask", HeaderText = "任务状态", MinimumWidth = 100, FillWeight = 12,
            UseColumnTextForButtonValue = false, ReadOnly = true,
        });
        _grid.Columns["colTask"]!.DisplayIndex = 2;
        _grid.Columns["colSelected"]!.Frozen = true;
        _grid.Columns["colName"]!.Frozen = true;
        _grid.RowTemplate.Height = 32;
        _grid.ColumnHeadersHeight = 34;
        _grid.CellClick += OnGridCellClick;
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Space || _grid.CurrentRow?.Tag is not ServiceConfig service) return;
            TogglePublishSelection(service);
            e.Handled = e.SuppressKeyPress = true;
        };

        var publishToolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
        _publishSelectedButton = new ToolStripButton("发布已选（0）", null, (_, _) => PublishSelectedServices()) { Enabled = false };
        publishToolbar.Items.Add(_publishSelectedButton);
        publishToolbar.Items.Add(new ToolStripButton("全选当前页", null, (_, _) =>
        {
            foreach (DataGridViewRow row in _grid.Rows)
                if (row.Tag is ServiceConfig service) _checkedServices.Add(service.Id);
            RefreshPublishSelection();
        }));
        publishToolbar.Items.Add(new ToolStripButton("清空选择", null, (_, _) => { _checkedServices.Clear(); RefreshPublishSelection(); }));
        publishToolbar.Items.Add(new ToolStripSeparator());
        _tasksButton = new ToolStripDropDownButton("任务（0）");
        _tasksButton.DropDownOpening += (_, _) => BuildPublishTaskMenu();
        publishToolbar.Items.Add(_tasksButton);
        _taskSummary = new ToolStripLabel("勾选服务后批量发布 · 最多同时执行 2 个") { ForeColor = SystemColors.GrayText };
        publishToolbar.Items.Add(_taskSummary);

        // 状态栏
        var statusStrip = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel("就绪");
        statusStrip.Items.Add(_statusLabel);

        _serviceTabs = new TabControl { Dock = DockStyle.Fill, ShowToolTips = true };
        _serviceTabs.SelectedIndexChanged += (_, _) =>
        {
            if (!_rebuildingTabs) RefreshVisibleServices();
        };
        Controls.Add(_serviceTabs);
        Controls.Add(publishToolbar);
        Controls.Add(_toolbar);
        Controls.Add(statusStrip);

        // 工具栏需置顶
        _toolbar.Dock = DockStyle.Top;
        _grid.Dock = DockStyle.Fill;
    }

    private void StartRefreshTimer()
    {
        _refreshTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _refreshTimer.Tick += (_, _) =>
        {
            RefreshStatusOnly();
            _ = _resources.TickAsync(_services);
            if (_sshSelfCheck.Enabled && !_sshSelfCheck.IsBusy && DateTime.UtcNow >= _sshSelfCheck.NextCheckUtc && !_remoteStatusBusy)
            {
                var block = _publishTasks.Any(task => !task.Finished || task.Pending && !task.PendingAcknowledged)
                    ? "发布、重启、停止任务进行中或结果待确认"
                    : _scriptUpdateForm?.Visible == true ? "SQL 脚本更新窗口已打开" : GetScriptUpdateBlockReason();
                _ = _sshSelfCheck.TickAsync(_services, block);
            }
            if (!_sshSelfCheck.IsBusy && DateTime.UtcNow >= _nextRemoteStatusCheck) _ = RefreshRemoteStatusAsync();
        };
        FormClosed += (_, _) => { _refreshTimer.Stop(); _refreshTimer.Dispose(); };
        _refreshTimer.Start();
    }

    // ---------- 数据 ----------
    private void ShowGitHubAccounts()
    {
        try { using var form = new GitHubAccountForm(); form.ShowDialog(this); }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
    }

    private void ShowGitHubPublish()
    {
        if (_grid.CurrentRow == null) return;
        var service = GetServiceForRow(_grid.CurrentRow.Index);
        if (service == null) return;
        try
        {
            using var form = new GitHubPublishForm(service, () =>
                _publishTasks.Any(t => t.Snapshot.Id == service.Id && (!t.Finished || t.Pending && !t.PendingAcknowledged)) || GetScriptUpdateBlockReason().Length > 0);
            form.ShowDialog(this);
        }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
    }

    private void ShowGitHubTasks()
    {
        try { using var form = new GitHubPublishForm(null); form.ShowDialog(this); }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
    }

    private bool HasBlockingGitHubTasks(string? serviceId = null)
    {
        try
        {
            if (!new GitHubRunStore().HasPending(serviceId)) return false;
            MessageBox.Show(this, "存在未结束或结果待确认的 GitHub 任务，请先在“GitHub 任务”中查询或核查后，再删除服务或导入配置。",
                "GitHub 任务待处理", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
        return true;
    }

    private void ShowResourceMonitor()
    {
        if (_resourceForm == null || _resourceForm.IsDisposed) _resourceForm = new ResourceMonitorForm(_resources);
        if (!_resourceForm.Visible) _resourceForm.Show(this);
        if (_resourceForm.WindowState == FormWindowState.Minimized) _resourceForm.WindowState = FormWindowState.Normal;
        _resourceForm.Activate();
    }

    private static SftpGroupKey GetSftpGroup(ServiceConfig service)
    {
        var settings = service.Publish;
        return string.IsNullOrWhiteSpace(settings?.Host)
            ? new SftpGroupKey("", 0, "")
            : new SftpGroupKey(settings.Host.Trim().ToUpperInvariant(), settings.Port, settings.Username.Trim());
    }

    private void RefreshGrid()
    {
        var hadTabs = _serviceTabs.TabCount > 0;
        var previousGroup = _serviceTabs.SelectedTab?.Tag as SftpGroupKey?;
        _rebuildingTabs = true;
        _serviceTabs.SuspendLayout();
        try
        {
            // 表格复用，先移出旧页，避免释放页签时一并释放表格。
            _grid.Parent = null;
            var oldPages = _serviceTabs.TabPages.Cast<TabPage>().ToArray();
            _serviceTabs.TabPages.Clear();
            foreach (var page in oldPages) page.Dispose();

            var groups = _services.GroupBy(GetSftpGroup).OrderBy(group => group.Key.Host.Length == 0);
            foreach (var group in groups)
            {
                var connection = group.First().Publish;
                var label = group.Key.Host.Length == 0 ? "未配置 SFTP"
                    : $"{group.Key.Username}@{connection.Host.Trim()}:{group.Key.Port}";
                _serviceTabs.TabPages.Add(new TabPage($"{label}（{group.Count()}）")
                {
                    Tag = group.Key, ToolTipText = label, UseVisualStyleBackColor = true,
                });
            }
            var allPage = new TabPage($"全部（{_services.Count}）") { UseVisualStyleBackColor = true };
            _serviceTabs.TabPages.Add(allPage);
            _serviceTabs.SelectedTab = hadTabs && previousGroup == null ? allPage
                : _serviceTabs.TabPages.Cast<TabPage>().FirstOrDefault(page =>
                    page.Tag is SftpGroupKey key && key == previousGroup) ?? _serviceTabs.TabPages[0];
        }
        finally
        {
            _serviceTabs.ResumeLayout();
            _rebuildingTabs = false;
        }
        RefreshVisibleServices();
        _nextRemoteStatusCheck = DateTime.MinValue;
    }

    private void RefreshVisibleServices()
    {
        var page = _serviceTabs.SelectedTab;
        if (page == null) return;
        var selectedId = (_grid.CurrentRow?.Tag as ServiceConfig)?.Id;
        var sortColumn = _grid.SortedColumn;
        var sortDirection = _grid.SortOrder == SortOrder.Descending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
        page.Controls.Add(_grid);
        var group = page.Tag as SftpGroupKey?;
        _grid.Rows.Clear();
        foreach (var svc in _services.Where(service => group == null || GetSftpGroup(service) == group))
        {
            var idx = _grid.Rows.Add();
            _grid.Rows[idx].Cells["colSelected"].Value = _checkedServices.Contains(svc.Id);
            _grid.Rows[idx].Cells["colName"].Value = svc.Name;
            _grid.Rows[idx].Cells["colDir"].Value = svc.WorkingDirectory;
            _grid.Rows[idx].Cells["colCmd"].Value = svc.Command;
            _grid.Rows[idx].Cells["colStatus"].Value = ServerStatus(svc).Text;
            _grid.Rows[idx].Tag = svc;
            _grid.Rows[idx].Cells["colPublishKind"].Value = svc.Publish?.Kind == PublishKind.StaticFiles ? "前端" : ".NET";
            _grid.Rows[idx].Cells["colPublish"].ToolTipText = $"{svc.Publish?.Host} → {svc.Publish?.RemoteDirectory}";

            if (svc.Publish?.Kind == PublishKind.StaticFiles)
                _grid.Rows[idx].Cells["colRestartRemote"] = new DataGridViewTextBoxCell
                { Value = "不适用", Style = new DataGridViewCellStyle { ForeColor = SystemColors.GrayText } };
            else
                _grid.Rows[idx].Cells["colRestartRemote"].ToolTipText = "使用服务器现有 DLL 重启，不构建或更新业务文件。";
            _grid.Rows[idx].Cells["colRestartRemote"].ReadOnly = true;
            if (svc.Publish?.Kind == PublishKind.StaticFiles)
                _grid.Rows[idx].Cells["colStopRemote"] = new DataGridViewTextBoxCell
                { Value = "不适用", Style = new DataGridViewCellStyle { ForeColor = SystemColors.GrayText } };
            else
                _grid.Rows[idx].Cells["colStopRemote"].ToolTipText = "仅停止该服务器上的目标进程，不更新文件或重新启动。";
            _grid.Rows[idx].Cells["colStopRemote"].ReadOnly = true;
            ApplyStatusColor(idx);
        }

        if (sortColumn != null) _grid.Sort(sortColumn, sortDirection);
        var selectedRow = _grid.Rows.Cast<DataGridViewRow>()
            .FirstOrDefault(row => (row.Tag as ServiceConfig)?.Id == selectedId);
        if (selectedRow != null)
        {
            _grid.ClearSelection();
            _grid.CurrentCell = selectedRow.Cells[0];
            selectedRow.Selected = true;
        }
        RefreshPublishSelection();
        RefreshPublishTaskState();
        _statusLabel.Text = $"当前 {_grid.Rows.Count} / 全部 {_services.Count} 个服务  |  服务器状态每 10 秒检查  |  配置文件：{ConfigStore.ConfigPath}";
    }

    private void RefreshStatusOnly()
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            var svc = GetServiceForRow(row.Index);
            if (svc == null) continue;

            var status = ServerStatus(svc);
            row.Cells["colStatus"].Value = status.Text;
            row.Cells["colStatus"].ToolTipText = status.Detail + (status.CheckedUtc == DateTime.MinValue ? "" : "\n检查时间：" + status.CheckedUtc.ToLocalTime().ToString("HH:mm:ss"));
            ApplyStatusColor(row.Index);
        }
    }

    private void ApplyStatusColor(int rowIndex)
    {
        var cell = _grid.Rows[rowIndex].Cells["colStatus"];
        var status = cell.Value?.ToString();
        cell.Style.ForeColor = status switch
        {
            "未运行" or "静态文件" or "未配置远程" or "查询中" or "状态过期" => SystemColors.GrayText,
            { } value when value.StartsWith("运行中") || value.StartsWith("健康正常") => Color.Green,
            _ => Color.Red,
        };
        cell.Style.Font = new Font(_grid.Font, FontStyle.Bold);
    }

    private DataGridViewCell GetStatusCell(int rowIndex)
        => _grid.Rows[rowIndex].Cells["colStatus"];

    private ServiceConfig? GetServiceForRow(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _grid.Rows.Count) return null;
        return _grid.Rows[rowIndex].Tag as ServiceConfig;
    }

    // ---------- 事件 ----------

    private void OnGridCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var selected = GetServiceForRow(e.RowIndex);
        var columnName = _grid.Columns[e.ColumnIndex].Name;
        if (columnName == "colSelected") { if (selected != null) TogglePublishSelection(selected); return; }
        if (columnName == "colTask")
        {
            var task = _publishTasks.LastOrDefault(item => item.Snapshot.Id == selected?.Id);
            if (task != null) ShowPublishTask(task);
            return;
        }
        if (columnName == "colLogs") { if (selected != null) ShowRuntimeLogs(selected); return; }
        if (columnName == "colStopRemote")
        {
            if (selected?.Publish?.Kind == PublishKind.DotNet) PublishService(selected, stopOnly: true);
            return;
        }
        if (columnName == "colRestartRemote")
        {
            if (selected?.Publish?.Kind == PublishKind.DotNet) PublishService(selected, restartOnly: true);
            return;
        }
        if (columnName == "colPublish") { if (selected != null) PublishService(selected); return; }

    }

    // ---------- 服务操作 ----------

    private void AddService()
    {
        var form = new ServiceEditForm(new ServiceConfig
        {
            Name = "新服务",
            Publish = new RemotePublishSettings { BuildBeforePublish = true },
            WorkingDirectory = @"C:\Services\",
            Command = "dotnet YourApp.dll --environment=Production",
        });
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            _services.Add(form.Result!);
            ConfigStore.Save(_services);
            RefreshGrid();
            _statusLabel.Text = $"已添加服务：{form.Result!.Name}";
        }
    }

    private void EditService()
    {
        if (_grid.CurrentRow == null) return;
        var idx = _grid.CurrentRow.Index;
        var svc = GetServiceForRow(idx);
        if (svc == null) return;

        if (IsPublishing(svc)) return;

        // 完整携带原配置（含本地源码目录、项目路径、跳过规则等），编辑时才能看到/保留
        var form = new ServiceEditForm(new ServiceConfig
        {
            Id = svc.Id,
            Name = svc.Name,
            WorkingDirectory = svc.WorkingDirectory,
            Command = svc.Command,
            LocalSourceDir = svc.LocalSourceDir,
            ProjectPath = svc.ProjectPath,
            SkipDefaultConfigs = svc.SkipDefaultConfigs,
            UpdateSkipPatterns = svc.UpdateSkipPatterns,
            Publish = svc.Publish?.Copy() ?? new RemotePublishSettings(),
            GitHub = svc.GitHub?.Copy() ?? new(),
        });
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            _services[_services.IndexOf(svc)] = form.Result!;
            ConfigStore.Save(_services);
            RefreshGrid();
            _statusLabel.Text = $"已保存服务：{form.Result!.Name}";
        }
    }

    private void CopyService()
    {
        if (_grid.CurrentRow == null) return;
        var source = GetServiceForRow(_grid.CurrentRow.Index);
        if (source == null || IsPublishing(source)) return;

        using var form = new ServiceCopyForm(source);
        if (form.ShowDialog(this) != DialogResult.OK || form.Result == null) return;
        var copy = form.Result;
        try
        {
            ConfigStore.Save(_services.Append(copy).ToList());
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "复制保存失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        _services.Add(copy);
        RefreshGrid();
        _statusLabel.Text = $"已复制服务：{copy.Name}";
    }

    private void DeleteService()
    {
        if (_grid.CurrentRow == null) return;
        var idx = _grid.CurrentRow.Index;
        var svc = GetServiceForRow(idx);
        if (svc == null) return;

        if (IsPublishing(svc)) return;
        if (HasBlockingGitHubTasks(svc.Id)) return;

        var confirm = MessageBox.Show(
            this,
            $"确定删除服务「{svc.Name}」？\n（不会停止其已启动的 cmd 窗口）",
            "删除服务",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        if (HasBlockingGitHubTasks(svc.Id)) return;
        _services.Remove(svc);
        ConfigStore.Save(_services);
        RefreshGrid();
        _statusLabel.Text = $"已删除服务：{svc.Name}";
    }

    private void StartAll()
    {
        foreach (var svc in _services)
        {
            StartService(svc, silent: true);
        }
        RefreshGrid();
    }

    private void StopAll()
    {
        var running = _services.Count(svc => svc.Publish?.Kind != PublishKind.StaticFiles && ProcessManager.GetStatus(svc).IsRunning);
        if (running == 0)
        {
            _statusLabel.Text = "没有正在运行的 cmd";
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"确定停止全部 {running} 个正在运行的 cmd 实例吗？",
            "停止全部",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        var stopped = 0;
        foreach (var svc in _services)
        {
            if (svc.Publish?.Kind != PublishKind.StaticFiles) stopped += ProcessManager.Stop(svc);
        }
        RefreshGrid();
        _statusLabel.Text = stopped > 0 ? $"已停止 {stopped} 个 cmd 实例" : "没有正在运行的 cmd";
    }

    private void StartService(ServiceConfig svc, bool silent = false)
    {
        if (svc.Publish?.Kind == PublishKind.StaticFiles) return;
        // 多开检测：已存在运行实例时提示
        var status = ProcessManager.GetStatus(svc);
        if (status.IsRunning)
        {
            var msg = status.IsMultiOpen
                ? $"「{svc.Name}」已检测到 {status.InstanceCount} 个实例（多开）。\n确定再启动一个吗？"
                : $"「{svc.Name}」已经在运行。\n确定再启动一个实例（多开）吗？";
            var answer = MessageBox.Show(
                this,
                msg,
                "检测到运行实例",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                _statusLabel.Text = $"已取消启动「{svc.Name}」（存在运行实例）";
                return;
            }
        }

        if (ProcessManager.Start(svc, out var error))
        {
            _statusLabel.Text = $"已启动「{svc.Name}」：{svc.Command}";
        }
        else
        {
            if (!silent)
            {
                MessageBox.Show(this, $"启动失败：{error}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            _statusLabel.Text = $"启动失败「{svc.Name}」：{error}";
        }

        RefreshStatusOnly();
    }

    private void StopService(ServiceConfig svc)
    {
        // 停止预览：列出将停止的窗口，防止误杀（如窗口标题匹配错乱）
        var preview = ProcessManager.PreviewStop(svc);

        // 匹配到多个窗口时，先展示确认，避免"点一个停全部"的误杀
        if (preview.Count > 1)
        {
            var lines = string.Join(Environment.NewLine, preview.Select(p => "  " + p));
            var confirm = MessageBox.Show(this,
                $"「{svc.Name}」匹配到 {preview.Count} 个窗口：\n\n{lines}\n\n" +
                "确定全部停止吗？（如果这些窗口属于不同服务，请点「取消」，再用「🔍 检测诊断」排查）",
                "停止确认",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
            {
                _statusLabel.Text = $"已取消停止「{svc.Name}」";
                return;
            }
        }

        var count = ProcessManager.Stop(svc);
        _statusLabel.Text = count > 0
            ? $"已停止「{svc.Name}」{count} 个实例"
            : $"「{svc.Name}」没有检测到运行中的 cmd";
        RefreshStatusOnly();
    }

    /// <summary>设置对话框：打包保存目录。</summary>
    private void ShowSettings()
    {
        var settings = AppSettingsStore.Load();

        using var form = new Form
        {
            Text = "设置",
            Size = new Size(620, 300),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 5,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        // 打包保存目录（带浏览按钮）
        root.Controls.Add(new Label
        {
            Text = "打包保存目录（本地打包 / 打包发布包的默认保存位置）",
            Dock = DockStyle.Fill,
        }, 0, 0);
        var dirRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        var pkgDirBox = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 6, 0) };
        pkgDirBox.Text = settings.PackageOutputDir;
        var pkgDirBrowse = new Button { Text = "浏览…", Dock = DockStyle.Fill };
        pkgDirBrowse.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "选择打包保存目录（留空则每次手动选择）",
                SelectedPath = Directory.Exists(pkgDirBox.Text) ? pkgDirBox.Text : "",
                UseDescriptionForTitle = true,
            };
            if (fbd.ShowDialog(form) == DialogResult.OK)
                pkgDirBox.Text = fbd.SelectedPath;
        };
        dirRow.Controls.Add(pkgDirBox, 0, 0);
        dirRow.Controls.Add(pkgDirBrowse, 1, 0);
        root.Controls.Add(dirRow, 0, 1);

        var tip = new Label
        {
            Text = "打包保存目录：留空 = 每次弹窗手动选择（会记住上次位置）；\n" +
                   "配置后 = 打包默认直接保存到该目录（本地打包可一键出包）。",
            ForeColor = SystemColors.GrayText,
            Dock = DockStyle.Fill,
            AutoSize = false,
            Padding = new Padding(0, 8, 0, 0),
        };
        root.Controls.Add(tip, 0, 2);

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
        };
        var save = new Button { Text = "保存", Width = 96, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Width = 96, DialogResult = DialogResult.Cancel };
        btnPanel.Controls.Add(cancel);
        btnPanel.Controls.Add(save);
        root.Controls.Add(btnPanel, 0, 4);

        form.Controls.Add(root);
        form.AcceptButton = save;
        form.CancelButton = cancel;

        if (form.ShowDialog(this) != DialogResult.OK) return;

        settings.PackageOutputDir = pkgDirBox.Text.Trim();
        AppSettingsStore.Save(settings);
        _statusLabel.Text = "设置已保存";
    }

    /// <summary>打包发布包：选择 publish 目录 → 按跳过规则打包为 zip。</summary>
    private void CreatePackage()
    {
        // 选择要打包的源目录（如 dotnet publish 输出目录）
        using var fbd = new FolderBrowserDialog
        {
            Description = "选择要打包的发布目录（dotnet publish 输出目录）",
            UseDescriptionForTitle = true,
        };
        if (fbd.ShowDialog(this) != DialogResult.OK) return;

        var sourceDir = fbd.SelectedPath;
        if (!Directory.Exists(sourceDir))
        {
            MessageBox.Show(this, $"目录不存在：{sourceDir}", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 选择保存位置（优先设置里配置的固定目录，其次记忆目录，默认桌面）
        var settings = AppSettingsStore.Load();
        var defaultDir = Directory.Exists(settings.PackageOutputDir)
            ? settings.PackageOutputDir
            : Directory.Exists(settings.LastPackageDir)
                ? settings.LastPackageDir
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var defaultName = new DirectoryInfo(sourceDir).Name + "-publish.zip";
        using var sfd = new SaveFileDialog
        {
            Title = "保存发布包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = defaultName,
            InitialDirectory = defaultDir,
            DefaultExt = "zip",
            AddExtension = true,
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        var zipPath = sfd.FileName;

        // 记住本次目录
        var chosenDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(chosenDir) && chosenDir != settings.LastPackageDir)
        {
            settings.LastPackageDir = chosenDir;
            AppSettingsStore.Save(settings);
        }

        // 打包（使用默认跳过规则）
        try
        {
            var result = UpdateManager.CreatePackage(sourceDir, zipPath, null);
            var msg = $"打包完成：\n  源目录：{sourceDir}\n  发布包：{zipPath}\n\n" +
                      $"已打包 {result.Copied} 个文件，跳过 {result.Skipped} 个，失败 {result.Failed} 个。\n\n" +
                      $"跳过示例：{string.Join("、", result.SkippedFiles.Take(8))}";

            if (result.Skipped > 8) msg += $" 等共 {result.Skipped} 个";
            if (result.Errors.Count > 0)
                msg += "\n\n失败明细：\n" + string.Join("\n", result.Errors.Take(20));

            MessageBox.Show(this, msg, "打包发布包",
                MessageBoxButtons.OK,
                result.Failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            _statusLabel.Text = $"已打包 {result.Copied} 个文件 → {zipPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打包失败：{ex.Message}", "错误",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>

    /// <summary>
    /// 通用构建进度窗口：后台执行构建函数，实时显示日志，完成后可关闭。
    /// </summary>
    private void ShowBuildProgress(string title, Func<BuildResult> build, Action<BuildResult>? onDone = null)
    {
        using var progressForm = new Form
        {
            Text = title,
            Size = new Size(680, 420),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            MinimizeBox = false,
            MaximizeBox = false,
        };
        var logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9F),
        };
        var closeBtn = new Button { Text = "打包中…", Dock = DockStyle.Bottom, Height = 34, Enabled = false };
        closeBtn.Click += (_, _) => progressForm.Close();
        progressForm.Controls.Add(logBox);
        progressForm.Controls.Add(closeBtn);
        progressForm.FormClosing += (_, e) => { if (!closeBtn.Enabled) e.Cancel = true; };

        BuildResult? buildResult = null;
        var thread = new Thread(() =>
        {
            try
            {
                buildResult = build();
                progressForm.BeginInvoke(() =>
                {
                    logBox.AppendText(Environment.NewLine + string.Join(Environment.NewLine, buildResult.Log));
                    logBox.AppendText(Environment.NewLine + (buildResult.Success
                        ? $"== 打包完成：{buildResult.Copied} 个文件，跳过 {buildResult.Skipped}，失败 {buildResult.Failed} =="
                        : "== 打包失败 =="));
                    if (buildResult.Errors.Count > 0)
                        logBox.AppendText(Environment.NewLine + "错误：" + string.Join(Environment.NewLine, buildResult.Errors));
                    closeBtn.Text = "关闭";
                    closeBtn.Enabled = true;
                    onDone?.Invoke(buildResult);
                });
            }
            catch (Exception ex)
            {
                progressForm.BeginInvoke(() =>
                {
                    logBox.AppendText(Environment.NewLine + "异常：" + ex.Message);
                    closeBtn.Text = "关闭";
                    closeBtn.Enabled = true;
                });
            }
        });
        thread.IsBackground = true;
        progressForm.Shown += (_, _) => thread.Start();

        progressForm.ShowDialog(this);
    }

    /// <summary>
    /// 行内版本地打包：优先使用该服务配置的本地源码目录（LocalSourceDir），
    /// 未配置时退化为手动选择源码目录。项目路径复用服务的 ProjectPath（可留空自动查找）。
    /// </summary>
    private void LocalSourcePackage(ServiceConfig svc)
    {
        // ===== 一键打包模式：配置齐全时直接打包，无任何弹窗 =====
        // 需要：本地源码目录已配置且存在 + 设置里配置了打包输出目录
        var settings = AppSettingsStore.Load();
        var srcOk = !string.IsNullOrWhiteSpace(svc.LocalSourceDir) && Directory.Exists(svc.LocalSourceDir);
        var outOk = !string.IsNullOrWhiteSpace(settings.PackageOutputDir) && Directory.Exists(settings.PackageOutputDir);

        if (srcOk && outOk)
        {
            // 项目路径：优先服务配置；否则扫描（唯一项目可自动，多个项目需选择）
            string? oneClickProject = null;
            if (!string.IsNullOrWhiteSpace(svc.ProjectPath))
            {
                var probe = Path.Combine(svc.LocalSourceDir, svc.ProjectPath.Replace('\\', '/'));
                if (File.Exists(probe))
                    oneClickProject = svc.ProjectPath.Replace('\\', '/');
            }
            if (oneClickProject == null)
            {
                var foundProjects = LocalBuildManager.ScanProjects(svc.LocalSourceDir);
                if (foundProjects.Count == 1)
                {
                    oneClickProject = Path.GetRelativePath(svc.LocalSourceDir, foundProjects[0]).Replace('\\', '/');
                }
                else if (foundProjects.Count > 1)
                {
                    // 多项目且未配置 ProjectPath：退化为交互选择
                    oneClickProject = null;
                }
                else
                {
                    MessageBox.Show(this, $"在 {svc.LocalSourceDir} 下未找到 .csproj 项目文件。",
                        "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            if (oneClickProject != null)
            {
                // 一键打包：自动命名（服务名-项目名-时间戳），直接执行
                var oneClickProjectName = Path.GetFileNameWithoutExtension(oneClickProject);
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var oneClickZip = Path.Combine(settings.PackageOutputDir,
                    $"{svc.Name}-{oneClickProjectName}-{stamp}.zip");

                _statusLabel.Text = $"正在打包「{svc.Name}」...";
                ShowBuildProgress($"正在一键打包「{svc.Name}」...",
                    () => LocalBuildManager.BuildPackage(svc.LocalSourceDir, oneClickProject, oneClickZip, svc),
                    r =>
                    {
                        _statusLabel.Text = r.Success
                            ? $"「{svc.Name}」打包完成 → {oneClickZip}"
                            : $"「{svc.Name}」打包未完成";
                        MessageBox.Show(this,
                            r.Success
                                ? $"「{svc.Name}」打包完成：\n{oneClickZip}\n\n" +
                                  $"覆盖 {r.Copied}，跳过 {r.Skipped}，失败 {r.Failed}"
                                : $"「{svc.Name}」打包失败：\n{string.Join("\n", r.Errors.Take(10))}",
                            r.Success ? "打包完成" : "打包失败",
                            MessageBoxButtons.OK,
                            r.Success ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                    });
                return;
            }
            // projectRel == null 且多项目：继续走下方交互流程
        }

        string sourceDir;
        string? preProjectRel = null;

        if (!string.IsNullOrWhiteSpace(svc.LocalSourceDir) && Directory.Exists(svc.LocalSourceDir))
        {
            sourceDir = svc.LocalSourceDir;
        }
        else
        {
            // 未配置本地源码目录：弹窗选择
            using var fbd = new FolderBrowserDialog
            {
                Description = "选择本地源码目录（仓库根目录）",
                UseDescriptionForTitle = true,
            };
            if (fbd.ShowDialog(this) != DialogResult.OK) return;
            sourceDir = fbd.SelectedPath;
            if (!Directory.Exists(sourceDir))
            {
                MessageBox.Show(this, $"目录不存在：{sourceDir}", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        // 项目路径：优先复用服务配置的 ProjectPath
        if (!string.IsNullOrWhiteSpace(svc.ProjectPath))
        {
            var probe = Path.Combine(sourceDir, svc.ProjectPath.Replace('\\', '/'));
            if (File.Exists(probe))
                preProjectRel = svc.ProjectPath.Replace('\\', '/');
        }

        // 扫描项目
        var projects = LocalBuildManager.ScanProjects(sourceDir);
        if (projects.Count == 0)
        {
            MessageBox.Show(this, $"在 {sourceDir} 下未找到 .csproj 项目文件。",
                "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string projectRel;
        if (preProjectRel != null)
        {
            projectRel = preProjectRel;
        }
        else if (projects.Count == 1)
        {
            projectRel = Path.GetRelativePath(sourceDir, projects[0]).Replace('\\', '/');
        }
        else
        {
            var relProjects = projects
                .Select(p => Path.GetRelativePath(sourceDir, p).Replace('\\', '/'))
                .ToList();
            using var picker = new Form
            {
                Text = "选择要打包的项目",
                Size = new Size(560, 320),
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false,
            };
            var list = new ListBox
            {
                Dock = DockStyle.Fill,
                DataSource = relProjects,
                ScrollAlwaysVisible = true,
            };
            var ok = new Button { Text = "确定", Dock = DockStyle.Bottom, Height = 34 };
            ok.Click += (_, _) => picker.DialogResult = DialogResult.OK;
            picker.Controls.Add(list);
            picker.Controls.Add(ok);
            picker.AcceptButton = ok;
            if (picker.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0)
                return;
            projectRel = relProjects[list.SelectedIndex];
        }

        // 选择 zip 保存位置（优先设置的固定目录，其次记忆目录）
        var defaultDir = Directory.Exists(settings.PackageOutputDir)
            ? settings.PackageOutputDir
            : Directory.Exists(settings.LastPackageDir)
                ? settings.LastPackageDir
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var projectName = Path.GetFileNameWithoutExtension(projectRel);
        var defaultName = $"{svc.Name}-{projectName}-publish.zip";
        using var sfd = new SaveFileDialog
        {
            Title = $"保存发布包（{svc.Name}）",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = defaultName,
            InitialDirectory = defaultDir,
            DefaultExt = "zip",
            AddExtension = true,
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        var zipPath = sfd.FileName;

        var chosenDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(chosenDir) && chosenDir != settings.LastPackageDir)
        {
            settings.LastPackageDir = chosenDir;
            AppSettingsStore.Save(settings);
        }

        // 确认并执行
        var confirm = MessageBox.Show(this,
            $"将从本地源码打包：\n\n" +
            $"源码目录：{sourceDir}\n" +
            $"项目：{projectRel}\n" +
            $"发布包：{zipPath}\n\n" +
            "流程：dotnet publish → 按跳过规则打包（appsettings*.json、pdb 等不进入包）。\n" +
            "生成的 zip 可拷到线上用「📦 更新服务文件」直接发布。\n\n确定继续吗？",
            "本地源码打包",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        ShowBuildProgress($"正在本地打包「{svc.Name}」...",
            () => LocalBuildManager.BuildPackage(sourceDir, projectRel, zipPath, svc),
            r => _statusLabel.Text = r.Success
                ? $"「{svc.Name}」本地打包完成 → {zipPath}"
                : $"「{svc.Name}」本地打包未完成");
    }

    /// <summary>本地源码打包：选择本地源码目录 → 选项目 → publish → 打包 zip（不依赖 Git）。</summary>
    private void LocalSourcePackage()
    {
        // 1) 选择本地源码目录
        using var fbd = new FolderBrowserDialog
        {
            Description = "选择本地源码目录（仓库根目录）",
            UseDescriptionForTitle = true,
        };
        if (fbd.ShowDialog(this) != DialogResult.OK) return;
        var sourceDir = fbd.SelectedPath;
        if (!Directory.Exists(sourceDir))
        {
            MessageBox.Show(this, $"目录不存在：{sourceDir}", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 2) 扫描项目文件
        var projects = LocalBuildManager.ScanProjects(sourceDir);
        if (projects.Count == 0)
        {
            MessageBox.Show(this, $"在 {sourceDir} 下未找到 .csproj 项目文件。",
                "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 3) 选择要打包的项目
        var relProjects = projects
            .Select(p => Path.GetRelativePath(sourceDir, p).Replace('\\', '/'))
            .ToList();
        string projectRel;
        if (relProjects.Count == 1)
        {
            projectRel = relProjects[0];
        }
        else
        {
            using var picker = new Form
            {
                Text = "选择要打包的项目",
                Size = new Size(560, 320),
                StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false,
            };
            var list = new ListBox
            {
                Dock = DockStyle.Fill,
                DataSource = relProjects,
                ScrollAlwaysVisible = true,
            };
            var ok = new Button { Text = "确定", Dock = DockStyle.Bottom, Height = 34 };
            ok.Click += (_, _) => picker.DialogResult = DialogResult.OK;
            picker.Controls.Add(list);
            picker.Controls.Add(ok);
            picker.AcceptButton = ok;
            if (picker.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0)
                return;
            projectRel = relProjects[list.SelectedIndex];
        }

        // 4) 选择 zip 保存位置（优先设置的固定目录，其次记忆目录）
        var settings = AppSettingsStore.Load();
        var defaultDir = Directory.Exists(settings.PackageOutputDir)
            ? settings.PackageOutputDir
            : Directory.Exists(settings.LastPackageDir)
                ? settings.LastPackageDir
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var projectName = Path.GetFileNameWithoutExtension(projectRel);
        var defaultName = $"{projectName}-local-publish.zip";
        using var sfd = new SaveFileDialog
        {
            Title = "保存本地打包发布包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = defaultName,
            InitialDirectory = defaultDir,
            DefaultExt = "zip",
            AddExtension = true,
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        var zipPath = sfd.FileName;

        var chosenDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(chosenDir) && chosenDir != settings.LastPackageDir)
        {
            settings.LastPackageDir = chosenDir;
            AppSettingsStore.Save(settings);
        }

        // 5) 确认并执行
        var confirm = MessageBox.Show(this,
            $"将从本地源码打包：\n\n" +
            $"源码目录：{sourceDir}\n" +
            $"项目：{projectRel}\n" +
            $"发布包：{zipPath}\n\n" +
            "流程：dotnet publish → 按跳过规则打包（appsettings*.json、pdb 等不进入包）。\n" +
            "生成的 zip 可拷到线上用「📦 更新服务文件」直接发布。\n\n确定继续吗？",
            "本地源码打包",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        ShowBuildProgress($"正在本地打包 {projectName} ...",
            () => LocalBuildManager.BuildPackage(sourceDir, projectRel, zipPath, null),
            r => _statusLabel.Text = r.Success
                ? $"本地打包完成 → {zipPath}"
                : "本地打包未完成");
    }

    /// <summary>工具栏版：选择要更新的服务。</summary>
    private void UpdateServiceFiles()
    {
        if (_services.Count == 0)
        {
            MessageBox.Show(this, "没有可用的服务，请先添加服务。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_grid.CurrentRow != null)
        {
            var svc = GetServiceForRow(_grid.CurrentRow.Index);
            if (svc != null)
            {
                UpdateServiceFiles(svc);
                return;
            }
        }

        // 没有选中行时让用户选择
        var names = _services.Select(s => s.Name).ToArray();
        using var picker = new Form
        {
            Text = "选择要更新的服务",
            Size = new Size(360, 220),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
        };
        var list = new ListBox
        {
            Dock = DockStyle.Fill,
            DataSource = names,
        };
        var ok = new Button { Text = "下一步", Dock = DockStyle.Bottom, Height = 34 };
        ok.Click += (_, _) => picker.DialogResult = DialogResult.OK;
        picker.Controls.Add(list);
        picker.Controls.Add(ok);
        picker.AcceptButton = ok;
        if (picker.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0)
        {
            UpdateServiceFiles(_services[list.SelectedIndex]);
        }
    }

    /// <summary>更新指定服务的文件：选 zip → 预览 → 确认 → 解压覆盖。</summary>
    private void UpdateServiceFiles(ServiceConfig svc)
    {
        if (string.IsNullOrWhiteSpace(svc.WorkingDirectory) || !Directory.Exists(svc.WorkingDirectory))
        {
            MessageBox.Show(this, $"服务工作目录不存在：{svc.WorkingDirectory}\n请先在配置页设置正确的目录。",
                "无法更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using var ofd = new OpenFileDialog
        {
            Title = $"选择更新包（将解压到 {svc.Name} 的工作目录）",
            Filter = "ZIP 压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            DefaultExt = "zip",
            CheckFileExists = true,
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        List<UpdatePreviewItem> preview;
        try
        {
            preview = UpdateManager.Preview(ofd.FileName, svc);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"读取压缩包失败：{ex.Message}", "错误",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (preview.Count == 0)
        {
            MessageBox.Show(this, "压缩包内没有文件。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var toCopy = preview.Where(p => !p.Skipped).ToList();
        var toSkip = preview.Where(p => p.Skipped).ToList();

        var detail = new List<string> { $"将解压到：{svc.WorkingDirectory}" };
        detail.Add($"将覆盖 {toCopy.Count} 个文件：");
        foreach (var p in toCopy.Take(30))
        {
            detail.Add($"  {(p.Exists ? "覆盖" : "新增")}  {p.EntryPath}");
        }
        if (toCopy.Count > 30) detail.Add($"  ... 等共 {toCopy.Count} 个");
        if (toSkip.Count > 0)
        {
            detail.Add($"将跳过 {toSkip.Count} 个文件（命中跳过规则）：");
            foreach (var p in toSkip.Take(15))
            {
                detail.Add($"  跳过  {p.EntryPath}  ({p.SkipReason})");
            }
            if (toSkip.Count > 15) detail.Add($"  ... 等共 {toSkip.Count} 个");
        }

        var confirm = MessageBox.Show(this,
            string.Join(Environment.NewLine, detail) + "\n\n确定执行更新吗？",
            "更新预览",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        try
        {
            var result = UpdateManager.Apply(ofd.FileName, svc);
            var msg = $"更新完成：覆盖 {result.Copied} 个，跳过 {result.Skipped} 个，失败 {result.Failed} 个。";
            if (result.Errors.Count > 0)
            {
                msg += "\n\n失败明细：\n" + string.Join("\n", result.Errors.Take(20));
            }
            MessageBox.Show(this, msg, "更新完成",
                MessageBoxButtons.OK,
                result.Failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            _statusLabel.Text = $"已更新「{svc.Name}」：覆盖 {result.Copied} 个文件";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"更新失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenConfigDir()
    {
        var dir = Path.GetDirectoryName(ConfigStore.ConfigPath);
        if (dir != null && Directory.Exists(dir))
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{ConfigStore.ConfigPath}\"");
        }
    }

    /// <summary>显示自动 SSH 自检状态，并保留本地窗口与服务匹配诊断。</summary>
    private void ShowDiagnostics()
    {
        var text = ProcessManager.BuildDiagnostics(_services);
        using var form = new SshSelfCheckForm(_sshSelfCheck, text);
        form.ShowDialog(this);
    }

    /// <summary>导出配置为 JSON 文件，便于切机器时迁移。</summary>
    private void ExportConfig()
    {
        using var sfd = new SaveFileDialog
        {
            Title = "导出配置",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = "services.json",
            DefaultExt = "json",
            AddExtension = true,
        };

        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            File.WriteAllText(sfd.FileName, ConfigStore.Serialize(_services));
            _statusLabel.Text = $"配置已导出到：{sfd.FileName}";
            MessageBox.Show(this, $"配置已导出：\n{sfd.FileName}", "导出成功",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导出失败：{ex.Message}", "错误",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>从 JSON 文件导入配置（替换当前配置）。</summary>
    private void ImportConfig()
    {
        if (HasBlockingGitHubTasks()) return;
        if (_publishTasks.Any(task => !task.Finished))
        {
            MessageBox.Show(this, "仍有任务执行或排队，请全部结束后再导入配置。", "任务进行中", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var ofd = new OpenFileDialog
        {
            Title = "导入配置",
            Filter = "JSON 文件 (*.json)|*.json",
            DefaultExt = "json",
            CheckFileExists = true,
        };

        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var list = ConfigStore.Deserialize(File.ReadAllText(ofd.FileName));
            if (list == null)
            {
                MessageBox.Show(this, "文件内容或服务配置结构无效，无法导入。", "导入失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(this,
                $"将用「{ofd.FileName}」中的 {list.Count} 个服务替换当前配置，是否继续？",
                "确认导入",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            if (HasBlockingGitHubTasks()) return;
            ConfigStore.Save(list);
            _services.Clear();
            _services.AddRange(list);
            RefreshGrid();
            _statusLabel.Text = $"已从 {ofd.FileName} 导入 {list.Count} 个服务";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导入失败：{ex.Message}", "错误",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private RemoteRuntimeStatus ServerStatus(ServiceConfig service)
    {
        if (service.Publish.Kind == PublishKind.StaticFiles) return new("静态文件", "前端没有独立 .NET 进程。", DateTime.MinValue);
        if (string.IsNullOrWhiteSpace(service.Publish.Host)) return new("未配置远程", "请填写服务器连接。", DateTime.MinValue);
        if (_remoteStatuses.TryGetValue(service.Id, out var cached) && cached.Key == RemoteRuntimeMonitor.ConfigurationKey(service))
            return DateTime.UtcNow - cached.Status.CheckedUtc > TimeSpan.FromSeconds(45)
                ? cached.Status with { Text = "状态过期", Detail = "上次结果：" + cached.Status.Text + "\n" + cached.Status.Detail }
                : cached.Status;
        return new("查询中", "正在等待服务器状态检查。", DateTime.MinValue);
    }

    private async Task RefreshRemoteStatusAsync()
    {
        if (_remoteStatusBusy || IsDisposed || Disposing) return;
        _remoteStatusBusy = true;
        var snapshot = _services.Select(service => new ServiceConfig { Id = service.Id, Name = service.Name, Publish = service.Publish.Copy() }).ToArray();
        try
        {
            var results = await Task.Run(() => RemoteRuntimeMonitor.Query(snapshot));
            if (IsDisposed || Disposing) return;
            foreach (var service in snapshot)
                if (results.TryGetValue(service.Id, out var status))
                    _remoteStatuses[service.Id] = (RemoteRuntimeMonitor.ConfigurationKey(service), status);
            RefreshStatusOnly();
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            foreach (var service in snapshot)
                _remoteStatuses[service.Id] = (RemoteRuntimeMonitor.ConfigurationKey(service), RemoteRuntimeMonitor.Failure(ex));
            RefreshStatusOnly();
        }
        finally { _remoteStatusBusy = false; _nextRemoteStatusCheck = DateTime.UtcNow.AddSeconds(10); }
    }

    private bool SavePublishedProcess(ServiceConfig service, ServiceConfig published, RemotePublishResult outcome, Action<string> log)
    {
        var updated = service.Publish.Copy();
        if (RemoteRuntimeMonitor.ConfigurationKey(service) != RemoteRuntimeMonitor.ConfigurationKey(published) ||
            !RemoteRuntimeMonitor.ApplyPublishedProcess(updated, published.Publish, outcome))
        {
            log("远程操作成功，但未获得可回写的进程身份或配置已变更；请在服务器状态中确认。" + Environment.NewLine);
            return false;
        }
        try
        {
            var revision = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..12];
            var backups = Path.Combine(Path.GetDirectoryName(ConfigStore.ConfigPath)!, "service-config-backups", revision);
            Directory.CreateDirectory(backups);
            if (File.Exists(ConfigStore.ConfigPath)) File.Copy(ConfigStore.ConfigPath, Path.Combine(backups, "user-services.json"));
            if (File.Exists(ConfigStore.PortableConfigPath)) File.Copy(ConfigStore.PortableConfigPath, Path.Combine(backups, "portable-services.json"));
            var previous = service.Publish;
            service.Publish = updated;
            try { ConfigStore.Save(_services); }
            catch { service.Publish = previous; throw; }
            log("已自动保存服务器进程：PID " + updated.InitialProcessId + "；创建时间 " + updated.InitialProcessCreatedUtc + "。后续发布将使用此记录。");
            return true;
        }
        catch (Exception ex)
        {
            log("服务器操作已成功，但新进程信息保存失败：" + ex.Message + "；PID " + outcome.ApplicationPid);
            return false;
        }
    }

    private void ShowRuntimeLogs(ServiceConfig service)
    {
        try
        {
            var form = new RemoteLogsForm(service.Name, service.Publish);
            form.Show(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "运行日志", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void TogglePublishSelection(ServiceConfig service)
    {
        if (!_checkedServices.Remove(service.Id)) _checkedServices.Add(service.Id);
        RefreshPublishSelection();
    }

    private void RefreshPublishSelection()
    {
        _checkedServices.IntersectWith(_services.Select(service => service.Id));
        foreach (DataGridViewRow row in _grid.Rows)
            if (row.Tag is ServiceConfig service) row.Cells["colSelected"].Value = _checkedServices.Contains(service.Id);
        _publishSelectedButton.Text = $"发布已选（{_checkedServices.Count}）";
        _publishSelectedButton.Enabled = _checkedServices.Count > 0;
    }

    private bool IsPublishing(ServiceConfig service)
    {
        var task = _publishTasks.LastOrDefault(item => item.Snapshot.Id == service.Id && !item.Finished);
        if (task == null) return false;
        ShowPublishTask(task);
        MessageBox.Show(this, $"「{service.Name}」正在执行或排队，请结束后再编辑、删除。", "任务进行中", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    private void PublishSelectedServices()
    {
        var selected = _services.Where(service => _checkedServices.Contains(service.Id)).ToArray();
        var errors = new List<string>();
        foreach (var service in selected)
        {
            if (TryQueuePublish(service, false, out var error)) _checkedServices.Remove(service.Id);
            else if (!string.IsNullOrEmpty(error)) errors.Add($"{service.Name}：{error}");
        }
        RefreshPublishSelection();
        SchedulePublishTasks();
        if (errors.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", errors), "部分服务未加入队列", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void PublishService(ServiceConfig svc, bool restartOnly = false, bool stopOnly = false)
    {
        var existing = _publishTasks.LastOrDefault(task => task.Snapshot.Id == svc.Id && !task.Finished);
        if (existing != null) { ShowPublishTask(existing); return; }
        if (stopOnly && MessageBox.Show(this,
            $"确定停止远程服务「{svc.Name}」？\n服务器：{svc.Publish.Host}:{svc.Publish.Port}\n目录：{svc.Publish.RemoteDirectory}\n目标：{svc.Publish.DllPath}\n\n将结束唯一匹配的进程，正在处理的请求可能中断。停止后不会自动启动。",
            "停止服务", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!TryQueuePublish(svc, restartOnly, out var error, stopOnly))
        {
            MessageBox.Show(this, error, "未创建任务", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ShowPublishTask(_publishTasks[^1]);
        SchedulePublishTasks();
    }

    private string GetScriptUpdateBlockReason()
    {
        try
        {
            // 每次创建任务都读取持久记录，重开启动器或尚未打开脚本窗口也不能绕过未知结果。
            if (_scriptUpdateForm?.HasPendingResult == true ||
                RemoteSqlExecutionManager.LoadPending(RemoteSqlExecutionManager.DefaultWorkDirectory).Count > 0)
                return "SQL 脚本更新或执行结果待确认，请先打开“SQL 脚本更新”查询原任务并核查结果。";
            return "";
        }
        catch (Exception ex)
        {
            return "SQL 执行记录读取失败，暂不能开始发布或重启；请先核查记录：" + ex.Message;
        }
    }
    private bool TryQueuePublish(ServiceConfig service, bool restartOnly, out string error, bool stopOnly = false)
    {
        error = "";
        error = GetScriptUpdateBlockReason();
        if (error.Length > 0) return false;
        try
        {
            if (new GitHubRunStore().Load().Any(r => r.ServiceId == service.Id && r.Pending))
            {
                error = "该服务有未完成或结果待确认的 GitHub 任务，请先在 GitHub 发布窗口查询。";
                return false;
            }
            if (_publishTasks.Any(task => task.Snapshot.Id == service.Id && !task.Finished))
            {
                error = "已有执行或排队中的任务，可在任务菜单查看。";
                return false;
            }
            var errors = RemotePublishManager.Validate(service, restartOnly: restartOnly, stopOnly: stopOnly);
            if (errors.Count > 0) { error = string.Join("\n", errors); return false; }
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<ServiceConfig>(
                System.Text.Json.JsonSerializer.Serialize(service))!;
            if (_publishTasks.Any(task => task.Pending && !task.PendingAcknowledged && RemoteTargetsOverlap(task.Snapshot, snapshot)))
            {
                error = "同一服务器目标存在结果待确认的任务，请先在任务菜单核查并确认上次结果。";
                return false;
            }
            var settings = AppSettingsStore.Load();
            var packageDirectory = string.IsNullOrWhiteSpace(settings.PackageOutputDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "Packages")
                : settings.PackageOutputDir;
            var task = new PublishTaskState
            {
                Snapshot = snapshot, PackageDirectory = packageDirectory, RestartOnly = restartOnly, StopOnly = stopOnly,
                Form = new PublishProgressForm(snapshot.Name, stopOnly ? "停止" : restartOnly ? "重启" : "发布", PublishTargetDescription(snapshot, restartOnly || stopOnly)),
            };
            AttachPublishForm(task);
            _publishTasks.Add(task);
            AddPublishLog(task, "任务已加入队列，等待可用执行位置；最多同时执行 2 个任务。" );
            RefreshPublishTaskState();
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static string PublishTargetDescription(ServiceConfig snapshot, bool restartOnly)
        => $"{(snapshot.Publish.Kind == PublishKind.StaticFiles ? "前端静态文件" : ".NET 后端")}  |  {snapshot.Publish.Host}:{snapshot.Publish.Port}\n" +
            (restartOnly ? $"服务器现有文件：{snapshot.Publish.RemoteDirectory}  |  {snapshot.Publish.DllPath}"
            : $"{(snapshot.Publish.BuildBeforePublish ? "源码构建：" + snapshot.LocalSourceDir : "已有文件：" + snapshot.Publish.LocalDirectory)}\n发布到：{snapshot.Publish.RemoteDirectory}");

    private void AttachPublishForm(PublishTaskState task)
    {
        task.Form.Owner = this;
        task.Form.SetQueued(!task.Running && !task.Finished);
        task.Form.CancelQueuedRequested += (_, _) => CancelQueuedPublish(task);
    }

    private void ShowPublishTask(PublishTaskState task)
    {
        if (task.Form.IsDisposed)
        {
            // 成功窗口自动释放后仍能查看本次结果，重开不重新执行发布。
            task.Form = new PublishProgressForm(task.Snapshot.Name, task.Operation, PublishTargetDescription(task.Snapshot, task.ControlOnly))
            { AutoCloseOnSuccess = false };
            AttachPublishForm(task);
            foreach (var line in task.Log) task.Form.AppendLog(line);
            task.Form.Complete(task.Success, task.Pending, task.Message, task.HasWarning);
        }
        task.Form.ShowProgress(this);
    }

    private static string NormalizePublishPath(string path)
        => Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\');

    private static bool PathsOverlap(string first, string second)
    {
        var a = NormalizePublishPath(first);
        var b = NormalizePublishPath(second);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool RemoteTargetsOverlap(ServiceConfig first, ServiceConfig second)
        => string.Equals(first.Publish.Host.Trim().TrimEnd('.'), second.Publish.Host.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase)
            && first.Publish.Port == second.Publish.Port
            && PathsOverlap(first.Publish.RemoteDirectory, second.Publish.RemoteDirectory);

    private static string LocalPublishSource(PublishTaskState task)
        => task.ControlOnly ? "" : task.Snapshot.Publish.BuildBeforePublish ? task.Snapshot.LocalSourceDir : task.Snapshot.Publish.LocalDirectory;

    private static bool PublishTasksConflict(PublishTaskState first, PublishTaskState second)
    {
        if (RemoteTargetsOverlap(first.Snapshot, second.Snapshot)) return true;
        var firstSource = LocalPublishSource(first);
        var secondSource = LocalPublishSource(second);
        if (string.IsNullOrEmpty(firstSource) || string.IsNullOrEmpty(secondSource)) return false;
        // 前端会移动并重建输出；其他任务读取相同树内的已有文件时也必须等待。
        var frontendWriter = !first.RestartOnly && first.Snapshot.Publish.Kind == PublishKind.StaticFiles && first.Snapshot.Publish.BuildBeforePublish
            || !second.RestartOnly && second.Snapshot.Publish.Kind == PublishKind.StaticFiles && second.Snapshot.Publish.BuildBeforePublish;
        return frontendWriter && PathsOverlap(firstSource, secondSource);
    }

    private void SchedulePublishTasks()
    {
        if (_schedulingPublishTasks || IsDisposed) return;
        _schedulingPublishTasks = true;
        try
        {
            foreach (var task in _publishTasks.Where(task => !task.Finished && !task.Running).ToArray())
            {
                if (_publishTasks.Any(previous => previous.Pending && !previous.PendingAcknowledged && RemoteTargetsOverlap(previous.Snapshot, task.Snapshot)))
                {
                    FinishPublishTask(task, new RemotePublishResult { Message = "未执行：同一目标的前一任务结果待确认，请检查服务器记录。" });
                    continue;
                }
                var source = LocalPublishSource(task);
                if (!string.IsNullOrEmpty(source) && LocalBuildManager.HasUncertainBuild(source))
                {
                    FinishPublishTask(task, new RemotePublishResult { Message = "未执行：本地构建结束状态不明，请确认构建进程已停止后重开启动器。" });
                    continue;
                }
                if (_publishTasks.Count(item => item.Running) >= MaximumPublishTasks)
                {
                    task.Status = "排队中";
                    task.Form.SetStatus("排队中 · 等待执行位置");
                    continue;
                }
                // 不越过前面有目录冲突的排队任务，避免父目录任务持续被后来的子目录任务插队。
                if (_publishTasks.TakeWhile(previous => previous != task)
                    .Any(previous => !previous.Finished && PublishTasksConflict(previous, task))
                    || _publishTasks.Any(previous => previous.Running && PublishTasksConflict(previous, task)))
                {
                    task.Status = "等待目录";
                    task.Form.SetStatus("排队中 · 等待目录占用结束");
                    continue;
                }
                task.Running = true;
                task.Status = task.Operation + "中";
                task.Form.SetQueued(false);
                task.Form.SetStatus(task.Status);
                _ = ExecutePublishTaskAsync(task);
            }
        }
        finally { _schedulingPublishTasks = false; RefreshPublishTaskState(); }
    }

    private async Task ExecutePublishTaskAsync(PublishTaskState task)
    {
        var progress = new Progress<string>(message => AddPublishLog(task, message));
        bool TrustHost(string fingerprint)
        {
            if (!InvokeRequired) return ConfirmPublishHost(task, fingerprint);
            // 两个后台任务首次连接时只展示一个指纹确认，避免模态对话框重入和配置竞争。
            _hostTrustGate.Wait();
            try { return (bool)Invoke(new Func<bool>(() => ConfirmPublishHost(task, fingerprint))); }
            finally { _hostTrustGate.Release(); }
        }
        RemotePublishResult outcome;
        try
        {
            outcome = await Task.Run(() => task.StopOnly
                ? RemotePublishManager.Stop(task.Snapshot, TrustHost, text => ((IProgress<string>)progress).Report(text))
                : task.RestartOnly
                ? RemotePublishManager.Restart(task.Snapshot, TrustHost, text => ((IProgress<string>)progress).Report(text))
                : RemotePublishManager.Publish(task.Snapshot, task.PackageDirectory, TrustHost, text => ((IProgress<string>)progress).Report(text)));
        }
        catch (Exception ex) { outcome = new RemotePublishResult { Message = task.Operation + "任务异常：" + ex.Message }; }
        FinishPublishTask(task, outcome);
        SchedulePublishTasks();
        _nextRemoteStatusCheck = DateTime.MinValue;
        _ = RefreshRemoteStatusAsync();
        if (_exitAfterPublishTasks && _publishTasks.All(item => item.Finished))
        {
            _exitAfterPublishTasks = false;
            if (_publishTasks.All(item => item.Success && !item.Pending && !item.HasWarning)) Close();
        }
    }

    private bool ConfirmPublishHost(PublishTaskState task, string fingerprint)
    {
        var service = _services.FirstOrDefault(item => item.Id == task.Snapshot.Id);
        if (service == null || RemoteRuntimeMonitor.ConfigurationKey(service) != RemoteRuntimeMonitor.ConfigurationKey(task.Snapshot))
            throw new InvalidOperationException("服务连接配置已变化，本次任务不能保存服务器指纹。");
        if (!string.IsNullOrWhiteSpace(service.Publish.HostKeyFingerprint))
            return string.Equals(service.Publish.HostKeyFingerprint.Trim().TrimEnd('='), fingerprint, StringComparison.Ordinal);
        ShowPublishTask(task);
        if (MessageBox.Show(task.Form, $"首次连接 {task.Snapshot.Publish.Host}:{task.Snapshot.Publish.Port}\n服务器指纹：\n{fingerprint}\n\n请与服务器提供的指纹核对。信任并保存？",
            "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        var previous = service.Publish.HostKeyFingerprint;
        service.Publish.HostKeyFingerprint = fingerprint;
        try { ConfigStore.Save(_services); }
        catch { service.Publish.HostKeyFingerprint = previous; throw; }
        task.Snapshot.Publish.HostKeyFingerprint = fingerprint;
        return true;
    }

    private void AddPublishLog(PublishTaskState task, string message)
    {
        task.Log.Add(message);
        if (task.Form.IsDisposed) return;
        task.Form.AppendLog(message);
        if (!task.Running || task.Finished) return;
        var phase = message switch
        {
            var line when line.StartsWith("正在预检") => "预检服务器连接",
            var line when line.StartsWith("正在构建") => "构建源码",
            var line when line.StartsWith("正在打包") => "打包文件",
            var line when line.StartsWith("上传发布包：") => line,
            var line when line.StartsWith("上传完成") => "服务器校验与更新",
            var line when line.Contains("远程发布任务已启动") || line.Contains("远程重启任务已启动") || line.Contains("远程停止任务已启动") => "等待服务器执行结果",
            _ => "",
        };
        if (phase.Length > 0) task.Form.SetStatus(phase);
    }

    private void FinishPublishTask(PublishTaskState task, RemotePublishResult outcome)
    {
        if (task.Finished) return;
        task.Running = false;
        task.Finished = true;
        task.Success = outcome.Success && !outcome.Pending;
        task.Pending = outcome.Pending;
        task.Message = string.IsNullOrWhiteSpace(outcome.Message)
            ? task.Success ? task.Operation + "完成" : task.Pending ? "结果待确认，请检查服务器记录。" : task.Operation + "未完成"
            : outcome.Message;
        AddPublishLog(task, task.Message);
        if (!string.IsNullOrEmpty(outcome.LocalPackagePath)) AddPublishLog(task, "本地发布包：" + outcome.LocalPackagePath);
        if (!string.IsNullOrEmpty(outcome.RemoteRunDirectory)) AddPublishLog(task, "远程记录目录：" + outcome.RemoteRunDirectory);
        if (task.Success && !task.StopOnly && task.Snapshot.Publish.Kind == PublishKind.DotNet)
        {
            var service = _services.FirstOrDefault(item => item.Id == task.Snapshot.Id);
            task.HasWarning = service == null || !SavePublishedProcess(service, task.Snapshot, outcome, line => AddPublishLog(task, line));
            if (service == null) AddPublishLog(task, "服务器操作成功，但服务配置已不存在，未保存新进程身份。");
            if (task.HasWarning) task.Message += "\n服务器操作成功，但进程信息需要确认，请查看日志。";
        }
        task.Status = task.Pending ? "结果待确认" : task.Success ? task.HasWarning ? "成功·有提醒" : "已成功" : "未完成";
        if (!task.Success || task.Pending || task.HasWarning) _exitAfterPublishTasks = false;
        task.Form.SetQueued(false);
        task.Form.Complete(task.Success, task.Pending, task.Message, task.HasWarning);
        RefreshPublishTaskState();
    }

    private void CancelQueuedPublish(PublishTaskState task)
    {
        if (task.Running || task.Finished) return;
        FinishPublishTask(task, new RemotePublishResult { Message = "已取消排队，未执行构建、上传或服务器操作。" });
        task.Status = "已取消";
        SchedulePublishTasks();
    }

    private void RefreshPublishTaskState()
    {
        var running = _publishTasks.Count(task => task.Running);
        var waiting = _publishTasks.Count(task => !task.Running && !task.Finished);
        var attention = _publishTasks.Count(task => task.Finished && (!task.Success || task.Pending || task.HasWarning));
        _tasksButton.Text = $"任务（{_publishTasks.Count}）";
        _taskSummary.Text = _publishTasks.Count == 0 ? "勾选服务后批量发布 · 最多同时执行 2 个"
            : $"执行 {running} / 2 · 排队 {waiting} · 需查看 {attention}" + (_exitAfterPublishTasks ? " · 全部成功后退出" : "");
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is not ServiceConfig service) continue;
            var task = _publishTasks.LastOrDefault(item => item.Snapshot.Id == service.Id);
            row.Cells["colTask"].Value = task?.Status ?? "—";
            row.Cells["colTask"].ToolTipText = task == null ? "暂无任务" : task.Operation + " · " + task.Status + "，点击查看详情";
            row.Cells["colTask"].Style.ForeColor = task == null ? SystemColors.GrayText
                : !task.Finished ? Color.RoyalBlue : task.Success && !task.HasWarning ? Color.ForestGreen : Color.Firebrick;
        }
    }

    private void BuildPublishTaskMenu()
    {
        var oldItems = _tasksButton.DropDownItems.Cast<ToolStripItem>().ToArray();
        _tasksButton.DropDownItems.Clear();
        foreach (var item in oldItems) item.Dispose();
        foreach (var task in _publishTasks.AsEnumerable().Reverse())
        {
            var menu = new ToolStripMenuItem($"{task.Snapshot.Name} · {task.Operation} · {task.Status}");
            menu.DropDownItems.Add(new ToolStripMenuItem(task.Finished ? "查看结果" : "查看进度", null, (_, _) => ShowPublishTask(task)));
            if (!task.Running && !task.Finished)
                menu.DropDownItems.Add(new ToolStripMenuItem("取消排队", null, (_, _) => CancelQueuedPublish(task)));
            if (task.Pending && !task.PendingAcknowledged)
                menu.DropDownItems.Add(new ToolStripMenuItem("已核查服务器结果…", null, (_, _) => AcknowledgePendingPublish(task)));
            _tasksButton.DropDownItems.Add(menu);
        }
        if (_publishTasks.Count == 0) _tasksButton.DropDownItems.Add(new ToolStripMenuItem("暂无任务") { Enabled = false });
    }

    private void AcknowledgePendingPublish(PublishTaskState task)
    {
        if (!task.Pending || task.PendingAcknowledged) return;
        if (MessageBox.Show(this, $"「{task.Snapshot.Name}」上次任务结果待确认。\n请核对远程记录和服务状态，确认服务器任务已经结束。\n\n是否解除此目标的等待限制，允许之后手动创建新任务？",
            "确认已核查服务器结果", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        task.PendingAcknowledged = true;
        AddPublishLog(task, "用户确认已核查服务器结果，已允许手动创建后续任务；本次历史结果仍为待确认。" );
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_publishTasks.Any(task => !task.Finished))
        {
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing && !_exitAfterPublishTasks)
            {
                var waitForCompletion = MessageBox.Show(this, "仍有任务执行或排队，退出会中断连接。\n是否等待全部成功后自动退出？\n任一任务失败或结果待确认时将保留窗口。",
                    "任务进行中", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                // 确认框也会处理 UI 消息；最后一个任务可能已在用户答复前结束。
                _exitAfterPublishTasks = waitForCompletion && !_publishTasks.Any(task => task.Finished && (!task.Success || task.Pending || task.HasWarning));
                if (_exitAfterPublishTasks && _publishTasks.All(task => task.Finished))
                {
                    _exitAfterPublishTasks = false;
                    BeginInvoke(new Action(Close));
                }
                RefreshPublishTaskState();
            }
        }
        base.OnFormClosing(e);
    }
}

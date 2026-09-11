using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>
/// 主窗体：按 SFTP 连接分组展示服务，提供远程发布、重启和运行日志入口，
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

    public MainForm()
    {
        _services = ConfigStore.Load();
        BuildUi();
        RefreshGrid();
        StartRefreshTimer();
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
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(new ToolStripButton("➕ 添加服务", null, (_, _) => AddService()));
        _toolbar.Items.Add(new ToolStripButton("✏️ 编辑服务", null, (_, _) => EditService()));
        _toolbar.Items.Add(new ToolStripButton("🗑️ 删除服务", null, (_, _) => DeleteService()));
        _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(new ToolStripButton("🔄 刷新", null, (_, _) => RefreshGrid()));
        _toolbar.Items.Add(new ToolStripButton("🔍 检测诊断", null, (_, _) => ShowDiagnostics()));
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
            MultiSelect = false,
            BackgroundColor = SystemColors.Window,
            BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        };

        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colName",
            HeaderText = "服务名",
            FillWeight = 18,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colDir",
            HeaderText = "工作目录",
            FillWeight = 28,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colCmd",
            HeaderText = "命令",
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
            Name = "colPublishKind", HeaderText = "发布类型", FillWeight = 10, ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colPublish", HeaderText = "远程发布", Text = "↑ 发布",
            UseColumnTextForButtonValue = true, FillWeight = 10,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colRestartRemote", HeaderText = "远程重启", Text = "重启远端 .NET",
            UseColumnTextForButtonValue = true, MinimumWidth = 115, FillWeight = 12,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = "colLogs", HeaderText = "远程日志", Text = "运行日志",
            UseColumnTextForButtonValue = true, MinimumWidth = 85, FillWeight = 10,
        });
        _grid.CellClick += OnGridCellClick;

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
            if (DateTime.UtcNow >= _nextRemoteStatusCheck) _ = RefreshRemoteStatusAsync();
        };
        FormClosed += (_, _) => { _refreshTimer.Stop(); _refreshTimer.Dispose(); };
        _refreshTimer.Start();
    }

    // ---------- 数据 ----------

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
            var idx = _grid.Rows.Add(
                svc.Name,
                svc.WorkingDirectory,
                svc.Command,
                ServerStatus(svc).Text);
            _grid.Rows[idx].Tag = svc;
            _grid.Rows[idx].Cells["colPublishKind"].Value = svc.Publish?.Kind == PublishKind.StaticFiles ? "前端" : ".NET";
            _grid.Rows[idx].Cells["colPublish"].ToolTipText = $"{svc.Publish?.Host} → {svc.Publish?.RemoteDirectory}";

            if (svc.Publish?.Kind == PublishKind.StaticFiles)
                _grid.Rows[idx].Cells["colRestartRemote"] = new DataGridViewTextBoxCell
                { Value = "不适用", Style = new DataGridViewCellStyle { ForeColor = SystemColors.GrayText } };
            else
                _grid.Rows[idx].Cells["colRestartRemote"].ToolTipText = "使用服务器现有 DLL 重启，不构建或更新业务文件。";
            _grid.Rows[idx].Cells["colRestartRemote"].ReadOnly = true;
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
        if (columnName == "colLogs") { if (selected != null) ShowRuntimeLogs(selected); return; }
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
        });
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            _services[_services.IndexOf(svc)] = form.Result!;
            ConfigStore.Save(_services);
            RefreshGrid();
            _statusLabel.Text = $"已保存服务：{form.Result!.Name}";
        }
    }

    private void DeleteService()
    {
        if (_grid.CurrentRow == null) return;
        var idx = _grid.CurrentRow.Index;
        var svc = GetServiceForRow(idx);
        if (svc == null) return;

        var confirm = MessageBox.Show(
            this,
            $"确定删除服务「{svc.Name}」？\n（不会停止其已启动的 cmd 窗口）",
            "删除服务",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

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

    /// <summary>显示检测诊断：列出所有可见窗口 + 每个服务的匹配结果。</summary>
    private void ShowDiagnostics()
    {
        var text = ProcessManager.BuildDiagnostics(_services);
        using var form = new Form
        {
            Text = "检测诊断",
            Font = new Font("Consolas", 9F),
            Size = new Size(820, 560),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Text = text,
        };
        var btn = new Button
        {
            Text = "关闭",
            Dock = DockStyle.Bottom,
            Height = 34,
        };
        btn.Click += (_, _) => form.Close();
        form.Controls.Add(box);
        form.Controls.Add(btn);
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
                MessageBox.Show(this, "文件内容无效或为空，无法导入。", "导入失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(this,
                $"将用「{ofd.FileName}」中的 {list.Count} 个服务替换当前配置，是否继续？",
                "确认导入",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            _services.Clear();
            _services.AddRange(list);
            ConfigStore.Save(_services);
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
        if (_remoteStatuses.TryGetValue(service.Id, out var cached) && cached.Key == RemoteRuntimeMonitor.ConfigurationKey(service.Publish))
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
                    _remoteStatuses[service.Id] = (RemoteRuntimeMonitor.ConfigurationKey(service.Publish), status);
            RefreshStatusOnly();
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            foreach (var service in snapshot)
                _remoteStatuses[service.Id] = (RemoteRuntimeMonitor.ConfigurationKey(service.Publish), RemoteRuntimeMonitor.Failure(ex));
            RefreshStatusOnly();
        }
        finally { _remoteStatusBusy = false; _nextRemoteStatusCheck = DateTime.UtcNow.AddSeconds(10); }
    }

    private void SavePublishedProcess(ServiceConfig service, RemotePublishSettings published, RemotePublishResult outcome, TextBox log)
    {
        var updated = service.Publish.Copy();
        if (!RemoteRuntimeMonitor.ApplyPublishedProcess(updated, published, outcome))
        {
            log.AppendText("远程操作成功，但未获得可回写的进程身份或配置已变更；请在服务器状态中确认。" + Environment.NewLine);
            return;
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
            log.AppendText("已自动保存服务器进程：PID " + updated.InitialProcessId + "；创建时间 " + updated.InitialProcessCreatedUtc + "。后续发布将使用此记录。" + Environment.NewLine);
        }
        catch (Exception ex)
        {
            log.AppendText("服务器操作已成功，但新进程信息保存失败：" + ex.Message + "；PID " + outcome.ApplicationPid + Environment.NewLine);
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

    private void PublishService(ServiceConfig svc, bool restartOnly = false)
    {
        var operation = restartOnly ? "重启" : "发布";
        var errors = RemotePublishManager.Validate(svc, restartOnly: restartOnly);
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, errors) + "\n\n请在“编辑服务”的远程连接和发布设置中完善配置。",
                $"{operation}配置未完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<ServiceConfig>(
            System.Text.Json.JsonSerializer.Serialize(svc))!;
        var settings = AppSettingsStore.Load();
        var packageDirectory = string.IsNullOrWhiteSpace(settings.PackageOutputDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "Packages")
            : settings.PackageOutputDir;
        using var progressForm = new Form
        {
            Text = $"{operation}「{svc.Name}」",
            Size = new Size(900, 540),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false,
        };
        var targetLabel = new Label
        {
            Dock = DockStyle.Top, Height = 64, Padding = new Padding(12, 8, 12, 4),
            Text = $"{(snapshot.Publish.Kind == PublishKind.StaticFiles ? "前端静态文件" : ".NET 后端")}  |  {snapshot.Publish.Host}:{snapshot.Publish.Port}\n" +
                (restartOnly ? $"服务器现有文件：{snapshot.Publish.RemoteDirectory}  |  {snapshot.Publish.DllPath}" :
                $"{(snapshot.Publish.BuildBeforePublish ? "源码构建：" + snapshot.LocalSourceDir : "已有文件：" + snapshot.Publish.LocalDirectory)}  →  {snapshot.Publish.RemoteDirectory}"),
        };
        var logBox = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Font = new Font("Microsoft YaHei UI", 9F),
        };
        var close = new Button { Text = operation + "中…", Dock = DockStyle.Bottom, Height = 38, Enabled = false };
        var finished = false;
        close.Click += (_, _) => progressForm.Close();
        progressForm.FormClosing += (_, e) => { if (!finished) e.Cancel = true; };
        progressForm.Controls.Add(logBox);
        progressForm.Controls.Add(targetLabel);
        progressForm.Controls.Add(close);
        var progress = new Progress<string>(message =>
        {
            if (!logBox.IsDisposed) logBox.AppendText(message + Environment.NewLine);
        });
        bool TrustHost(string fingerprint)
        {
            if (progressForm.InvokeRequired) return (bool)progressForm.Invoke(() => TrustHost(fingerprint));
            if (MessageBox.Show(progressForm, $"首次连接 {snapshot.Publish.Host}:{snapshot.Publish.Port}\n服务器指纹：\n{fingerprint}\n\n请与服务器提供的指纹核对。信任并保存？",
                "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            svc.Publish.HostKeyFingerprint = fingerprint;
            ConfigStore.Save(_services);
            return true;
        }
        progressForm.Shown += async (_, _) =>
        {
            try
            {
                _statusLabel.Text = $"正在{operation}「{svc.Name}」…";
                var outcome = await Task.Run(() => restartOnly
                    ? RemotePublishManager.Restart(snapshot, TrustHost, text => ((IProgress<string>)progress).Report(text))
                    : RemotePublishManager.Publish(snapshot, packageDirectory, TrustHost, text => ((IProgress<string>)progress).Report(text)));
                _statusLabel.Text = outcome.Success ? $"「{svc.Name}」{operation}完成" :
                    outcome.Pending ? $"「{svc.Name}」结果待确认，请检查远程发布记录" : $"「{svc.Name}」{operation}未完成";
                progressForm.Text = _statusLabel.Text;
                if (outcome.Success && snapshot.Publish.Kind == PublishKind.DotNet) SavePublishedProcess(svc, snapshot.Publish, outcome, logBox);
                _nextRemoteStatusCheck = DateTime.MinValue;
                _ = RefreshRemoteStatusAsync();
                if (!string.IsNullOrEmpty(outcome.RemoteRunDirectory))
                    logBox.AppendText("\n远程记录目录：" + outcome.RemoteRunDirectory + Environment.NewLine);
            }
            catch (Exception ex)
            {
                logBox.AppendText(operation + "任务异常：" + ex.Message + Environment.NewLine);
                _statusLabel.Text = $"「{svc.Name}」{operation}未完成";
            }
            finally
            {
                finished = true;
                close.Text = "关闭";
                close.Enabled = true;
            }
        };
        progressForm.ShowDialog(this);
    }
}

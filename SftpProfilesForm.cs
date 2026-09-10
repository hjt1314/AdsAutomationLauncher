using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>集中维护连接方案，服务仅在用户选择套用时复制连接内容。</summary>
public class SftpProfilesForm : Form
{
    private readonly SftpProfileStore _store;
    private readonly DataGridView _grid = new();
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 34, Padding = new Padding(10, 7, 10, 0) };
    private readonly Button _editButton = new() { Text = "编辑选中配置", AutoSize = true };
    private readonly Button _useButton = new() { Text = "使用选中配置", AutoSize = true };
    public SftpConnectionProfile? SelectedProfile { get; private set; }

    public SftpProfilesForm(SftpProfileStore? store = null, bool allowSelection = false)
    {
        _store = store ?? new SftpProfileStore();
        Text = "SFTP 连接配置";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(850, 440);
        MinimumSize = new Size(720, 380);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        var tip = new Label { Dock = DockStyle.Top, Height = 64, Padding = new Padding(10),
            Text = "为不同服务器保存命名连接，在服务的“远程连接”页下拉套用。\n密码按当前 Windows 用户加密保存；编辑方案后，需要到服务页重新套用才会更新该服务的连接。" };
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.RowHeadersVisible = false;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoGenerateColumns = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.BorderStyle = BorderStyle.FixedSingle;
        foreach (var column in new[] {
            new DataGridViewTextBoxColumn { HeaderText = "配置名称", DataPropertyName = nameof(SftpConnectionProfile.Name), FillWeight = 26 },
            new DataGridViewTextBoxColumn { HeaderText = "服务器", DataPropertyName = nameof(SftpConnectionProfile.Host), FillWeight = 25 },
            new DataGridViewTextBoxColumn { HeaderText = "端口", DataPropertyName = nameof(SftpConnectionProfile.Port), FillWeight = 10 },
            new DataGridViewTextBoxColumn { HeaderText = "账号", DataPropertyName = nameof(SftpConnectionProfile.Username), FillWeight = 21 },
            new DataGridViewTextBoxColumn { HeaderText = "SFTP 映射", DataPropertyName = nameof(SftpConnectionProfile.SftpParentDirectory), FillWeight = 18 }
        }) _grid.Columns.Add(column);
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditSelected(); };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8), WrapContents = false };
        var add = new Button { Text = "新增 SFTP 配置", AutoSize = true };
        add.Click += (_, _) => EditProfile(null);
        _editButton.Click += (_, _) => EditSelected();
        _useButton.Visible = allowSelection;
        _useButton.Click += (_, _) =>
        {
            if (_grid.CurrentRow?.DataBoundItem is not SftpConnectionProfile selected) return;
            SelectedProfile = selected;
            DialogResult = DialogResult.OK;
        };
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.AddRange(new Control[] { add, _editButton, _useButton, close });
        Controls.Add(_grid);
        Controls.Add(_status);
        Controls.Add(actions);
        Controls.Add(tip);
        CancelButton = close;
        Reload();
    }

    private void Reload(string? selectedId = null)
    {
        var profiles = _store.Load();
        _grid.DataSource = profiles;
        if (selectedId != null)
        {
            foreach (DataGridViewRow row in _grid.Rows)
                if (row.DataBoundItem is SftpConnectionProfile profile && profile.Id == selectedId)
                    _grid.CurrentCell = row.Cells[0];
        }
        _status.Text = profiles.Count == 0 ? "尚无已保存配置，点击“新增 SFTP 配置”开始。" : $"已保存 {profiles.Count} 套 SFTP 配置";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = _grid.CurrentRow?.DataBoundItem is SftpConnectionProfile;
        _editButton.Enabled = selected;
        _useButton.Enabled = selected;
    }

    private void EditSelected()
    {
        if (_grid.CurrentRow?.DataBoundItem is SftpConnectionProfile selected) EditProfile(selected);
    }

    private void EditProfile(SftpConnectionProfile? profile)
    {
        using var editor = new ServiceEditForm(new ServiceConfig
        {
            Id = profile?.Id ?? Guid.NewGuid().ToString("N"), Name = profile?.Name ?? "",
            Publish = profile?.ToSettings() ?? new RemotePublishSettings { Kind = PublishKind.StaticFiles }
        }, connectionOnly: true, profileStore: _store, saveConnection: result =>
            _store.Save(SftpConnectionProfile.FromSettings(result.Name, result.Publish, result.Id)));
        if (editor.ShowDialog(this) != DialogResult.OK || editor.Result is not { } result) return;
        try
        {
            Reload(result.Id);
        }
        catch (Exception ex) { MessageBox.Show(this, "SFTP 配置保存失败：" + ex.Message, "SFTP 配置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}

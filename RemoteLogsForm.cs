using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>增量采集服务日志到本地，并按本地采集日期查看近五天内容；关闭窗口不操作服务器进程。</summary>
public sealed class RemoteLogsForm : Form
{
    private const string AllBatches = "全部已缓存批次";
    private readonly RemoteRuntimeLogReader _reader;
    private readonly LocalRuntimeLogStore _store;
    private readonly bool _disableRemoteSync;
    private readonly ComboBox _batches = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _output = LogBox();
    private readonly TextBox _error = LogBox();
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _batchInfo = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _pause = new() { Text = "暂停刷新", AutoSize = true };
    private readonly CheckBox _errorsOnly = new() { Text = "仅筛选 error（忽略大小写，含前 2 / 后 20 行上下文）", AutoSize = true };
    private readonly CheckBox _followLatest = new() { Text = "跟随最新", AutoSize = true, Checked = true };
    private readonly TextBox _search = new() { Dock = DockStyle.Fill, PlaceholderText = "模糊搜索：输入关键词，匹配近五天全部本地内容" };
    private readonly Label _pageInfo = new() { AutoSize = true, Margin = new Padding(12, 8, 12, 0) };
    private readonly Button _previous = new() { Text = "上一页", AutoSize = true, Enabled = false };
    private readonly Button _next = new() { Text = "下一页", AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 300 };
    private List<RemoteLogBatch> _remoteBatches = new();
    private List<RemoteLogBatch> _localBatches = new();
    private readonly Queue<RemoteLogBatch> _pendingBatches = new();
    private readonly HashSet<string> _pendingBatchIds = new(StringComparer.Ordinal);
    private RemoteLogBatch? _trackedLatestBatch;
    private string _backlogWarning = "";
    private CancellationTokenSource? _queryCancellation;
    private readonly CancellationTokenSource _textCancellation = new();
    private bool _textBusy;
    private string _textError = "";
    private DateTime _nextTextRefresh = DateTime.MinValue;
    private bool _busy, _closed, _paused, _updatingList;
    private bool _queryBusy, _pendingPageRefresh;
    private int _queryVersion, _localListVersion, _pageIndex = -1, _pageCount;
    private string _syncMessage = "本地缓存尚未读取。", _syncError = "", _viewError = "";
    private DateTime _nextListRefresh = DateTime.MinValue;
    private DateTime _lastViewDate = DateTime.MinValue;

    public RemoteLogsForm(string serviceName, RemotePublishSettings settings)
        : this(serviceName, settings, null, false) { }

    internal RemoteLogsForm(string serviceName, RemotePublishSettings settings, LocalRuntimeLogStore? store, bool disableRemoteSync)
    {
        var copiedSettings = settings.Copy();
        _reader = new RemoteRuntimeLogReader(copiedSettings);
        _store = store ?? new LocalRuntimeLogStore(copiedSettings);
        _disableRemoteSync = disableRemoteSync;
        if (disableRemoteSync) _syncMessage = "仅查看本地缓存。";
        Text = "运行日志 · " + serviceName;
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1040, 640);
        MinimumSize = new Size(800, 520);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 10 };
        foreach (var height in new[] { 54F, 36F, 30F, 38F, 32F, 36F }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.Controls.Add(new Label {
            Dock = DockStyle.Fill,
            Text = "按本地采集日期展示今天及前 4 天，并非原始日志发生日期；更早的本地文件保留。\n每个批次首次仅采集各文件末尾 256 KB，之后每 2 秒增量保存。关闭窗口后停止采集，下次打开续读。"
        }, 0, 0);
        var selection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selection.Controls.Add(new Label { Text = "启动批次", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        selection.Controls.Add(_batches, 1, 0);
        layout.Controls.Add(selection, 0, 1);
        layout.Controls.Add(_batchInfo, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var refresh = new Button { Text = "刷新批次", AutoSize = true };
        refresh.Click += async (_, _) => {
            await LoadLocalBatchesAsync();
            await QueryPageAsync();
            await RefreshAsync(true);
        };
        _pause.Click += async (_, _) => {
            _paused = !_paused;
            _pause.Text = _paused ? "继续刷新" : "暂停刷新";
            if (_paused) { CancelQuery(); _queryBusy = false; _pendingPageRefresh = false; }
            UpdateStatus();
            if (!_paused) await RefreshAsync(true);
        };
        var copy = new Button { Text = "复制当前页", AutoSize = true };
        copy.Click += (_, _) => {
            var box = _tabs.SelectedIndex == 1 ? _error : _output;
            var text = box.SelectionLength > 0 ? box.SelectedText : box.Text;
            if (text.Length == 0) { _status.Text = "当前没有可复制的输出。"; return; }
            try { Clipboard.SetText(text); _status.Text = "已复制" + (box.SelectionLength > 0 ? "选中文字。" : "当前页日志。"); }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        };
        var copyPath = new Button { Text = "复制服务器路径", AutoSize = true };
        copyPath.Click += (_, _) => {
            var path = _batches.SelectedItem is RemoteLogBatch batch ? Path.Combine(_reader.WindowsRoot, batch.Id) : _reader.WindowsRoot;
            try { Clipboard.SetText(path); _status.Text = "已复制服务器日志目录，可通过 SFTP 查看完整文件。"; }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        };
        var localPath = new Button { Text = "复制本地缓存路径", AutoSize = true };
        localPath.Click += (_, _) => {
            try { Clipboard.SetText(_store.RootDirectory); _status.Text = "已复制本地缓存目录，按服务器、服务、批次和采集日期保存。"; }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        };
        var close = new Button { Text = "关闭", AutoSize = true };
        close.Click += (_, _) => Close();
        actions.Controls.AddRange(new Control[] { refresh, _pause, copy, copyPath, localPath, close });
        layout.Controls.Add(actions, 0, 3);
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        filters.Controls.AddRange(new Control[] { _errorsOnly, _followLatest });
        layout.Controls.Add(filters, 0, 4);
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        searchRow.Controls.Add(new Label { Text = "模糊搜索", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        searchRow.Controls.Add(_search, 1, 0);
        var clearSearch = new Button { Text = "清除", Dock = DockStyle.Fill };
        clearSearch.Click += async (_, _) => {
            _search.Clear(); _searchTimer.Stop();
            ResetPage(); await QueryPageAsync();
        };
        searchRow.Controls.Add(clearSearch, 2, 0);
        layout.Controls.Add(searchRow, 0, 5);
        var stdout = new TabPage("标准输出（含程序日志）"); stdout.Controls.Add(_output);
        var stderr = new TabPage("错误输出"); stderr.Controls.Add(_error); _error.ForeColor = Color.DarkRed;
        _tabs.TabPages.AddRange(new[] { stdout, stderr });
        layout.Controls.Add(_tabs, 0, 6);
        var pages = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var latest = new Button { Text = "到最新页", AutoSize = true };
        _previous.Click += async (_, _) => {
            _followLatest.Checked = false;
            _pageIndex = Math.Max(0, _pageIndex - 1); await QueryPageAsync();
        };
        _next.Click += async (_, _) => {
            _followLatest.Checked = false;
            _pageIndex = Math.Min(_pageCount - 1, _pageIndex + 1); await QueryPageAsync();
        };
        latest.Click += async (_, _) => {
            if (!_followLatest.Checked) _followLatest.Checked = true;
            else { _pageIndex = -1; await QueryPageAsync(); }
        };
        pages.Controls.AddRange(new Control[] { _previous, _next, latest, _pageInfo });
        layout.Controls.Add(pages, 0, 7);
        var textFiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        textFiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        textFiles.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
        var textPath = new TextBox {
            Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None,
            BackColor = SystemColors.Control, Text = _store.TextLogDirectory, Margin = new Padding(3, 10, 3, 0)
        };
        var openTextLogs = new Button { Text = "打开完整日志目录", Dock = DockStyle.Fill };
        openTextLogs.Click += (_, _) => {
            try {
                Directory.CreateDirectory(_store.TextLogDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_store.TextLogDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { _status.Text = "打开完整日志目录失败：" + ex.Message; _status.ForeColor = Color.DarkRed; }
        };
        textFiles.Controls.Add(textPath, 0, 0);
        textFiles.Controls.Add(openTextLogs, 1, 0);
        layout.Controls.Add(textFiles, 0, 8);
        layout.Controls.Add(_status, 0, 9);
        Controls.Add(layout);
        CancelButton = close;
        _batches.SelectedIndexChanged += async (_, _) => {
            if (_updatingList) return;
            ResetPage(); UpdateBatchInfo();
            await QueryPageAsync();
            if (!_paused) await RefreshAsync();
        };
        _tabs.SelectedIndexChanged += async (_, _) => { ResetPage(); await QueryPageAsync(); };
        _errorsOnly.CheckedChanged += async (_, _) => { ResetPage(); await QueryPageAsync(); };
        _followLatest.CheckedChanged += async (_, _) => {
            if (_followLatest.Checked) _pageIndex = -1;
            await QueryPageAsync();
        };
        _search.TextChanged += (_, _) => {
            CancelQuery(); ResetPage(); _searchTimer.Stop(); _searchTimer.Start();
        };
        _searchTimer.Tick += async (_, _) => { _searchTimer.Stop(); await QueryPageAsync(); };
        _timer.Tick += async (_, _) => {
            // 本地日期窗口独立于网络推进，离线或暂停采集也会退出已过期的日期。
            var localRefresh = _lastViewDate != DateTime.Today ? RefreshCurrentPageAsync() : Task.CompletedTask;
            // TXT 补写独立于网络与筛选，离线、暂停或没有新日志时仍能恢复失败的保存。
            var textRefresh = SaveTextLogsAsync();
            var remoteRefresh = !_paused ? RefreshAsync() : Task.CompletedTask;
            await Task.WhenAll(localRefresh, textRefresh, remoteRefresh);
        };
        Shown += async (_, _) => {
            // 先独立加载本地记录，服务器连接超时也不妨碍翻页和搜索。
            await LoadLocalBatchesAsync(); await QueryPageAsync();
            await SaveTextLogsAsync(true);
            if (_closed) return;
            _timer.Start(); await RefreshAsync(true);
        };
        FormClosed += (_, _) => {
            _closed = true; _timer.Stop(); _timer.Dispose();
            _searchTimer.Stop(); _searchTimer.Dispose(); CancelQuery();
            _textCancellation.Cancel();
            if (!_textBusy) _textCancellation.Dispose();
            // 正在读取时由该读取的 finally 释放，避免并发 Dispose 与 SFTP 操作冲突。
            if (!_busy) _reader.Dispose();
        };
    }

    private static TextBox LogBox() => new() {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10F), BackColor = SystemColors.Window
    };

    private void UpdateBatchInfo()
    {
        if (_batches.SelectedItem is not RemoteLogBatch batch) {
            _batchInfo.Text = "查看所有已缓存批次的近五天内容；在线时自动采集最新远端批次。异常也可能出现在标准输出中。";
            return;
        }
        _batchInfo.Text = !string.IsNullOrEmpty(batch.LaunchError) ? "本次启动失败：" + batch.LaunchError :
            $"所选记录 PID {batch.ProcessId} · 进程当前是否存活请看主列表；异常也可能出现在“标准输出”中。";
    }

    private async Task RefreshAsync(bool reloadList = false)
    {
        if (_busy || _textBusy || _closed || _disableRemoteSync) return;
        _busy = true;
        try
        {
            if (reloadList || DateTime.UtcNow >= _nextListRefresh)
            {
                _syncMessage = "正在连接服务器读取批次，本地日志仍可查询。"; UpdateStatus();
                var batches = await Task.Run(_reader.ListBatches);
                if (_closed) return;
                _remoteBatches = batches.OrderByDescending(b => b.Id, StringComparer.Ordinal).ToList();
                UpdateBatchList();
                _nextListRefresh = DateTime.UtcNow.AddSeconds(10);
            }
            if (_paused) { UpdateStatus(); return; }
            var allBatches = _batches.SelectedItem is not RemoteLogBatch;
            var batch = _batches.SelectedItem as RemoteLogBatch ?? _remoteBatches.FirstOrDefault();
            if (batch == null)
            {
                _syncError = "";
                _syncMessage = "服务器尚无启动日志；已缓存的本地内容仍可查看。"; UpdateStatus();
                return;
            }
            if (allBatches)
            {
                if (_trackedLatestBatch == null)
                {
                    // 重开窗口时从已有本地进度补查旧批次，恢复关闭前尚未读完的尾部。
                    foreach (var cached in _localBatches.Where(b => b.Id != batch.Id && _remoteBatches.Any(r => r.Id == b.Id)))
                        EnqueuePendingBatch(cached);
                }
                else if (_trackedLatestBatch.Id != batch.Id) EnqueuePendingBatch(_trackedLatestBatch);
                _trackedLatestBatch = batch;
            }

            _syncError = "";
            var result = await SyncBatchAsync(batch);
            if (_closed) return;
            if (result != null) RememberLocalBatch(batch);
            long addedBytes = result?.AddedBytes ?? 0;
            var sourceReset = result?.SourceReset == true;
            var hasMore = result?.HasMore == true;

            // 最新批次优先；每轮最多补一个旧批次，避免重启前的尾部积压被直接跳过。
            if (allBatches && !_paused && _pendingBatches.Count > 0)
            {
                var pending = _pendingBatches.Dequeue();
                _pendingBatchIds.Remove(pending.Id);
                var previousResult = await SyncBatchAsync(pending);
                if (_closed) return;
                if (previousResult != null) RememberLocalBatch(pending);
                addedBytes += previousResult?.AddedBytes ?? 0;
                sourceReset |= previousResult?.SourceReset == true;
                if (previousResult == null || previousResult.HasMore) EnqueuePendingBatch(pending);
            }

            _syncMessage = $"同步于 {DateTime.Now:HH:mm:ss} · 本次新增 {addedBytes:N0} 字节" +
                (hasMore ? " · 当前批次仍有积压，后续刷新继续补读。" : " · 当前批次已追上本次读取的服务器位置。") +
                (_pendingBatches.Count > 0 ? $" 待补读旧批次 {_pendingBatches.Count} 个。" : "") +
                (sourceReset ? " 文件已截断或替换，已从新内容继续采集。" : "") + _backlogWarning;

            // 两个标准流分别落盘；其中一个失败时仍展示另一个已经保存的内容。
            var cacheMayHaveChanged = addedBytes > 0 || sourceReset;
            if (!string.IsNullOrEmpty(_syncError)) _ = RefreshLocalAfterSyncFailureAsync();
            else if (!_paused && (cacheMayHaveChanged || _lastViewDate != DateTime.Today)) _ = RefreshCurrentPageAsync();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            _reader.Dispose();
            if (!_closed)
            {
                _nextListRefresh = DateTime.UtcNow.AddSeconds(10);
                _syncError = "服务器同步失败，本地记录仍可翻页和搜索：" + ex.Message;
                _ = RefreshLocalAfterSyncFailureAsync();
                UpdateStatus();
            }
        }
        finally { _busy = false; if (_closed) _reader.Dispose(); }
    }

    private async Task SaveTextLogsAsync(bool force = false)
    {
        if (_closed || _textBusy || (!force && DateTime.UtcNow < _nextTextRefresh)) return;
        _textBusy = true;
        _nextTextRefresh = DateTime.UtcNow.AddSeconds(10);
        var token = _textCancellation.Token;
        try
        {
            await Task.Run(() => _store.SaveTextLogs(token), token);
            if (!_closed) _textError = "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed) _textError = "完整日志 TXT 保存失败，JSON 缓存保留并会重试：" + ex.Message;
        }
        finally
        {
            _textBusy = false;
            if (_closed) _textCancellation.Dispose();
            else UpdateStatus();
        }
    }

    private async Task<LocalLogSyncResult?> SyncBatchAsync(RemoteLogBatch batch)
    {
        try { return await Task.Run(() => _store.Sync(_reader, batch)); }
        catch (Exception ex)
        {
            _reader.Dispose();
            if (!_closed) _syncError = $"批次 {batch.Id} 同步失败，已保存的本地内容仍可查看：" + ex.Message;
            return null;
        }
    }

    private void EnqueuePendingBatch(RemoteLogBatch batch)
    {
        if (_pendingBatchIds.Contains(batch.Id)) return;
        if (_pendingBatches.Count >= 100)
        {
            _backlogWarning = " 旧批次补读队列已满，请选择遗漏批次手动续读；现有缓存与读取进度保留。";
            return;
        }
        _pendingBatchIds.Add(batch.Id);
        _pendingBatches.Enqueue(batch);
    }

    private void RememberLocalBatch(RemoteLogBatch batch)
    {
        var index = _localBatches.FindIndex(b => b.Id == batch.Id);
        if (index >= 0) _localBatches[index] = batch;
        else _localBatches.Add(batch);
        UpdateBatchList();
    }

    private async Task RefreshLocalAfterSyncFailureAsync()
    {
        // 此路径不占用远端同步的忙状态；局部落盘的数据仍要独立刷新出来。
        await LoadLocalBatchesAsync();
        if (!_closed && !_paused) await RefreshCurrentPageAsync();
    }

    private async Task LoadLocalBatchesAsync()
    {
        var version = ++_localListVersion;
        try
        {
            var batches = await Task.Run(_store.ListBatches);
            if (_closed || version != _localListVersion) return;
            _localBatches = batches; UpdateBatchList();
        }
        catch (Exception ex)
        {
            if (_closed || version != _localListVersion) return;
            UpdateBatchList();
            _viewError = "本地批次读取失败：" + ex.Message; UpdateStatus();
        }
    }

    private void UpdateBatchList()
    {
        var selected = _batches.SelectedItem as RemoteLogBatch;
        var merged = _remoteBatches.Concat(_localBatches).GroupBy(b => b.Id, StringComparer.Ordinal)
            .Select(g => g.First()).OrderByDescending(b => b.Id, StringComparer.Ordinal).ToList();
        // 刷新期间保持用户正在查看的旧批次，即使远端已经移走该目录。
        if (selected != null && !merged.Any(b => b.Id == selected.Id)) merged.Add(selected);
        _updatingList = true;
        try
        {
            _batches.Items.Clear(); _batches.Items.Add(AllBatches);
            _batches.Items.AddRange(merged.Cast<object>().ToArray());
            _batches.SelectedItem = selected == null ? AllBatches : merged.First(b => b.Id == selected.Id);
        }
        finally { _updatingList = false; }
        UpdateBatchInfo();
    }

    private void ResetPage()
    {
        _pageIndex = _followLatest.Checked ? -1 : 0;
        _output.Clear(); _error.Clear();
        _previous.Enabled = false; _next.Enabled = false; _pageInfo.Text = "正在查询本地日志…";
    }

    private void CancelQuery()
    {
        _queryVersion++;
        _queryCancellation?.Cancel();
    }

    private Task RefreshCurrentPageAsync()
    {
        if (_queryBusy || _searchTimer.Enabled) { _pendingPageRefresh = true; return Task.CompletedTask; }
        return QueryPageAsync();
    }

    private async Task QueryPageAsync()
    {
        if (_closed) return;
        CancelQuery();
        var version = _queryVersion;
        var cancellation = new CancellationTokenSource();
        _queryCancellation = cancellation;
        _queryBusy = true; _pendingPageRefresh = false;
        // 在 UI 线程固定查询条件，后台不访问控件，也不复用远端连接。
        var batchId = (_batches.SelectedItem as RemoteLogBatch)?.Id;
        var channelIndex = _tabs.SelectedIndex;
        var channel = channelIndex == 1 ? "stderr" : "stdout";
        var errorsOnly = _errorsOnly.Checked;
        var keyword = _search.Text.Trim();
        var following = _followLatest.Checked;
        var requestedPage = following ? -1 : Math.Max(0, _pageIndex);
        try
        {
            var page = await Task.Run(() => _store.ReadPage(batchId, channel, errorsOnly, requestedPage,
                cancellationToken: cancellation.Token, keyword: keyword), cancellation.Token);
            if (_closed || version != _queryVersion || cancellation.IsCancellationRequested) return;
            _pageIndex = page.PageIndex; _pageCount = page.PageCount; _lastViewDate = DateTime.Today;
            SetLog(channelIndex == 1 ? _error : _output, page.Text, following);
            _pageInfo.Text = page.TotalLines == 0 ? "近五天暂无符合条件的日志" :
                $"第 {page.PageIndex + 1:N0} / {page.PageCount:N0} 页 · 共 {page.TotalLines:N0} 行";
            _previous.Enabled = page.PageIndex > 0;
            _next.Enabled = page.PageIndex + 1 < page.PageCount;
            _viewError = ""; UpdateStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_closed || version != _queryVersion) return;
            _viewError = "本地日志查询失败：" + ex.Message; UpdateStatus();
        }
        finally
        {
            if (ReferenceEquals(_queryCancellation, cancellation)) _queryCancellation = null;
            cancellation.Dispose();
            if (version == _queryVersion)
            {
                _queryBusy = false;
                if (!_closed && _pendingPageRefresh && !_searchTimer.Enabled) {
                    _pendingPageRefresh = false; await QueryPageAsync();
                }
            }
        }
    }

    private void UpdateStatus()
    {
        if (_closed) return;
        var message = !string.IsNullOrEmpty(_textError) ? _textError :
            !string.IsNullOrEmpty(_viewError) ? _viewError :
            !string.IsNullOrEmpty(_syncError) ? _syncError : _syncMessage;
        _status.ForeColor = string.IsNullOrEmpty(_textError) && string.IsNullOrEmpty(_viewError) && string.IsNullOrEmpty(_syncError)
            ? SystemColors.ControlText : Color.DarkRed;
        _status.Text = (_paused ? "已暂停采集；本地查询仍可使用。 " : "") + message;
    }

    private static void SetLog(TextBox box, string text, bool followLatest)
    {
        if (box.Text == text) return;
        var selectionStart = box.SelectionStart;
        var selectionLength = box.SelectionLength;
        box.Text = text;
        box.SelectionStart = followLatest ? box.TextLength : Math.Min(selectionStart, box.TextLength);
        box.SelectionLength = followLatest ? 0 : Math.Min(selectionLength, box.TextLength - box.SelectionStart);
        if (followLatest) box.ScrollToCaret();
    }
}

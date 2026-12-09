using System.Drawing.Drawing2D;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>按服务器、服务查看最近一天/一周/一个月；窗口关闭不停止主窗体采集。</summary>
public sealed class ResourceMonitorForm : Form
{
    private readonly ResourceHistoryStore _store;
    private readonly RemoteResourceMonitor? _monitor;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ComboBox _servers = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    private readonly ComboBox _range = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckedListBox _services = new() { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
    private readonly UsageChart _cpu = new("CPU · 整机容量百分比");
    private readonly UsageChart _gpu = new("GPU · 最忙引擎百分比");
    private readonly DataGridView _summary = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 42, AutoEllipsis = true, Padding = new Padding(8) };
    private readonly CancellationTokenSource _closing = new();
    private List<ResourceSample> _data = new();
    private readonly Dictionary<string, Color> _colors = new();
    private bool _loading, _reload, _binding;
    private DateTimeOffset _from, _until;
    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private sealed record ServiceChoice(string Key, string Label, Color Color) { public override string ToString() => Label; }

    public ResourceMonitorForm(RemoteResourceMonitor monitor) : this(monitor.Store, monitor, null) { }
    internal ResourceMonitorForm(ResourceHistoryStore store, RemoteResourceMonitor? monitor = null, Func<DateTimeOffset>? clock = null)
    {
        _store = store; _monitor = monitor; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Text = "CPU / GPU 资源监控";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1160, 800); MinimumSize = new Size(960, 700);
        StartPosition = FormStartPosition.CenterParent;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(8), WrapContents = false };
        top.Controls.Add(new Label { Text = "服务器", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        top.Controls.Add(_servers);
        _range.Items.AddRange(new object[] { "最近一天", "最近一周", "最近一个月" }); _range.SelectedIndex = 0;
        top.Controls.Add(_range);
        var refresh = new Button { Text = "刷新历史", AutoSize = true };
        refresh.Click += async (_, _) => await ReloadAsync(); top.Controls.Add(refresh);
        top.Controls.Add(new Label { Text = "每分钟采样 · 仅保留一个月 · 缺失数据断线显示", AutoSize = true, Margin = new Padding(10, 6, 0, 0) });

        var chartArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        chartArea.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); chartArea.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        chartArea.Controls.Add(_cpu, 0, 0); chartArea.Controls.Add(_gpu, 0, 1);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(8) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); body.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));
        var legend = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 8, 0) };
        legend.Controls.Add(_services);
        legend.Controls.Add(new Label { Dock = DockStyle.Top, Height = 27, Text = "勾选曲线 / 颜色与表格对应" });
        body.Controls.Add(legend, 0, 0); body.Controls.Add(chartArea, 1, 0);
        body.Controls.Add(_summary, 0, 1); body.SetColumnSpan(_summary, 2);
        foreach (var title in new[] { "服务", "CPU 最新", "CPU 平均", "CPU 峰值", "GPU 最新", "GPU 平均", "GPU 峰值", "最近采样 / 状态" }) _summary.Columns.Add(title, title);
        _summary.Columns[0].FillWeight = 140; _summary.Columns[7].FillWeight = 320;
        Controls.Add(body); Controls.Add(top); Controls.Add(_status);
        _range.SelectedIndexChanged += async (_, _) => await ReloadAsync();
        _servers.SelectedIndexChanged += (_, _) => { if (!_binding) BindServices(); };
        _services.ItemCheck += (_, _) => { if (!_binding && IsHandleCreated && !_closing.IsCancellationRequested) BeginInvoke(new Action(DrawData)); };
        Shown += async (_, _) => await ReloadAsync();
        if (_monitor != null) _monitor.Updated += OnUpdated;
        FormClosed += (_, _) => { if (_monitor != null) _monitor.Updated -= OnUpdated; _closing.Cancel(); };
    }

    private async void OnUpdated() { if (!_closing.IsCancellationRequested) await ReloadAsync(); }
    private async Task ReloadAsync()
    {
        if (_loading) { _reload = true; return; }
        if (_closing.IsCancellationRequested) return;
        _loading = true;
        try
        {
            var range = _range.SelectedIndex;
            var until = _clock();
            var from = range == 0 ? until.AddDays(-1) : range == 1 ? until.AddDays(-7) : until.AddMonths(-1);
            var records = await Task.Run(() => _store.Read(from, _closing.Token), _closing.Token);
            if (_closing.IsCancellationRequested) return;
            _data = records; _from = from; _until = until;
            var selected = (_servers.SelectedItem as Choice)?.Key;
            _binding = true;
            _servers.Items.Clear();
            foreach (var group in records.GroupBy(s => s.ServerKey)) _servers.Items.Add(new Choice(group.Key, group.Last().ServerName));
            if (_servers.Items.Count > 0) _servers.SelectedItem = _servers.Items.Cast<Choice>().FirstOrDefault(c => c.Key == selected) ?? _servers.Items[0];
            _binding = false;
            BindServices();
            _status.Text = (_monitor?.LastStatus ?? "历史数据") + "  CPU 为采样间隔平均，GPU 为采样时刻值；曲线按分钟 / 15 分钟 / 1 小时取平均，峰值见表格和悬停提示。";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_closing.IsCancellationRequested) _status.Text = "历史读取或清理失败，可能正在被另一实例使用，或文件损坏/权限不足。请稍后刷新；当前曲线未更新。"; }
        finally
        {
            _binding = false; _loading = false;
            if (_reload && !_closing.IsCancellationRequested) { _reload = false; await ReloadAsync(); }
        }
    }

    private void BindServices()
    {
        var checkedKeys = _services.CheckedItems.Cast<ServiceChoice>().Select(c => c.Key).ToHashSet();
        var known = _services.Items.Cast<ServiceChoice>().Select(c => c.Key).ToHashSet();
        _binding = true; _services.Items.Clear();
        var server = (_servers.SelectedItem as Choice)?.Key;
        foreach (var group in _data.Where(s => s.ServerKey == server).GroupBy(s => s.ServiceKey).OrderBy(g => g.Key == "total" ? 0 : 1).ThenBy(g => g.Last().ServiceName))
        {
            if (!_colors.TryGetValue(group.Key, out var color))
            {
                color = group.Key == "total" ? Color.FromArgb(45, 45, 45) : UsageChart.SeriesColor(_colors.Count);
                _colors[group.Key] = color;
            }
            var index = _services.Items.Add(new ServiceChoice(group.Key, group.Last().ServiceName, color));
            _services.SetItemChecked(index, !known.Contains(group.Key) || checkedKeys.Contains(group.Key));
        }
        _binding = false;
        DrawData();
    }

    private void DrawData()
    {
        if (_closing.IsCancellationRequested) return;
        var server = (_servers.SelectedItem as Choice)?.Key;
        var rows = _data.Where(s => s.ServerKey == server).ToLookup(s => s.ServiceKey);
        var minutes = _range.SelectedIndex == 0 ? 1 : _range.SelectedIndex == 1 ? 15 : 60;
        var cpu = new List<UsageChart.Series>(); var gpu = new List<UsageChart.Series>();
        _summary.Rows.Clear();
        foreach (var choice in _services.CheckedItems.Cast<ServiceChoice>())
        {
            var samples = rows[choice.Key].OrderBy(s => s.Time).ToList();
            if (samples.Count == 0) continue;
            cpu.Add(new(choice.Label, choice.Color, UsageChart.Aggregate(samples, false, minutes)));
            gpu.Add(new(choice.Label, choice.Color, UsageChart.Aggregate(samples, true, minutes)));
            var last = samples[^1];
            var stale = (_until - last.Time).TotalSeconds > 150;
            static string Pct(double? value) => value.HasValue ? value.Value.ToString("0.0") + "%" : "无数据";
            var cpuValues = samples.Where(s => s.Cpu.HasValue).Select(s => s.Cpu!.Value).ToArray();
            var gpuValues = samples.Where(s => s.Gpu.HasValue).Select(s => s.Gpu!.Value).ToArray();
            var index = _summary.Rows.Add(choice.Label, Pct(stale ? null : last.Cpu), Pct(cpuValues.Length == 0 ? null : cpuValues.Average()), Pct(cpuValues.Length == 0 ? null : cpuValues.Max()),
                Pct(stale ? null : last.Gpu), Pct(gpuValues.Length == 0 ? null : gpuValues.Average()), Pct(gpuValues.Length == 0 ? null : gpuValues.Max()),
                last.Time.LocalDateTime.ToString("MM-dd HH:mm") + " · " + (stale ? "数据过期；" : "") + last.Status);
            var style = _summary.Rows[index].Cells[0].Style;
            style.BackColor = style.SelectionBackColor = choice.Color;
            style.ForeColor = style.SelectionForeColor = Color.White;
        }
        _cpu.SetData(cpu, _from, _until); _gpu.SetData(gpu, _from, _until);
    }

    internal sealed class UsageChart : Control
    {
        internal sealed record Point(DateTimeOffset Time, double Average, double Peak, int Count, int Segment);
        internal sealed record Series(string Name, Color Color, List<Point> Points);
        private List<Series> _series = new();
        private readonly string _title;
        private DateTimeOffset _from, _until;
        private readonly ToolTip _tip = new() { AutoPopDelay = 10000 };
        private readonly List<(PointF Position, string Label)> _hits = new();
        private string _lastTip = "";
        public UsageChart(string title)
        {
            _title = title; Dock = DockStyle.Fill; DoubleBuffered = true; BackColor = Color.White;
            MouseMove += (_, e) =>
            {
                var hit = _hits.OrderBy(h => Math.Abs(h.Position.X - e.X) + Math.Abs(h.Position.Y - e.Y)).FirstOrDefault();
                var text = hit.Label != null && Math.Abs(hit.Position.X - e.X) < 16 && Math.Abs(hit.Position.Y - e.Y) < 20 ? hit.Label : "";
                if (text != _lastTip) { _tip.SetToolTip(this, text); _lastTip = text; }
            };
        }
        internal static Color SeriesColor(int index)
        {
            Color[] colors = { Color.RoyalBlue, Color.SeaGreen, Color.DarkOrange, Color.MediumVioletRed, Color.DarkViolet, Color.Teal, Color.Sienna, Color.SlateBlue, Color.OliveDrab };
            if (index < colors.Length) return colors[index];
            var hue = index * 137.508 % 360 / 60;
            var x = 0.65 * (1 - Math.Abs(hue % 2 - 1));
            (double r, double g, double b) = hue < 1 ? (0.65, x, 0d) : hue < 2 ? (x, 0.65, 0d) : hue < 3 ? (0d, 0.65, x)
                : hue < 4 ? (0d, x, 0.65) : hue < 5 ? (x, 0d, 0.65) : (0.65, 0d, x);
            return Color.FromArgb((int)((r + 0.12) * 255), (int)((g + 0.12) * 255), (int)((b + 0.12) * 255));
        }
        internal static List<Point> Aggregate(IReadOnlyList<ResourceSample> samples, bool gpu, int minutes)
        {
            var values = new List<(ResourceSample Sample, double Value, int Segment)>();
            DateTimeOffset? previous = null; string? session = null; int segment = 0;
            foreach (var sample in samples.OrderBy(s => s.Time))
            {
                var value = gpu ? sample.Gpu : sample.Cpu;
                if (previous.HasValue && ((sample.Time - previous.Value).TotalSeconds > 150 || session != sample.SessionId)) segment++;
                session = sample.SessionId;
                previous = sample.Time;
                if (!value.HasValue || !double.IsFinite(value.Value)) { segment++; continue; }
                values.Add((sample, value.Value, segment));
            }
            return values.GroupBy(v => (Bucket: v.Sample.Time.ToUnixTimeSeconds() / (minutes * 60), v.Segment))
                .Select(g => new Point(g.First().Sample.Time + TimeSpan.FromTicks((g.Last().Sample.Time - g.First().Sample.Time).Ticks / 2),
                    g.Average(v => v.Value), g.Max(v => v.Value), g.Count(), g.Key.Segment)).OrderBy(p => p.Time).ToList();
        }
        public void SetData(List<Series> series, DateTimeOffset from, DateTimeOffset until) { _series = series; _from = from; _until = until; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); _hits.Clear();
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var plot = new RectangleF(48, 34, Math.Max(1, Width - 66), Math.Max(1, Height - 66));
            using var text = new SolidBrush(Color.FromArgb(60, 60, 60)); using var grid = new Pen(Color.FromArgb(228, 232, 238));
            g.DrawString(_title, Font, text, 8, 8);
            for (int i = 0; i <= 4; i++)
            {
                var y = plot.Bottom - plot.Height * i / 4;
                g.DrawLine(grid, plot.Left, y, plot.Right, y); g.DrawString((i * 25) + "%", Font, text, 3, y - 8);
                var time = _from + TimeSpan.FromTicks((_until - _from).Ticks * i / 4);
                var label = time.LocalDateTime.ToString((_until - _from).TotalDays > 2 ? "MM-dd HH:mm" : "HH:mm");
                var width = g.MeasureString(label, Font).Width;
                g.DrawString(label, Font, text, Math.Clamp(plot.Left + plot.Width * i / 4 - width / 2, 0, Math.Max(0, Width - width)), plot.Bottom + 4);
            }
            if (_until <= _from) return;
            foreach (var series in _series)
            {
                using var pen = new Pen(series.Color, 1.7f); using var dot = new SolidBrush(series.Color);
                Point? last = null; PointF lastPosition = default;
                foreach (var point in series.Points)
                {
                    var x = plot.Left + (float)((point.Time - _from).TotalSeconds / (_until - _from).TotalSeconds) * plot.Width;
                    var y = plot.Bottom - (float)Math.Clamp(point.Average, 0, 100) / 100 * plot.Height;
                    var position = new PointF(x, y);
                    if (last != null && point.Segment == last.Segment) g.DrawLine(pen, lastPosition, position);
                    g.FillEllipse(dot, x - 1.5f, y - 1.5f, 3, 3);
                    _hits.Add((position, $"{series.Name}\n{point.Time.LocalDateTime:yyyy-MM-dd HH:mm}\n平均 {point.Average:0.0}% · 峰值 {point.Peak:0.0}% · {point.Count} 个有效样本"));
                    last = point; lastPosition = position;
                }
            }
            if (_series.All(s => s.Points.Count == 0)) g.DrawString("此时间范围无有效数据（等待采样、未选择服务或服务器不支持）", Font, text, plot.Left + 8, plot.Top + plot.Height / 2);
        }
        protected override void Dispose(bool disposing) { if (disposing) _tip.Dispose(); base.Dispose(disposing); }
    }
}

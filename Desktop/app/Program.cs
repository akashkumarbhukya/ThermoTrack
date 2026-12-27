using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static System.Math;
static class Program
{
    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MonitorWindow());
    }
}
class MonitorWindow : Form
{
    [DllImport("kernel32.dll")] static extern bool Beep(uint frequency, uint duration);
    readonly Dashboard board = new() { Dock = DockStyle.Fill };
    readonly ListView grid = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Dashboard.PanelColor, ForeColor = Color.White, Visible = false };
    readonly TextBox filter = new() { Dock = DockStyle.Top, PlaceholderText = "Search hardware, sensor or category", Visible = false };
    readonly CancellationTokenSource stop = new();
    readonly Dictionary<string, (double lo, double hi)> range = [];
    volatile bool sound = true;
    bool closing;
    Task? worker;
    Frame? latest;
    static string Number(double value, string unit) => double.IsFinite(value) ? $"{value:0.##} {unit}" : "—";
    public MonitorWindow()
    {
        Text = "ThermoTrack   /   Thermal monitor";
        BackColor = Dashboard.Bg;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(1120, 785);
        MinimumSize = new Size(720, 490);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(10, 6, 0, 0), WrapContents = false };
        Button Btn(string title, int width)
        {
            var b = new Button { Text = title, FlatStyle = FlatStyle.Flat, Width = width, Height = 34, BackColor = Dashboard.PanelColor, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderSize = 0;
            bar.Controls.Add(b);
            return b;
        }
        var home = Btn("Overview", 112);
        var models = Btn("Forecasts", 110);
        var all = Btn("All sensors", 118);
        var beep = Btn("Sound on", 108);
        var about = Btn("About", 86);
        Button[] tabs = [home, models, all];
        void Tab(int i)
        {
            for (int j = 0; j < 3; j++)
                tabs[j].BackColor = i == j ? Color.FromArgb(27, 92, 120) : Dashboard.PanelColor;
            board.Visible = i != 2;
            filter.Visible = grid.Visible = i == 2;
            board.Detail = i == 1;
            board.AutoScrollPosition = Point.Empty;
            board.Invalidate();
            if (i == 2)
                RefreshGrid();
        }
        home.Click += (_, _) => Tab(0);
        models.Click += (_, _) => Tab(1);
        all.Click += (_, _) => Tab(2);
        beep.Click += (_, _) => { sound = !sound; beep.Text = sound ? "Sound on" : "Sound off"; };
        about.Click += (_, _) => MessageBox.Show(this, "ThermoTrack  •  Windows x64\n\nRead-only monitoring. History stays in memory. Closing the window stops monitoring. Hardware and drivers determine sensor availability. CPU readings may require PawnIO.\n\nForecasts assume constant load and power. Thresholds are prototype settings, not manufacturer limits. No automatic shutdown.\n\nLibreHardwareMonitorLib 0.9.6  •  MPL 2.0\nSource: github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6\nMath.NET Numerics 5.0  •  MIT\n.NET 8  •  Microsoft", "About ThermoTrack");
        foreach (var (text, width) in new[] { ("Hardware", 250), ("Sensor", 240), ("Category", 118), ("Current", 122), ("Minimum", 122), ("Maximum", 122) })
            grid.Columns.Add(text, width);
        filter.TextChanged += (_, _) => RefreshGrid();
        Controls.AddRange([board, grid, filter, bar]);
        Tab(0);
        Shown += (_, _) =>
        {
            if (Width > Screen.FromControl(this).WorkingArea.Width || Height > Screen.FromControl(this).WorkingArea.Height)
                WindowState = FormWindowState.Maximized;
            worker = Task.Run(Collect);
        };
        FormClosing += async (_, e) =>
        {
            if (worker == null || worker.IsCompleted || e.CloseReason == CloseReason.WindowsShutDown)
                return;
            e.Cancel = true;
            if (closing)
                return;
            closing = true;
            Text = "ThermoTrack   /   Closing sensors…";
            stop.Cancel();
            await Task.WhenAny(worker, Task.Delay(4000));
            worker = null;
            Close();
        };
    }
    void RefreshGrid()
    {
        if (latest == null || !grid.Visible)
            return;
        var items = latest.Sensors.Where(s => (s.Device + " " + s.Name + " " + s.Type).Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        grid.BeginUpdate();
        try
        {
            while (grid.Items.Count > items.Length)
                grid.Items.RemoveAt(grid.Items.Count - 1);
            for (int i = 0; i < items.Length; i++)
            {
                var s = items[i];
                var m = range.GetValueOrDefault(s.Id, (double.NaN, double.NaN));
                string[] cells = [s.Device, s.Name, s.Type, Number(s.Value, s.Unit), Number(m.Item1, s.Unit), Number(m.Item2, s.Unit)];
                if (i == grid.Items.Count)
                    grid.Items.Add(new ListViewItem(cells) { BackColor = i % 2 == 0 ? Dashboard.PanelColor : Dashboard.Bg });
                else
                    for (int j = 0; j < 6; j++)
                        if (grid.Items[i].SubItems[j].Text != cells[j])
                            grid.Items[i].SubItems[j].Text = cells[j];
            }
        }
        finally { grid.EndUpdate(); }
    }
    void Post(Action a)
    {
        if (!stop.IsCancellationRequested && IsHandleCreated)
            BeginInvoke(a);
    }
    async Task Collect()
    {
        using var hw = new Hardware();
        var h = new Queue<Sample>();
        int last = 0;
        try
        {
            hw.Open();
            string[] devices = [];
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                try
                {
                    var f = hw.Read();
                    if (!devices.SequenceEqual(f.Devices) || h.Count > 0 && f.Now.At - h.Last().At > 6)
                        h.Clear();
                    devices = f.Devices;
                    h.Enqueue(f.Now);
                    if (h.Count > 300)
                        h.Dequeue();
                    var samples = h.ToArray();
                    var a = new Analysis(samples);
                    Post(() =>
                    {
                        latest = f;
                        foreach (var s in f.Sensors)
                            if (double.IsFinite(s.Value))
                            {
                                var r = range.GetValueOrDefault(s.Id, (s.Value, s.Value));
                                range[s.Id] = (Min(r.Item1, s.Value), Max(r.Item2, s.Value));
                            }
                        board.ShowFrame(f, a, samples);
                        RefreshGrid();
                    });
                    if (sound && a.Level >= 2 && a.Level > last)
                    {
                        var severity = a.Level;
                        _ = Task.Run(() => { if (severity == 2) Beep(950, 300); else { Beep(1250, 450); Beep(1250, 450); } });
                    }
                    last = a.Level;
                }
                catch (Exception e) { Post(() => { latest = null; grid.Items.Clear(); board.Error("Reading interrupted • " + e.Message); }); }
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Post(() => board.Error("Hardware initialization failed • " + e.Message)); }
    }
}
class Dashboard : ScrollableControl
{
    public static Color Bg = Color.FromArgb(10, 18, 30), PanelColor = Color.FromArgb(22, 35, 52);
    static Color Ink = Color.FromArgb(235, 244, 250), Soft = Color.FromArgb(164, 187, 208), Line = Color.FromArgb(49, 68, 88);
    static Color[] Accent = [Color.FromArgb(81, 209, 237), Color.FromArgb(192, 162, 255), Color.FromArgb(255, 183, 92), Color.FromArgb(99, 223, 170)];
    static Color[] Status = [Soft, Accent[3], Color.Gold, Color.Orange, Color.Salmon];
    public bool Detail;
    Frame? frame; Analysis? result; Sample[] history = []; string message = "Discovering hardware…"; DateTime stamp;
    readonly System.Windows.Forms.Timer age = new() { Interval = 2000 };
    public Dashboard()
    {
        AutoScroll = true;
        BackColor = Bg;
        DoubleBuffered = true;
        ResizeRedraw = true;
        age.Tick += (_, _) => { if (frame != null && (DateTime.Now - stamp).TotalSeconds > 5) Invalidate(); };
        age.Start();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            age.Dispose();
        base.Dispose(disposing);
    }
    public void ShowFrame(Frame f, Analysis a, Sample[] h)
    {
        frame = f;
        result = a;
        history = h;
        stamp = DateTime.Now;
        Invalidate();
    }
    public void Error(string s)
    {
        message = s;
        frame = null;
        Invalidate();
    }
    static string F(double v, string suffix = "", string fmt = "0.0") => double.IsFinite(v) ? v.ToString(fmt) + suffix : "—";
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale = DeviceDpi / 96f;
        int W = Max(965, (int)(ClientSize.Width / scale));
        var size = new Size((int)(965 * scale), (int)(722 * scale));
        if (AutoScrollMinSize != size)
            AutoScrollMinSize = size;
        var g = e.Graphics;
        g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        void TextAt(string s, float x, float y, float width, float px, Color color, bool bold = false)
        {
            using var font = new Font("Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(color);
            using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(s, font, brush, new RectangleF(x, y, width, px * 1.65f), fmt);
        }
        void Box(int x, int y, int w, int h)
        {
            using var b = new SolidBrush(PanelColor);
            using var path = new GraphicsPath();
            path.AddArc(x, y, 22, 22, 180, 90);
            path.AddArc(x + w - 22, y, 22, 22, 270, 90);
            path.AddArc(x + w - 22, y + h - 22, 22, 22, 0, 90);
            path.AddArc(x, y + h - 22, 22, 22, 90, 90);
            path.CloseFigure();
            g.FillPath(b, path);
        }
        TextAt("ThermoTrack", 20, 9, 270, 28, Ink, true);
        if (frame == null || result == null)
        {
            TextAt(message, 22, 70, W - 44, 17, Soft);
            return;
        }
        var f = frame;
        var p = f.Now;
        var a = result;
        int l = a.Level + 1;
        bool stale = (DateTime.Now - stamp).TotalSeconds > 5;
        TextAt(stale ? "STALE" : new[] { "UNAVAILABLE", "NORMAL", "WATCH", "WARNING", "CRITICAL" }[l], 235, 19, 168, 15, stale ? Color.Orange : Status[l], true);
        TextAt($"{f.Sensors.Length} sensors    /    {stamp:HH:mm:ss}", W - 237, 19, 220, 14, Soft);
        int width = W - 40;
        if (!Detail)
        {
            int w = (width - 24) / 3;
            for (int i = 0; i < 3; i++)
            {
                int x = 20 + i * (w + 12);
                Box(x, 62, w, 164);
                TextAt(Analysis.Names[i].ToUpperInvariant(), x + 15, 74, w - 30, 14, Accent[i], true);
                TextAt(f.Devices[i], x + 15, 96, w - 30, 13, Soft);
                TextAt(F(p.T[i], " °C"), x + 13, 114, w - 26, 33, Ink, true);
                TextAt((i == 2 ? "Activity  " : "Load  ") + F(p.Load[i], "%") + (i < 2 ? "     Power  " + F(p.Power[i], " W") : ""), x + 15, 165, w - 30, 14, Ink);
                TextAt("Rate  " + F(a.Models[i].Rate, " °C/s", "+0.000;-0.000;0.000") + (i == 1 ? "    Hotspot  " + F(p.Hot, " °C") : ""), x + 15, 193, w - 30, 13, Soft);
            }
            int hottest = Enumerable.Range(0, 3).Where(i => double.IsFinite(p.T[i])).OrderByDescending(i => p.T[i]).DefaultIfEmpty(-1).First();
            TextAt("RAM   " + F(f.RamUsed, " GB") + "   /   " + F(p.Load[3], "%") + "          Hottest   " + (hottest < 0 ? "—" : Analysis.Names[hottest] + "  " + F(p.T[hottest], " °C")) + "          Top CPU process   " + f.Processes.FirstOrDefault("—"), 22, 240, width, 15, Ink);
            Box(20, 277, width, 106);
            TextAt(a.Alert, 35, 288, width - 30, 17, Status[l], true);
            TextAt(a.Cause, 35, 320, width - 30, 15, Ink);
            TextAt(a.Advice, 35, 348, width - 30, 15, Soft);
            void Plot(int x, int w, bool temp)
            {
                Box(x, 398, w, 212);
                TextAt(temp ? "Temperature   /   °C" : "Utilization   /   %", x + 14, 409, w - 30, 16, Ink, true);
                var rows = history.TakeLast(60).ToArray();
                double Get(Sample s, int k) => temp ? s.T[k] : s.Load[k];
                var values = rows.SelectMany(s => temp ? s.T : new double[] { s.Load[0], s.Load[1], s.Load[3] }).Where(double.IsFinite).ToArray();
                double low = temp && values.Length > 0 ? Max(0, Floor((values.Min() - 3) / 5) * 5) : 0, high = temp && values.Length > 0 ? Ceiling((values.Max() + 3) / 5) * 5 : 100;
                using var pen = new Pen(Line);
                for (int j = 0; j <= 4; j++)
                {
                    int y = 459 + j * 29;
                    TextAt(F(high - (high - low) * j / 4, "", "0"), x + 10, y - 9, 38, 12, Soft);
                    g.DrawLine(pen, x + 45, y, x + w - 15, y);
                }
                for (int j = 0; j < 3; j++)
                {
                    int k = !temp && j == 2 ? 3 : j;
                    using var stroke = new Pen(Accent[k], 2);
                    TextAt(k == 3 ? "RAM" : Analysis.Names[k], x + 15 + j * 70, 434, 66, 12, Accent[k], true);
                    PointF? last = null;
                    foreach (var s in rows)
                    {
                        double v = Get(s, k);
                        if (!double.IsFinite(v))
                        {
                            last = null;
                            continue;
                        }
                        PointF pt = new((float)(x + 45 + (w - 60) * (s.At - rows[0].At) / Max(1, rows[^1].At - rows[0].At)), (float)(575 - 116 * Clamp((v - low) / (high - low), 0, 1)));
                        if (last.HasValue)
                            g.DrawLine(stroke, last.Value, pt);
                        else
                            g.DrawEllipse(stroke, pt.X - 1, pt.Y - 1, 2, 2);
                        last = pt;
                    }
                }
                TextAt($"{rows[^1].At - rows[0].At:0} s ago", x + 43, 582, 126, 12, Soft);
                TextAt("Now", x + w - 48, 582, 48, 12, Soft);
            }
            int half = (width - 12) / 2;
            Plot(20, half, true);
            Plot(32 + half, half, false);
            TextAt("CPU activity    " + string.Join("     ", f.Processes), 20, 626, width, 14, Ink);
            TextAt(f.Notes.Length > 0 ? f.Notes : "Sensor history stays in memory. Close this window to stop monitoring.", 20, 658, width, 14, f.Notes.Length > 0 ? Color.Orange : Soft);
            TextAt("Advisory only    /    No automatic shutdown    /    Forecasts and threshold times are on the Forecasts tab.", 20, 688, width, 13, Soft);
        }
        else
        {
            void Table(int y, string title, string[] labels, Func<Forecast, string[]> cells)
            {
                Box(20, y, width, 201);
                TextAt(title, 35, y + 12, width - 32, 18, Ink, true);
                int dx = (width - 158) / labels.Length;
                for (int j = 0; j < labels.Length; j++)
                    TextAt(labels[j], 160 + j * dx, y + 51, dx, 13, Soft, true);
                for (int i = 0; i < 3; i++)
                {
                    int yy = y + 80 + i * 38;
                    TextAt(Analysis.Names[i], 35, yy, 120, 16, Accent[i], true);
                    var c = cells(a.Models[i]);
                    for (int j = 0; j < c.Length; j++)
                        TextAt(c[j], 160 + j * dx, yy, dx - 3, j == 0 ? 14 : 16, Ink);
                }
            }
            Table(62, "Temperature estimates", ["Model", "5 min", "10 min", "30 min", "Fit score"], m => [m.Mode, F(m.Future[0], " °C"), F(m.Future[1], " °C"), F(m.Future[2], " °C"), F(m.Fit, "%")]);
            Table(277, "Time to critical temperature   /   CPU 95 °C     GPU 88 °C     Drive 75 °C", ["Bisection", "Newton-Raphson", "Curve-fit RMSE", "Heating rate"], m => [F(m.Bis / 60, " min"), F(m.Newton / 60, " min"), F(m.Error, " °C", "0.000"), F(m.Rate, " °C/s", "0.000")]);
            Box(20, 492, width, 115);
            TextAt("Numerical analysis", 35, 505, width - 30, 17, Ink, true);
            TextAt(a.Pca, 35, 539, width - 30, 15, Ink);
            TextAt(a.Balance, 35, 570, width - 30, 15, Soft);
            TextAt("Estimates assume unchanged load and power. Fit reflects recent data, not future accuracy.", 20, 623, width, 15, Ink);
            TextAt("A dash means insufficient data or no modeled crossing within 30 minutes. Linear trends have no countdown.", 20, 653, width, 14, Soft);
            TextAt("The stability calculation describes a fixed teaching model. Device limits vary by manufacturer.", 20, 683, width, 14, Soft);
        }
    }
}

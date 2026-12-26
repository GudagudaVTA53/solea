using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DoHieuNang
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(23, 18, 42), Panel = Color.FromArgb(33, 26, 58), Line = Color.FromArgb(58, 47, 94), Track = Color.FromArgb(46, 37, 78), Bar = Color.FromArgb(126, 108, 178);
        public static readonly Color Text = Color.FromArgb(255, 240, 216), Muted = Color.FromArgb(172, 159, 208);
        public static readonly Color Cpu = Color.FromArgb(246, 169, 203), Gpu1 = Color.FromArgb(255, 215, 154), Gpu2 = Color.FromArgb(143, 178, 255);
        public static readonly Color Ram = Color.FromArgb(203, 184, 247), Fps = Color.FromArgb(224, 140, 245);
        public static readonly Color Warn = Color.FromArgb(255, 184, 77), Hot = Color.FromArgb(255, 107, 107);
        public static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
        public static Color Device(string l) { return l == "CPU" ? Cpu : l == "GPU2" ? Gpu2 : Gpu1; }
        public static Color Temp(float? t) { return t >= 90 ? Hot : t >= 80 ? Warn : Text; }
        public static string N(double? v, string unit, string f = "0") { return v.HasValue ? v.Value.ToString(f, Vi) + unit : "–"; }
        public static string N(float? v, string unit) { return N((double?)v, unit); }
    }

    class Cell { public string T; public Color C; public Cell(string t, Color c) { T = t; C = c; } }

    class Overlay : Form
    {
        public Overlay() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true; }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var c = base.CreateParams; c.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8 | 0x08000000; return c; } // layered, xuyên chuột, không vào Alt+Tab
        }

        public static Bitmap Render(Snapshot s, double fps, int px, bool bg, bool vram)
        {
            var rows = new List<Cell[]>();
            foreach (var d in s.Devices)
                rows.Add(new[] { new Cell(d.Label, Theme.Device(d.Label)), new Cell(Theme.N(d.Temp, "°C"), Theme.Temp(d.Temp)), new Cell(Theme.N(d.Load, "%"), Theme.Text), new Cell(Theme.N(d.Clock, " MHz"), Theme.Text), new Cell(Theme.N(d.Power, " W"), Theme.Text), new Cell(d.Label == "CPU" ? "" : Theme.N((double?)d.VramUsed, " GB", "0.0"), Theme.Text) });
            var ram = new Cell(s.RamUsed.ToString("0.0", Theme.Vi) + " / " + s.RamTotal.ToString("0", Theme.Vi) + " GB", Theme.Text);
            string ft = fps > 0 ? (1000 / fps).ToString("0.0", Theme.Vi) + " ms" : "";

            using (var font = new Font("Consolas", px, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tmp = new Bitmap(1, 1))
            using (var g0 = Graphics.FromImage(tmp))
            using (var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap })
            {
                Func<string, float> W = t => g0.MeasureString(t, font, 9999, fmt).Width;
                // Độ rộng cột cố định để chữ không nhảy khi số đổi.
                float[] w = { W("GPU2"), W("100°C"), W("100%"), W("5000 MHz"), W("300 W"), W("24,0 GB") };
                int cols = vram ? 6 : 5;
                float gap = px * 0.75f, pad = px * 0.6f, lh = px * 1.3f;
                float tw = w.Take(cols).Sum() + gap * (cols - 1);
                int bw = (int)Math.Ceiling(tw + pad * 2), bh = (int)Math.Ceiling(lh * (rows.Count + 2) + pad * 2);
                var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    if (bg) using (var b = new SolidBrush(Color.FromArgb(150, 23, 16, 44))) g.FillRectangle(b, 0, 0, bw, bh);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    int o = Math.Max(1, px / 16);
                    Action<string, float, float, Color> D = (t, x, y, c) =>
                    {
                        using (var k = new SolidBrush(Color.FromArgb(210, 14, 8, 30)))
                            for (int dx = -o; dx <= o; dx += o) for (int dy = -o; dy <= o; dy += o) if (dx != 0 || dy != 0) g.DrawString(t, font, k, x + dx, y + dy, fmt);
                        using (var b = new SolidBrush(c)) g.DrawString(t, font, b, x, y, fmt);
                    };
                    float yy = pad;
                    foreach (var r in rows)
                    {
                        float x = pad;
                        for (int i = 0; i < cols; i++) { D(r[i].T, i == 0 ? x : x + w[i] - W(r[i].T), yy, r[i].C); x += w[i] + gap; }
                        yy += lh;
                    }
                    float c1 = pad + w[0] + gap, right = pad + tw;
                    string rp = s.RamPercent.ToString("0", Theme.Vi) + "%";
                    float loadRight = c1 + w[1] + gap + w[2];
                    D("RAM", pad, yy, Theme.Ram); D(rp, loadRight - W(rp), yy, Theme.Text); D(ram.T, right - W(ram.T), yy, ram.C); yy += lh;
                    string fs = fps > 0 ? fps.ToString("0", Theme.Vi) : "–";
                    D("FPS", pad, yy, Theme.Fps); D(fs, loadRight - W(fs), yy, Theme.Text); D(ft, right - W(ft), yy, Theme.Muted);
                }
                return bmp;
            }
        }

        int lastTop = -100000;
        public void Present(Bitmap b, Rectangle area, int corner)
        {
            int m = 12;
            var pos = new Native.POINT(corner % 2 == 0 ? area.Left + m : area.Right - b.Width - m, corner < 2 ? area.Top + m : area.Bottom - b.Height - m);
            IntPtr screen = Native.GetDC(IntPtr.Zero), dc = Native.CreateCompatibleDC(screen), hb = b.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(dc, hb);
            try
            {
                var size = new Native.POINT(b.Width, b.Height); var zero = new Native.POINT(0, 0);
                var bl = new Native.BLEND { Alpha = 255, Format = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref pos, ref size, dc, ref zero, 0, ref bl, 2);
            }
            finally { Native.SelectObject(dc, old); Native.DeleteObject(hb); Native.DeleteDC(dc); Native.ReleaseDC(IntPtr.Zero, screen); }
            if (unchecked(Environment.TickCount - lastTop) < 5000) return;
            lastTop = Environment.TickCount;
            Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // giữ trên cùng
        }
    }

    class Dashboard : Control
    {
        public Snapshot Snap; public double Fps; public string FpsName, FpsError; public bool Playing; public EnergyMeter Energy; public float S = 1; public bool Summary;
        public Dashboard() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = Theme.Bg; }

        static Font F(string n, float px, FontStyle st = FontStyle.Regular) { return new Font(n, px, st, GraphicsUnit.Pixel); }
        protected override void OnPaint(PaintEventArgs e) { if (Summary) DrawSummary(e.Graphics); else Draw(e.Graphics); }

        public void Draw(Graphics g)
        {
            g.Clear(Theme.Bg);
            g.ScaleTransform(S, S);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float W = Width / S, L = 28, R = W - 28;
            using (var small = F("Segoe UI", 13)) using (var name = F("Segoe UI", 17, FontStyle.Bold)) using (var val = F("Segoe UI", 23, FontStyle.Bold)) using (var huge = F("Segoe UI", 44, FontStyle.Bold))
            {
                var near = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
                Action<string, Font, Color, float, float> T = (t, f, c, x, y) => { using (var b = new SolidBrush(c)) g.DrawString(t, f, b, x, y, near); };
                Action<string, Font, Color, float, float> TR = (t, f, c, x, y) => { float w = g.MeasureString(t, f, 9999, near).Width; T(t, f, c, x - w, y); };
                Action<string, Font, Color, RectangleF> TB = (t, f, c, r) => { using (var b = new SolidBrush(c)) g.DrawString(t, f, b, r, near); };
                Action<float, float, float, double, Color> Bar = (x, y, w, pct, c) =>
                {
                    // đầu thanh bo tròn cho mềm
                    Action<float, Color> Pill = (len, col) => { using (var p = new Pen(col, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, x + 3, y + 3, x + 3 + Math.Max(0.1f, len - 6), y + 3); };
                    Pill(w, Theme.Track);
                    if (pct >= 0.5) Pill((float)(w * Math.Min(100, pct) / 100), c);
                };
                Action<float> Rule = yy => { using (var p = new Pen(Theme.Line)) g.DrawLine(p, L, yy, R, yy); };

                // cột: tên | nhiệt | xung | tải | điện
                float cT = 340, cC = 480, cLoad = 520, cP = R;
                float y0 = 18;
                TR("Nhiệt độ", small, Theme.Muted, cT, y0); TR("Xung", small, Theme.Muted, cC, y0); T("Hiệu năng", small, Theme.Muted, cLoad, y0); TR("Điện", small, Theme.Muted, cP, y0);
                float y = y0 + 26;
                if (Snap == null) { T("Đang đọc cảm biến…", name, Theme.Muted, L, y + 10); return; }
                foreach (var d in Snap.Devices)
                {
                    Rule(y);
                    var c = Theme.Device(d.Label);
                    T(d.Label, name, c, L, y + 10);
                    TB(d.Name, small, Theme.Muted, new RectangleF(L, y + 34, 215, 20));
                    TR(Theme.N(d.Temp, " °C"), val, Theme.Temp(d.Temp), cT, y + 14);
                    TR(Theme.N(d.Clock, " MHz"), val, Theme.Text, cC, y + 14);
                    T(Theme.N(d.Load, "%"), val, Theme.Text, cLoad, y + 8); Bar(cLoad, y + 43, 170, d.Load ?? 0, c);
                    TR(Theme.N(d.Power, " W"), val, Theme.Text, cP, y + 14);
                    y += 62;
                    if (d.VramUsed.HasValue)
                    {
                        double pct = d.VramTotal > 0 ? d.VramUsed.Value / d.VramTotal.Value * 100 : 0;
                        TR("VRAM", small, Theme.Muted, cT, y - 1);
                        TR(Theme.N((double?)d.VramUsed, "", "0.0") + (d.VramTotal > 0 ? " / " + d.VramTotal.Value.ToString("0", Theme.Vi) : "") + " GB", name, Theme.Text, cC, y - 4);
                        Bar(cLoad, y + 6, 170, pct, c);
                        TR(pct.ToString("0", Theme.Vi) + "%", name, pct >= 95 ? Theme.Warn : Theme.Text, cP, y - 4);
                        y += VramRow;
                    }
                }
                Rule(y);
                T("RAM", name, Theme.Ram, L, y + 18);
                TR(Snap.RamUsed.ToString("0.0", Theme.Vi) + " / " + Snap.RamTotal.ToString("0", Theme.Vi) + " GB", val, Theme.Text, cC, y + 14);
                T(Snap.RamPercent.ToString("0", Theme.Vi) + "%", val, Theme.Text, cLoad, y + 8); Bar(cLoad, y + 43, 170, Snap.RamPercent, Theme.Ram);
                y += 62; Rule(y);
                T("FPS", name, Theme.Fps, L, y + 18);
                TR(Fps > 0 ? Fps.ToString("0", Theme.Vi) : "–", val, Theme.Text, cC, y + 14);
                TB(Fps > 0 ? FpsName + (Playing ? " (đang chơi)" : "") : FpsError != null ? "Chưa đo được FPS, xem log.txt" : "Chưa có app nào đang vẽ hình", small, Theme.Muted, new RectangleF(cLoad, y + 21, R - cLoad, 20));
                y += 62; Rule(y);

                // điện
                y += 18;
                var now = Energy.Now(); var today = Energy.Day(now); var ses = Energy.Session; var mw = Snap.MeasuredWatts;
                T("Điện hôm nay, " + now.ToString("dd/MM", CultureInfo.InvariantCulture), small, Theme.Muted, L, y);
                string big = (today.Total / 1000).ToString("0.00", Theme.Vi);
                T(big, huge, Theme.Text, L - 2, y + 16);
                T("kWh", name, Theme.Muted, L + g.MeasureString(big, huge, 9999, near).Width + 6, y + 42);
                T("Riêng CPU và GPU: " + (today.Measured / 1000).ToString("0.00", Theme.Vi) + " kWh", small, Theme.Muted, L, y + 76);

                float x2 = 290;
                T("Từ lúc bật máy (" + Energy.BootTime.ToString("HH:mm dd/MM", CultureInfo.InvariantCulture) + ")", small, Theme.Muted, x2, y);
                T((ses.Total / 1000).ToString("0.00", Theme.Vi) + " kWh", val, Theme.Text, x2, y + 18);
                T("Cả máy lúc này", small, Theme.Muted, x2, y + 54);
                T(mw.HasValue ? "≈ " + Energy.WallWatts(mw.Value).ToString("0", Theme.Vi) + " W" : "–", val, Theme.Text, x2, y + 70);

                float x3 = cLoad, cw = (R - x3) / 7;
                T("7 ngày gần đây (kWh)", small, Theme.Muted, x3, y);
                var week = Enumerable.Range(0, 7).Select(i => now.Date.AddDays(i - 6)).ToList();
                var kwh = week.Select(d => Energy.Day(d).Total / 1000).ToList(); double max = Math.Max(0.01, kwh.Max());
                using (var tiny = F("Segoe UI", 11))
                    for (int i = 0; i < 7; i++)
                    {
                        float h = (float)(kwh[i] / max * 40), bx = x3 + i * cw, by = y + 80;
                        using (var b = new SolidBrush(i == 6 ? Theme.Fps : Theme.Bar)) g.FillRectangle(b, bx, by - Math.Max(h, 2), cw - 8, Math.Max(h, 2));
                        if (kwh[i] > 0) T(kwh[i].ToString("0.0", Theme.Vi), tiny, Theme.Text, bx, by - Math.Max(h, 2) - 16);
                        T(week[i].ToString("dd/MM", CultureInfo.InvariantCulture), tiny, i == 6 ? Theme.Text : Theme.Muted, bx, by + 4);
                    }
                near.Dispose();
            }
        }
        public void DrawSummary(Graphics g)
        {
            g.Clear(Theme.Bg); g.ScaleTransform(S, S);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float L = 28, R = Width / S - 28, H = Height / S;
            var now = Energy.Now().Date; var mon = EnergyMeter.Monday(now); var first = new DateTime(now.Year, now.Month, 1);
            var from = new[] { now, mon, first }; var to = new[] { now, mon.AddDays(6), first.AddMonths(1).AddDays(-1) };
            var pFrom = new[] { now.AddDays(-1), mon.AddDays(-7), first.AddMonths(-1) }; var pTo = new[] { now.AddDays(-1), mon.AddDays(-1), first.AddDays(-1) };
            Func<DateTime, string> D = d => d.ToString("dd/MM", CultureInfo.InvariantCulture);
            var head = new[] { "Hôm nay, " + D(now), "Tuần này, " + D(mon) + "–" + D(to[1]), "Tháng " + now.Month };
            var prev = new[] { "Hôm qua", "Tuần trước", "Tháng trước" };
            float[] cx = { 200, 410, 620 };
            using (var tiny = F("Segoe UI", 11)) using (var small = F("Segoe UI", 13)) using (var name = F("Segoe UI", 17, FontStyle.Bold)) using (var big = F("Segoe UI", 28, FontStyle.Bold))
            using (var near = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
            {
                Action<string, Font, Color, float, float> T = (t, f, c, x, y0) => { using (var b = new SolidBrush(c)) g.DrawString(t, f, b, x, y0, near); };
                Func<string, Font, float> W = (t, f) => g.MeasureString(t, f, 9999, near).Width;
                Action<float> Rule = yy => { using (var p = new Pen(Theme.Line)) g.DrawLine(p, L, yy, R, yy); };
                Func<double, string> K = wh => (wh / 1000).ToString("0.00", Theme.Vi);

                float y = 16;
                for (int i = 0; i < 3; i++) T(head[i], small, Theme.Muted, cx[i], y);
                y = 42; Rule(y);
                T("Tổng điện", name, Theme.Text, L, y + 14); T("ước tính cả máy", small, Theme.Muted, L, y + 38);
                T("Thời gian đo", small, Theme.Muted, L, y + 72);
                for (int i = 0; i < 3; i++)
                {
                    var e = Energy.Range(from[i], to[i]); var p = Energy.Range(pFrom[i], pTo[i]);
                    string v = K(e.Total);
                    T(v, big, Theme.Text, cx[i], y + 4); T("kWh", small, Theme.Muted, cx[i] + W(v, big) + 5, y + 20);
                    T(p.Seconds > 0 ? prev[i] + ": " + K(p.Total) + " kWh" : prev[i] + ": chưa có số", small, Theme.Muted, cx[i], y + 42);
                    int min = (int)(e.Seconds / 60);
                    T(min / 60 + " giờ " + min % 60 + " phút", small, Theme.Text, cx[i], y + 72);
                }
                y += 100; Rule(y);
                T("Hiệu năng trung bình", small, Theme.Muted, L, y + 8);
                y += 30;
                var parts = new List<string>(); if (Snap != null) parts.AddRange(Snap.Devices.Select(d => d.Label)); else parts.Add("CPU");
                parts.Add("RAM"); parts.Add("FPS");
                foreach (var part in parts)
                {
                    var c = part == "RAM" ? Theme.Ram : part == "FPS" ? Theme.Fps : Theme.Device(part);
                    T(part, name, c, L, y);
                    if (part == "FPS") T("khi chơi game", small, Theme.Muted, L + W("FPS ", name) + 4, y + 4);
                    for (int i = 0; i < 3; i++)
                    {
                        var u = Energy.RangeUsage(part, from[i], to[i]);
                        string v = u.Average.HasValue ? u.Average.Value.ToString("0", Theme.Vi) + (part == "FPS" ? "" : "%") : "–";
                        T(v, name, Theme.Text, cx[i], y);
                        if (u.MaxTemp > 0) T("nóng nhất " + u.MaxTemp.ToString("0", Theme.Vi) + " °C", small, u.MaxTemp >= 80 ? Theme.Temp((float)u.MaxTemp) : Theme.Muted, cx[i] + 52, y + 4);
                    }
                    y += 30;
                }
                y += 4; Rule(y);

                // từng ngày trong tháng
                int n = to[2].Day; float cw = (R - L) / n, baseY = H - 26, top = y + 46;
                T("Điện từng ngày trong tháng " + now.Month + " (kWh)", small, Theme.Muted, L, y + 8);
                var k = Enumerable.Range(0, n).Select(i => Energy.Day(first.AddDays(i)).Total / 1000).ToList(); double max = Math.Max(0.01, k.Max());
                for (int i = 0; i < n; i++)
                {
                    bool today = i + 1 == now.Day; float h = Math.Max(2, (float)(k[i] / max * Math.Max(10, baseY - top))), bx = L + i * cw;
                    using (var b = new SolidBrush(today ? Theme.Fps : k[i] > 0 ? Theme.Bar : Theme.Track)) g.FillRectangle(b, bx, baseY - h, cw - 5, h);
                    if (k[i] > 0) { string v = k[i].ToString("0.0", Theme.Vi); T(v, tiny, Theme.Text, bx + (cw - 5 - W(v, tiny)) / 2, baseY - h - 15); }
                    string ds = (i + 1).ToString(); T(ds, tiny, today ? Theme.Text : Theme.Muted, bx + (cw - 5 - W(ds, tiny)) / 2, baseY + 5);
                }
            }
        }
        const int VramRow = 28;
        public static int HeightFor(Snapshot s) { return s == null ? HeightDefault : Math.Max(500, 44 + 62 * (s.Devices.Count() + 2) + VramRow * s.Gpus.Count(g => g.VramUsed.HasValue) + 18 + 112); }
        const int HeightDefault = 44 + 62 * 5 + VramRow * 2 + 18 + 112;
    }

    class MainForm : Form
    {
        readonly Settings cfg; readonly EnergyMeter energy; readonly SensorReader sensors; readonly FpsReader fps; readonly GameDetector game;
        readonly Dashboard dash = new Dashboard(); readonly Overlay overlay = new Overlay(); readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 500 };
        readonly Panel tabs = new Panel(), bottom = new Panel(), banner = new Panel();
        readonly ComboBox mode, corner; readonly TrackBar size; Label sizeLabel; DateTime previewUntil; readonly CheckBox auto, bg, vram; readonly NumericUpDown other;
        ToolStripMenuItem notGame;
        readonly float S; readonly bool test; bool startHidden, quitting; int dashH = Dashboard.HeightFor(null); string lastGame; bool loading = true;
        public static readonly uint ShowMsg = Native.RegisterWindowMessage("DoHieuNang.Show");

        public MainForm(bool hidden, bool testMode, Settings c, EnergyMeter e, SensorReader sr, FpsReader f)
        {
            startHidden = hidden; test = testMode; cfg = c; energy = e; sensors = sr; fps = f; game = new GameDetector(cfg, fps);
            using (var g = CreateGraphics()) S = g.DpiX / 96f;
            Text = "Soléa"; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 13 * S, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            Icon = MakeIcon();
            dash.S = S; dash.Energy = energy; Controls.Add(dash);

            banner.BackColor = Color.FromArgb(74, 48, 52);
            var bl = new Label { Text = "Thiếu driver PawnIO nên chưa đọc được nhiệt, xung và điện của CPU.", AutoSize = true, ForeColor = Theme.Warn, Location = P(28, 14) };
            var bb = Btn("Cài driver"); bb.SetBounds(I(700), I(8), I(110), I(30)); bb.Click += (s, a) => InstallDriver();
            banner.Controls.Add(bl); banner.Controls.Add(bb); banner.Visible = !test && !SensorReader.DriverInstalled; Controls.Add(banner);

            tabs.BackColor = Theme.Panel; Controls.Add(tabs);
            tabLive = Tab("Đang đo", 28); tabSum = Tab("Tổng kết", 148);
            tabLive.Click += (s, a) => ShowPage(false); tabSum.Click += (s, a) => ShowPage(true); ShowPage(false);

            bottom.BackColor = Theme.Panel; Controls.Add(bottom);
            mode = Combo("Tự hiện khi chơi game", "Luôn hiện", "Tắt"); mode.SelectedIndex = (int)cfg.Mode;
            corner = Combo("Trên trái", "Trên phải", "Dưới trái", "Dưới phải"); corner.SelectedIndex = cfg.Corner;
            size = new TrackBar { Minimum = Settings.MinFont, Maximum = Settings.MaxFont, Value = cfg.FontSize, TickStyle = TickStyle.None, AutoSize = false, SmallChange = 1, LargeChange = 3, BackColor = bottom.BackColor };
            Field("Số trên game", mode, 28, 190); Field("Vị trí", corner, 234, 116); sizeLabel = Field(SizeText(), size, 366, 104);
            other = new NumericUpDown { Minimum = 0, Maximum = 500, Value = (decimal)cfg.OtherWatts, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            Field("Linh kiện khác (W)", other, 482, 120);
            bg = Check("Nền mờ sau chữ", cfg.Background, 626, 8); vram = Check("VRAM trong game", cfg.OverlayVram, 626, 32); auto = Check("Chạy cùng Windows", false, 626, 56);
            vram.CheckedChanged += (s, a) => { cfg.OverlayVram = vram.Checked; Changed(); };

            mode.SelectedIndexChanged += (s, a) => { cfg.Mode = (OverlayMode)mode.SelectedIndex; Changed(); };
            corner.SelectedIndexChanged += (s, a) => { cfg.Corner = corner.SelectedIndex; Changed(); };
            size.ValueChanged += (s, a) => { cfg.FontSize = size.Value; sizeLabel.Text = SizeText(); Changed(); };
            other.ValueChanged += (s, a) => { cfg.OtherWatts = (double)other.Value; Changed(); };
            bg.CheckedChanged += (s, a) => { cfg.Background = bg.Checked; Changed(); };
            auto.CheckedChanged += (s, a) =>
            {
                if (loading) return;
                if (!AutoStart.Set(auto.Checked)) { loading = true; auto.Checked = !auto.Checked; loading = false; MessageBox.Show(this, "Windows không cho đổi mục khởi động cùng máy. Xem thêm trong log.txt.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Mở bảng đo", null, (s, a) => ShowMain());
            menu.Items.Add("Đổi góc hiện số (Ctrl+Shift+F9)", null, (s, a) => NextCorner());
            menu.Items.Add("Bật/tắt số trên game (Ctrl+Shift+F10)", null, (s, a) => ToggleOverlay());
            notGame = new ToolStripMenuItem("Đây không phải game"); notGame.Click += (s, a) => { if (lastGame != null) { cfg.NotGames.Add(lastGame); cfg.Save(); } }; menu.Items.Add(notGame);
            menu.Items.Add("Mở thư mục số liệu", null, (s, a) => { Directory.CreateDirectory(Paths.Data); Process.Start("explorer.exe", "\"" + Paths.Data + "\""); });
            menu.Items.Add("Giấy phép thư viện", null, (s, a) =>
            {
                Directory.CreateDirectory(Paths.Data); string f = Path.Combine(Paths.Data, "giay-phep.txt");
                File.WriteAllBytes(f, Bundle.Bytes("licenses.txt")); Process.Start("notepad.exe", "\"" + f + "\"");
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Thoát hẳn", null, (s, a) => { quitting = true; Close(); });
            menu.Opening += (s, a) => { notGame.Visible = lastGame != null && !game.Blocked(lastGame); notGame.Text = "\"" + lastGame + "\" không phải game"; };
            tray.Icon = Icon; tray.Text = "Soléa"; tray.ContextMenuStrip = menu; tray.Visible = !test; tray.DoubleClick += (s, a) => ShowMain();

            DoLayout();
            Load += (s, a) => Init();
            timer.Tick += (s, a) => { try { Tick(); } catch (Exception ex) { Paths.Log("tick: " + ex); } };
        }

        Button tabLive, tabSum;
        Button Tab(string t, int x)
        {
            var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, Font = new Font(Font, FontStyle.Bold) };
            b.FlatAppearance.BorderSize = 0; b.SetBounds(I(x), I(6), I(112), I(30)); tabs.Controls.Add(b); return b;
        }
        public void ShowPage(bool sum)
        {
            dash.Summary = sum; dash.Invalidate();
            foreach (var b in new[] { tabLive, tabSum }) { bool on = (b == tabSum) == sum; b.BackColor = on ? Theme.Line : tabs.BackColor; b.ForeColor = on ? Theme.Text : Theme.Muted; }
        }

        string SizeText() { return "Cỡ khung: " + Math.Round(cfg.FontSize / 18.0 * 100) + "%"; }
        void ResizeOverlay(int step) { size.Value = Math.Max(size.Minimum, Math.Min(size.Maximum, size.Value + step)); }
        int I(float v) { return (int)Math.Round(v * S); }
        Point P(float x, float y) { return new Point(I(x), I(y)); }
        Button Btn(string t) { var b = new Button { Text = t, FlatStyle = FlatStyle.Flat, BackColor = Theme.Warn, ForeColor = Color.Black }; b.FlatAppearance.BorderSize = 0; return b; }
        ComboBox Combo(params string[] items) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Track, ForeColor = Theme.Text }; c.Items.AddRange(items); return c; }
        Label Field(string label, Control c, int x, int w) { var l = new Label { Text = label, AutoSize = true, ForeColor = Theme.Muted, Location = P(x - 3, 10) }; bottom.Controls.Add(l); c.SetBounds(I(x), I(33), I(w), I(26)); c.AccessibleName = label; bottom.Controls.Add(c); return l; }
        CheckBox Check(string t, bool on, int x, int y) { var c = new CheckBox { Text = t, Checked = on, AutoSize = true, Location = P(x, y) }; bottom.Controls.Add(c); return c; }

        void DoLayout()
        {
            int w = I(838), y = I(42); tabs.SetBounds(0, 0, w, y);
            if (!test && !SensorReader.DriverInstalled) { banner.SetBounds(0, y, w, I(46)); y += I(46); }
            int dh = I(dashH); dash.SetBounds(0, y, w, dh); bottom.SetBounds(0, y + dh, w, I(86));
            ClientSize = new Size(w, y + dh + I(86));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
            Native.ChangeWindowMessageFilterEx(Handle, ShowMsg, 1, IntPtr.Zero);
            Native.RegisterHotKey(Handle, 1, 0x4006, 0x79); Native.RegisterHotKey(Handle, 2, 0x4006, 0x78);
            Native.RegisterHotKey(Handle, 3, 0x0006, 0x7A); Native.RegisterHotKey(Handle, 4, 0x0006, 0x7B);   // giữ phím để đổi liên tục
        }
        // Khởi động cùng Windows thì nằm yên ở khay hệ thống.
        protected override void SetVisibleCore(bool v)
        {
            if (startHidden && v) { startHidden = false; if (!IsHandleCreated) CreateHandle(); Init(); base.SetVisibleCore(false); return; }
            base.SetVisibleCore(v);
        }
        bool inited;
        void Init()
        {
            if (inited) return; inited = true;
            if (!test)
            {
                if (!cfg.FirstRunDone) { cfg.FirstRunDone = AutoStart.Set(true); cfg.Save(); }
                else if (AutoStart.Enabled) AutoStart.Set(true);   // cập nhật đường dẫn nếu thư mục bị dời
                auto.Checked = AutoStart.Enabled;
            }
            loading = false; timer.Start();
        }

        // Đổi cài đặt thì hiện khung vài giây để xem trước, dù chưa vào game.
        void Changed()
        {
            if (loading) return;
            cfg.Save();
            if (cfg.Mode != OverlayMode.Off) previewUntil = DateTime.Now.AddSeconds(4);
            if (sensors.Latest != null) DrawOverlay(true);
        }
        void NextCorner() { corner.SelectedIndex = (corner.SelectedIndex + 1) % 4; }
        OverlayMode back = OverlayMode.Auto;
        void ToggleOverlay()
        {
            if (cfg.Mode == OverlayMode.Off) mode.SelectedIndex = (int)back;
            else { back = cfg.Mode; mode.SelectedIndex = (int)OverlayMode.Off; }
        }
        void ShowMain() { Show(); WindowState = FormWindowState.Normal; Activate(); }
        // Thu nhỏ hay bấm X đều nằm gọn ở khay cạnh wifi, không chiếm taskbar.
        void HideToTray() { Hide(); WindowState = FormWindowState.Normal; }

        double curFps;
        int lastDraw; string lastKey;
        void DrawOverlay(bool force = false)
        {
            var s = sensors.Latest;
            bool show = s != null && cfg.Mode != OverlayMode.Off && (cfg.Mode == OverlayMode.Always || game.Playing || DateTime.Now < previewUntil);
            if (!show) { if (overlay.Visible) overlay.Hide(); return; }
            if (!overlay.Visible) { overlay.Show(); force = true; }
            // Chỉ vẽ lại khi số đổi, tối đa mỗi giây một lần: mỗi lần vẽ là một lần Windows phải ghép hình lại với game.
            int t = Environment.TickCount;
            if (!force && unchecked(t - lastDraw) < 950) return;
            lastDraw = t;
            var scr = game.Playing && game.Window != IntPtr.Zero ? Screen.FromHandle(game.Window) : Screen.PrimaryScreen;
            var area = game.Playing ? scr.Bounds : scr.WorkingArea;
            string key = string.Join("|", s.Devices.Select(d => Theme.N(d.Temp, "") + "," + Theme.N(d.Load, "") + "," + Theme.N(d.Clock, "") + "," + Theme.N(d.Power, "") + "," + Theme.N((double?)d.VramUsed, "", "0.0"))) + "|" + s.RamUsed.ToString("0.0") + "|" + curFps.ToString("0") + "|" + cfg.FontSize + cfg.Background + cfg.OverlayVram + cfg.Corner + area;
            if (!force && key == lastKey) return;
            lastKey = key;
            using (var b = Overlay.Render(s, curFps, I(cfg.FontSize), cfg.Background, cfg.OverlayVram)) overlay.Present(b, area, cfg.Corner);
        }

        void Tick()
        {
            var s = sensors.Latest;
            game.Tick();
            if (game.Playing) lastGame = game.Name;
            sensors.Gaming = game.Playing; sensors.GameFps = game.Playing ? game.Fps : 0;
            string n; double f;
            if (game.Playing) { f = game.Fps; n = game.Name; } else f = fps.Best(out n);

            curFps = f; DrawOverlay();

            if (Visible && WindowState != FormWindowState.Minimized)
            {
                if (s != null) { int k = Dashboard.HeightFor(s); if (k != dashH) { dashH = k; DoLayout(); } }
                dash.Snap = s; dash.Fps = f; dash.FpsName = n; dash.FpsError = fps.Error; dash.Playing = game.Playing; dash.Invalidate();
            }
        }

        void InstallDriver()
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Bundle.Extract("PawnIO_setup.exe")) { UseShellExecute = true })) p.WaitForExit();
                Program.Restart = true; quitting = true; Close();
            }
            catch (Exception ex) { MessageBox.Show(this, "Chưa cài được driver: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x112 && ((int)m.WParam.ToInt64() & 0xFFF0) == 0xF020 && !test) { HideToTray(); return; }
            if (m.Msg == 0x312) { int id = (int)m.WParam; if (id == 1) ToggleOverlay(); else if (id == 2) NextCorner(); else if (id == 3) ResizeOverlay(-1); else if (id == 4) ResizeOverlay(1); }
            else if (m.Msg == ShowMsg && ShowMsg != 0) ShowMain();
            else if (m.Msg == 0x16 && m.WParam != IntPtr.Zero) energy.Save();   // Windows đang tắt
            base.WndProc(ref m);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!quitting && !test && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
            timer.Stop(); tray.Visible = false; energy.Save(); base.OnFormClosing(e);
        }

        static Icon MakeIcon()
        {
            var ico = Bundle.Bytes("app.ico");
            if (ico != null) return new Icon(new MemoryStream(ico));

            using (var b = new Bitmap(32, 32)) using (var g = Graphics.FromImage(b))
            {
                g.Clear(Theme.Bg);
                var c = new[] { Theme.Cpu, Theme.Gpu1, Theme.Gpu2, Theme.Fps }; int[] h = { 12, 20, 16, 25 };
                for (int i = 0; i < 4; i++) using (var br = new SolidBrush(c[i])) g.FillRectangle(br, 3 + i * 7, 29 - h[i], 5, h[i]);
                IntPtr p = b.GetHicon(); try { using (var t = Icon.FromHandle(p)) return (Icon)t.Clone(); } finally { Native.DestroyIcon(p); }
            }
        }
    }

    static class Program
    {
        public static bool Restart;
        [STAThread]
        static int Main(string[] a) { Bundle.Hook(); return Real(a); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static int Real(string[] a)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Paths.Log("crash: " + e.ExceptionObject);
            Application.ThreadException += (s, e) => Paths.Log("ui: " + e.Exception);
#if TEST
            return Tests.Run(a);
#else
            bool first;
            using (var mx = new Mutex(true, "Global\\DoHieuNang", out first))
            {
                if (!first && !Bundle.ReplaceOther(mx)) { Native.PostMessage(new IntPtr(0xffff), MainForm.ShowMsg, IntPtr.Zero, IntPtr.Zero); return 0; }
                var cfg = Settings.Load();
                var en = new EnergyMeter(cfg, EnergyMeter.FindBootTime());
                using (var sr = new SensorReader(en)) using (var fp = new FpsReader())
                {
                    sr.Start(); fp.Start();
                    Application.Run(new MainForm(a.Contains("--tray"), false, cfg, en, sr, fp));
                }
                en.Save(); mx.ReleaseMutex();
            }
            if (Restart) Process.Start(System.Reflection.Assembly.GetExecutingAssembly().Location);
            return 0;
#endif
        }
    }
}

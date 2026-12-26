using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace DoHieuNang
{
    static class Paths
    {
        // Giữ thư mục tên cũ để không mất số điện đã ghi.
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DoHieuNang");
        static readonly object LogLock = new object();
        public static void Log(string s)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(Data);
                    string f = Path.Combine(Data, "log.txt");
                    if (File.Exists(f) && new FileInfo(f).Length > 500000) File.Delete(f);
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n");
                }
            }
            catch { }
        }
        // Ghi qua file tạm để mất điện giữa chừng không làm hỏng số liệu cũ.
        public static void SafeWrite(string file, string text)
        {
            Directory.CreateDirectory(Data);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
    }

    enum OverlayMode { Auto, Always, Off }

    class Settings
    {
        public OverlayMode Mode = OverlayMode.Auto;
        public int Corner = 0;            // 0 trên-trái, 1 trên-phải, 2 dưới-trái, 3 dưới-phải
        public const int MinFont = 9, MaxFont = 54;   // 50% đến 300%
        public int FontSize = 18;
        public bool Background = true;
        public bool OverlayVram = false;
        public bool FirstRunDone = false;
        public double OtherWatts = 45;    // main, RAM, ổ cứng, quạt: không có cảm biến
        public double PsuEfficiency = 0.88;
        public HashSet<string> NotGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string FileName { get { return Path.Combine(Paths.Data, "caidat.txt"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FileName)) return s;
                foreach (var line in File.ReadAllLines(FileName))
                {
                    int i = line.IndexOf('=');
                    if (i < 1) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    int n; double d;
                    bool isInt = int.TryParse(v, out n);
                    bool isDbl = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                    if (k == "mode" && isInt && n >= 0 && n <= 2) s.Mode = (OverlayMode)n;
                    else if (k == "corner" && isInt && n >= 0 && n <= 3) s.Corner = n;
                    else if (k == "font" && isInt && n >= MinFont && n <= MaxFont) s.FontSize = n;
                    else if (k == "bg") s.Background = v == "1";
                    else if (k == "vram") s.OverlayVram = v == "1";
                    else if (k == "first") s.FirstRunDone = v == "1";
                    else if (k == "other" && isDbl && d >= 0 && d <= 500) s.OtherWatts = d;
                    else if (k == "psu" && isDbl && d >= 0.5 && d <= 1) s.PsuEfficiency = d;
                    else if (k == "notgame" && v.Length > 0) s.NotGames.Add(v);
                }
            }
            catch (Exception ex) { Paths.Log("settings: " + ex.Message); }
            return s;
        }
        public void Save()
        {
            try
            {
                var c = CultureInfo.InvariantCulture;
                var b = new StringBuilder();
                b.AppendLine("mode=" + (int)Mode).AppendLine("corner=" + Corner).AppendLine("font=" + FontSize)
                 .AppendLine("bg=" + (Background ? 1 : 0)).AppendLine("vram=" + (OverlayVram ? 1 : 0)).AppendLine("first=" + (FirstRunDone ? 1 : 0))
                 .AppendLine("other=" + OtherWatts.ToString(c)).AppendLine("psu=" + PsuEfficiency.ToString(c));
                foreach (var g in NotGames) b.AppendLine("notgame=" + g);
                Paths.SafeWrite(FileName, b.ToString());
            }
            catch (Exception ex) { Paths.Log("settings save: " + ex.Message); }
        }
    }

    class Device
    {
        public string Label, Name;
        public float? Temp, Load, Clock, Power, VramUsed, VramTotal;   // VRAM tính bằng GB
    }

    class Snapshot
    {
        public Device Cpu;
        public List<Device> Gpus = new List<Device>();
        public double RamUsed, RamTotal;
        public double RamPercent { get { return RamTotal > 0 ? RamUsed / RamTotal * 100 : 0; } }
        public double? MeasuredWatts
        {
            get
            {
                double t = 0; bool any = false;
                if (Cpu != null && Cpu.Power.HasValue) { t += Cpu.Power.Value; any = true; }
                foreach (var g in Gpus) if (g.Power.HasValue) { t += g.Power.Value; any = true; }
                return any ? t : (double?)null;
            }
        }
        public IEnumerable<Device> Devices
        {
            get { if (Cpu != null) yield return Cpu; foreach (var g in Gpus) yield return g; }
        }
    }

    class SensorReader : IDisposable
    {
        public volatile Snapshot Latest;
        public volatile string Error;
        public double GameFps;   // 0 khi không chơi
        public volatile bool Gaming;   // đang chơi thì đọc thưa lại
        NvidiaFast nv; IntelFast intel;
        readonly EnergyMeter energy;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread thread;

        public SensorReader(EnergyMeter e) { energy = e; }

        public static bool DriverInstalled
        {
            get { try { return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled; } catch { return false; } }
        }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "sensors", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        void Run()
        {
            Computer pc = null;
            try
            {
                nv = NvidiaFast.Open(); intel = IntelFast.Open();
                // Chỉ nhờ tới thư viện nặng cho phần cứng không có đường đọc nhanh.
                if (nv == null || intel == null)
                {
                    pc = new Computer { IsCpuEnabled = intel == null, IsGpuEnabled = nv == null };
                    pc.Open();
                }
                Paths.Log("nguồn đọc: CPU=" + (intel != null ? "nhanh" : "thư viện") + " GPU=" + (nv != null ? "nhanh" : "thư viện"));
            }
            catch (Exception ex) { Error = ex.Message; Paths.Log("open: " + ex); }

            var clock = Stopwatch.StartNew();
            double last = 0, worst = 0, sum = 0; int reads = 0, n = 0; bool wasGaming = false;
            do
            {
                try
                {
                    bool gaming = Gaming;
                    double t0 = clock.Elapsed.TotalMilliseconds;
                    var s = Read(pc, !gaming || n % 3 == 0);
                    double ms = clock.Elapsed.TotalMilliseconds - t0;
                    if (gaming != wasGaming)
                    {
                        if (reads > 0) Paths.Log((wasGaming ? "trong game" : "ngoài game") + ": " + reads + " lần đọc, trung bình " + (sum / reads).ToString("0.0") + " ms, lâu nhất " + worst.ToString("0.0") + " ms");
                        wasGaming = gaming; worst = sum = 0; reads = 0;
                    }
                    if (n > 0) { reads++; sum += ms; worst = Math.Max(worst, ms); }
                    Latest = s;
                    double now = clock.Elapsed.TotalSeconds;
                    double dt = now - last; last = now;
                    energy.Add(s.MeasuredWatts, dt);
                    energy.AddUsage(s, GameFps, dt);
                    if (n++ == 3)
                    {
                        Paths.Log("driver=" + DriverInstalled + " | " + string.Join(" | ", s.Devices.Select(d => d.Label + " " + d.Name + " T=" + d.Temp + " C=" + d.Clock + " L=" + d.Load + " P=" + d.Power)));
                    }
                }
                catch (Exception ex)
                {
                    if (Error != ex.Message) Paths.Log("read: " + ex);
                    Error = ex.Message;
                }
            } while (!stop.WaitOne(Gaming ? 2000 : 1000));
            try { if (pc != null) pc.Close(); } catch { }
            if (nv != null) nv.Close();
            if (intel != null) intel.Close();
        }

        static float? Pick(IHardware hw, SensorType t, bool zeroIsMissing, params string[] names)
        {
            foreach (var n in names)
                foreach (var s in hw.Sensors)
                    if (s.SensorType == t && s.Name == n && s.Value.HasValue && !float.IsNaN(s.Value.Value)
                        && !(zeroIsMissing && s.Value.Value <= 0)) return s.Value;
            return null;
        }

        Snapshot Read(Computer pc, bool gpuPower)
        {
            var r = new Snapshot();
            var m = new Native.MEMORYSTATUSEX();
            if (Native.GlobalMemoryStatusEx(m))
            {
                r.RamTotal = m.ullTotalPhys / 1073741824.0;
                r.RamUsed = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
            }
            if (intel != null) r.Cpu = intel.Read();
            if (nv != null) nv.Read(r.Gpus, gpuPower);
            if (pc == null) return r;

            var gpus = new List<IHardware>();
            foreach (var hw in pc.Hardware)
            {
                if (hw.HardwareType == HardwareType.Cpu && r.Cpu == null)
                {
                    hw.Update();
                    var clocks = hw.Sensors.Where(x => x.SensorType == SensorType.Clock && x.Value.HasValue && x.Value.Value > 0
                        && x.Name.Contains("Core") && !x.Name.Contains("Effective") && !x.Name.Contains("Average")).Select(x => x.Value.Value).ToList();
                    r.Cpu = new Device
                    {
                        Label = "CPU", Name = hw.Name,
                        Temp = Pick(hw, SensorType.Temperature, true, "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Core Max"),
                        Load = Pick(hw, SensorType.Load, false, "CPU Total"),
                        Clock = clocks.Count > 0 ? clocks.Max() : (float?)null,
                        Power = Pick(hw, SensorType.Power, true, "CPU Package", "Package")
                    };
                }
                else if (hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel)
                    gpus.Add(hw);
            }
            // Có card rời thì bỏ qua đồ họa tích hợp Intel (điện của nó đã nằm trong CPU Package).
            if (gpus.Any(g => g.HardwareType != HardwareType.GpuIntel)) gpus.RemoveAll(g => g.HardwareType == HardwareType.GpuIntel);
            gpus = gpus.OrderBy(g => g.HardwareType == HardwareType.GpuNvidia ? 0 : 1).ThenBy(g => g.Identifier.ToString(), StringComparer.Ordinal).ToList();
            for (int i = 0; i < gpus.Count; i++)
            {
                var hw = gpus[i];
                hw.Update();
                r.Gpus.Add(new Device
                {
                    Label = gpus.Count > 1 ? "GPU" + (i + 1) : "GPU", Name = hw.Name,
                    Temp = Pick(hw, SensorType.Temperature, true, "GPU Core"),
                    Load = Pick(hw, SensorType.Load, false, "GPU Core", "D3D 3D"),
                    Clock = Pick(hw, SensorType.Clock, false, "GPU Core"),
                    Power = Pick(hw, SensorType.Power, true, "GPU Package", "GPU PPT", "GPU Core", "GPU Power"),
                    VramUsed = Pick(hw, SensorType.SmallData, false, "GPU Memory Used", "D3D Dedicated Memory Used") / 1024f,
                    VramTotal = Pick(hw, SensorType.SmallData, true, "GPU Memory Total") / 1024f
                });
            }
            return r;
        }

        public void Dispose() { stop.Set(); if (thread != null) thread.Join(3000); }
    }

    class DayEnergy { public double Measured, Total, Seconds; }

    // Hiệu năng cộng dồn của một linh kiện: Sum = giá trị × giây, chia cho Seconds ra trung bình.
    class Usage
    {
        public double Seconds, Sum, MaxTemp;
        public double? Average { get { return Seconds > 0 ? Sum / Seconds : (double?)null; } }
        public void Add(Usage o) { Seconds += o.Seconds; Sum += o.Sum; MaxTemp = Math.Max(MaxTemp, o.MaxTemp); }
    }

    // Cộng dồn điện (Wh) theo ngày lịch và theo lần bật máy.
    class EnergyMeter
    {
        readonly object gate = new object();
        readonly Settings cfg;
        readonly string file;
        readonly SortedDictionary<string, DayEnergy> days = new SortedDictionary<string, DayEnergy>(StringComparer.Ordinal);
        readonly SortedDictionary<string, Usage> usage = new SortedDictionary<string, Usage>(StringComparer.Ordinal);   // "ngày,linh kiện"
        string UsageFile { get { return Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file) + "-hieunang.csv"); } }
        DayEnergy session = new DayEnergy();
        double unsaved;
        public readonly DateTime BootTime;
        public Func<DateTime> Now = () => DateTime.Now;

        public EnergyMeter(Settings s, DateTime boot, string path = null)
        {
            cfg = s; BootTime = boot;
            file = path ?? Path.Combine(Paths.Data, "dien.csv");
            Load(); LoadUsage();
        }

        // Fast Startup không xóa bộ đếm uptime, nên hỏi nhật ký Kernel-Boot trước.
        public static DateTime FindBootTime()
        {
            try { var t = FromEventLog(); if (t.HasValue) return t.Value; }
            catch (Exception ex) { Paths.Log("boot event: " + ex.Message); }
            return DateTime.Now.AddMilliseconds(-(double)Native.GetTickCount64());
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static DateTime? FromEventLog()
        {
            var q = new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]") { ReverseDirection = true };
            using (var r = new EventLogReader(q))
                for (int i = 0; i < 50; i++)
                    using (var e = r.ReadEvent())
                    {
                        if (e == null) break;
                        // BootType 2 = dậy từ ngủ đông, không phải bật máy mới
                        string type = e.Properties.Count > 0 ? Convert.ToString(e.Properties[0].Value) : "0";
                        if (type != "2" && e.TimeCreated.HasValue) return e.TimeCreated.Value;
                    }
            return null;
        }

        void Load()
        {
            var c = CultureInfo.InvariantCulture;
            foreach (var f in new[] { file, file + ".tmp" })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    foreach (var line in File.ReadAllLines(f))
                    {
                        var p = line.Split(',');
                        double a, b, s;
                        if (p.Length < 4 || !double.TryParse(p[1], NumberStyles.Float, c, out a) || !double.TryParse(p[2], NumberStyles.Float, c, out b) || !double.TryParse(p[3], NumberStyles.Float, c, out s)) continue;
                        var d = new DayEnergy { Measured = a, Total = b, Seconds = s };
                        if (p[0].StartsWith("boot:"))
                        {
                            DateTime t;
                            if (DateTime.TryParseExact(p[0].Substring(5), "yyyy-MM-dd HH:mm:ss", c, DateTimeStyles.None, out t) && Math.Abs((t - BootTime).TotalSeconds) < 90) session = d;
                        }
                        else if (p[0].Length == 10 && char.IsDigit(p[0][0])) days[p[0]] = d;
                    }
                    if (days.Count > 0) return;
                }
                catch (Exception ex) { Paths.Log("energy load: " + ex.Message); }
            }
        }

        void LoadUsage()
        {
            var c = CultureInfo.InvariantCulture;
            foreach (var f in new[] { UsageFile, UsageFile + ".tmp" })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    foreach (var line in File.ReadAllLines(f))
                    {
                        var p = line.Split(','); double a, b, t;
                        if (p.Length < 5 || !double.TryParse(p[2], NumberStyles.Float, c, out a) || !double.TryParse(p[3], NumberStyles.Float, c, out b) || !double.TryParse(p[4], NumberStyles.Float, c, out t)) continue;
                        usage[p[0] + "," + p[1]] = new Usage { Seconds = a, Sum = b, MaxTemp = t };
                    }
                    if (usage.Count > 0) return;
                }
                catch (Exception ex) { Paths.Log("usage load: " + ex.Message); }
            }
        }

        public void AddUsage(Snapshot s, double gameFps, double dt)
        {
            if (dt <= 0 || dt > 15) return;
            lock (gate)
            {
                string day = Now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var d in s.Devices) if (d.Load.HasValue) Put(day, d.Label, d.Load.Value, d.Temp ?? 0, dt);
                if (s.RamTotal > 0) Put(day, "RAM", s.RamPercent, 0, dt);
                if (gameFps > 0) Put(day, "FPS", gameFps, 0, dt);
                unsaved += dt;
            }
            if (unsaved >= 30) Save();
        }
        void Put(string day, string part, double value, double temp, double dt)
        {
            Usage u; string k = day + "," + part;
            if (!usage.TryGetValue(k, out u)) usage[k] = u = new Usage();
            u.Seconds += dt; u.Sum += value * dt; u.MaxTemp = Math.Max(u.MaxTemp, temp);
        }

        static string Key(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        // Tổng từ ngày a tới ngày b, tính cả hai đầu.
        public DayEnergy Range(DateTime a, DateTime b)
        {
            string x = Key(a), y = Key(b); var r = new DayEnergy();
            lock (gate)
                foreach (var d in days)
                    if (string.CompareOrdinal(d.Key, x) >= 0 && string.CompareOrdinal(d.Key, y) <= 0) { r.Measured += d.Value.Measured; r.Total += d.Value.Total; r.Seconds += d.Value.Seconds; }
            return r;
        }
        public Usage RangeUsage(string part, DateTime a, DateTime b)
        {
            string x = Key(a), y = Key(b); var r = new Usage();
            lock (gate)
                foreach (var u in usage)
                {
                    string day = u.Key.Substring(0, 10);
                    if (u.Key.Substring(11) == part && string.CompareOrdinal(day, x) >= 0 && string.CompareOrdinal(day, y) <= 0) r.Add(u.Value);
                }
            return r;
        }
        public string FirstUsageDay { get { lock (gate) return usage.Count > 0 ? usage.Keys.First().Substring(0, 10) : null; } }
        public static DateTime Monday(DateTime d) { return d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)); }

        public double WallWatts(double measured) { return (measured + cfg.OtherWatts) / cfg.PsuEfficiency; }

        public void Add(double? measured, double dt)
        {
            // dt lớn = máy vừa ngủ dậy; không tính khoảng đó.
            if (!measured.HasValue || dt <= 0 || dt > 15) return;
            lock (gate)
            {
                string key = Now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                DayEnergy d;
                if (!days.TryGetValue(key, out d)) days[key] = d = new DayEnergy();
                double m = measured.Value * dt / 3600, t = WallWatts(measured.Value) * dt / 3600;
                d.Measured += m; d.Total += t; d.Seconds += dt;
                session.Measured += m; session.Total += t; session.Seconds += dt;
            }
        }

        public void Save()
        {
            try
            {
                lock (gate)
                {
                    var c = CultureInfo.InvariantCulture;
                    var b = new StringBuilder("ngay,do_duoc_Wh,uoc_tinh_ca_may_Wh,so_giay\r\n");
                    foreach (var k in days) b.AppendLine(string.Join(",", k.Key, k.Value.Measured.ToString("0.###", c), k.Value.Total.ToString("0.###", c), k.Value.Seconds.ToString("0", c)));
                    b.AppendLine(string.Join(",", "boot:" + BootTime.ToString("yyyy-MM-dd HH:mm:ss", c), session.Measured.ToString("0.###", c), session.Total.ToString("0.###", c), session.Seconds.ToString("0", c)));
                    Paths.SafeWrite(file, b.ToString());
                    var h = new StringBuilder("ngay,linh_kien,so_giay,tong_gia_tri_x_giay,nhiet_cao_nhat\r\n");
                    foreach (var u in usage) h.AppendLine(string.Join(",", u.Key, u.Value.Seconds.ToString("0", c), u.Value.Sum.ToString("0.#", c), u.Value.MaxTemp.ToString("0", c)));
                    Paths.SafeWrite(UsageFile, h.ToString());
                    unsaved = 0;
                }
            }
            catch (Exception ex) { Paths.Log("energy save: " + ex.Message); }
        }

        public DayEnergy Day(DateTime d)
        {
            lock (gate)
            {
                DayEnergy e;
                return days.TryGetValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out e)
                    ? new DayEnergy { Measured = e.Measured, Total = e.Total, Seconds = e.Seconds } : new DayEnergy();
            }
        }
        public DayEnergy Session { get { lock (gate) return new DayEnergy { Measured = session.Measured, Total = session.Total, Seconds = session.Seconds }; } }
    }

    // Đếm FPS bằng PresentMon (đọc sự kiện của Windows, không chèn gì vào game).
    class FpsReader : IDisposable
    {
        class Chain { public Queue<double> Ms = new Queue<double>(); public double Sum; public long LastTick; public int Pid; public string Name; }
        readonly Dictionary<string, Chain> chains = new Dictionary<string, Chain>();
        readonly object gate = new object();
        const string Session = "DoHieuNang";
        volatile bool stopping;
        volatile int fails;
        Process proc;
        int cPid = -1, cChain = -1, cMs = -1, cCount;
        public volatile string Error;
        static string exePath;
        static string Exe { get { return exePath ?? (exePath = Bundle.Extract("PresentMon.exe")); } }

        public void Start() { new Thread(Run) { IsBackground = true, Name = "fps" }.Start(); }

        void Run()
        {
            while (!stopping)
            {
                try
                {
                    var psi = new ProcessStartInfo(Exe, "--output_stdout --no_console_stats --stop_existing_session --session_name " + Session + " --no_track_gpu --no_track_input --exclude dwm.exe --set_circular_buffer_size 8192")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (var p = Process.Start(psi))
                    {
                        proc = p;
                        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                        p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { if (fails <= 1) Paths.Log("PresentMon: " + e.Data); Error = e.Data; } };
                        p.BeginErrorReadLine();
                        string line;
                        while ((line = p.StandardOutput.ReadLine()) != null) { if (fails > 0) { fails = 0; Error = null; } Feed(line); }
                        p.WaitForExit(2000);
                    }
                }
                catch (Exception ex) { Error = ex.Message; Paths.Log("fps: " + ex.Message); }
                proc = null;
                int wait = ++fails < 3 ? 30 : 300;
                for (int i = 0; i < wait && !stopping; i++) Thread.Sleep(100);
            }
        }

        public void Feed(string line)
        {
            var p = line.Split(',');
            if (line.Contains("ProcessID,SwapChainAddress"))
            {
                cPid = Array.IndexOf(p, "ProcessID"); cChain = Array.IndexOf(p, "SwapChainAddress");
                cMs = Array.FindIndex(p, x => x.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase)); cCount = p.Length;
                if (cPid < 0 || cChain < 0 || cMs < 0) Paths.Log("PresentMon header lạ: " + line);
                return;
            }
            // Tên exe có dấu phẩy sẽ đẩy lệch cột: tính cột từ phải sang.
            int shift = p.Length - cCount;
            if (cPid < 0 || cChain < 0 || cMs < 0 || shift < 0) return;
            int pid; double ms;
            if (!int.TryParse(p[cPid + shift], out pid) || !double.TryParse(p[cMs + shift], NumberStyles.Float, CultureInfo.InvariantCulture, out ms) || ms <= 0) return;
            string key = pid + ":" + p[cChain + shift];
            lock (gate)
            {
                Chain c;
                if (!chains.TryGetValue(key, out c)) chains[key] = c = new Chain { Pid = pid, Name = string.Join(",", p.Take(shift + 1)) };
                c.Ms.Enqueue(ms); c.Sum += ms; c.LastTick = Environment.TickCount;
                while (c.Ms.Count > 1 && c.Sum - c.Ms.Peek() >= 1000) c.Sum -= c.Ms.Dequeue();
            }
        }

        static double Fps(Chain c) { return c.Sum > 0 ? c.Ms.Count * 1000.0 / c.Sum : 0; }
        void Prune()
        {
            int now = Environment.TickCount;
            foreach (var k in chains.Where(x => unchecked(now - (int)x.Value.LastTick) > 2500).Select(x => x.Key).ToList()) chains.Remove(k);
        }
        public double ForPid(int pid)
        {
            lock (gate) { Prune(); return chains.Values.Where(c => c.Pid == pid).Select(Fps).DefaultIfEmpty(0).Max(); }
        }
        public double Best(out string name)
        {
            lock (gate)
            {
                Prune();
                var b = chains.Values.OrderByDescending(Fps).FirstOrDefault();
                name = b == null ? null : Path.GetFileNameWithoutExtension(b.Name);
                return b == null ? 0 : Fps(b);
            }
        }

        public void Dispose()
        {
            stopping = true;
            try
            {
                var p = proc;
                if (p == null) return;
                using (var k = Process.Start(new ProcessStartInfo(Exe, "--terminate_existing_session --session_name " + Session) { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(2000);
                if (!p.HasExited && !p.WaitForExit(1000)) p.Kill();
            }
            catch { }
        }
    }

    // Quyết định cửa sổ đang mở có phải game không.
    class GameDetector
    {
        static readonly HashSet<string> Known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "explorer","dwm","SearchHost","StartMenuExperienceHost","ShellExperienceHost","LockApp","TextInputHost","Taskmgr","SystemSettings",
            "chrome","msedge","msedgewebview2","firefox","brave","opera","vivaldi","coccoc","browser","zen",
            "ChatGPT","LM Studio","lms","Code","Cursor","devenv","WindowsTerminal","cmd","powershell","pwsh","python","pythonw","node","electron",
            "Discord","Telegram","Zalo","Teams","ms-teams","Slack","Messenger","WhatsApp","WhatsApp.Root","Skype","Zoom",
            "Photoshop","Illustrator","AfterFX","Adobe Premiere Pro","CapCut","Canva","Figma","blender","Resolve","obs64","obs32",
            "WINWORD","EXCEL","POWERPNT","OUTLOOK","notepad","Notepad","mspaint","Photos","Microsoft.Photos","ApplicationFrameHost",
            "vlc","mpc-hc64","mpc-be64","PotPlayerMini64","PotPlayer","Spotify","wmplayer","Microsoft.Media.Player","Video.UI",
            "steam","steamwebhelper","EpicGamesLauncher","RiotClientUx","RiotClientServices","Battle.net","EADesktop","GalaxyClient",
            "wallpaper32","wallpaper64","MSIAfterburner","RTSS","NVIDIA app","NVIDIA Overlay","NVIDIA Share","ShareX","SnippingTool","mstsc","AnyDesk","TeamViewer","UltraViewer_Desktop","Soléa","DoHieuNang","ManHinhTan","lunea-desktop","Lunéa"
        };
        readonly Settings cfg; readonly FpsReader fps;
        int gamePid, candidate; int hits, misses;
        public bool Playing; public string Name; public double Fps; public IntPtr Window;
        public GameDetector(Settings s, FpsReader f) { cfg = s; fps = f; }
        public bool Blocked(string n) { return Known.Contains(n) || cfg.NotGames.Contains(n); }

        public void Tick()   // gọi mỗi 500 ms
        {
            IntPtr h = Native.GetForegroundWindow();
            uint upid = 0; if (h != IntPtr.Zero) Native.GetWindowThreadProcessId(h, out upid);
            int pid = (int)upid;
            string name = NameOf(pid);
            if (name == "ApplicationFrameHost")   // app/game từ Microsoft Store
            {
                int inner = 0;
                Native.EnumChildWindows(h, (c, l) => { uint q; Native.GetWindowThreadProcessId(c, out q); if (q != upid) { inner = (int)q; return false; } return true; }, IntPtr.Zero);
                if (inner != 0) { pid = inner; name = NameOf(pid); }
            }
            double f = pid > 0 ? fps.ForPid(pid) : 0;
            Update(pid, name, f, h);
        }

        public void Update(int pid, string name, double f, IntPtr h)
        {
            bool blocked = name == null || Blocked(name);
            if (Playing && pid == gamePid && !blocked) { Fps = f; Window = h; misses = 0; return; } // màn hình loading vẫn giữ
            if (!blocked && f >= 12)
            {
                if (candidate != pid) { candidate = pid; hits = 0; }
                if (++hits >= 3) { Playing = true; gamePid = pid; Name = name; Fps = f; Window = h; misses = 0; return; }
            }
            else { hits = 0; candidate = 0; }
            if (Playing && (++misses >= 3 || blocked && name != null)) { Playing = false; gamePid = 0; Name = null; misses = 0; }
        }

        int cachePid; string cacheName;
        string NameOf(int pid)
        {
            if (pid <= 0) return null;
            if (pid == cachePid) return cacheName;
            string n = null;
            try { using (var p = Process.GetProcessById(pid)) n = p.ProcessName; } catch { }
            cachePid = pid; cacheName = n; return n;
        }
    }

    static class AutoStart
    {
        const string Task = "Solea", OldTask = "DoHieuNang";
        static int Run(string args)
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args) { UseShellExecute = false, CreateNoWindow = true }))
            { if (!p.WaitForExit(10000)) return -1; return p.ExitCode; }
        }
        public static bool Enabled { get { try { return Run("/query /tn " + Task) == 0 || Run("/query /tn " + OldTask) == 0; } catch { return false; } } }
        public static string Xml(string exe, string sid)
        {
            Func<string, string> x = System.Security.SecurityElement.Escape;
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + x(sid) + "</UserId></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><UserId>" + x(sid) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>6</Priority></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + x(exe) + "</Command><Arguments>--tray</Arguments><WorkingDirectory>" + x(Path.GetDirectoryName(exe)) + "</WorkingDirectory></Exec></Actions></Task>";
        }
        public static bool Set(bool on)
        {
            try
            {
                if (!on) { Run("/delete /f /tn " + OldTask); Run("/delete /f /tn " + Task); return !Enabled; }
                Directory.CreateDirectory(Paths.Data);
                string f = Path.Combine(Paths.Data, "task.xml");
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                File.WriteAllText(f, Xml(System.Reflection.Assembly.GetExecutingAssembly().Location, sid), Encoding.Unicode);
                int rc = Run("/create /f /tn " + Task + " /xml \"" + f + "\"");
                File.Delete(f);
                if (rc != 0) Paths.Log("schtasks rc=" + rc);
                else Run("/delete /f /tn " + OldTask);   // bỏ mục khởi động mang tên cũ
                return rc == 0;
            }
            catch (Exception ex) { Paths.Log("autostart: " + ex.Message); return false; }
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public class MEMORYSTATUSEX
        {
            public uint dwLength = 64, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("kernel32")] public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        [DllImport("kernel32")] public static extern ulong GetTickCount64();
        [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32")] public static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
        [DllImport("user32")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32", SetLastError = true)] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT p, ref POINT size, IntPtr src, ref POINT sp, int key, ref BLEND b, int flags);
        [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint m, uint a, IntPtr s);
        [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
        [DllImport("user32")] public static extern bool DestroyIcon(IntPtr h);
    }
}

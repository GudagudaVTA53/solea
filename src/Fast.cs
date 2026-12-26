using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;
using Microsoft.Win32;

namespace DoHieuNang
{
    // Hỏi thẳng NVML đúng 4 số cần dùng. LibreHardwareMonitor hỏi thêm quạt, điện áp, băng thông PCIe... nên dễ gây khựng.
    class NvidiaFast
    {
        [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Mem; }
        [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint n);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr h);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr h, StringBuilder s, uint n);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr h, int sensor, out uint t);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr h, out Util u);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr h, int type, out uint mhz);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr h, out uint mw);

        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr h, out Memory m);

        class Card { public IntPtr H; public string Name; public float? Power; }
        readonly List<Card> cards = new List<Card>();

        public static NvidiaFast Open()
        {
            try
            {
                uint n;
                if (nvmlInit_v2() != 0 || nvmlDeviceGetCount_v2(out n) != 0 || n == 0) return null;
                var r = new NvidiaFast();
                for (uint i = 0; i < n; i++)
                {
                    IntPtr h;
                    if (nvmlDeviceGetHandleByIndex_v2(i, out h) != 0) continue;
                    var s = new StringBuilder(96);
                    r.cards.Add(new Card { H = h, Name = nvmlDeviceGetName(h, s, 96) == 0 ? s.ToString() : "NVIDIA" });
                }
                return r.cards.Count > 0 ? r : null;
            }
            catch (Exception ex) { Paths.Log("nvml: " + ex.Message); return null; }
        }

        public void Read(List<Device> to, bool withPower)
        {
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i]; uint v; Util u; Memory m;
                var d = new Device { Label = cards.Count > 1 ? "GPU" + (i + 1) : "GPU", Name = c.Name };
                if (nvmlDeviceGetTemperature(c.H, 0, out v) == 0) d.Temp = v;
                if (nvmlDeviceGetUtilizationRates(c.H, out u) == 0) d.Load = u.Gpu;
                if (nvmlDeviceGetClockInfo(c.H, 0, out v) == 0) d.Clock = v;
                if (nvmlDeviceGetMemoryInfo(c.H, out m) == 0 && m.Total > 0) { d.VramUsed = m.Used / 1073741824f; d.VramTotal = m.Total / 1073741824f; }
                if (withPower) c.Power = nvmlDeviceGetPowerUsage(c.H, out v) == 0 ? v / 1000f : (float?)null;
                d.Power = c.Power;   // giữa hai lần đo thì giữ số cũ
                to.Add(d);
            }
        }
        public void Close() { try { nvmlShutdown(); } catch { } }
    }

    // CPU Intel: mỗi lần chỉ đọc 3 thanh ghi, không nhảy qua từng nhân.
    class IntelFast
    {
        [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        readonly IntelMsr msr = new IntelMsr();
        readonly Stopwatch sw = Stopwatch.StartNew();
        readonly GroupAffinity core0 = GroupAffinity.Single(0, 0);
        string name; double unit; float tjMax;
        uint lastEnergy; double lastTime = -1; float? power;
        long pIdle, pTotal; float? load;

        public static IntelFast Open()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k == null || Convert.ToString(k.GetValue("VendorIdentifier")) != "GenuineIntel") return null;
                    var r = new IntelFast { name = Convert.ToString(k.GetValue("ProcessorNameString")).Replace("(R)", "").Replace("(TM)", "").Trim() };
                    uint a, d;
                    if (r.msr.ReadMsr(0x606, out a, out d) && a != 0) r.unit = 1.0 / (1 << (int)((a >> 8) & 0x1F));
                    if (r.msr.ReadMsr(0x1A2, out a, out d)) r.tjMax = (a >> 16) & 0xFF;
                    if (r.tjMax < 60) r.tjMax = 100;
                    return r;
                }
            }
            catch (Exception ex) { Paths.Log("intel: " + ex.Message); return null; }
        }

        public Device Read()
        {
            var dev = new Device { Label = "CPU", Name = name };
            uint a, d;
            if (msr.ReadMsr(0x1B1, out a, out d) && (a & 0x80000000) != 0) dev.Temp = tjMax - ((a >> 16) & 0x7F);
            if (msr.ReadMsr(0x198, out a, out d, core0) && ((a >> 8) & 0xFF) != 0) dev.Clock = ((a >> 8) & 0xFF) * 100f;
            if (unit > 0 && msr.ReadMsr(0x611, out a, out d))
            {
                double now = sw.Elapsed.TotalSeconds, dt = now - lastTime;
                if (lastTime >= 0 && dt > 0.05) power = dt < 60 ? (float)(unchecked(a - lastEnergy) * unit / dt) : (float?)null;
                lastEnergy = a; lastTime = now;
            }
            dev.Power = power > 0 ? power : null;
            long i, k, u;
            if (GetSystemTimes(out i, out k, out u))
            {
                long total = k + u, dT = total - pTotal, dI = i - pIdle;   // kernel đã gồm idle
                if (pTotal > 0 && dT > 0) load = Math.Max(0, Math.Min(100, 100f * (dT - dI) / dT));
                pTotal = total; pIdle = i;
            }
            dev.Load = load;
            return dev;
        }
        public void Close() { try { msr.Close(); } catch { } }
    }
}

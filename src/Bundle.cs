using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7.2", FrameworkDisplayName = ".NET Framework 4.7.2")]
[assembly: AssemblyTitle("Soléa")]
[assembly: AssemblyProduct("Soléa")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

namespace DoHieuNang
{
    // Mọi thư viện nằm sẵn trong Soléa.exe. DLL nạp thẳng từ bộ nhớ, hai file .exe phụ thì bung ra khi cần.
    static class Bundle
    {
        static readonly Assembly Self = Assembly.GetExecutingAssembly();
        static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        public static void Hook()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string n = new AssemblyName(e.Name).Name;
                lock (Loaded)
                {
                    Assembly a;
                    if (Loaded.TryGetValue(n, out a)) return a;
                    var b = Bytes("lib/" + n + ".dll");
                    if (b != null) Loaded[n] = a = Assembly.Load(b);
                    return a;
                }
            };
        }

        public static byte[] Bytes(string name)
        {
            using (var s = Self.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
            }
        }

        // Luôn so từng byte trước khi chạy: file bị ai sửa thì ghi đè lại bản gốc.
        public static string Extract(string name)
        {
            string dir = Path.Combine(Paths.Data, "bin"), f = Path.Combine(dir, name);
            var b = Bytes("lib/" + name);
            if (b == null) throw new FileNotFoundException("Thiếu " + name + " trong app");
            Directory.CreateDirectory(dir);
            if (!File.Exists(f) || !File.ReadAllBytes(f).SequenceEqual(b)) File.WriteAllBytes(f, b);
            return f;
        }

        // Bản cũ (nằm ở chỗ khác, kể cả khi còn tên DoHieuNang) đang chạy thì tắt nó để bản này thay chỗ.
        public static bool ReplaceOther(Mutex mx)
        {
            bool killed = false; int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("Soléa").Concat(Process.GetProcessesByName("DoHieuNang")))
                using (p)
                {
                    if (p.Id == me) continue;
                    try { if (string.Equals(p.MainModule.FileName, Self.Location, StringComparison.OrdinalIgnoreCase)) return false; } catch { }
                    try { p.Kill(); p.WaitForExit(5000); killed = true; } catch (Exception ex) { Paths.Log("thay bản cũ: " + ex.Message); }
                }
            if (!killed) return false;
            try { return mx.WaitOne(5000); } catch (AbandonedMutexException) { return true; }
        }
    }
}

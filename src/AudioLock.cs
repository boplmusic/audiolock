// AudioLock - lightweight tray app that locks down Windows power, USB and background polling for glitch-free live audio.
// Compiled with .NET Framework 4.x csc.exe (C# 5). No external dependencies.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioLock
{
    static class Program
    {
        // Portable: settings.ini, livemode-state.txt and logs\ live next to AudioLock.exe.
        public static string BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static string LogDir = Path.Combine(BaseDir, "logs");

        [STAThread]
        static int Main(string[] args)
        {
            Directory.CreateDirectory(LogDir);
            // Elevated helper modes (launched via UAC "runas" by the tray app).
            if (args.Length > 0 && args[0].StartsWith("--"))
            {
                return Elevated.Run(args);
            }
            bool created;
            using (Mutex mtx = new Mutex(true, @"Local\AudioLock_SingleInstance", out created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("monitor.log", "UI exception: " + e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("monitor.log", "Unhandled: " + e.ExceptionObject); };
                try { Application.Run(new MainForm(args.Contains("--show"))); }
                catch (Exception ex) { Log.Write("monitor.log", "Fatal: " + ex); return 1; }
            }
            return 0;
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static void Write(string file, string line)
        {
            try
            {
                lock (gate)
                {
                    string p = Path.Combine(Program.LogDir, file);
                    if (File.Exists(p) && new FileInfo(p).Length > 2 * 1024 * 1024)
                    {
                        string old = p + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(p, old);
                    }
                    File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
        public static void Append(string file, string text)
        {
            try { lock (gate) { File.AppendAllText(Path.Combine(Program.LogDir, file), text, Encoding.UTF8); } } catch { }
        }
    }

    // ---------------- Power settings via PowrProf ----------------
    static class Power
    {
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint idx);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint idx);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

        public static readonly Guid UsbSub = new Guid("2a737441-1930-4402-8d77-b2bebba308a3");
        public static readonly Guid UsbSelSuspend = new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

        public static Guid ActiveScheme()
        {
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return Guid.Empty;
            Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
            LocalFree(p);
            return g;
        }

        public static string SchemeName(Guid g)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\" + g.ToString("D")))
                    if (k != null) { string n = k.GetValue("FriendlyName") as string; if (!string.IsNullOrEmpty(n)) { int i = n.LastIndexOf(','); return i >= 0 ? n.Substring(i + 1) : n; } }
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings"))
                { }
            }
            catch { }
            string s = g.ToString("D");
            if (s.StartsWith("381b4222")) return "Balanced";
            if (s.StartsWith("8c5e7fda")) return "High performance";
            if (s.StartsWith("a1841308")) return "Power saver";
            if (s.StartsWith("e9a42b02")) return "Ultimate Performance";
            return s;
        }

        // returns -1 if unknown, 0 disabled, 1 enabled (AC value)
        public static int UsbSelectiveSuspendAC(Guid scheme)
        {
            Guid sub = UsbSub, set = UsbSelSuspend; uint v;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
        public static readonly Guid CpuSub = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid ProcMin = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c");
        public static int MinProcAC(Guid scheme)
        {
            Guid sub = CpuSub, set = ProcMin; uint v;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
        public static int MinProcDC(Guid scheme)
        {
            Guid sub = CpuSub, set = ProcMin; uint v;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
        public static readonly Guid IdleDisable = new Guid("5d76a2ca-e8c0-402f-a133-2158492d58ad"); // IDLEDISABLE (1 = C-states disabled)
        public static readonly Guid PcieSub = new Guid("501a4d13-42af-4429-9fd1-a8218c268e20");
        public static readonly Guid Aspm = new Guid("ee12f906-d277-404b-b6da-e5fa1a576df5");
        public static int ReadAC(Guid scheme, Guid subg, Guid setg)
        {
            Guid sub = subg, set = setg; uint v;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
        public static int IdleDisableAC(Guid scheme) { return ReadAC(scheme, CpuSub, IdleDisable); }
        public static int AspmAC(Guid scheme) { return ReadAC(scheme, PcieSub, Aspm); }
        public static readonly Guid CoreMin = new Guid("0cc5b647-c1df-4637-891a-dec35c318583"); // CPMINCORES
        public static int CoreMinAC(Guid scheme)
        {
            Guid sub = CpuSub, set = CoreMin; uint v;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
        // Default AC core-parking min cores for a scheme (from the scheme's DefaultPowerSchemeValues); -1 if unknown.
        public static int CoreMinACDefault(Guid scheme)
        {
            try
            {
                string path = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00\0cc5b647-c1df-4637-891a-dec35c318583\DefaultPowerSchemeValues\" + scheme.ToString("D");
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(path))
                {
                    if (k != null) { object v = k.GetValue("AcSettingIndex"); if (v != null) return Convert.ToInt32(v); }
                }
                // duplicated/custom schemes: fall back to the High performance default
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00\0cc5b647-c1df-4637-891a-dec35c318583\DefaultPowerSchemeValues\8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"))
                {
                    if (k != null) { object v = k.GetValue("AcSettingIndex"); if (v != null) return Convert.ToInt32(v); }
                }
            }
            catch { }
            return -1;
        }
        public static int UsbSelectiveSuspendDC(Guid scheme)
        {
            Guid sub = UsbSub, set = UsbSelSuspend; uint v;
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out v) != 0) return -1;
            return (int)v;
        }
    }

    // ---------------- Audio endpoints via registry (cheap, read-only) ----------------
    class EndpointInfo
    {
        public string Flow, Id, Name, Device;
        public int State;      // 1 active, 2 disabled, 4 not present, 8 unplugged
        public int Rate;       // Hz, 0 unknown
        public int SysFxDisabled; // -1 unknown, 0 enhancements on, 1 disabled
        public bool Active { get { return State == 1; } }
        public string StateText { get { switch (State & 0xF) { case 1: return "active"; case 2: return "disabled"; case 4: return "not present"; case 8: return "unplugged"; } return "state " + State; } }
    }

    static class AudioDeviceKinds
    {
        // True for endpoint device names that belong to a USB audio interface rather than built-in audio.
        public static bool IsUsbAudioEndpoint(string device)
        {
            if (string.IsNullOrEmpty(device)) return false;
            string d = device.ToLowerInvariant();
            if (d.Contains("usb")) return true;
            if (d.Contains("realtek") || d.Contains("intel") || d.Contains("smart sound") || d.Contains("nvidia") || d.Contains("amd") || d.Contains("high definition audio") || d.Contains("display audio") || d.Contains("bluetooth")) return false;
            return d.Contains("asio") || d.Contains("interface") || d.Contains("audio");
        }
    }

    static class AudioEndpoints
    {
        const string Root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio";
        public static List<EndpointInfo> Read(string flow)
        {
            List<EndpointInfo> list = new List<EndpointInfo>();
            try
            {
                using (RegistryKey r = Registry.LocalMachine.OpenSubKey(Root + "\\" + flow))
                {
                    if (r == null) return list;
                    foreach (string id in r.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = r.OpenSubKey(id))
                            {
                                if (k == null) continue;
                                EndpointInfo e = new EndpointInfo { Flow = flow, Id = id, SysFxDisabled = -1 };
                                object st = k.GetValue("DeviceState");
                                e.State = st == null ? 0 : Convert.ToInt32(st);
                                using (RegistryKey p = k.OpenSubKey("Properties"))
                                {
                                    if (p != null)
                                    {
                                        e.Name = p.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string;
                                        e.Device = p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
                                        byte[] fmt = p.GetValue("{f19f064d-082c-4e27-bc73-6882a1bb8e4c},0") as byte[];
                                        if (fmt != null && fmt.Length >= 20) e.Rate = BitConverter.ToInt32(fmt, 12);
                                    }
                                }
                                using (RegistryKey fx = k.OpenSubKey("FxProperties"))
                                {
                                    if (fx != null)
                                    {
                                        object d = fx.GetValue("{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5");
                                        if (d != null) e.SysFxDisabled = Convert.ToInt32(d) != 0 ? 1 : 0;
                                    }
                                }
                                if (e.Name == null) e.Name = "";
                                if (e.Device == null) e.Device = "";
                                list.Add(e);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return list;
        }
    }

    // ---------------- Event log watching ----------------
    class EvtRecord
    {
        public DateTime Time; public string Log, Provider, Level, Msg; public int Id;
        public bool Relevant, Severe;
        public override string ToString()
        {
            return string.Format("{0:HH:mm:ss} [{1}/{2}] {3} id {4}: {5}", Time, Log, Level, Provider, Id, Msg);
        }
    }

    static class EventWatch
    {
        static readonly string[] Logs = { "System", "Application", "Microsoft-Windows-Audio/Operational" };
        static readonly string[] Keywords = { "soundcraft", "thesycon", "tusbaudio", "vid_05fc", "realtek", "rtkaud", "intelaudio", "smart sound", "usbaudio", "audio", "usbxhci", "usbhub", "audiosrv", "audioendpointbuilder", "audiodg" };
        public static List<EvtRecord> Recent = new List<EvtRecord>();
        static readonly object gate = new object();
        static List<EventLogWatcher> watchers = new List<EventLogWatcher>();
        public static event Action<EvtRecord> OnRelevant;

        public static void Start()
        {
            DateTime since = DateTime.Now.AddHours(-24);
            foreach (string log in Logs)
            {
                try
                {
                    string xpath = "*[System[TimeCreated[timediff(@SystemTime) <= 86400000]]]";
                    EventLogQuery q = new EventLogQuery(log, PathType.LogName, xpath);
                    q.ReverseDirection = true;
                    using (EventLogReader rd = new EventLogReader(q))
                    {
                        int n = 0; EventRecord r;
                        List<EvtRecord> tmp = new List<EvtRecord>();
                        while ((r = rd.ReadEvent()) != null && n < 3000)
                        {
                            n++;
                            EvtRecord e = Convert(log, r); r.Dispose();
                            if (e != null && e.Relevant) tmp.Add(e);
                            if (e != null && e.Time < since) break;
                        }
                        tmp.Reverse();
                        lock (gate) { Recent.AddRange(tmp); }
                    }
                }
                catch (Exception ex) { Log.Write("monitor.log", "Event preload failed for " + log + ": " + ex.Message); }
                try
                {
                    EventLogWatcher w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, "*"));
                    string l = log;
                    w.EventRecordWritten += delegate(object s, EventRecordWrittenEventArgs a)
                    {
                        if (a.EventRecord == null) return;
                        try
                        {
                            EvtRecord e = Convert(l, a.EventRecord);
                            if (e != null && e.Relevant)
                            {
                                lock (gate) { Recent.Add(e); if (Recent.Count > 500) Recent.RemoveAt(0); }
                                Log.Write("events.log", (e.Severe ? "ALERT " : "info  ") + e.ToString());
                                Action<EvtRecord> h = OnRelevant; if (h != null) h(e);
                            }
                        }
                        catch { }
                        finally { a.EventRecord.Dispose(); }
                    };
                    w.Enabled = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { Log.Write("monitor.log", "Event watcher failed for " + log + ": " + ex.Message); }
            }
            lock (gate) { Recent.Sort(delegate(EvtRecord a, EvtRecord b) { return a.Time.CompareTo(b.Time); }); }
        }

        public static void Stop() { foreach (EventLogWatcher w in watchers) { try { w.Enabled = false; w.Dispose(); } catch { } } }

        public static List<EvtRecord> Since(DateTime t)
        {
            lock (gate) { return Recent.Where(e => e.Time >= t).ToList(); }
        }

        static EvtRecord Convert(string log, EventRecord r)
        {
            EvtRecord e = new EvtRecord();
            e.Log = log == "Microsoft-Windows-Audio/Operational" ? "Audio" : log;
            e.Time = r.TimeCreated ?? DateTime.Now;
            e.Provider = r.ProviderName ?? "";
            e.Id = r.Id;
            int lvl = r.Level ?? 4;
            e.Level = lvl == 1 ? "Critical" : lvl == 2 ? "Error" : lvl == 3 ? "Warning" : "Info";
            string msg;
            try { msg = r.FormatDescription() ?? ""; } catch { msg = ""; }
            msg = System.Text.RegularExpressions.Regex.Replace(msg, @"\s+", " ").Trim();
            if (msg.Length == 0)
            {
                try { msg = string.Join(" | ", r.Properties.Select(p => System.Convert.ToString(p.Value)).ToArray()); } catch { }
            }
            if (msg.Length > 300) msg = msg.Substring(0, 300) + "...";
            e.Msg = msg;
            string hay = (e.Provider + " " + msg).ToLowerInvariant();
            bool kw = Keywords.Any(k => hay.Contains(k));
            bool usb = hay.Contains("usb");
            bool warn = lvl <= 3;
            if (log == "Microsoft-Windows-Audio/Operational")
            {
                // Audio state-change spam (id 65) is normal; keep only warnings/errors or USB/Realtek audio device changes.
                e.Relevant = warn || ((hay.Contains("usb") || hay.Contains("realtek")) && (msg.Contains("| 4") || msg.Contains("| 8")));
                e.Severe = warn;
            }
            else
            {
                e.Relevant = (kw || usb) && (warn || hay.Contains("usbaudio") || hay.Contains("usb\\vid"));
                e.Severe = e.Relevant && warn;
                // Kernel-PnP 225 = an app vetoed a removal request; noisy and not an audio fault.
                if (e.Provider == "Microsoft-Windows-Kernel-PnP" && e.Id == 225 && !hay.Contains("usbaudio") && !hay.Contains("usb\\vid")) e.Relevant = false;
            }
            return e;
        }
    }

    // ---------------- Samples ----------------
    class Sample
    {
        public DateTime Time; public float Dpc, Isr, Cpu;
    }


    // ---------------- Tweak settings (settings.ini) ----------------
    static class Settings
    {
        public static string FilePath = Path.Combine(Program.BaseDir, "settings.ini");
        public static readonly string[] Keys = { "highperf", "usbsuspend", "minproc", "priority", "dell", "dellclient", "dellprocs", "awcc", "realtek", "usbpower", "intelaudio", "intelligo", "cstates", "killer", "intelpoll", "razer", "pcie" };
        public static readonly string[] Labels = {
            "Switch to High Performance power plan while Live Mode is on",
            "USB Selective Suspend OFF on AC",
            "Minimum Processor State 100% on AC",
            "High priority for audiodg and Ableton Live",
            "Pause Dell/Alienware telemetry services (SupportAssist, TechHub, Data Vault, SupportAssist Remediation)",
            "Pause Dell client/management services (Alienware Client Management, Digital Delivery, DellInstrumentation)",
            "Close leftover Dell TechHub/SupportAssist background processes (Dell.* sub-agents)",
            "Close Alienware Command Center sub-agents (AWCC.*) - off by default; OCControl fan/thermal service is never touched",
            "Pause Realtek Audio Universal Service (RtkAudioUniversalService) - off by default; Realtek jack effects/control app",
            "Disable USB hub power saving (USB root hubs + external/internal USB hubs)",
            "Pause IntelAudioService (Intel Smart Sound endpoint tracker)",
            "Pause intelliGo Audio Service (IgoAudioService)",
            "Disable CPU C-states (idle sleep) on AC",
            "Stop Killer Networking services",
            "Stop Intel clock & thermal polling (XTU, Dynamic Tuning, IPF)",
            "Stop Razer services (Synapse, Central, Game Manager, THX)",
            "PCIe Link State Power Management OFF on AC" };

        public static bool DefaultOn(string k) { return !(k == "awcc" || k == "realtek"); }

        public static Dictionary<string, bool> Load()
        {
            Dictionary<string, bool> d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in Keys) d[k] = DefaultOn(k);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                        if (d.ContainsKey(k)) d[k] = !(v == "0" || v.Equals("off", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase));
                    }
            }
            catch { }
            return d;
        }
        public static bool Get(string key) { bool v; return Load().TryGetValue(key, out v) ? v : true; }
        public static void Save(Dictionary<string, bool> d)
        {
            try
            {
                List<string> lines = new List<string> { "# AudioLock tweak toggles: 1 = on, 0 = off. Used when Live Mode is turned on." };
                foreach (string k in Keys) lines.Add(k + "=" + (d[k] ? "1" : "0"));
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch { }
        }
    }

    // ---------------- Service helpers ----------------
    static class Svc
    {
        public static readonly string[] Intel = { "IntelAudioService", "IgoAudioService" };

        public static string StartMode(string name)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name))
                {
                    if (k == null) return "missing";
                    object v = k.GetValue("Start");
                    if (v == null) return "?";
                    switch (Convert.ToInt32(v)) { case 2: return "Auto"; case 3: return "Manual"; case 4: return "Disabled"; case 0: return "Boot"; case 1: return "System"; }
                    return v.ToString();
                }
            }
            catch { return "?"; }
        }

        public static string State(string name)
        {
            try { using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name)) { sc.Refresh(); return sc.Status.ToString(); } }
            catch { return "missing"; }
        }

        public static string Describe(string name) { return name + ": " + State(name) + ", startup " + StartMode(name); }
    }

    // ---------------- Elevated helper ----------------
    static class Elevated
    {
        public static string StateFile = Path.Combine(Program.BaseDir, "livemode-state.txt");
        public static string ResultFile = Path.Combine(Program.LogDir, "elevated-result.txt");

        static int RunCmd(string exe, string args, StringBuilder log)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    log.AppendLine("  > " + exe + " " + args + " => exit " + p.ExitCode + (o.Trim().Length > 0 ? " : " + o.Trim().Replace("\r\n", " ") : ""));
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { log.AppendLine("  > " + exe + " " + args + " failed: " + ex.Message); return -1; }
        }

        static Dictionary<string, string> LoadState()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(StateFile))
                foreach (string line in File.ReadAllLines(StateFile))
                { int i = line.IndexOf('='); if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1); }
            return d;
        }
        static void SaveState(Dictionary<string, string> d)
        {
            File.WriteAllLines(StateFile, d.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        // Unix seconds (UTC) of the current OS boot, from the time since boot. Stable across checks within one boot.
        public static long CurrentBootUtc()
        {
            DateTime boot = DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64());
            return (long)Math.Round((boot - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        }

        // Live Mode only survives within the boot it was turned on in (power/USB settings are not kept across reboots).
        static bool StateIsStale(Dictionary<string, string> st, out string why)
        {
            why = "";
            string saved; long sb;
            if (!st.TryGetValue("BOOT_UTC", out saved) || !long.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out sb))
            { why = "no BOOT_UTC recorded"; return true; }
            long cur = CurrentBootUtc();
            if (Math.Abs(cur - sb) > 30) { why = "saved boot " + sb + " != current boot " + cur; return true; }
            return false;
        }

        // Moves a stale state file aside. Never reverts power/USB settings or services.
        static bool ArchiveStaleState(string why)
        {
            try
            {
                string dest = Path.Combine(Program.BaseDir, "livemode-state.stale-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(StateFile, dest);
                Log.Write("monitor.log", "Live Mode state file is stale from a previous boot (" + why + "); archived to " + Path.GetFileName(dest) + " without changing any settings. Live Mode is OFF.");
                return true;
            }
            catch (Exception ex)
            {
                try { File.Delete(StateFile); } catch { }
                Log.Write("monitor.log", "Live Mode state file is stale from a previous boot (" + why + "); could not archive (" + ex.Message + "), removed it. Live Mode is OFF.");
                return false;
            }
        }

        // True only if Live Mode is on in THIS boot. A state file left over from an earlier boot is archived and treated as OFF.
        public static bool IsLiveOn()
        {
            try
            {
                if (!File.Exists(StateFile)) return false;
                Dictionary<string, string> st = LoadState();
                string why;
                if (StateIsStale(st, out why)) { ArchiveStaleState(why); return false; }
                return true;
            }
            catch { return File.Exists(StateFile); }
        }

        static void SetPriority(string procName, StringBuilder log, Dictionary<string, string> state, bool save)
        {
            foreach (Process p in Process.GetProcessesByName(procName))
            {
                try
                {
                    ProcessPriorityClass before = p.PriorityClass;
                    if (save && !state.ContainsKey("prio." + p.Id)) state["prio." + p.Id] = p.ProcessName + "|" + before;
                    if (before != ProcessPriorityClass.High && before != ProcessPriorityClass.RealTime)
                    {
                        p.PriorityClass = ProcessPriorityClass.High;
                        log.AppendLine("  priority " + p.ProcessName + " (pid " + p.Id + ") " + before + " -> High");
                    }
                    else log.AppendLine("  priority " + p.ProcessName + " (pid " + p.Id + ") already " + before);
                }
                catch (Exception ex) { log.AppendLine("  priority " + procName + " (pid " + p.Id + ") failed: " + ex.Message); }
            }
        }


        // Dell/Alienware telemetry services paused while Live Mode is on. Dependents are listed first so they stop first.
        static readonly string[] TelemetryServices = { "DDVCollectorSvcApi", "DDVDataCollector", "DDVRulesProcessor", "SupportAssistAgent", "DellTechHub", "Alienware SupportAssist Remediation" };

        static void StopServices(List<string> names, Dictionary<string, string> st, StringBuilder log, bool first)
        {
            foreach (string name in names)
            {
                try
                {
                    using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                    {
                        sc.Refresh();
                        bool running = sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped && sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending;
                        string key = "svc." + name;
                        if (first && !st.ContainsKey(key)) st[key] = running ? "running" : "stopped";
                        if (!running) { log.AppendLine("  service " + name + " already stopped"); continue; }
                        if (!sc.CanStop) { log.AppendLine("  service " + name + " cannot be stopped"); continue; }
                        sc.Stop();
                        sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                        sc.Refresh();
                        log.AppendLine("  service " + name + " -> " + sc.Status);
                    }
                }
                catch (Exception ex) { log.AppendLine("  service " + name + " stop failed: " + ex.Message); }
            }
        }

        static void RestartStoppedServices(Dictionary<string, string> st, StringBuilder log)
        {
            List<string> all = new List<string>(TelemetryServices);
            all.Add("IgoAudioService"); all.Add("IntelAudioService");
            all.Reverse();
            // also include anything recorded that isn't in the list
            foreach (string k in st.Keys) if (k.StartsWith("svc.") && !all.Contains(k.Substring(4))) all.Add(k.Substring(4));
            foreach (string name in all)
            {
                string was;
                if (!st.TryGetValue("svc." + name, out was) || was != "running") continue;
                string sm = Svc.StartMode(name);
                if (sm == "Disabled") { log.AppendLine("  service " + name + " is set to Disabled; leaving it stopped"); continue; }
                try
                {
                    using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                    {
                        sc.Refresh();
                        if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running) { log.AppendLine("  service " + name + " already running"); continue; }
                        sc.Start();
                        sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                        sc.Refresh();
                        log.AppendLine("  service " + name + " -> " + sc.Status);
                    }
                }
                catch (Exception ex) { log.AppendLine("  service " + name + " start failed: " + ex.Message); }
            }
        }


        // Extra Dell client/management services (not the fan/thermal OCControl service).
        static readonly string[] DellClientServices = { "DellClientManagementService", "DellDigitalDelivery", "DellInstrumentation" };
        static readonly string[] RealtekServices = { "RtkAudioUniversalService" };

        static bool IsDellLeftover(string procName)
        {
            return procName.StartsWith("Dell.", StringComparison.OrdinalIgnoreCase) || procName.StartsWith("DellSupportAssist", StringComparison.OrdinalIgnoreCase);
        }
        static bool IsAwcc(string procName) { return procName.StartsWith("AWCC.", StringComparison.OrdinalIgnoreCase); }

        // Closes leftover Dell/AWCC user processes. Never touches OCControl.Service (Alienware fan/thermal control).
        static void CloseLeftovers(Dictionary<string, string> st, StringBuilder log, bool dell, bool awcc)
        {
            foreach (Process p in Process.GetProcesses())
            {
                string n = p.ProcessName;
                bool hit = (dell && IsDellLeftover(n)) || (awcc && IsAwcc(n));
                if (!hit) continue;
                try
                {
                    string key = "proc." + n;
                    if (!st.ContainsKey(key))
                    {
                        string path = ""; try { path = p.MainModule.FileName; } catch { }
                        st[key] = path;
                    }
                    p.Kill();
                    p.WaitForExit(5000);
                    log.AppendLine("  closed process " + n + " (pid " + p.Id + ")");
                }
                catch (Exception ex) { log.AppendLine("  close process " + n + " failed: " + ex.Message); }
            }
        }

        static void RelaunchLeftovers(Dictionary<string, string> st, StringBuilder log)
        {
            foreach (KeyValuePair<string, string> kv in st.Where(k => k.Key.StartsWith("proc.")).ToList())
            {
                string n = kv.Key.Substring(5);
                if (string.IsNullOrEmpty(kv.Value) || !File.Exists(kv.Value)) { log.AppendLine("  cannot relaunch " + n + " (path unknown)"); continue; }
                if (Process.GetProcessesByName(n).Length > 0) continue;
                try { Process.Start(new ProcessStartInfo(kv.Value) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }); log.AppendLine("  relaunched " + n); }
                catch (Exception ex) { log.AppendLine("  relaunch " + n + " failed: " + ex.Message); }
            }
        }

        // USB hub power saving via root\wmi MSPower_DeviceEnable ("Allow the computer to turn off this device to save power").
        // Device IDs (upper case) of currently present USB root hubs and generic/other USB hubs.
        static HashSet<string> PresentHubIds()
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (System.Management.ManagementObject mo in new System.Management.ManagementObjectSearcher("SELECT DeviceID, Name, Service FROM Win32_PnPEntity").Get())
                {
                    string id = Convert.ToString(mo["DeviceID"]);
                    if (string.IsNullOrEmpty(id) || !id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Convert.ToString(mo["Name"]) ?? "";
                    string svc = Convert.ToString(mo["Service"]) ?? "";
                    if (id.StartsWith("USB\\ROOT_HUB", StringComparison.OrdinalIgnoreCase)
                        || name.IndexOf("hub", StringComparison.OrdinalIgnoreCase) >= 0
                        || svc.Equals("usbhub", StringComparison.OrdinalIgnoreCase) || svc.Equals("usbhub3", StringComparison.OrdinalIgnoreCase)
                        || svc.Equals("iusb3hub", StringComparison.OrdinalIgnoreCase))
                        ids.Add(id.ToUpperInvariant());
                }
            }
            catch { }
            return ids;
        }

        static bool IsTargetHub(string instance, HashSet<string> hubs)
        {
            string u = instance.ToUpperInvariant();
            if (u.StartsWith("USB\\ROOT_HUB") || u.StartsWith("USB\\VID_2109") || u.StartsWith("USB\\VID_0BDA")) return true;
            // MSPower_DeviceEnable instance names are "<device id>_<n>"
            int us = u.LastIndexOf('_');
            string dev = us > 0 ? u.Substring(0, us) : u;
            return hubs.Contains(dev);
        }

        // Hub "Device Parameters" registry values that control hub power saving. Recorded as usbreg.<value>.<device id>.
        static readonly string[] HubRegValues = { "EnhancedPowerManagementEnabled", "SelectiveSuspendEnabled" };

        static void SetHubRegistryPowerSaving(bool enable, Dictionary<string, string> st, StringBuilder log, bool save, HashSet<string> hubs)
        {
            int changed = 0, failed = 0;
            foreach (string id in hubs)
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters", true))
                    {
                        if (k == null) continue;
                        foreach (string vn in HubRegValues)
                        {
                            object cur = k.GetValue(vn);
                            string key = "usbreg." + vn + "." + id;
                            if (save && st != null && !st.ContainsKey(key)) st[key] = cur == null ? "missing" : Convert.ToInt32(cur).ToString();
                            int want = enable ? 1 : 0;
                            if (cur != null && Convert.ToInt32(cur) == want) continue;
                            if (cur == null && enable) continue;
                            k.SetValue(vn, want, RegistryValueKind.DWord);
                            changed++;
                        }
                    }
                }
                catch (Exception ex) { failed++; log.AppendLine("  USB hub registry " + id + " failed: " + ex.Message); }
            }
            log.AppendLine("  USB hub registry power saving (EnhancedPowerManagementEnabled/SelectiveSuspendEnabled) -> " + (enable ? "allowed" : "disabled") + " (" + changed + " values changed, " + failed + " failed)");
        }

        static void RestoreHubRegistryPowerSaving(Dictionary<string, string> st, StringBuilder log)
        {
            int restored = 0;
            foreach (KeyValuePair<string, string> kv in st.Where(k => k.Key.StartsWith("usbreg.", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                string rest = kv.Key.Substring(7);
                int dot = rest.IndexOf('.');
                if (dot <= 0) continue;
                string vn = rest.Substring(0, dot), id = rest.Substring(dot + 1);
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters", true))
                    {
                        if (k == null) continue;
                        if (kv.Value == "missing") { if (k.GetValue(vn) != null) { k.DeleteValue(vn, false); restored++; } }
                        else { int want = int.Parse(kv.Value); object cur = k.GetValue(vn); if (cur == null || Convert.ToInt32(cur) != want) { k.SetValue(vn, want, RegistryValueKind.DWord); restored++; } }
                    }
                }
                catch (Exception ex) { log.AppendLine("  USB hub registry restore " + id + " failed: " + ex.Message); }
            }
            log.AppendLine("  USB hub registry power saving restored (" + restored + " values changed)");
        }

        static void SetUsbHubPowerSaving(bool enable, Dictionary<string, string> st, StringBuilder log, bool save)
        {
            int changed = 0, failed = 0;
            HashSet<string> hubs = PresentHubIds();
            try
            {
                using (System.Management.ManagementObjectSearcher srch = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSPower_DeviceEnable"))
                foreach (System.Management.ManagementObject mo in srch.Get())
                {
                    string inst = Convert.ToString(mo["InstanceName"]);
                    if (!IsTargetHub(inst, hubs)) continue;
                    bool cur = Convert.ToBoolean(mo["Enable"]);
                    string key = "usbpm." + inst;
                    if (save && st != null && !st.ContainsKey(key)) st[key] = cur ? "1" : "0";
                    if (cur == enable) continue;
                    try { mo["Enable"] = enable; mo.Put(); changed++; }
                    catch (Exception ex) { failed++; log.AppendLine("  USB power " + inst + " failed: " + ex.Message); }
                }
            }
            catch (Exception ex) { log.AppendLine("  USB power query failed: " + ex.Message); }
            log.AppendLine("  USB hub power saving -> " + (enable ? "allowed" : "disabled") + " on hubs (" + changed + " changed, " + failed + " failed)");
            SetHubRegistryPowerSaving(enable, st, log, save, hubs);
        }

        static void RestoreUsbHubPowerSaving(Dictionary<string, string> st, StringBuilder log)
        {
            int restored = 0;
            try
            {
                using (System.Management.ManagementObjectSearcher srch = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSPower_DeviceEnable"))
                foreach (System.Management.ManagementObject mo in srch.Get())
                {
                    string inst = Convert.ToString(mo["InstanceName"]);
                    string was;
                    if (!st.TryGetValue("usbpm." + inst, out was)) continue;
                    bool want = was == "1";
                    if (Convert.ToBoolean(mo["Enable"]) == want) continue;
                    try { mo["Enable"] = want; mo.Put(); restored++; } catch (Exception ex) { log.AppendLine("  USB power restore " + inst + " failed: " + ex.Message); }
                }
            }
            catch (Exception ex) { log.AppendLine("  USB power restore failed: " + ex.Message); }
            log.AppendLine("  USB hub power saving restored (" + restored + " changed)");
            if (st.Keys.Any(k => k.StartsWith("usbreg.", StringComparison.OrdinalIgnoreCase))) RestoreHubRegistryPowerSaving(st, log);
        }

        // ---- v2: background polling / vendor bloat services ----
        static readonly string[] KillerServices = { "Killer Network Service", "Killer Analytics Service", "Killer Provider Data Helper Service", "KAPSService", "KNDBWM" };
        static readonly string[] IntelPollServices = { "XTU3SERVICE", "dptftcs", "ipfsvc" };
        static readonly string[] RazerKnownServices = { "Razer Synapse Service", "Razer Game Manager Service", "Razer Central Service", "RzActionSvc", "RazerElevationService", "THXService" };

        // Known Razer services plus any installed service whose Name or DisplayName starts with "Razer". Only installed ones are returned.
        static List<string> RazerServices()
        {
            List<string> found = new List<string>();
            foreach (string k in RazerKnownServices) if (Svc.StartMode(k) != "missing") found.Add(k);
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (root != null)
                        foreach (string n in root.GetSubKeyNames())
                        {
                            string disp = "";
                            try { using (RegistryKey k = root.OpenSubKey(n)) { if (k != null) disp = Convert.ToString(k.GetValue("DisplayName")) ?? ""; } } catch { }
                            if ((n.StartsWith("Razer", StringComparison.OrdinalIgnoreCase) || disp.StartsWith("Razer", StringComparison.OrdinalIgnoreCase))
                                && !found.Contains(n, StringComparer.OrdinalIgnoreCase))
                                found.Add(n);
                        }
                }
            }
            catch { }
            return found;
        }

        static List<string> Installed(IEnumerable<string> names)
        {
            return names.Where(n => Svc.StartMode(n) != "missing").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Stop services, recording whether each was running before (svc.<name>) so Live Mode OFF restarts only those.
        // Not-installed services are skipped silently. An existing record is never overwritten (e.g. re-apply while already stopped).
        static void StopServicesV2(List<string> names, Dictionary<string, string> st, StringBuilder log)
        {
            foreach (string name in names)
            {
                if (Svc.StartMode(name) == "missing") continue;
                try
                {
                    using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                    {
                        sc.Refresh();
                        bool running = sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped && sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending;
                        string key = "svc." + name;
                        if (!st.ContainsKey(key)) st[key] = running ? "running" : "stopped";
                        if (!running) { log.AppendLine("  service " + name + " already stopped"); continue; }
                        try
                        {
                            sc.Stop();
                            sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                        }
                        catch (Exception ex)
                        {
                            // e.g. Stop() refused because dependent services are running: fall back to sc.exe stop
                            log.AppendLine("  service " + name + " Stop() failed (" + ex.Message + "); trying sc.exe stop");
                            RunCmd("sc.exe", "stop \"" + name + "\"", log);
                        }
                        sc.Refresh();
                        log.AppendLine("  service " + name + " -> " + sc.Status);
                    }
                }
                catch (Exception ex) { log.AppendLine("  service " + name + " stop failed: " + ex.Message); }
            }
        }

        static void ApplyV2Tweaks(Dictionary<string, bool> cfg, Dictionary<string, string> st, StringBuilder log, bool first)
        {
            Guid cur = Power.ActiveScheme();
            if (cfg["cstates"])
            {
                if (!st.ContainsKey("prevIdleAC")) { st["prevIdleAC"] = Power.IdleDisableAC(cur).ToString(); st["prevIdleScheme"] = cur.ToString("D"); }
                RunCmd("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR IDLEDISABLE 1", log);
                RunCmd("powercfg", "/setactive SCHEME_CURRENT", log);
                log.AppendLine("  CPU C-states (idle) disabled on AC: IDLEDISABLE=" + Power.IdleDisableAC(Power.ActiveScheme()));
            }
            else log.AppendLine("  CPU C-states tweak is off; unchanged");
            if (cfg["pcie"])
            {
                if (!st.ContainsKey("prevAspmAC")) { st["prevAspmAC"] = Power.AspmAC(cur).ToString(); st["prevAspmDC"] = ""; }
                RunCmd("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PCIEXPRESS ASPM 0", log);
                RunCmd("powercfg", "/setactive SCHEME_CURRENT", log);
                log.AppendLine("  PCIe Link State Power Management on AC: ASPM=" + Power.AspmAC(Power.ActiveScheme()));
            }
            if (cfg["killer"])
            {
                List<string> k = Installed(KillerServices);
                log.AppendLine("  Killer Networking services installed: " + (k.Count > 0 ? string.Join(", ", k.ToArray()) : "none"));
                StopServicesV2(k, st, log);
            }
            if (cfg["intelpoll"])
            {
                List<string> k = Installed(IntelPollServices);
                log.AppendLine("  Intel clock/thermal polling services installed: " + (k.Count > 0 ? string.Join(", ", k.ToArray()) : "none"));
                StopServicesV2(k, st, log);
            }
            if (cfg["razer"])
            {
                List<string> k = RazerServices();
                log.AppendLine("  Razer services installed: " + (k.Count > 0 ? string.Join(", ", k.ToArray()) : "none"));
                StopServicesV2(k, st, log);
            }
        }

        static void RevertV2Tweaks(Dictionary<string, string> st, StringBuilder log)
        {
            Guid cur = Power.ActiveScheme();
            Guid prev = cur;
            string ps;
            if (st.TryGetValue("prevScheme", out ps)) { try { prev = new Guid(ps); } catch { } }
            int idle;
            if (st.ContainsKey("prevIdleAC"))
            {
                idle = 0; // requirement: Live Mode OFF re-enables CPU idle (C-states) on AC
                RunCmd("powercfg", "/setacvalueindex " + prev.ToString("D") + " SUB_PROCESSOR IDLEDISABLE " + idle, log);
                if (cur != prev) RunCmd("powercfg", "/setacvalueindex " + cur.ToString("D") + " SUB_PROCESSOR IDLEDISABLE " + idle, log);
                log.AppendLine("  CPU C-states restored (IDLEDISABLE=" + idle + ")");
            }
            int aspm;
            if (st.ContainsKey("prevAspmAC") && int.TryParse(st["prevAspmAC"], out aspm) && aspm >= 0)
            {
                RunCmd("powercfg", "/setacvalueindex " + prev.ToString("D") + " SUB_PCIEXPRESS ASPM " + aspm, log);
                if (cur != prev) RunCmd("powercfg", "/setacvalueindex " + cur.ToString("D") + " SUB_PCIEXPRESS ASPM " + aspm, log);
                log.AppendLine("  PCIe ASPM restored (" + aspm + ")");
            }
            RunCmd("powercfg", "/setactive " + prev.ToString("D"), log);
        }

        // Merges keys into the existing Live Mode state file (used when fixes are applied while Live Mode is already on).
        static void MergeState(Dictionary<string, string> add)
        {
            if (!File.Exists(StateFile)) return;
            Dictionary<string, string> st = LoadState();
            foreach (KeyValuePair<string, string> kv in add) if (!st.ContainsKey(kv.Key)) st[kv.Key] = kv.Value;
            SaveState(st);
        }

        public static int Run(string[] args)
        {
            StringBuilder log = new StringBuilder();
            string mode = args[0];
            int rc = 0;
            try
            {
                if (mode == "--live-on" || mode == "--live-reapply")
                {
                    bool first = mode == "--live-on";
                    Dictionary<string, string> st = first ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : LoadState();
                    Guid cur = Power.ActiveScheme();
                    if (first)
                    {
                        st["prevScheme"] = cur.ToString("D");
                        st["prevUsbAC"] = Power.UsbSelectiveSuspendAC(cur).ToString();
                        st["prevUsbDC"] = Power.UsbSelectiveSuspendDC(cur).ToString();
                        st["prevMinAC"] = Power.MinProcAC(cur).ToString();
                        st["prevMinDC"] = Power.MinProcDC(cur).ToString();
                        st["prevCoreMinAC"] = Power.CoreMinAC(cur).ToString();
                        st["prevCoreMinScheme"] = cur.ToString("D");
                        st["enabledAt"] = DateTime.Now.ToString("s");
                    }
                    Dictionary<string, bool> cfg = Settings.Load();
                    log.AppendLine("  tweaks: " + string.Join(", ", Settings.Keys.Select(k => k + "=" + (cfg[k] ? "on" : "off")).ToArray()));
                    // Choose a performance plan: existing High performance / Ultimate, else duplicate the hidden High performance scheme.
                    Guid target = Guid.Empty;
                    if (!cfg["highperf"]) log.AppendLine("  High Performance plan tweak is off; keeping " + Power.SchemeName(cur));
                    string list = "";
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo("powercfg", "/list") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                        using (Process p = Process.Start(psi)) { list = p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); }
                    }
                    catch { }
                    foreach (string line in list.Split('\n'))
                    {
                        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(line, @"([0-9a-fA-F-]{36})\s+\((.+)\)");
                        if (!m.Success) continue;
                        string name = m.Groups[2].Value.Trim().ToLowerInvariant();
                        if (name.Contains("ultimate")) { target = new Guid(m.Groups[1].Value); break; }
                        if (name.Contains("high performance") && target == Guid.Empty) target = new Guid(m.Groups[1].Value);
                    }
                    if (target == Guid.Empty && cfg["highperf"])
                    {
                        Guid hp = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                        int dup = RunCmd("powercfg", "-duplicatescheme " + hp.ToString("D"), log);
                        if (dup == 0)
                        {
                            target = hp;
                            // duplicatescheme may create a new GUID; find it by listing again
                            try
                            {
                                ProcessStartInfo psi = new ProcessStartInfo("powercfg", "/list") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                                using (Process p = Process.Start(psi)) { list = p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); }
                                foreach (string line in list.Split('\n'))
                                    if (line.ToLowerInvariant().Contains("high performance"))
                                    { var m = System.Text.RegularExpressions.Regex.Match(line, @"([0-9a-fA-F-]{36})"); if (m.Success) target = new Guid(m.Groups[1].Value); }
                            }
                            catch { }
                        }
                    }
                    if (cfg["highperf"] && target != Guid.Empty && target != cur)
                    {
                        RunCmd("powercfg", "/setactive " + target.ToString("D"), log);
                        cur = Power.ActiveScheme();
                    }
                    else if (cfg["highperf"] && target == Guid.Empty) log.AppendLine("  High performance plan unavailable; keeping " + Power.SchemeName(cur));
                    st["liveScheme"] = cur.ToString("D");
                    if (!first && !st.ContainsKey("liveUsbAC." + cur.ToString("D")))
                    {
                        st["liveUsbAC." + cur.ToString("D")] = Power.UsbSelectiveSuspendAC(cur).ToString();
                    }
                    if (cfg["usbsuspend"])
                    {
                        RunCmd("powercfg", "/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0", log);
                        RunCmd("powercfg", "/setdcvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0", log);
                    }
                    else log.AppendLine("  USB Selective Suspend tweak is off; unchanged");
                    if (cfg["minproc"]) RunCmd("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 100", log);
                    else log.AppendLine("  Minimum processor state tweak is off; unchanged");
                    if (cfg["minproc"])
                    {
                        if (!st.ContainsKey("prevCoreMinAC")) { st["prevCoreMinAC"] = Power.CoreMinAC(cur).ToString(); st["prevCoreMinScheme"] = cur.ToString("D"); }
                        RunCmd("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR CPMINCORES 100", log);
                        log.AppendLine("  CPU core parking disabled on AC (min cores 100%)");
                    }
                    RunCmd("powercfg", "/setactive SCHEME_CURRENT", log);
                    if (cfg["priority"])
                    {
                        SetPriority("audiodg", log, st, true);
                        foreach (Process ap in Process.GetProcesses())
                            if (ap.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase)) SetPriority(ap.ProcessName, log, st, true);
                    }
                    else log.AppendLine("  Priority tweak is off; unchanged");
                    List<string> toStop = new List<string>();
                    if (cfg["dell"]) toStop.AddRange(TelemetryServices);
                    if (cfg["intelaudio"]) toStop.Add("IntelAudioService");
                    if (cfg["intelligo"]) toStop.Add("IgoAudioService");
                    if (cfg["dellclient"]) toStop.AddRange(DellClientServices);
                    if (cfg["realtek"]) toStop.AddRange(RealtekServices);
                    StopServices(toStop, st, log, first);
                    if (cfg["dellprocs"] || cfg["awcc"]) CloseLeftovers(st, log, cfg["dellprocs"], cfg["awcc"]);
                    if (cfg["usbpower"]) SetUsbHubPowerSaving(false, st, log, true);
                    ApplyV2Tweaks(cfg, st, log, first);
                    st["BOOT_UTC"] = CurrentBootUtc().ToString(CultureInfo.InvariantCulture);
                    SaveState(st);
                    cur = Power.ActiveScheme();
                    log.Insert(0, "LIVE MODE " + (first ? "ON" : "REAPPLY") + ": min processor AC=" + Power.MinProcAC(cur) + "%, core parking min cores AC=" + Power.CoreMinAC(cur) + "%, plan " + Power.SchemeName(cur) + ", USB selective suspend AC=" + Power.UsbSelectiveSuspendAC(cur) + ", BOOT_UTC=" + st["BOOT_UTC"] + Environment.NewLine);
                }
                else if (mode == "--live-off")
                {
                    Dictionary<string, string> st = LoadState();
                    string staleWhy;
                    if (File.Exists(StateFile) && StateIsStale(st, out staleWhy))
                    {
                        ArchiveStaleState(staleWhy);
                        log.AppendLine("LIVE MODE OFF skipped: the saved Live Mode state was from a previous boot (" + staleWhy + "). Archived it without reverting any settings.");
                        File.WriteAllText(ResultFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + log.ToString());
                        return 0;
                    }
                    Guid cur = Power.ActiveScheme();
                    if (st.ContainsKey("prevScheme"))
                    {
                        Guid prev = new Guid(st["prevScheme"]);
                        // restore USB selective suspend on the live-mode plan and on the previous plan
                        int ac, dc;
                        if (int.TryParse(st.ContainsKey("prevUsbAC") ? st["prevUsbAC"] : "-1", out ac) && ac >= 0)
                            RunCmd("powercfg", "/setacvalueindex " + cur.ToString("D") + " 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 " + ac, log);
                        if (int.TryParse(st.ContainsKey("prevUsbDC") ? st["prevUsbDC"] : "-1", out dc) && dc >= 0)
                            RunCmd("powercfg", "/setdcvalueindex " + cur.ToString("D") + " 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 " + dc, log);
                        if (prev != cur)
                        {
                            if (ac >= 0) RunCmd("powercfg", "/setacvalueindex " + prev.ToString("D") + " 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 " + ac, log);
                            if (dc >= 0) RunCmd("powercfg", "/setdcvalueindex " + prev.ToString("D") + " 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 " + dc, log);
                            RunCmd("powercfg", "/setactive " + prev.ToString("D"), log);
                        }
                        else RunCmd("powercfg", "/setactive SCHEME_CURRENT", log);
                        int mac, mdc;
                        if (int.TryParse(st.ContainsKey("prevMinAC") ? st["prevMinAC"] : "-1", out mac) && mac >= 0)
                        {
                            RunCmd("powercfg", "/setacvalueindex " + prev.ToString("D") + " SUB_PROCESSOR PROCTHROTTLEMIN " + mac, log);
                            if (cur != prev) RunCmd("powercfg", "/setacvalueindex " + cur.ToString("D") + " SUB_PROCESSOR PROCTHROTTLEMIN " + mac, log);
                        }
                        if (int.TryParse(st.ContainsKey("prevMinDC") ? st["prevMinDC"] : "-1", out mdc) && mdc >= 0)
                            RunCmd("powercfg", "/setdcvalueindex " + prev.ToString("D") + " SUB_PROCESSOR PROCTHROTTLEMIN " + mdc, log);
                        int cm;
                        if (!(int.TryParse(st.ContainsKey("prevCoreMinAC") ? st["prevCoreMinAC"] : "-1", out cm) && cm >= 0))
                        {
                            Guid cs = prev;
                            string psc; Guid parsed;
                            if (st.TryGetValue("prevCoreMinScheme", out psc) && Guid.TryParse(psc, out parsed)) cs = parsed;
                            cm = Power.CoreMinACDefault(cs);
                            log.AppendLine("  previous core parking min cores not saved; using scheme default " + cm);
                        }
                        if (cm >= 0)
                        {
                            RunCmd("powercfg", "/setacvalueindex " + prev.ToString("D") + " SUB_PROCESSOR CPMINCORES " + cm, log);
                            if (cur != prev) RunCmd("powercfg", "/setacvalueindex " + cur.ToString("D") + " SUB_PROCESSOR CPMINCORES " + cm, log);
                        }
                        RunCmd("powercfg", "/setactive " + prev.ToString("D"), log);
                    }
                    RevertV2Tweaks(st, log);
                    RestartStoppedServices(st, log);
                    RelaunchLeftovers(st, log);
                    if (st.Keys.Any(k => k.StartsWith("usbpm."))) RestoreUsbHubPowerSaving(st, log);
                    foreach (KeyValuePair<string, string> kv in st.Where(k => k.Key.StartsWith("prio.")).ToList())
                    {
                        int pid; if (!int.TryParse(kv.Key.Substring(5), out pid)) continue;
                        string[] parts = kv.Value.Split('|');
                        try
                        {
                            Process p = Process.GetProcessById(pid);
                            if (p.ProcessName == parts[0])
                            {
                                p.PriorityClass = (ProcessPriorityClass)Enum.Parse(typeof(ProcessPriorityClass), parts[1]);
                                log.AppendLine("  restored priority " + p.ProcessName + " (pid " + pid + ") -> " + parts[1]);
                            }
                        }
                        catch { }
                    }
                    try { if (File.Exists(StateFile)) File.Delete(StateFile); } catch { }
                    Guid now = Power.ActiveScheme();
                    log.Insert(0, "LIVE MODE OFF: plan " + Power.SchemeName(now) + ", USB selective suspend AC=" + Power.UsbSelectiveSuspendAC(now) + ", core parking min cores AC=" + Power.CoreMinAC(now) + "%" + Environment.NewLine);
                }
                else if (mode == "--intel-disable" || mode == "--intel-enable")
                {
                    bool disable = mode == "--intel-disable";
                    log.AppendLine(disable ? "DISABLE IntelAudioService + intelliGo (IgoAudioService)" : "RE-ENABLE IntelAudioService + intelliGo (IgoAudioService)");
                    foreach (string name in Svc.Intel)
                    {
                        log.AppendLine("  before " + Svc.Describe(name));
                        if (disable)
                        {
                            try
                            {
                                using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                                {
                                    sc.Refresh();
                                    if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped && sc.CanStop)
                                    { sc.Stop(); sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)); }
                                }
                            }
                            catch (Exception ex) { log.AppendLine("  stop " + name + " failed: " + ex.Message); }
                            RunCmd("sc.exe", "config \"" + name + "\" start= disabled", log);
                        }
                        else
                        {
                            RunCmd("sc.exe", "config \"" + name + "\" start= auto", log);
                            try
                            {
                                using (System.ServiceProcess.ServiceController sc = new System.ServiceProcess.ServiceController(name))
                                {
                                    sc.Refresh();
                                    if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Running)
                                    { sc.Start(); sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(20)); }
                                }
                            }
                            catch (Exception ex) { log.AppendLine("  start " + name + " failed: " + ex.Message); }
                        }
                        log.AppendLine("  after  " + Svc.Describe(name));
                    }
                    if (disable)
                    {
                        // intelliGo also runs helper processes named iGoSwServer; report if any are still running.
                        Process[] ig = Process.GetProcessesByName("iGoSwServer");
                        log.AppendLine("  iGoSwServer processes still running: " + ig.Length);
                    }
                }
                else if (mode == "--apply-extra")
                {
                    Dictionary<string, bool> cfg = Settings.Load();
                    Dictionary<string, string> rec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    log.AppendLine("APPLY EXTRA FIXES (tweaks: " + string.Join(", ", Settings.Keys.Select(k => k + "=" + (cfg[k] ? "on" : "off")).ToArray()) + ")");
                    List<string> toStop = new List<string>();
                    if (cfg["dellclient"]) toStop.AddRange(DellClientServices);
                    if (cfg["realtek"]) toStop.AddRange(RealtekServices);
                    StopServices(toStop, rec, log, true);
                    if (cfg["dellprocs"] || cfg["awcc"]) CloseLeftovers(rec, log, cfg["dellprocs"], cfg["awcc"]);
                    if (cfg["usbpower"]) SetUsbHubPowerSaving(false, rec, log, true);
                    MergeState(rec);
                    log.AppendLine("  recorded for Live Mode restore: " + (File.Exists(StateFile) ? string.Join(", ", rec.Keys.ToArray()) : "(Live Mode not on, nothing recorded)"));
                }
                else if (mode == "--restart-audio")
                {
                    log.AppendLine("RESTART WINDOWS AUDIO");
                    RunCmd("net", "stop Audiosrv /y", log);
                    RunCmd("net", "stop AudioEndpointBuilder /y", log);
                    RunCmd("net", "start AudioEndpointBuilder", log);
                    RunCmd("net", "start Audiosrv", log);
                }
                else if (mode == "--boost-priorities")
                {
                    Dictionary<string, string> st = LoadState();
                    SetPriority("audiodg", log, st, true);
                    foreach (Process p in Process.GetProcesses()) { if (p.ProcessName.StartsWith("Ableton Live")) { SetPriority(p.ProcessName, log, st, true); } }
                    SaveState(st);
                    log.Insert(0, "BOOST PRIORITIES" + Environment.NewLine);
                }
                else rc = 2;
            }
            catch (Exception ex) { log.AppendLine("ERROR: " + ex); rc = 1; }
            try { File.WriteAllText(ResultFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + log.ToString()); } catch { }
            Log.Append("monitor.log", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [elevated] " + log.ToString().Replace("\r\n", Environment.NewLine + "    ") + Environment.NewLine);
            return rc;
        }
    }


    // ---------------- Audio sessions (Core Audio COM) ----------------
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ep);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice dev);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit)]
    struct PROPVARIANT { [FieldOffset(0)] public short vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr p2; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int c);
        [PreserveSig] int GetAt(int i, out PROPERTYKEY k);
        [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr g, int f, out IntPtr c);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr g, int f, out IntPtr v);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string n);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo {}

    static class AudioSessions
    {
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
        static void Rel(object o) { if (o != null && Marshal.IsComObject(o)) { try { Marshal.ReleaseComObject(o); } catch { } } }

        static string FriendlyName(IMMDevice d)
        {
            IPropertyStore ps = null;
            try
            {
                if (d.OpenPropertyStore(0, out ps) != 0 || ps == null) return "?";
                PROPERTYKEY k = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                PROPVARIANT v;
                if (ps.GetValue(ref k, out v) != 0) return "?";
                string name = v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : "?";
                PropVariantClear(ref v);
                return name;
            }
            catch { return "?"; }
            finally { Rel(ps); }
        }

        static string ProcName(uint pid)
        {
            if (pid == 0) return "(system)";
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return "pid " + pid; }
        }

        // Returns formatted lines: App | Direction | Endpoint (sound card) | State
        public static List<string[]> Query(out string error)
        {
            error = null;
            List<string[]> rows = new List<string[]>();
            IMMDeviceEnumerator en = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                for (int flow = 0; flow <= 1; flow++)
                {
                    IMMDeviceCollection col = null;
                    try
                    {
                        if (en.EnumAudioEndpoints(flow, 1, out col) != 0 || col == null) continue;
                        uint n; col.GetCount(out n);
                        for (uint i = 0; i < n; i++)
                        {
                            IMMDevice dev = null; object mgrObj = null; IAudioSessionEnumerator se = null;
                            try
                            {
                                if (col.Item(i, out dev) != 0 || dev == null) continue;
                                string epName = FriendlyName(dev);
                                Guid iid = typeof(IAudioSessionManager2).GUID;
                                if (dev.Activate(ref iid, 23, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) continue;
                                IAudioSessionManager2 mgr = (IAudioSessionManager2)mgrObj;
                                if (mgr.GetSessionEnumerator(out se) != 0 || se == null) continue;
                                int cnt; se.GetCount(out cnt);
                                for (int j = 0; j < cnt; j++)
                                {
                                    object so = null;
                                    try
                                    {
                                        if (se.GetSession(j, out so) != 0 || so == null) continue;
                                        IAudioSessionControl2 sc = so as IAudioSessionControl2;
                                        if (sc == null) continue;
                                        int st; sc.GetState(out st);
                                        if (st == 2) continue; // expired
                                        uint pid; sc.GetProcessId(out pid);
                                        string app = ProcName(pid);
                                        if (sc.IsSystemSoundsSession() == 0) app = "Windows system sounds";
                                        rows.Add(new string[] { app + (pid != 0 ? " (" + pid + ")" : ""), flow == 0 ? "Playback" : "Capture", epName, st == 1 ? "Active" : "Idle" });
                                    }
                                    catch { }
                                    finally { Rel(so); }
                                }
                            }
                            catch { }
                            finally { Rel(se); Rel(mgrObj); Rel(dev); }
                        }
                    }
                    finally { Rel(col); }
                }
            }
            catch (Exception ex) { error = ex.Message; }
            finally { Rel(en); }

            // ASIO apps bypass WASAPI sessions, so add them explicitly.
            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    if (p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase))
                        rows.Add(new string[] { p.ProcessName + " (" + p.Id + ")", "ASIO in/out", "ASIO driver (ASIO bypasses WASAPI)", "Running" });
                }
            }
            catch { }
            rows.Sort(delegate(string[] a, string[] b) { int ra = a[3] == "Active" || a[3] == "Running" ? 0 : 1, rb = b[3] == "Active" || b[3] == "Running" ? 0 : 1; if (ra != rb) return ra - rb; int c = string.Compare(a[2], b[2], StringComparison.OrdinalIgnoreCase); if (c == 0) c = string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase); return c; });
            return rows;
        }

        public static string Format(List<string[]> rows, string error)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format("  {0,-34} {1,-12} {2,-8} {3}", "App (pid)", "Direction", "State", "Sound card / endpoint"));
            foreach (string[] r in rows) sb.AppendLine(string.Format("  {0,-34} {1,-12} {2,-8} {3}", Trunc(r[0], 34), r[1], r[3], r[2]));
            if (rows.Count == 0) sb.AppendLine("  (no audio sessions)");
            if (error != null) sb.AppendLine("  session query error: " + error);
            return sb.ToString().TrimEnd();
        }
        static string Trunc(string s, int n) { return s.Length > n ? s.Substring(0, n - 1) + "~" : s; }
    }

    // ---------------- Main window + tray ----------------
    class DarkTabControl : TabControl
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x000F || m.Msg == 0x0014) // WM_PAINT / WM_ERASEBKGND: paint the strip behind the tab headers dark
            {
                try
                {
                    using (Graphics g = Graphics.FromHwnd(Handle))
                    using (Brush b = new SolidBrush(Color.FromArgb(24, 28, 36)))
                    using (Brush card = new SolidBrush(Color.FromArgb(38, 44, 58)))
                    {
                        if (TabCount == 0) { g.FillRectangle(b, 0, 0, Width, 40); return; }
                        Rectangle r0 = GetTabRect(0), rl = GetTabRect(TabCount - 1);
                        g.FillRectangle(b, 0, 0, Width, r0.Top);
                        g.FillRectangle(b, rl.Right, r0.Top, Width - rl.Right, r0.Bottom - r0.Top + 3);
                        g.FillRectangle(b, 0, r0.Top, r0.Left, r0.Bottom - r0.Top + 3);
                        for (int i = 0; i < TabCount - 1; i++)
                        {
                            Rectangle a = GetTabRect(i), c = GetTabRect(i + 1);
                            if (c.Left > a.Right) g.FillRectangle(b, a.Right, r0.Top, c.Left - a.Right, r0.Bottom - r0.Top + 3);
                        }
                        g.FillRectangle(b, 0, r0.Bottom, Width, 3);
                    }
                }
                catch { }
            }
        }
    }

    class MainForm : Form
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        const int WM_HOTKEY = 0x0312;
        const int HOTKEY_ID = 0x4D21;

        NotifyIcon tray;
        System.Windows.Forms.Timer tick;
        Label lblStatus, lblMetrics, lblPeaks, lblPower, lblDevices, lblProcs, lblLive, lblHogs, lblNote;
        Button btnLive;
        GroupBox grpTweaks;
        Label lblLiveBadge;
        Panel pagesHost;
        Panel[] pages;
        Button[] tabBtns;
        int tabIndex;
        TextBox txtMonitor;
        ToolTip tips = new ToolTip { AutoPopDelay = 12000, InitialDelay = 400 };
        static readonly Color CBg = Color.FromArgb(24, 28, 36);
        static readonly Color CPanel = Color.FromArgb(31, 36, 48);
        static readonly Color CCard = Color.FromArgb(38, 44, 58);
        static readonly Color CText = Color.FromArgb(232, 236, 243);
        static readonly Color CMuted = Color.FromArgb(160, 170, 188);
        static readonly Color CGreen = Color.FromArgb(34, 160, 90);
        static readonly Color CAccent = Color.FromArgb(58, 110, 190);
        Label lblIntel;
        Button btnIntel;
        Dictionary<string, CheckBox> tweakBoxes = new Dictionary<string, CheckBox>();
        bool intelDisabled;
        TextBox txtEvents;
        TextBox txtSessions;
        List<string[]> sessionRows = new List<string[]>();
        string sessionError;
        DateTime sessionsAt = DateTime.MinValue;
        CheckBox chkTop;

        PerformanceCounter pcDpc, pcIsr, pcCpu;
        List<Sample> ring = new List<Sample>();
        int tickCount = 0;
        DateTime started = DateTime.Now;

        // cached slow checks
        Guid scheme; string schemeName = "?"; int usbAc = -1, usbDc = -1; int minProcAc = -1;
        bool soundcraftPresent, realtekPresent, streamMixActive;
        string soundcraftText = "?", realtekText = "?", streamText = "?";
        int soundcraftRate, realtekRate;
        List<string> hogs = new List<string>();
        string procText = "";
        bool abletonRunning, streamlabsRunning, audiodgRunning;
        DateTime lastSevereEvent = DateTime.MinValue;
        DateTime lastMark = DateTime.MinValue;
        DateTime redUntil = DateTime.MinValue;
        string redReason = "";
        int sustainedHigh = 0;
        bool hotkeyOk = false;
        string lastStatus = "";
        Dictionary<int, TimeSpan> prevProcCpu = new Dictionary<int, TimeSpan>();
        DateTime prevProcTime = DateTime.MinValue;
        List<string> topProcs = new List<string>();
        bool liveOn;
        bool exitRequested = false;

        static readonly string[] HogPatterns = { "SupportAssist", "Dell.TechHub", "DellTechHub", "Dell.CoreServices", "Dell.Remediation", "Dell.Update", "Dell.UCA", "AWCC", "Alienware", "RtkAudUService", "Nahimic", "WavesSysSvc", "WavesAudioService", "MaxxAudio", "IntelAudioService", "IAStorDataMgrSvc", "Adobe Desktop Service", "OneDrive" };

        public MainForm(bool show)
        {
            liveOn = Elevated.IsLiveOn();
            Text = "AudioLock";
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(820, 720);
            MinimumSize = new Size(640, 520);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;

            BackColor = CBg; ForeColor = CText;
            ClientSize = new Size(940, 760);
            MinimumSize = new Size(760, 600);
            Text = "AudioLock";

            // ---------- hero bar ----------
            Panel hero = new Panel { Dock = DockStyle.Top, Height = 104, BackColor = CPanel, Padding = new Padding(16, 12, 16, 12) };
            lblLiveBadge = new Label { AutoSize = false, Size = new Size(210, 76), Location = new Point(16, 14), TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI Semibold", 16f, FontStyle.Bold), Text = "LIVE MODE: OFF", BackColor = CCard, ForeColor = CMuted };
            btnLive = new Button { Text = "Turn Live Mode ON", Size = new Size(210, 76), Location = new Point(238, 14), FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI Semibold", 12f, FontStyle.Bold), BackColor = CGreen, ForeColor = Color.White, Cursor = Cursors.Hand };
            btnLive.FlatAppearance.BorderSize = 0;
            btnLive.Click += delegate { ToggleLiveMode(); };
            Button btnMark = HeroButton("Mark Crackle\n(Ctrl+Alt+M)", new Point(464, 14), 170);
            btnMark.Click += delegate { MarkCrackle("button"); };
            Button btnLogs = HeroButton("Open Logs", new Point(646, 14), 130);
            btnLogs.Click += delegate { try { Process.Start("explorer.exe", "\"" + Program.LogDir + "\""); } catch { } };
            chkTop = new CheckBox { Text = "Always on top", AutoSize = true, Location = new Point(790, 42), ForeColor = CMuted, BackColor = CPanel };
            chkTop.CheckedChanged += delegate { TopMost = chkTop.Checked; };
            hero.Controls.Add(lblLiveBadge); hero.Controls.Add(btnLive); hero.Controls.Add(btnMark); hero.Controls.Add(btnLogs); hero.Controls.Add(chkTop);
            hero.Resize += delegate { chkTop.Left = Math.Max(790, hero.Width - chkTop.Width - 20); };

            lblLive = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 0, 0), BackColor = CPanel, ForeColor = CMuted, Text = "Ready.", AutoEllipsis = true };

            Panel tabBar = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = CBg };
            pagesHost = new Panel { Dock = DockStyle.Fill, BackColor = CBg };
            pages = new Panel[3];
            tabBtns = new Button[3];
            string[] tabNames = { "Live Mode", "Audio Sessions", "Activity Log" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                pages[i] = new Panel { Dock = DockStyle.Fill, BackColor = CBg, Padding = new Padding(12), Visible = i == 0, AutoScroll = i == 0 };
                pagesHost.Controls.Add(pages[i]);
                Button tb = new Button { Text = tabNames[i], Size = new Size(150, 34), Location = new Point(12 + i * 154, 6), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 10f), Cursor = Cursors.Hand, BackColor = CPanel, ForeColor = CMuted };
                tb.FlatAppearance.BorderSize = 0;
                tb.Click += delegate { SelectTab(idx); };
                tabBtns[i] = tb;
                tabBar.Controls.Add(tb);
            }
            Panel tabLive = pages[0], tabSess = pages[1], tabLog = pages[2];
            Controls.Add(pagesHost);
            Controls.Add(tabBar);
            Controls.Add(hero);
            Controls.Add(lblLive);
            pagesHost.BringToFront();
            SelectTab(0);

            // ---------- Live Mode tab ----------
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = CBg };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tabLive.Controls.Add(t);

            lblStatus = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold), Text = "Starting...", Margin = new Padding(4, 4, 4, 6) };
            lblMetrics = Mono(); lblPeaks = Mono(); lblPower = Mono(); lblDevices = Mono(); lblProcs = Mono(); lblHogs = Mono();
            lblNote = new Label { AutoSize = true, MaximumSize = new Size(860, 0), ForeColor = CMuted, Margin = new Padding(4, 4, 4, 4),
                Text = "Tip: if crackles keep coming back, raise Ableton's buffer from 128 to 256 samples and keep the laptop on AC power. Press Mark Crackle (Ctrl+Alt+M) whenever you hear a pop; the snapshot is saved to logs\\crackle-events.log." };
            txtSessions = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = CCard, ForeColor = CText, BorderStyle = BorderStyle.None };
            txtEvents = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = CCard, ForeColor = CText, BorderStyle = BorderStyle.None };

            Panel statusCard = Card("System status");
            FlowLayoutPanel sf = CardFlow(statusCard);
            sf.Controls.Add(lblStatus); sf.Controls.Add(lblMetrics); sf.Controls.Add(lblPeaks);
            sf.Controls.Add(lblPower); sf.Controls.Add(lblDevices); sf.Controls.Add(lblProcs);
            t.Controls.Add(statusCard);

            Label hint = new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(6, 10, 4, 2),
                Text = "Live Mode options - tick what Live Mode should do. Saved automatically to settings.ini. Changes apply the next time Live Mode is turned on." };
            t.Controls.Add(hint);

            Dictionary<string, bool> cfg0 = Settings.Load();
            TableLayoutPanel cards = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, BackColor = CBg, Margin = new Padding(0) };
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cards.Controls.Add(ToggleCard("CPU & Power", cfg0, new string[] { "highperf", "minproc", "cstates", "priority" }), 0, 0);
            cards.Controls.Add(ToggleCard("USB & PCIe", cfg0, new string[] { "usbsuspend", "usbpower", "pcie" }), 1, 0);
            cards.Controls.Add(ToggleCard("Background Polling & Bloat", cfg0, new string[] { "killer", "intelpoll", "dell", "dellclient", "dellprocs", "razer", "awcc" }), 0, 1);
            cards.Controls.Add(ToggleCard("Audio Enhancers & Services", cfg0, new string[] { "intelaudio", "intelligo", "realtek" }), 1, 1);
            t.Controls.Add(cards);

            Panel tools = Card("Tools");
            FlowLayoutPanel tf2 = CardFlow(tools);
            FlowLayoutPanel b2 = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            Button btnRestart = ToolButton("Restart Windows Audio (briefly cuts sound)");
            btnRestart.Click += delegate { RestartAudio(); };
            Button btnSound = ToolButton("Sound Settings (48 kHz / enhancements)");
            btnSound.Click += delegate { try { Process.Start("control.exe", "mmsys.cpl"); } catch (Exception ex) { Note("Could not open sound settings: " + ex.Message); } };
            b2.Controls.Add(btnRestart); b2.Controls.Add(btnSound);
            tf2.Controls.Add(b2);
            FlowLayoutPanel ir = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
            lblIntel = new Label { AutoSize = true, Font = new Font("Consolas", 9f), ForeColor = CText, Padding = new Padding(0, 8, 8, 0) };
            btnIntel = ToolButton("Disable IntelAudio & intelliGo");
            btnIntel.Click += delegate { ToggleIntel(); };
            ir.Controls.Add(lblIntel); ir.Controls.Add(btnIntel);
            tf2.Controls.Add(ir);
            tf2.Controls.Add(lblHogs);
            tf2.Controls.Add(lblNote);
            t.Controls.Add(tools);
            grpTweaks = null;

            // ---------- Audio Sessions tab ----------
            tabSess.Controls.Add(txtSessions);
            tabSess.Controls.Add(new Label { Dock = DockStyle.Top, Height = 28, ForeColor = CMuted, Text = "Apps using each sound card (WASAPI sessions + ASIO apps), refreshed every ~4.5 s while this window is open." });

            // ---------- Activity Log tab ----------
            txtMonitor = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = CCard, ForeColor = CText, BorderStyle = BorderStyle.None };
            SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = CBg, SplitterWidth = 8 };
            split.Panel1.Controls.Add(txtEvents);
            split.Panel1.Controls.Add(new Label { Dock = DockStyle.Top, Height = 26, ForeColor = CMuted, Text = "Recent relevant Windows events (last 24 h)" });
            split.Panel2.Controls.Add(txtMonitor);
            split.Panel2.Controls.Add(new Label { Dock = DockStyle.Top, Height = 26, ForeColor = CMuted, Text = "AudioLock activity (logs\\monitor.log)" });
            tabLog.Controls.Add(split);

            split.HandleCreated += delegate { try { split.SplitterDistance = Math.Max(80, split.Height / 2); } catch { } };

            tray = new NotifyIcon { Visible = true, Text = "AudioLock" };
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open AudioLock", null, delegate { ShowWindow(); });
            menu.Items.Add("Mark Crackle (Ctrl+Alt+M)", null, delegate { MarkCrackle("tray"); });
            ToolStripMenuItem liveItem = new ToolStripMenuItem("Live Mode");
            liveItem.Click += delegate { ToggleLiveMode(); };
            menu.Items.Add(liveItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Restart Windows Audio (briefly cuts sound)", null, delegate { RestartAudio(); });
            menu.Items.Add("Sound Settings", null, delegate { try { Process.Start("control.exe", "mmsys.cpl"); } catch { } });
            menu.Items.Add("Open Logs Folder", null, delegate { try { Process.Start("explorer.exe", "\"" + Program.LogDir + "\""); } catch { } });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { exitRequested = true; Close(); });
            menu.Opening += delegate { liveItem.Checked = liveOn; liveItem.Text = liveOn ? "Live Mode (on) - click to turn off" : "Live Mode (off) - click to turn on"; };
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };
            SetTrayIcon(Color.Gray);

            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!exitRequested && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
            Shown += delegate
            {
                hotkeyOk = RegisterHotKey(Handle, HOTKEY_ID, 0x0002 | 0x0001 | 0x4000, (uint)Keys.M);
                if (!hotkeyOk) hotkeyOk = RegisterHotKey(Handle, HOTKEY_ID, 0x0002 | 0x0001, (uint)Keys.M);
                Log.Write("monitor.log", "Started. Hotkey Ctrl+Alt+M " + (hotkeyOk ? "registered" : "NOT registered (in use by another app)") + ". Live Mode " + (liveOn ? "on (state file present, this boot)" : "off"));
                try
                {
                    pcDpc = new PerformanceCounter("Processor Information", "% DPC Time", "_Total", true);
                    pcIsr = new PerformanceCounter("Processor Information", "% Interrupt Time", "_Total", true);
                    pcCpu = new PerformanceCounter("Processor Information", "% Processor Time", "_Total", true);
                    pcDpc.NextValue(); pcIsr.NextValue(); pcCpu.NextValue();
                }
                catch (Exception ex) { Log.Write("monitor.log", "Performance counters unavailable: " + ex.Message); }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    EventWatch.OnRelevant += OnEvent;
                    EventWatch.Start();
                    try { BeginInvoke((Action)RefreshEvents); } catch { }
                });
                SlowChecks();
                tick = new System.Windows.Forms.Timer { Interval = 1500 };
                tick.Tick += delegate { OnTick(); };
                tick.Start();
                if (show) ShowWindow();
            };
            UpdateLiveBadge();
            startHidden = !show;
        }


        Button HeroButton(string text, Point loc, int w)
        {
            Button b = new Button { Text = text, Size = new Size(w, 76), Location = loc, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 10f), BackColor = CCard, ForeColor = CText, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            return b;
        }
        Button ToolButton(string text)
        {
            Button b = new Button { Text = text, AutoSize = true, Padding = new Padding(8, 4, 8, 4), FlatStyle = FlatStyle.Flat, BackColor = CCard, ForeColor = CText, Cursor = Cursors.Hand, Margin = new Padding(3, 3, 6, 3) };
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 80, 100);
            return b;
        }
        Panel Card(string title)
        {
            cardTitle = title;
            Panel p = new Panel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = CPanel, Padding = new Padding(12, 8, 12, 10), Margin = new Padding(4, 4, 4, 6), Dock = DockStyle.Top, MinimumSize = new Size(200, 0) };
            return p;
        }
        FlowLayoutPanel CardFlow(Panel card)
        {
            FlowLayoutPanel f = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Top, BackColor = CPanel };
            string title = cardTitle;
            f.Controls.Add(new Label { AutoSize = true, Text = title.Replace("&", "&&"), Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 180, 255), Margin = new Padding(2, 0, 2, 6) });
            card.Controls.Add(f);
            return f;
        }
        string cardTitle = "";
        static readonly Dictionary<string, string[]> Short = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) {
            { "highperf", new string[] { "High performance power plan", "Switches Windows to the High performance plan while Live Mode is on." } },
            { "minproc", new string[] { "Keep CPU at full speed (min 100%, no core parking)", "Minimum processor state 100% and core parking off (CPMINCORES 100) on AC." } },
            { "cstates", new string[] { "Disable CPU C-states (idle sleep) on AC", "Stops the CPU dropping into low-power idle between USB audio packets." } },
            { "priority", new string[] { "High priority for audiodg and Ableton Live", "Gives Windows audio and Ableton more CPU scheduling priority." } },
            { "usbsuspend", new string[] { "USB Selective Suspend OFF", "Prevents Windows from suspending USB devices to save power." } },
            { "usbpower", new string[] { "USB hub power saving OFF", "Turns off 'allow the computer to turn off this device' on USB root hubs and hubs." } },
            { "pcie", new string[] { "PCIe Link State Power Management OFF", "Stops the PCIe bus from entering low-power link states." } },
            { "killer", new string[] { "Stop Killer Networking services", "Pauses Killer bandwidth/analytics/AP services. Wi-Fi and Ethernet keep working." } },
            { "intelpoll", new string[] { "Stop Intel clock & thermal polling", "Pauses XTU (XTU3SERVICE), Dynamic Tuning (dptftcs) and IPF (ipfsvc)." } },
            { "dell", new string[] { "Pause Dell / Alienware telemetry services", "SupportAssist, TechHub, Data Vault, SupportAssist Remediation." } },
            { "dellclient", new string[] { "Pause Dell client / management services", "Alienware Client Management, Digital Delivery, DellInstrumentation." } },
            { "dellprocs", new string[] { "Close leftover Dell background processes", "Dell TechHub / SupportAssist sub-agents left running in the background." } },
            { "razer", new string[] { "Stop Razer services", "Razer Synapse, Central, Game Manager, THX and other Razer services (skipped if not installed)." } },
            { "awcc", new string[] { "Close Alienware Command Center sub-agents", "Off by default. Fan/thermal control (OCControl) is never touched." } },
            { "intelaudio", new string[] { "Pause IntelAudioService", "Intel Smart Sound endpoint tracker." } },
            { "intelligo", new string[] { "Pause intelliGo Audio Service", "IgoAudioService audio processing service." } },
            { "realtek", new string[] { "Pause Realtek Audio Universal Service", "Off by default. Realtek jack effects / control app." } },
        };

        Panel ToggleCard(string title, Dictionary<string, bool> cfg0, string[] keys)
        {
            Panel card = Card(title);
            card.Dock = DockStyle.Fill;
            FlowLayoutPanel f = CardFlow(card);
            foreach (string key in keys)
            {
                string k = key;
                string[] sd; if (!Short.TryGetValue(k, out sd)) sd = new string[] { k, "" };
                Panel row = new Panel { AutoSize = false, Size = new Size(410, 52), Margin = new Padding(2, 1, 2, 1), BackColor = CPanel };
                CheckBox cb = new CheckBox { Text = sd[0], AutoSize = false, Size = new Size(396, 21), Location = new Point(0, 0), Checked = cfg0[k], ForeColor = CText, BackColor = CPanel, Font = new Font("Segoe UI", 9.5f) };
                Label desc = new Label { Text = sd[1], AutoSize = false, Size = new Size(386, 30), Location = new Point(20, 21), ForeColor = CMuted, BackColor = CPanel, Font = new Font("Segoe UI", 8.25f) };
                tips.SetToolTip(cb, sd[1]); tips.SetToolTip(desc, sd[1]);
                cb.CheckedChanged += delegate
                {
                    Dictionary<string, bool> cfg = Settings.Load();
                    cfg[k] = cb.Checked;
                    Settings.Save(cfg);
                    Log.Write("monitor.log", "Tweak " + k + " -> " + (cb.Checked ? "on" : "off"));
                    if (liveOn) Note("Saved. Turn Live Mode off and on again to apply this change.");
                };
                tweakBoxes[k] = cb;
                row.Controls.Add(cb); row.Controls.Add(desc);
                f.Controls.Add(row);
            }
            return card;
        }

        void SelectTab(int idx)
        {
            tabIndex = idx;
            for (int i = 0; i < 3; i++)
            {
                pages[i].Visible = i == idx;
                tabBtns[i].BackColor = i == idx ? CCard : CPanel;
                tabBtns[i].ForeColor = i == idx ? CText : CMuted;
            }
            pages[idx].BringToFront();
            if (idx == 1) RefreshSessions(true);
            RefreshMonitorLog();
        }


        void RefreshMonitorLog()
        {
            try
            {
                if (txtMonitor == null || tabIndex != 2) return;
                string p = Path.Combine(Program.LogDir, "monitor.log");
                if (!File.Exists(p)) return;
                string[] lines;
                using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs))
                    lines = sr.ReadToEnd().Replace("\r", "").Split('\n');
                string txt = string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 250)).ToArray());
                if (txtMonitor.Text != txt) { txtMonitor.Text = txt; txtMonitor.SelectionStart = txt.Length; txtMonitor.ScrollToCaret(); }
            }
            catch { }
        }

        void UpdateLiveBadge()
        {
            if (lblLiveBadge == null) return;
            lblLiveBadge.Text = liveOn ? "LIVE MODE: ON" : "LIVE MODE: OFF";
            lblLiveBadge.BackColor = liveOn ? CGreen : CCard;
            lblLiveBadge.ForeColor = liveOn ? Color.White : CMuted;
            btnLive.Text = liveOn ? "Turn Live Mode OFF" : "Turn Live Mode ON";
            btnLive.BackColor = liveOn ? Color.FromArgb(190, 70, 60) : CGreen;
        }

        Label Mono() { return new Label { AutoSize = true, Font = new Font("Consolas", 9f), ForeColor = CText, Padding = new Padding(0, 2, 0, 2) }; }

bool startHidden = false;
        protected override void OnShown(EventArgs e) { base.OnShown(e); if (startHidden) { startHidden = false; Hide(); ShowInTaskbar = false; } }

        void ShowWindow() { ShowInTaskbar = true; Show(); WindowState = FormWindowState.Normal; Activate(); RefreshSessions(true); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID) MarkCrackle("hotkey");
            base.WndProc(ref m);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
            EventWatch.Stop();
            tray.Visible = false;
            Log.Write("monitor.log", "Exited.");
            base.OnFormClosed(e);
        }

        void OnEvent(EvtRecord e)
        {
            if (e.Severe)
            {
                lastSevereEvent = DateTime.Now;
                redUntil = DateTime.Now.AddSeconds(60);
                redReason = "event: " + e.Provider + " " + e.Id;
            }
            try { BeginInvoke((Action)RefreshEvents); } catch { }
        }

        void RefreshEvents()
        {
            List<EvtRecord> list = EventWatch.Since(DateTime.Now.AddHours(-24));
            StringBuilder sb = new StringBuilder();
            foreach (EvtRecord e in list.Skip(Math.Max(0, list.Count - 60))) sb.AppendLine((e.Severe ? "! " : "  ") + e.ToString());
            if (sb.Length == 0) sb.AppendLine("  (none)");
            txtEvents.Text = sb.ToString();
            txtEvents.SelectionStart = txtEvents.Text.Length; txtEvents.ScrollToCaret();
        }

        void OnTick()
        {
            tickCount++;
            Sample s = new Sample { Time = DateTime.Now };
            try { if (pcDpc != null) { s.Dpc = pcDpc.NextValue(); s.Isr = pcIsr.NextValue(); s.Cpu = pcCpu.NextValue(); } } catch { }
            ring.Add(s);
            ring.RemoveAll(x => (s.Time - x.Time).TotalSeconds > 10.5);
            if (tickCount % 4 == 1) { SlowChecks(); RefreshIntel(); }
            if (tickCount % 2 == 0) SampleTopProcs();
            if (tickCount % 3 == 1) RefreshSessions(Visible);

            float peakDpc = ring.Max(x => x.Dpc), peakIsr = ring.Max(x => x.Isr), peakCpu = ring.Max(x => x.Cpu);
            List<string> yellow = new List<string>();
            List<string> red = new List<string>();
            if (s.Dpc >= 10 || s.Isr >= 15) red.Add(string.Format("spike DPC {0:0.0}% ISR {1:0.0}%", s.Dpc, s.Isr));
            else if (s.Dpc >= 3 || s.Isr >= 5) yellow.Add(string.Format("elevated DPC {0:0.0}% ISR {1:0.0}%", s.Dpc, s.Isr));
            if (s.Cpu >= 95) yellow.Add(string.Format("CPU {0:0}%", s.Cpu));
            if (peakDpc >= 3 || peakIsr >= 5) sustainedHigh++; else sustainedHigh = 0;
            if (usbAc == 1 && !liveOn) yellow.Add("USB selective suspend enabled");
            if (minProcAc >= 0 && minProcAc < 100) yellow.Add("min processor state AC " + minProcAc + "%");
            if (soundcraftRate != 0 && soundcraftRate != 48000) yellow.Add("USB audio interface not at 48 kHz");
            if (realtekRate != 0 && realtekRate != 48000) yellow.Add("Realtek not at 48 kHz");
            if (DateTime.Now < redUntil) red.Add(redReason);
            if ((DateTime.Now - lastMark).TotalSeconds < 30) red.Add("crackle marked");

            Color c; string status;
            if (red.Count > 0) { c = Color.FromArgb(220, 40, 40); status = "RED - " + string.Join("; ", red.ToArray()); }
            else if (yellow.Count > 0) { c = Color.FromArgb(230, 180, 20); status = "YELLOW - " + string.Join("; ", yellow.ToArray()); }
            else { c = Color.FromArgb(40, 170, 60); status = "GREEN - healthy"; }
            if (status != lastStatus)
            {
                if (lastStatus.Length > 0) Log.Write("monitor.log", "Status -> " + status);
                lastStatus = status;
            }
            SetTrayIcon(c);
            string tip = "AudioLock: " + status + (liveOn ? " [Live Mode]" : "");
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            tray.Text = tip;
            lblStatus.Text = status + (liveOn ? "   [Live Mode ON]" : "");
            lblStatus.ForeColor = c;

            if (Visible)
            {
                lblMetrics.Text = string.Format(CultureInfo.InvariantCulture, "Now:    DPC {0,5:0.00}%   ISR {1,5:0.00}%   CPU {2,5:0.0}%", s.Dpc, s.Isr, s.Cpu);
                lblPeaks.Text = string.Format(CultureInfo.InvariantCulture, "10 s:   DPC peak {0,5:0.00}%   ISR peak {1,5:0.00}%   CPU peak {2,5:0.0}%   ({3} samples)", peakDpc, peakIsr, peakCpu, ring.Count);
                lblPower.Text = "Power:  plan " + schemeName + "   USB selective suspend AC " + Tri(usbAc) + " / DC " + Tri(usbDc) + "   min CPU AC " + (minProcAc < 0 ? "?" : minProcAc + "%");
                lblDevices.Text = "Audio:  " + soundcraftText + Environment.NewLine + "        " + realtekText + Environment.NewLine + "        " + streamText;
                lblProcs.Text = "Apps:   " + procText;
                lblHogs.Text = "Background apps/services that can cause latency (not stopped, just noted):" + Environment.NewLine + "        " + (hogs.Count > 0 ? string.Join(", ", hogs.ToArray()) : "none detected");
                if (sustainedHigh >= 20) lblNote.ForeColor = Color.Firebrick; else lblNote.ForeColor = Color.DimGray;
            }
            // periodic heartbeat every 5 minutes
            if (tickCount % 200 == 0)
            {
                Log.Write("monitor.log", string.Format(CultureInfo.InvariantCulture, "Heartbeat: {0} | DPC {1:0.00}% ISR {2:0.00}% CPU {3:0.0}% | mem {4:0.0} MB", status, s.Dpc, s.Isr, s.Cpu, Process.GetCurrentProcess().WorkingSet64 / 1048576.0));
            }
            // keep priorities applied in Live Mode when Ableton/audiodg (re)start
            if (liveOn && tickCount % 20 == 0) BoostIfNeeded();
            if (Visible && tickCount % 3 == 0) RefreshMonitorLog();
            if (tickCount % 4 == 2) { bool nowLive = Elevated.IsLiveOn(); if (nowLive != liveOn) { liveOn = nowLive; UpdateLiveBadge(); } }
        }

        static string Tri(int v) { return v < 0 ? "?" : v == 0 ? "disabled" : "ENABLED"; }

        void SlowChecks()
        {
            try
            {
                scheme = Power.ActiveScheme(); schemeName = Power.SchemeName(scheme);
                usbAc = Power.UsbSelectiveSuspendAC(scheme); usbDc = Power.UsbSelectiveSuspendDC(scheme);
                minProcAc = Power.MinProcAC(scheme);
            }
            catch { }
            try
            {
                // Generic: any USB audio device (any external USB interface), not tied to one vendor.
                soundcraftPresent = false;
                using (var searcher = new System.Management.ManagementObjectSearcher("SELECT DeviceID, Service, Status FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID%' AND Status='OK'"))
                {
                    foreach (var o in searcher.Get())
                    {
                        string svc = Convert.ToString(o["Service"]) ?? "";
                        if (svc.Equals("usbaudio", StringComparison.OrdinalIgnoreCase) || svc.StartsWith("tusbaudio", StringComparison.OrdinalIgnoreCase)) { soundcraftPresent = true; break; }
                    }
                }
            }
            catch { soundcraftPresent = true; }
            try
            {
                List<EndpointInfo> ren = AudioEndpoints.Read("Render");
                List<EndpointInfo> cap = AudioEndpoints.Read("Capture");
                List<EndpointInfo> sc = ren.Concat(cap).Where(e => AudioDeviceKinds.IsUsbAudioEndpoint(e.Device)).ToList();
                int scActive = sc.Count(e => e.Active);
                EndpointInfo scAny = sc.FirstOrDefault(e => e.Active && e.Rate > 0);
                soundcraftRate = scAny != null ? scAny.Rate : 0;
                if (scActive > 0) soundcraftPresent = true;
                string scNames = string.Join(", ", sc.Where(e => e.Active).Select(e => e.Device).Distinct().ToArray());
                soundcraftText = "USB audio interface: " + (soundcraftPresent ? "connected" + (scNames.Length > 0 ? " (" + scNames + ")" : "") : "none detected") + ", " + scActive + " active endpoints" + (soundcraftRate > 0 ? ", " + soundcraftRate + " Hz" : "");
                EndpointInfo rt = ren.FirstOrDefault(e => e.Device.IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) >= 0 && e.Active);
                realtekPresent = rt != null;
                realtekRate = rt != null ? rt.Rate : 0;
                realtekText = rt != null ? "Realtek " + rt.Name + ": active, " + rt.Rate + " Hz, enhancements " + (rt.SysFxDisabled == 1 ? "disabled" : rt.SysFxDisabled == 0 ? "on" : "default (on)") : "Realtek output: not active";
                List<EndpointInfo> usbCap = cap.Where(e => AudioDeviceKinds.IsUsbAudioEndpoint(e.Device)).ToList();
                int usbCapActive = usbCap.Count(e => e.Active);
                streamMixActive = usbCapActive > 0;
                streamText = "USB audio inputs: " + (usbCap.Count == 0 ? "none found" : usbCapActive + " of " + usbCap.Count + " active" + (usbCapActive > 0 ? " (" + string.Join(", ", usbCap.Where(e => e.Active).Select(e => e.Name + " - " + e.Device).Distinct().Take(3).ToArray()) + ")" : ""));
            }
            catch (Exception ex) { soundcraftText = "endpoint check failed: " + ex.Message; }
            try
            {
                Process[] all = Process.GetProcesses();
                abletonRunning = all.Any(p => p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase));
                streamlabsRunning = all.Any(p => p.ProcessName.IndexOf("streamlabs", StringComparison.OrdinalIgnoreCase) >= 0);
                audiodgRunning = all.Any(p => p.ProcessName.Equals("audiodg", StringComparison.OrdinalIgnoreCase));
                string prio = "";
                Process ab = all.FirstOrDefault(p => p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase));
                Process ad = all.FirstOrDefault(p => p.ProcessName.Equals("audiodg", StringComparison.OrdinalIgnoreCase));
                try { if (ab != null) prio += ", Ableton priority " + ab.PriorityClass; } catch { }
                try { if (ad != null) prio += ", audiodg priority " + ad.PriorityClass; } catch { prio += ", audiodg priority (needs admin to read)"; }
                procText = "Ableton " + (abletonRunning ? "running" : "not running") + "   Streamlabs " + (streamlabsRunning ? "running" : "not running") + "   audiodg " + (audiodgRunning ? "running" : "not running") + prio;
                HashSet<string> h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Process p in all)
                    foreach (string pat in HogPatterns)
                        if (p.ProcessName.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) { h.Add(p.ProcessName); break; }
                hogs = h.OrderBy(x => x).ToList();
            }
            catch { }
        }


        void RefreshSessions(bool updateUi)
        {
            try
            {
                string err;
                sessionRows = AudioSessions.Query(out err);
                sessionError = err;
                sessionsAt = DateTime.Now;
                if (updateUi && txtSessions != null)
                {
                    string txt = AudioSessions.Format(sessionRows, sessionError);
                    if (txtSessions.Text != txt) txtSessions.Text = txt;
                }
            }
            catch { }
        }

        void SampleTopProcs()
        {
            try
            {
                DateTime now = DateTime.Now;
                Dictionary<int, TimeSpan> cur = new Dictionary<int, TimeSpan>();
                List<KeyValuePair<string, double>> usage = new List<KeyValuePair<string, double>>();
                double secs = (now - prevProcTime).TotalSeconds;
                foreach (Process p in Process.GetProcesses())
                {
                    try
                    {
                        TimeSpan t = p.TotalProcessorTime;
                        cur[p.Id] = t;
                        TimeSpan prev;
                        if (prevProcCpu.TryGetValue(p.Id, out prev) && secs > 0)
                        {
                            double pct = (t - prev).TotalSeconds / secs / Environment.ProcessorCount * 100.0;
                            if (pct > 0.05) usage.Add(new KeyValuePair<string, double>(p.ProcessName + " (" + p.Id + ")", pct));
                        }
                    }
                    catch { }
                }
                prevProcCpu = cur; prevProcTime = now;
                topProcs = usage.OrderByDescending(k => k.Value).Take(8).Select(k => string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.0}%", k.Key, k.Value)).ToList();
            }
            catch { }
        }

        void SetTrayIcon(Color c)
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (Brush b = new SolidBrush(c)) g.FillEllipse(b, 3, 3, 26, 26);
                    using (Pen p = new Pen(Color.FromArgb(60, 60, 60), 2)) g.DrawEllipse(p, 3, 3, 26, 26);
                    IntPtr h = bmp.GetHicon();
                    Icon old = tray.Icon;
                    tray.Icon = (Icon)Icon.FromHandle(h).Clone();
                    DestroyIcon(h);
                    Icon = tray.Icon;
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        void Note(string s)
        {
            lblLive.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + s;
            try { tray.ShowBalloonTip(2500, "AudioLock", s, ToolTipIcon.Info); } catch { }
        }

        public void MarkCrackle(string source)
        {
            DateTime now = DateTime.Now;
            lastMark = now;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("==================================================================");
            sb.AppendLine("CRACKLE MARKED " + now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  (via " + source + ")");
            sb.AppendLine("Status at mark: " + lastStatus + (liveOn ? "  [Live Mode ON]" : "  [Live Mode off]"));
            sb.AppendLine("-- DPC / ISR / CPU history (last ~10 s) --");
            foreach (Sample s in ring)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0:HH:mm:ss}  DPC {1,6:0.00}%  ISR {2,6:0.00}%  CPU {3,5:0.0}%", s.Time, s.Dpc, s.Isr, s.Cpu));
            if (ring.Count > 0)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  peaks: DPC {0:0.00}%  ISR {1:0.00}%  CPU {2:0.0}%", ring.Max(x => x.Dpc), ring.Max(x => x.Isr), ring.Max(x => x.Cpu)));
            sb.AppendLine("-- Top CPU processes --");
            foreach (string t in topProcs) sb.AppendLine("  " + t);
            if (topProcs.Count == 0) sb.AppendLine("  (collecting)");
            SlowChecks();
            sb.AppendLine("-- Power --");
            sb.AppendLine("  plan " + schemeName + " (" + scheme + "), USB selective suspend AC " + Tri(usbAc) + " / DC " + Tri(usbDc) + ", min processor AC " + minProcAc + "%");
            sb.AppendLine("  on AC power: " + (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online ? "yes" : "no"));
            sb.AppendLine("-- Audio / USB --");
            sb.AppendLine("  " + soundcraftText);
            sb.AppendLine("  " + realtekText);
            sb.AppendLine("  " + streamText);
            sb.AppendLine("  " + procText);
            sb.AppendLine("-- Audio sessions / apps by sound card --");
            RefreshSessions(false);
            sb.AppendLine(AudioSessions.Format(sessionRows, sessionError));
            sb.AppendLine("-- Intel audio services --");
            sb.AppendLine("  " + Svc.Describe("IntelAudioService"));
            sb.AppendLine("  " + Svc.Describe("IgoAudioService") + " (intelliGo)");
            sb.AppendLine("  tweak settings: " + string.Join(", ", Settings.Load().Select(kv => kv.Key + "=" + (kv.Value ? "on" : "off")).ToArray()));
            sb.AppendLine("-- Background apps noted --");
            sb.AppendLine("  " + (hogs.Count > 0 ? string.Join(", ", hogs.ToArray()) : "none"));
            sb.AppendLine("-- Relevant events (last 10 min) --");
            List<EvtRecord> ev = EventWatch.Since(now.AddMinutes(-10));
            foreach (EvtRecord e in ev) sb.AppendLine("  " + e.ToString());
            if (ev.Count == 0) sb.AppendLine("  (none)");
            sb.AppendLine();
            Log.Append("crackle-events.log", sb.ToString());
            Log.Write("monitor.log", "Crackle marked via " + source);
            Note("Crackle marked at " + now.ToString("HH:mm:ss") + " - snapshot saved to crackle-events.log");
        }

        bool RunElevated(string arg)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, arg) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (Process p = Process.Start(psi)) { p.WaitForExit(60000); Log.Write("monitor.log", "Elevated action " + arg + " exit " + p.ExitCode); return p.ExitCode == 0; }
            }
            catch (System.ComponentModel.Win32Exception) { Note("Admin prompt was cancelled; nothing changed."); Log.Write("monitor.log", "Elevated action " + arg + " cancelled at UAC"); return false; }
            catch (Exception ex) { Note("Elevated action failed: " + ex.Message); return false; }
        }

        string ElevatedResult()
        {
            try { return File.Exists(Elevated.ResultFile) ? File.ReadAllText(Elevated.ResultFile).Trim().Replace("\r\n", " | ") : ""; } catch { return ""; }
        }


        void RefreshIntel()
        {
            try
            {
                string a = Svc.State("IntelAudioService"), am = Svc.StartMode("IntelAudioService");
                string b = Svc.State("IgoAudioService"), bm = Svc.StartMode("IgoAudioService");
                intelDisabled = am == "Disabled" && bm == "Disabled";
                if (lblIntel != null)
                {
                    lblIntel.Text = "IntelAudioService: " + a + " / " + am + "     intelliGo (IgoAudioService): " + b + " / " + bm;
                    btnIntel.Text = intelDisabled ? "Re-enable IntelAudio & intelliGo" : "Disable IntelAudio & intelliGo";
                }
            }
            catch { }
        }

        void ToggleIntel()
        {
            RefreshIntel();
            bool disable = !intelDisabled;
            Note((disable ? "Disabling" : "Re-enabling") + " IntelAudioService and intelliGo - approve the admin prompt if Windows asks.");
            RunElevated(disable ? "--intel-disable" : "--intel-enable");
            RefreshIntel();
            string res = ElevatedResult();
            Note((intelDisabled ? "IntelAudio & intelliGo are disabled. " : "IntelAudio & intelliGo status updated. ") + res);
            Log.Write("monitor.log", "Intel toggle (" + (disable ? "disable" : "enable") + "): " + res);
        }

        void ToggleLiveMode()
        {
            if (!liveOn)
            {
                Note("Turning Live Mode on - approve the admin prompt if Windows asks.");
                bool ok = RunElevated("--live-on");
                liveOn = Elevated.IsLiveOn();
                if (liveOn) Note("Live Mode ON. " + ElevatedResult());
                else if (ok) Note("Live Mode did not turn on. " + ElevatedResult());
            }
            else
            {
                bool ok = RunElevated("--live-off");
                liveOn = Elevated.IsLiveOn();
                Note(liveOn ? "Live Mode could not be turned off. " + ElevatedResult() : "Live Mode OFF, previous settings restored. " + ElevatedResult());
            }
            UpdateLiveBadge();
            SlowChecks();
            RefreshIntel();
        }

        void BoostIfNeeded()
        {
            try
            {
                bool need = false;
                foreach (Process p in Process.GetProcesses())
                {
                    if (p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase))
                    { try { if (p.PriorityClass != ProcessPriorityClass.High) need = true; } catch { } }
                }
                // audiodg priority can't be read without admin; skip it here to avoid repeated prompts.
                if (need)
                {
                    // Ableton belongs to the same user, so this normally works without elevation.
                    foreach (Process p in Process.GetProcesses())
                        if (p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase))
                            try { if (p.PriorityClass == ProcessPriorityClass.Normal) p.PriorityClass = ProcessPriorityClass.High; } catch { }
                }
            }
            catch { }
        }

        void RestartAudio()
        {
            DialogResult r = MessageBox.Show(this.Visible ? this : null, "Restart Windows Audio services?\n\nThis briefly cuts ALL sound (Ableton, Streamlabs, Discord) for a few seconds. Only do this between songs or when not streaming.", "Restart Windows Audio", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (r != DialogResult.OK) return;
            if (RunElevated("--restart-audio")) Note("Windows Audio restarted. " + ElevatedResult());
            SlowChecks();
        }
    }
}

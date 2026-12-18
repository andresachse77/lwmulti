// Last War Multi - kleiner Launcher fuer mehrere Last-War-Accounts gleichzeitig.
// Account 1 = eigener Windows-Benutzer (normales Spiel), Account N = lokaler Benutzer "LastWarN".
// Kompilieren: Build-LastWarMulti.ps1 (nutzt den csc.exe von .NET Framework 4, C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LastWarMulti
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--release") return LockTool.ReleaseOwn();
            if (args.Length >= 1 && args[0] == "--arrange") return WindowTool.Arrange(Config.Load(), 0); // ohne Fenster anordnen
            if (args.Length >= 3 && args[0] == "--inner") return Inner.Run(args[1], args[2]);

            bool created;
            using (var gui = new Mutex(true, "LastWarMultiLauncherGui", out created))
            {
                if (!created)
                {
                    // Launcher laeuft schon (evtl. versteckt im Infobereich): Fenster dort hervorholen.
                    try { using (var ev = EventWaitHandle.OpenExisting(MainForm.ShowEventName)) ev.Set(); } catch { }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                List<int> start = null;
                bool tray = false;
                for (int i = 0; i < args.Length; i++)
                {
                    int n;
                    if (args[i] == "--tray") tray = true;
                    else if (args[i] == "--start") start = new List<int>();
                    else if (start != null && int.TryParse(args[i], out n)) start.Add(n);
                }
                Application.Run(new MainForm(start, tray));
            }
            return 0;
        }
    }

    static class Paths
    {
        public const string GameMutex = "Survival-Game-Game-LastWar-exe-SingleInstanceMutex-Default";
        public static string AppDir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }
        public static string Exe { get { return Application.ExecutablePath; } }
        public static string LogDir { get { return Path.Combine(AppDir, "logs"); } }
        public static string ConfigFile { get { return Path.Combine(AppDir, "LastWarMulti.ini"); } }
        public static string GameRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FunFly\Last War-Survival Game"); } }
        public static string Launcher { get { return Path.Combine(GameRoot, "LastWarLauncher.exe"); } }
        public static string OwnData { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\FunFly\Last War-Survival Game"); } }
        public static string Q(string s) { return "\"" + s + "\""; }
    }

    // ---------------------------------------------------------------- Einzelinstanz-Sperre
    static class LockTool
    {
        [StructLayout(LayoutKind.Sequential)] struct Entry { public IntPtr Object; public UIntPtr Pid; public UIntPtr Handle; public uint Access; public ushort Creator; public ushort TypeIndex; public uint Attr; public uint Res; }
        [StructLayout(LayoutKind.Sequential)] struct US { public ushort Length; public ushort Max; public IntPtr Buffer; }
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);
        [DllImport("ntdll.dll")] static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint acc, bool inh, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DuplicateHandle(IntPtr sp, IntPtr sh, IntPtr tp, out IntPtr th, uint acc, bool inh, uint opt);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenMutex(uint acc, bool inh, string name);

        /// <summary>true, solange irgendeine Instanz in dieser Sitzung die Sperre haelt.</summary>
        public static bool GameLockExists()
        {
            IntPtr h = OpenMutex(0x00100000, false, Paths.GameMutex); // SYNCHRONIZE
            if (h != IntPtr.Zero) { CloseHandle(h); return true; }
            return Marshal.GetLastWin32Error() != 2; // 2 = nicht gefunden; 5 = existiert, gehoert anderem Benutzer
        }

        static string Str(IntPtr h, int cls)
        {
            IntPtr b = Marshal.AllocHGlobal(4096);
            try
            {
                int r;
                if (NtQueryObject(h, cls, b, 4096, out r) != 0) return null;
                var u = (US)Marshal.PtrToStructure(b, typeof(US));
                return u.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(u.Buffer, u.Length / 2);
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        /// <summary>Schliesst im Prozess pid nur das Einzelinstanz-Mutex des Spiels.</summary>
        public static int Release(int pid)
        {
            int len = 1 << 20, ret, closed = 0; IntPtr buf;
            while (true)
            {
                buf = Marshal.AllocHGlobal(len);
                int st = NtQuerySystemInformation(64, buf, len, out ret); // SystemExtendedHandleInformation
                if (st == unchecked((int)0xC0000004)) { Marshal.FreeHGlobal(buf); len = Math.Max(len * 2, ret + 65536); continue; }
                if (st != 0) { Marshal.FreeHGlobal(buf); return 0; }
                break;
            }
            IntPtr proc = OpenProcess(0x0040, false, pid); // PROCESS_DUP_HANDLE
            if (proc == IntPtr.Zero) { Marshal.FreeHGlobal(buf); return 0; }
            try
            {
                long count = (long)Marshal.ReadIntPtr(buf);
                int size = Marshal.SizeOf(typeof(Entry));
                IntPtr p = buf + IntPtr.Size * 2;
                for (long i = 0; i < count; i++, p += size)
                {
                    var e = (Entry)Marshal.PtrToStructure(p, typeof(Entry));
                    if ((long)e.Pid != pid) continue;
                    IntPtr dup;
                    if (!DuplicateHandle(proc, (IntPtr)(long)e.Handle, GetCurrentProcess(), out dup, 0, false, 2)) continue;
                    try
                    {
                        if (Str(dup, 2) != "Mutant") continue;
                        string name = Str(dup, 1);
                        if (name == null || !name.EndsWith(Paths.GameMutex, StringComparison.OrdinalIgnoreCase)) continue;
                        IntPtr dummy;
                        if (DuplicateHandle(proc, (IntPtr)(long)e.Handle, IntPtr.Zero, out dummy, 0, false, 1)) closed++; // DUPLICATE_CLOSE_SOURCE
                    }
                    finally { CloseHandle(dup); }
                }
            }
            finally { CloseHandle(proc); Marshal.FreeHGlobal(buf); }
            return closed;
        }

        /// <summary>Gibt die Sperre in allen eigenen LastWar.exe-Prozessen frei.</summary>
        public static int ReleaseOwn()
        {
            int n = 0;
            foreach (var p in Process.GetProcessesByName("LastWar"))
            {
                try { n += Release(p.Id); } catch { }
            }
            return n;
        }
    }

    // ---------------------------------------------------------------- Windows-Benutzer
    static class Accounts
    {
        public const int Max = 6;
        public static string UserFor(int n) { return n <= 1 ? Environment.UserName : "LastWar" + n; }
        public static string Qualified(string user) { return Environment.MachineName + "\\" + user; }

        public static int IndexForOwner(string owner)
        {
            if (string.IsNullOrEmpty(owner)) return 0;
            if (string.Equals(owner, Environment.UserName, StringComparison.OrdinalIgnoreCase)) return 1;
            for (int n = 2; n <= Max; n++)
                if (string.Equals(owner, UserFor(n), StringComparison.OrdinalIgnoreCase)) return n;
            return 0;
        }

        public static HashSet<string> ExistingUsers()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_UserAccount WHERE LocalAccount=True"))
                    foreach (ManagementObject mo in s.Get()) set.Add((string)mo["Name"]);
            }
            catch { }
            return set;
        }

        public static bool HasGameAccess(string user)
        {
            try
            {
                var sec = Directory.GetAccessControl(Paths.GameRoot);
                foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(NTAccount)))
                {
                    if (r.AccessControlType != AccessControlType.Allow) continue;
                    if (!r.IdentityReference.Value.EndsWith("\\" + user, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((r.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify) return true;
                }
            }
            catch { }
            return false;
        }

        public static bool HasSavedCred(string user)
        {
            string output = Run("cmdkey.exe", "/list", 10000);
            return output.IndexOf("interactive=" + Qualified(user), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Startet ein Programm ohne Fenster und liefert die Ausgabe.</summary>
        public static string Run(string file, string args, int timeoutMs)
        {
            int dummy;
            return Run(file, args, timeoutMs, out dummy);
        }

        public static string Run(string file, string args, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850)
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardInput.Close(); // keine Passwortabfrage im Verborgenen
                    var sb = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return sb.ToString(); }
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    return sb.ToString();
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>runas-Argumente fuer "dieses Programm als Benutzer user mit args".</summary>
        public static string RunasArgs(string user, string selfArgs)
        {
            string inner = Paths.Q(Paths.Exe) + " " + selfArgs;
            return "/savecred /user:" + Qualified(user) + " \"" + inner.Replace("\"", "\\\"") + "\"";
        }
    }

    // ---------------------------------------------------------------- Prozess-Status
    class GameProc { public int Pid; public string Name; public string Owner; }

    static class Procs
    {
        public static List<GameProc> Query()
        {
            var list = new List<GameProc>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Handle, ProcessId, Name FROM Win32_Process WHERE Name='LastWar.exe' OR Name='LastWarLauncher.exe'"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        var gp = new GameProc { Pid = (int)(uint)mo["ProcessId"], Name = (string)mo["Name"] };
                        try
                        {
                            var o = new object[2];
                            if (Convert.ToInt32(mo.InvokeMethod("GetOwner", o)) == 0) gp.Owner = o[0] as string;
                        }
                        catch { }
                        list.Add(gp);
                    }
                }
            }
            catch { }
            return list;
        }
    }

    // ---------------------------------------------------------------- Teil, der als LastWarN laeuft
    static class Inner
    {
        static string logFile;
        static void Log(string s)
        {
            try { File.AppendAllText(logFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); } catch { }
        }

        public static int Run(string gameRoot, string sourceData)
        {
            try { Directory.CreateDirectory(Paths.LogDir); } catch { }
            logFile = Path.Combine(Paths.LogDir, Environment.UserName + "-start.log");
            Log("Start als " + Environment.UserName);
            string target = Paths.OwnData;
            Directory.CreateDirectory(target);

            // Nur Spielinhalte. NICHT kopiert (konto-/geraetebezogen): config.db, SystemUUID.enc,
            // Cookies, BIStorage, HTTPCache, ChatPhotos, Library, Unity, *.log
            string[] dirs = { "table", "lwScripts", "locale", "Assemblies", "FileContents", "LocalImages", "NewsCenterPhotos" };
            string[] files = { ".pkgVer", "bundle_cache_path.txt", "CheckVersion.txt", "data_config.txt", "xlua_version.txt" };
            if (Directory.Exists(sourceData))
            {
                foreach (var d in dirs)
                {
                    string s = Path.Combine(sourceData, d);
                    if (!Directory.Exists(s)) continue;
                    int code;
                    Accounts.Run("robocopy.exe", Paths.Q(s) + " " + Paths.Q(Path.Combine(target, d)) + " /MIR /R:1 /W:1 /NFL /NDL /NJH /NJS /NP", 30 * 60 * 1000, out code);
                    Log("Abgleich " + d + " (robocopy " + code + ")");
                }
                foreach (var f in files)
                {
                    try { string s = Path.Combine(sourceData, f); if (File.Exists(s)) File.Copy(s, Path.Combine(target, f), true); }
                    catch (Exception ex) { Log("Kopieren " + f + ": " + ex.Message); }
                }
            }
            else Log("Kein Zugriff auf " + sourceData + ", starte ohne Abgleich");

            LockTool.ReleaseOwn();
            string launcher = Path.Combine(gameRoot, "LastWarLauncher.exe");
            try
            {
                Process.Start(new ProcessStartInfo(launcher) { WorkingDirectory = gameRoot, UseShellExecute = true });
                Log("Launcher gestartet");
                return 0;
            }
            catch (Exception ex) { Log("Launcher-Start fehlgeschlagen: " + ex.Message); return 1; }
        }
    }

    // ---------------------------------------------------------------- Einstellungen
    class Config
    {
        public int Count = 2;
        public string[] Names = new string[Accounts.Max + 1];

        public static Config Load()
        {
            var c = new Config();
            try
            {
                if (File.Exists(Paths.ConfigFile))
                    foreach (var line in File.ReadAllLines(Paths.ConfigFile, Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                        int n;
                        if (k == "Count" && int.TryParse(v, out n)) c.Count = Math.Max(1, Math.Min(Accounts.Max, n));
                        else if (k == "Columns" && int.TryParse(v, out n)) c.ColumnsP[0] = Math.Max(1, Math.Min(6, n));
                        else if (k == "EventColumns" && int.TryParse(v, out n)) c.ColumnsP[1] = Math.Max(1, Math.Min(6, n));
                        else if (k == "Event") c.Event = v == "1";
                        else if (k.StartsWith("EventSlot") && int.TryParse(k.Substring(9), out n) && n >= 1 && n <= Accounts.Max)
                        { int s; if (int.TryParse(v, out s)) c.SlotsP[1][n] = Math.Max(0, Math.Min(6, s)); }
                        else if (k == "Monitor" && int.TryParse(v, out n)) c.Monitor = Math.Max(0, n);
                        else if (k == "AutoArrange") c.AutoArrange = v == "1";
                        else if (k == "Overlap" && int.TryParse(v, out n)) c.Overlap = Math.Max(0, Math.Min(20, n));
                        else if (k.StartsWith("Name") && int.TryParse(k.Substring(4), out n) && n >= 1 && n <= Accounts.Max) c.Names[n] = v;
                        else if (k.StartsWith("Slot") && int.TryParse(k.Substring(4), out n) && n >= 1 && n <= Accounts.Max)
                        { int s; if (int.TryParse(v, out s)) c.SlotsP[0][n] = Math.Max(0, Math.Min(6, s)); }
                    }
            }
            catch { }
            return c;
        }

        // Fenster-Anordnung: Bildschirm in Columns Spalten; Slots[n] = Spalte (1..Columns) oder 0 = nicht anordnen.
        // Standard: links frei (Browser), Account 1 Mitte, Account 2 rechts.
        // Overlap 3: Windows 11 macht den 1-px-Rand ohne Randfarbe durchsichtig; erst ab 3 px Ueberlappung scheint nichts mehr durch.
        // Zwei Anordnungen: [0] normal (3 Spalten, links Browser), [1] Event (2 Spalten, mehr Platz je Spiel).
        public int Monitor = 0, Overlap = 3;
        public bool AutoArrange = true, Event;
        public readonly int[] ColumnsP = { 3, 2 };
        public readonly int[][] SlotsP = { new[] { 0, 2, 3, 3, 2, 3, 2 }, new[] { 0, 1, 2, 2, 1, 2, 1 } };
        int P { get { return Event ? 1 : 0; } }
        public int Columns { get { return ColumnsP[P]; } set { ColumnsP[P] = value; } }
        public int[] Slots { get { return SlotsP[P]; } }

        public int SlotFor(int n) { return Slots[n] == 0 ? 0 : Math.Min(Slots[n], Columns); }

        public static string ColText(int c) { return c == 1 ? "1 Spalte" : c + " Spalten"; }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Count=" + Count);
            sb.AppendLine("Event=" + (Event ? "1" : "0"));
            sb.AppendLine("Columns=" + ColumnsP[0]);
            sb.AppendLine("EventColumns=" + ColumnsP[1]);
            sb.AppendLine("Monitor=" + Monitor);
            sb.AppendLine("AutoArrange=" + (AutoArrange ? "1" : "0"));
            sb.AppendLine("Overlap=" + Overlap);
            for (int n = 1; n <= Accounts.Max; n++) sb.AppendLine("Slot" + n + "=" + SlotsP[0][n]);
            for (int n = 1; n <= Accounts.Max; n++) sb.AppendLine("EventSlot" + n + "=" + SlotsP[1][n]);
            for (int n = 1; n <= Accounts.Max; n++)
                if (!string.IsNullOrEmpty(Names[n])) sb.AppendLine("Name" + n + "=" + Names[n]);
            try { File.WriteAllText(Paths.ConfigFile, sb.ToString(), Encoding.UTF8); } catch { }
        }

        /// <summary>Fenstertitel des Spiels, z. B. "Kommandant Rex · Last War".</summary>
        public string TitleFor(int n)
        {
            string name = !string.IsNullOrEmpty(Names[n]) ? Names[n] : "Account " + n;
            return name + " · Last War";
        }

        public string NameFor(int n)
        {
            if (!string.IsNullOrEmpty(Names[n])) return Names[n];
            return n == 1 ? "Account 1 (Hauptspiel)" : "Account " + n;
        }
    }

    // ---------------------------------------------------------------- Fenster anordnen
    static class WindowTool
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetWindowText(IntPtr h, string s);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        /// <summary>Windows 11: keine runden Ecken und kein 1-px-Rand, damit nebeneinanderliegende
        /// Spiele ohne durchscheinenden Desktop aneinanderstossen.</summary>
        public static void Flatten(IntPtr h)
        {
            try
            {
                int noRound = 1;                       // DWMWCP_DONOTROUND
                DwmSetWindowAttribute(h, 33, ref noRound, 4);
                int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
                DwmSetWindowAttribute(h, 34, ref noBorder, 4);
            }
            catch { } // aeltere Windows-Versionen
        }

        /// <summary>Beschriftet jedes laufende Spielfenster (Titelleiste + Taskleiste) mit dem Charakternamen.
        /// Wird regelmaessig aufgerufen, falls das Spiel den Titel zuruecksetzt.</summary>
        public static void ApplyTitles(Config cfg, List<GameProc> procs)
        {
            foreach (var p in procs)
            {
                if (!p.Name.Equals("LastWar.exe", StringComparison.OrdinalIgnoreCase)) continue;
                int n = Accounts.IndexForOwner(p.Owner);
                if (n == 0) continue;
                IntPtr h = FindMain(p.Pid);
                if (h == IntPtr.Zero) continue;
                if (cfg.SlotFor(n) != 0) Flatten(h);
                string want = cfg.TitleFor(n);
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, 512);
                if (sb.ToString() != want) SetWindowText(h, want);
            }
        }

        /// <summary>Hauptfenster (sichtbar, mit Titel, groesstes) eines Prozesses.</summary>
        public static IntPtr FindMain(int pid)
        {
            IntPtr best = IntPtr.Zero; long bestArea = 0;
            EnumWindows((h, l) =>
            {
                uint p; GetWindowThreadProcessId(h, out p);
                if (p != pid || !IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
                RECT r; GetWindowRect(h, out r);
                long a = (long)(r.R - r.L) * (r.B - r.T);
                if (a >= bestArea) { bestArea = a; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        [StructLayout(LayoutKind.Sequential)] struct WINDOWPLACEMENT { public int Length, Flags, ShowCmd; public int MinX, MinY, MaxX, MaxY; public RECT Normal; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
        delegate bool MonitorProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc proc, IntPtr data);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);

        /// <summary>Echte Bildschirmpixel verwenden (sonst verfaelscht die Windows-Skalierung alles).</summary>
        static IntPtr BeginDpiAware()
        {
            try { return SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { return IntPtr.Zero; } // PER_MONITOR_AWARE_V2
        }
        static void EndDpiAware(IntPtr old)
        {
            if (old != IntPtr.Zero) try { SetThreadDpiAwarenessContext(old); } catch { }
        }

        /// <summary>Setzt das Fenster so, dass sein sichtbarer Rahmen genau target fuellt (physische Pixel).</summary>
        static void Place(IntPtr h, Rectangle target, MONITORINFO mon)
        {
            if (IsZoomed(h)) ShowWindow(h, 4);                       // maximiert -> normal
            if (IsIconic(h)) { ShowWindow(h, 4); Thread.Sleep(300); } // minimiert -> normal, ohne Fokus
            if (!IsIconic(h))
            {
                RECT win, vis;
                GetWindowRect(h, out win);
                // Unsichtbare Fensterraender (Windows 10/11) herausrechnen
                int l = 0, t = 0, r = 0, b = 0;
                if (DwmGetWindowAttribute(h, 9, out vis, Marshal.SizeOf(typeof(RECT))) == 0) // DWMWA_EXTENDED_FRAME_BOUNDS
                { l = vis.L - win.L; t = vis.T - win.T; r = win.R - vis.R; b = win.B - vis.B; }
                if (l < 0 || l > 64 || r < 0 || r > 64 || b < 0 || b > 64) l = t = r = b = 0;
                SetWindowPos(h, IntPtr.Zero, target.X - l, target.Y - t, target.Width + l + r, target.Height + t + b, 0x0014); // NOZORDER|NOACTIVATE
            }
            else
            {
                // Bleibt minimiert (z. B. gesperrter Bildschirm): nur die Wiederherstellen-Position setzen.
                int border = (int)(7 * Math.Max(96u, GetDpiForWindow(h)) / 96);
                var wp = new WINDOWPLACEMENT { Length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
                GetWindowPlacement(h, ref wp);
                int dx = mon.Work.L - mon.Monitor.L, dy = mon.Work.T - mon.Monitor.T; // Arbeitsbereichs-Koordinaten
                wp.Normal = new RECT { L = target.X - border - dx, T = target.Y - dy, R = target.Right + border - dx, B = target.Bottom + border - dy };
                wp.ShowCmd = 2; // SW_SHOWMINIMIZED: minimiert lassen
                SetWindowPlacement(h, ref wp);
            }
        }

        static List<MONITORINFO> Monitors()
        {
            var list = new List<MONITORINFO>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hm, hdc, rc, d) =>
            {
                var mi = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(hm, ref mi)) { if ((mi.Flags & 1) != 0) list.Insert(0, mi); else list.Add(mi); }
                return true;
            }, IntPtr.Zero);
            return list; // Hauptmonitor zuerst
        }

        /// <summary>Ordnet alle laufenden Spiele nach den Einstellungen an. only = nur diesen Account bewegen (0 = alle).</summary>
        public static int Arrange(Config cfg, int only)
        {
            IntPtr oldCtx = BeginDpiAware();
            try { return ArrangeCore(cfg, only); }
            finally { EndDpiAware(oldCtx); }
        }

        static int ArrangeCore(Config cfg, int only)
        {
            var wins = new SortedDictionary<int, IntPtr>(); // Account -> Fenster
            foreach (var p in Procs.Query())
            {
                if (!p.Name.Equals("LastWar.exe", StringComparison.OrdinalIgnoreCase)) continue;
                int n = Accounts.IndexForOwner(p.Owner);
                if (n == 0 || n > cfg.Count || cfg.SlotFor(n) == 0) continue;
                IntPtr h = FindMain(p.Pid);
                if (h != IntPtr.Zero) wins[n] = h;
            }
            var mons = Monitors();
            if (mons.Count == 0) return 0;
            var mon = mons[cfg.Monitor >= 0 && cfg.Monitor < mons.Count ? cfg.Monitor : 0];
            var wa = new Rectangle(mon.Work.L, mon.Work.T, mon.Work.R - mon.Work.L, mon.Work.B - mon.Work.T);
            int moved = 0;
            for (int col = 1; col <= cfg.Columns; col++)
            {
                var inCol = new List<int>();
                foreach (var kv in wins) if (cfg.SlotFor(kv.Key) == col) inCol.Add(kv.Key);
                if (inCol.Count == 0 || (only != 0 && !inCol.Contains(only))) continue;
                int x0 = wa.X + wa.Width * (col - 1) / cfg.Columns, x1 = wa.X + wa.Width * col / cfg.Columns;
                for (int i = 0; i < inCol.Count; i++)
                {
                    int y0 = wa.Y + wa.Height * i / inCol.Count, y1 = wa.Y + wa.Height * (i + 1) / inCol.Count;
                    var rect = new Rectangle(x0, y0, x1 - x0, y1 - y0);
                    rect.Inflate(cfg.Overlap, cfg.Overlap); // leicht ueberlappen: keine Haarlinien zwischen den Fenstern
                    Flatten(wins[inCol[i]]);
                    Place(wins[inCol[i]], rect, mon);
                    moved++;
                }
            }
            return moved;
        }
    }

    // ---------------------------------------------------------------- Oberflaeche
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(17, 19, 24);
        public static readonly Color Card = Color.FromArgb(29, 32, 40);
        public static readonly Color CardHover = Color.FromArgb(35, 39, 49);
        public static readonly Color Text = Color.FromArgb(236, 238, 243);
        public static readonly Color Muted = Color.FromArgb(140, 146, 160);
        public static readonly Color Accent = Color.FromArgb(242, 140, 40);
        public static readonly Color AccentHover = Color.FromArgb(255, 165, 74);
        public static readonly Color Off = Color.FromArgb(78, 83, 96);
        public static readonly Color Green = Color.FromArgb(76, 201, 122);
        public static readonly Color Amber = Color.FromArgb(240, 190, 70);

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    class FlatButton : Control
    {
        bool hover;
        public Color Fill = Theme.Accent, FillHover = Theme.AccentHover;
        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            ForeColor = Color.FromArgb(24, 20, 14);
            Font = new Font("Segoe UI Semibold", 9.75f);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = !Enabled ? Theme.Off : (hover ? FillHover : Fill);
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8))
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    // Dunkles Kontextmenue fuer den Infobereich
    class DarkMenuColors : ProfessionalColorTable
    {
        static readonly Color Line = Color.FromArgb(50, 54, 66);
        public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color MenuItemBorder { get { return Theme.CardHover; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(44, 49, 61); } }
        public override Color MenuItemSelectedGradientBegin { get { return MenuItemSelected; } }
        public override Color MenuItemSelectedGradientEnd { get { return MenuItemSelected; } }
        public override Color MenuItemPressedGradientBegin { get { return MenuItemSelected; } }
        public override Color MenuItemPressedGradientEnd { get { return MenuItemSelected; } }
        public override Color SeparatorDark { get { return Line; } }
        public override Color SeparatorLight { get { return Theme.Card; } }
        public override Color CheckBackground { get { return Theme.Card; } }
        public override Color CheckSelectedBackground { get { return MenuItemSelected; } }
        public override Color CheckPressedBackground { get { return MenuItemSelected; } }
    }

    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var mi = e.Item as ToolStripMenuItem;
            bool status = mi != null && !string.IsNullOrEmpty(mi.ShortcutKeyDisplayString) && e.Text == mi.ShortcutKeyDisplayString;
            e.TextColor = !e.Item.Enabled ? Color.FromArgb(100, 106, 120) : status ? Theme.Muted : Theme.Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Accent, 2f))
                e.Graphics.DrawLines(pen, new[] {
                    new PointF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.72f),
                    new PointF(r.X + r.Width * 0.78f, r.Y + r.Height * 0.30f) });
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Muted;
            base.OnRenderArrow(e);
        }
    }

    enum State { NotSetUp, Ready, Starting, Launcher, Running }

    class AccountRow : Control
    {
        public readonly int Index;
        public State State = State.Ready;
        public readonly FlatButton Button = new FlatButton();
        public string Title = "", Status = "";
        public event EventHandler TitleClicked;
        bool hover;
        static readonly Font TitleFont = new Font("Segoe UI Semibold", 11f);
        static readonly Font StatusFont = new Font("Segoe UI", 9f);
        static readonly Font PenFont = new Font("Segoe UI Symbol", 10f);

        public AccountRow(int index)
        {
            Index = index;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Height = 64;
            Button.Size = new Size(108, 36);
            Controls.Add(Button);
        }

        protected override void OnResize(EventArgs e)
        {
            Button.Location = new Point(Width - Button.Width - 14, (Height - Button.Height) / 2);
            base.OnResize(e);
        }
        Rectangle TitleRect { get { return new Rectangle(40, 10, Width - Button.Width - 64, 24); } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = TitleRect.Contains(e.Location);
            if (h != hover) { hover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Cursor = Cursors.Default; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (TitleRect.Contains(e.Location) && TitleClicked != null) TitleClicked(this, EventArgs.Empty);
            base.OnMouseClick(e);
        }

        public Color Dot
        {
            get
            {
                switch (State)
                {
                    case State.Running: return Theme.Green;
                    case State.Starting: case State.Launcher: return Theme.Amber;
                    case State.NotSetUp: return Color.FromArgb(60, 64, 75);
                    default: return Theme.Off;
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10))
            using (var b = new SolidBrush(BackColor)) g.FillPath(b, path);
            if (State == State.Running)
                using (var glow = new SolidBrush(Color.FromArgb(50, Theme.Green))) g.FillEllipse(glow, 13, Height / 2 - 9, 18, 18);
            using (var b = new SolidBrush(Dot)) g.FillEllipse(b, 17, Height / 2 - 5, 10, 10);
            var tr = TitleRect;
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            int tw = Math.Min(TextRenderer.MeasureText(g, Title, TitleFont, tr.Size, flags).Width, tr.Width - 22);
            TextRenderer.DrawText(g, Title, TitleFont, new Rectangle(tr.X, tr.Y, tw, tr.Height), hover ? Theme.Accent : Theme.Text, flags);
            // Stift-Symbol: Klick auf den Namen = umbenennen
            TextRenderer.DrawText(g, "✎", PenFont, new Rectangle(tr.X + tw + 2, tr.Y, 20, tr.Height), hover ? Theme.Accent : Theme.Off, flags);
            TextRenderer.DrawText(g, Status, StatusFont, new Rectangle(40, 34, Width - Button.Width - 64, 20), Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    class MainForm : Form
    {
        readonly Config cfg = Config.Load();
        readonly List<AccountRow> rows = new List<AccountRow>();
        readonly Panel list = new Panel();
        readonly Label countLabel = new Label();
        readonly FlatButton minus = new FlatButton(), plus = new FlatButton();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly DateTime[] startingUntil = new DateTime[Accounts.Max + 1];
        readonly bool[] busy = new bool[Accounts.Max + 1];
        HashSet<string> users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int refreshing;
        const int Pad = 18, RowGap = 10;

        List<int> autoStart;
        readonly FlatButton arrange = new FlatButton(), columnsBtn = new FlatButton(), startAll = new FlatButton();
        readonly ToolTip tips = new ToolTip();

        // Infobereich (Tray): der Launcher hat keine Taskleisten-Schaltflaeche.
        public const string ShowEventName = "LastWarMultiLauncherShow";
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        EventWaitHandle showEvent;
        bool allowShow, exiting, hinted, handleReady;

        void ArrangeAsync(int only)
        {
            ThreadPool.QueueUserWorkItem(_ => { try { WindowTool.Arrange(cfg, only); } catch { } });
        }

        /// <summary>Nach dem Start: warten, bis das Spielfenster da ist, dann (mehrmals, weil Unity
        /// beim Laden die Groesse noch aendert) in seine Spalte setzen.</summary>
        void ArrangeAfterStart(int n)
        {
            if (!cfg.AutoArrange || cfg.SlotFor(n) == 0) return;
            DateTime end = DateTime.Now.AddSeconds(90);
            while (DateTime.Now < end && WindowTool.Arrange(cfg, n) == 0) Thread.Sleep(1500);
            foreach (int wait in new[] { 8000, 20000 }) { Thread.Sleep(wait); try { WindowTool.Arrange(cfg, n); } catch { } }
        }

        public MainForm() : this(null, false) { }

        /// <param name="start">Accounts, die nach dem Oeffnen automatisch starten (--start 1 2 ...).</param>
        /// <param name="hidden">Nur im Infobereich starten (--tray).</param>
        public MainForm(List<int> start, bool hidden)
        {
            autoStart = start;
            allowShow = !hidden;
            Text = "Last War Multi";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.75f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(500, 300);
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Paths.Exe); } catch { }

            // Kopf
            var header = new Panel { Location = new Point(0, 0), Size = new Size(500, 84), BackColor = Theme.Bg };
            header.Paint += PaintHeader;
            Controls.Add(header);

            list.Location = new Point(Pad, 92);
            list.BackColor = Theme.Bg;
            Controls.Add(list);

            // Fuss: Anzahl Accounts
            countLabel.AutoSize = false; countLabel.ForeColor = Theme.Muted; countLabel.BackColor = Theme.Bg;
            countLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(countLabel);
            foreach (var b in new[] { minus, plus })
            {
                b.Size = new Size(32, 30); b.Fill = Theme.Card; b.FillHover = Theme.CardHover; b.ForeColor = Theme.Text;
                b.Font = new Font("Segoe UI Semibold", 12f); b.BackColor = Theme.Bg;
                Controls.Add(b);
            }
            minus.Text = "−"; plus.Text = "+";
            minus.Click += (s, e) => SetCount(cfg.Count - 1);
            plus.Click += (s, e) => SetCount(cfg.Count + 1);

            var help = new LinkLabel { Text = "Anleitung", AutoSize = true, LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, BackColor = Theme.Bg, LinkBehavior = LinkBehavior.HoverUnderline };
            help.LinkClicked += (s, e) =>
            {
                string readme = Path.Combine(Paths.AppDir, "README.md");
                try { Process.Start(readme); }
                catch { try { Process.Start("notepad.exe", Paths.Q(readme)); } catch { } }
            };
            help.Name = "help";
            Controls.Add(help);

            var layout = new LinkLabel { Text = "Anordnung einstellen …", AutoSize = true, LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, BackColor = Theme.Bg, LinkBehavior = LinkBehavior.HoverUnderline, Name = "layout" };
            layout.LinkClicked += (s, e) => OpenLayout();
            Controls.Add(layout);

            arrange.Text = "Fenster anordnen"; arrange.Size = new Size(140, 30);
            arrange.Fill = Color.FromArgb(52, 57, 70); arrange.FillHover = Color.FromArgb(64, 70, 86);
            arrange.ForeColor = Theme.Text; arrange.BackColor = Theme.Bg;
            arrange.Click += (s, e) => ArrangeAsync(0);
            Controls.Add(arrange);

            // Umschalter normal (3 Spalten) <-> Event (2 Spalten)
            columnsBtn.Size = new Size(110, 30); columnsBtn.BackColor = Theme.Bg;
            columnsBtn.Click += (s, e) => SetEvent(!cfg.Event);
            Controls.Add(columnsBtn);
            UpdateColumnsButton();

            startAll.Text = "▶  Alle starten"; startAll.Height = 40; startAll.BackColor = Theme.Bg;
            startAll.Font = new Font("Segoe UI Semibold", 10.5f);
            startAll.Click += (s, e) => StartAll();
            Controls.Add(startAll);

            SetupTray();
            BuildRows();
            timer.Interval = 2500;
            timer.Tick += (s, e) => RefreshAsync(false);
            timer.Start();
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } // dunkle Titelleiste
            if (handleReady) return;
            handleReady = true;
            RefreshAsync(true);
            // Zweiter Programmstart -> dieses Fenster aus dem Infobereich holen
            try
            {
                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                new Thread(() =>
                {
                    while (true)
                    {
                        showEvent.WaitOne();
                        try { BeginInvoke((Action)Surface); } catch { }
                    }
                }) { IsBackground = true }.Start();
            }
            catch { }
        }

        // ---- Infobereich
        void SetupTray()
        {
            try { tray.Icon = new Icon(Icon, SystemInformation.SmallIconSize); } catch { tray.Icon = SystemIcons.Application; }
            tray.Text = "Last War Multi";
            trayMenu.Renderer = new DarkMenuRenderer();
            trayMenu.ShowImageMargin = true;
            trayMenu.Opening += (s, e) => { BuildTrayMenu(); e.Cancel = false; };
            trayMenu.Items.Add("…"); // sonst oeffnet das Menue beim ersten Mal nicht
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Surface(); };
            tray.Visible = true;
        }

        static readonly Dictionary<Color, Bitmap> dots = new Dictionary<Color, Bitmap>();
        static Bitmap DotImage(Color c)
        {
            Bitmap b;
            if (dots.TryGetValue(c, out b)) return b;
            b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b))
            using (var br = new SolidBrush(c))
            { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(br, 4, 4, 8, 8); }
            dots[c] = b;
            return b;
        }

        ToolStripMenuItem MenuItem(string text, Action click)
        {
            var it = new ToolStripMenuItem(text);
            it.Click += (s, e) => click();
            return it;
        }

        void BuildTrayMenu()
        {
            var m = trayMenu.Items;
            m.Clear();
            var open = MenuItem("Last War Multi öffnen", Surface);
            open.Font = new Font(trayMenu.Font, FontStyle.Bold);
            m.Add(open);
            m.Add(new ToolStripSeparator());

            var all = MenuItem("Alle starten", StartAll);
            all.Enabled = AnyReady();
            m.Add(all);
            foreach (var row in rows)
            {
                var r = row;
                var it = MenuItem(r.Title, () =>
                {
                    if (r.State == State.NotSetUp) Surface();
                    OnStartClicked(r.Index);
                });
                it.Image = DotImage(r.Dot);
                switch (r.State)
                {
                    case State.Running: it.ShortcutKeyDisplayString = "läuft"; break;
                    case State.Starting: case State.Launcher: it.ShortcutKeyDisplayString = "startet …"; break;
                    case State.NotSetUp: it.ShortcutKeyDisplayString = "einrichten"; break;
                    default: it.ShortcutKeyDisplayString = "starten"; break;
                }
                it.Enabled = r.State == State.Ready || r.State == State.NotSetUp;
                m.Add(it);
            }
            m.Add(new ToolStripSeparator());

            m.Add(MenuItem("Fenster anordnen", () => ArrangeAsync(0)));
            var normal = MenuItem(Config.ColText(cfg.ColumnsP[0]) + " (normal)", () => SetEvent(false));
            normal.Checked = !cfg.Event;
            var ev = MenuItem(Config.ColText(cfg.ColumnsP[1]) + " (Event)", () => SetEvent(true));
            ev.Checked = cfg.Event;
            m.Add(normal); m.Add(ev);
            m.Add(MenuItem("Anordnung einstellen …", OpenLayout));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("Beenden", ExitApp));
        }

        /// <summary>Fenster aus dem Infobereich holen und nach vorne bringen.</summary>
        void Surface()
        {
            allowShow = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            try { SetForegroundWindow(Handle); } catch { }
        }

        void HideToTray()
        {
            Hide();
            if (hinted) return;
            hinted = true;
            tray.ShowBalloonTip(4000, "Last War Multi läuft weiter",
                "Hier im Infobereich. Rechtsklick auf das Symbol für alle Aktionen, Beenden ebenfalls dort.", ToolTipIcon.None);
        }

        void ExitApp()
        {
            exiting = true;
            tray.Visible = false;
            Close();
            Application.Exit();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!allowShow)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle(); // Status/Titel laufen auch versteckt
            }
            base.SetVisibleCore(value);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) { HideToTray(); WindowState = FormWindowState.Normal; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        // ---- Spalten-Umschalter und Anordnung
        void UpdateColumnsButton()
        {
            columnsBtn.Text = "▥  " + Config.ColText(cfg.Columns);
            bool ev = cfg.Event;
            columnsBtn.Fill = ev ? Theme.Amber : Color.FromArgb(52, 57, 70);
            columnsBtn.FillHover = ev ? Color.FromArgb(255, 210, 110) : Color.FromArgb(64, 70, 86);
            columnsBtn.ForeColor = ev ? Color.FromArgb(24, 20, 14) : Theme.Text;
            tips.SetToolTip(columnsBtn, ev
                ? "Event-Modus aktiv. Klicken: zurück auf " + Config.ColText(cfg.ColumnsP[0])
                : "Klicken: Event-Modus mit " + Config.ColText(cfg.ColumnsP[1]) + " (mehr Platz je Spiel)");
            columnsBtn.Invalidate();
        }

        void SetEvent(bool on)
        {
            if (cfg.Event == on) return;
            cfg.Event = on;
            cfg.Save();
            UpdateColumnsButton();
            ArrangeAsync(0);
        }

        void OpenLayout()
        {
            Surface();
            if (LayoutDialog.Show(this, cfg)) { cfg.Save(); UpdateColumnsButton(); ArrangeAsync(0); }
        }

        // ---- Alle starten
        bool AnyReady()
        {
            foreach (var r in rows) if (r.State == State.Ready && !busy[r.Index]) return true;
            return false;
        }

        void StartAll()
        {
            if (!File.Exists(Paths.Launcher)) { OnStartClicked(1); return; } // zeigt die Fehlermeldung einmal
            foreach (var r in rows.ToArray())
                if (r.State == State.Ready && !busy[r.Index]) OnStartClicked(r.Index);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var r = new Rectangle(Pad, 20, 44, 44);
            Icon ico = null;
            try { ico = new Icon(Path.Combine(Paths.GameRoot, "icon.ico"), 48, 48); } catch { }
            if (ico != null) { using (var bmp = ico.ToBitmap()) g.DrawImage(bmp, r); ico.Dispose(); }
            else using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, r);
            using (var f = new Font("Segoe UI Semibold", 15f))
                TextRenderer.DrawText(g, "Last War Multi", f, new Point(Pad + 56, 18), Theme.Text);
            TextRenderer.DrawText(g, "Mehrere Accounts gleichzeitig spielen", Font, new Point(Pad + 58, 47), Theme.Muted);
            using (var pen = new Pen(Color.FromArgb(38, 42, 52))) g.DrawLine(pen, Pad, 83, ClientSize.Width - Pad, 83);
        }

        void BuildRows()
        {
            list.SuspendLayout();
            foreach (var r in rows) { list.Controls.Remove(r); r.Dispose(); }
            rows.Clear();
            int w = ClientSize.Width - 2 * Pad, y = 0;
            for (int n = 1; n <= cfg.Count; n++)
            {
                var row = new AccountRow(n) { Location = new Point(0, y), Width = w };
                int idx = n;
                row.Button.Click += (s, e) => OnStartClicked(idx);
                row.TitleClicked += (s, e) => Rename(idx);
                rows.Add(row);
                list.Controls.Add(row);
                y += row.Height + RowGap;
            }
            list.Size = new Size(w, Math.Max(0, y - RowGap));
            list.ResumeLayout();

            startAll.SetBounds(Pad, list.Bottom + 14, w, 40);
            int footY = startAll.Bottom + 16;
            countLabel.Text = "Accounts: " + cfg.Count;
            countLabel.SetBounds(Pad, footY, 96, 30);
            minus.Location = new Point(Pad + 98, footY);
            plus.Location = new Point(Pad + 134, footY);
            minus.Enabled = cfg.Count > 1; plus.Enabled = cfg.Count < Accounts.Max;
            arrange.Location = new Point(ClientSize.Width - Pad - arrange.Width, footY);
            columnsBtn.Location = new Point(arrange.Left - 8 - columnsBtn.Width, footY);
            var help = Controls["help"];
            help.Location = new Point(ClientSize.Width - Pad - help.PreferredSize.Width, footY + 44);
            Controls["layout"].Location = new Point(Pad - 2, footY + 44);
            ClientSize = new Size(ClientSize.Width, footY + 44 + 20 + Pad);
            UpdateRows(null);
        }

        void SetCount(int n)
        {
            n = Math.Max(1, Math.Min(Accounts.Max, n));
            if (n == cfg.Count) return;
            cfg.Count = n; cfg.Save();
            BuildRows();
            RefreshAsync(true);
        }

        void Rename(int n)
        {
            string name = Prompt.Show(this, "Charaktername für Account " + n, cfg.Names[n] ?? "");
            if (name == null) return;
            cfg.Names[n] = name.Trim(); // leer = Standardname
            cfg.Save();
            RefreshAsync(false); // Fenstertitel sofort anpassen
            UpdateRows(null);
        }

        // ---- Status
        List<GameProc> lastProcs = new List<GameProc>();

        void RefreshAsync(bool withUsers)
        {
            if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var procs = Procs.Query();
                try { WindowTool.ApplyTitles(cfg, procs); } catch { }
                HashSet<string> u = withUsers ? Accounts.ExistingUsers() : null;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (u != null) users = u;
                        UpdateRows(procs);
                        if (u != null && autoStart != null)
                        {
                            var todo = autoStart; autoStart = null;
                            foreach (int n in todo)
                            {
                                var row = rows.Find(r => r.Index == n);
                                if (row != null && row.State == State.Ready) OnStartClicked(n);
                            }
                        }
                    }));
                }
                catch { }
                Interlocked.Exchange(ref refreshing, 0);
            });
        }

        void UpdateRows(List<GameProc> procs)
        {
            if (procs != null) lastProcs = procs;
            var game = new bool[Accounts.Max + 1];
            var launcher = new bool[Accounts.Max + 1];
            foreach (var p in lastProcs)
            {
                int i = Accounts.IndexForOwner(p.Owner);
                if (i == 0) continue;
                if (p.Name.Equals("LastWar.exe", StringComparison.OrdinalIgnoreCase)) game[i] = true; else launcher[i] = true;
            }
            foreach (var row in rows)
            {
                int n = row.Index;
                bool setUp = n == 1 || users.Count == 0 || users.Contains(Accounts.UserFor(n));
                if (game[n]) startingUntil[n] = DateTime.MinValue;
                State st;
                if (!setUp) st = State.NotSetUp;
                else if (game[n]) st = State.Running;
                else if (launcher[n]) st = State.Launcher;
                else if (busy[n] || DateTime.Now < startingUntil[n]) st = State.Starting;
                else st = State.Ready;

                row.State = st;
                row.Title = cfg.NameFor(n);
                switch (st)
                {
                    case State.NotSetUp: row.Status = "Noch nicht eingerichtet"; row.Button.Text = "Einrichten"; break;
                    case State.Running: row.Status = "Läuft"; row.Button.Text = "Läuft"; break;
                    case State.Launcher: row.Status = "Launcher ist offen …"; row.Button.Text = "Startet …"; break;
                    case State.Starting: row.Status = n == 1 ? "Wird gestartet …" : "Wird gestartet (Daten abgleichen) …"; row.Button.Text = "Startet …"; break;
                    default: row.Status = n == 1 ? "Bereit · dein normales Spiel" : "Bereit · Windows-Benutzer " + Accounts.UserFor(n); row.Button.Text = "Starten"; break;
                }
                row.Button.Enabled = st == State.Ready || st == State.NotSetUp;
                bool secondary = st == State.NotSetUp;
                row.Button.Fill = secondary ? Color.FromArgb(52, 57, 70) : Theme.Accent;
                row.Button.FillHover = secondary ? Color.FromArgb(64, 70, 86) : Theme.AccentHover;
                row.Button.ForeColor = secondary ? Theme.Text : Color.FromArgb(24, 20, 14);
                row.Invalidate();
            }

            int running = 0;
            foreach (var row in rows) if (row.State == State.Running) running++;
            startAll.Enabled = AnyReady();
            startAll.Text = running > 0 && running == rows.Count ? "✓  Alle laufen" : "▶  Alle starten";
            string tip = "Last War Multi · " + running + " von " + rows.Count + " laufen" + (cfg.Event ? " · Event" : "");
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        // ---- Starten
        void OnStartClicked(int n)
        {
            var row = rows.Find(r => r.Index == n);
            if (row == null || busy[n]) return;
            string user = Accounts.UserFor(n);

            if (row.State == State.NotSetUp)
            {
                Surface();
                if (MessageBox.Show(this,
                    "Für Account " + n + " wird ein eigener Windows-Benutzer \"" + user + "\" angelegt.\n\n" +
                    "Du bestätigst gleich eine Administrator-Abfrage und vergibst im Fenster ein Passwort.\n" +
                    "Beim ersten Start fragt Windows dieses Passwort noch einmal ab und merkt es sich dann.",
                    "Account " + n + " einrichten", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                RunSetup(user, n);
                return;
            }

            if (!File.Exists(Paths.Launcher))
            {
                Surface();
                MessageBox.Show(this, "Last War ist nicht unter\n" + Paths.GameRoot + "\ninstalliert.", "Last War Multi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (n > 1 && !Accounts.HasGameAccess(user))
            {
                Surface();
                if (MessageBox.Show(this, user + " hat keinen Zugriff mehr auf den Spielordner (z. B. nach einem Update).\n\nJetzt neu einrichten? Der Benutzer und sein Login bleiben erhalten.",
                    "Zugriff fehlt", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) RunSetup(user, n);
                return;
            }

            busy[n] = true;
            startingUntil[n] = DateTime.Now.AddMinutes(3);
            UpdateRows(null);
            bool needsPassword = n > 1 && !Accounts.HasSavedCred(user);
            int ticket;
            lock (startGate) ticket = nextTicket++;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error = null;
                try
                {
                    // Starts nacheinander: erst wenn ein Spiel laeuft (und seine Sperre angelegt hat),
                    // kann die Sperre fuer das naechste freigegeben werden.
                    WaitTurn(ticket);
                    try
                    {
                        ReleaseAllLocks();
                        if (n == 1)
                            Process.Start(new ProcessStartInfo(Paths.Launcher) { WorkingDirectory = Paths.GameRoot, UseShellExecute = true });
                        else
                            error = StartAs(user, needsPassword);
                        if (error == null) WaitForGame(n, 180);
                    }
                    finally { NextTurn(); }
                    if (error == null) ThreadPool.QueueUserWorkItem(__ => { try { ArrangeAfterStart(n); } catch { } });
                }
                catch (Exception ex) { error = ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    busy[n] = false;
                    if (error != null)
                    {
                        startingUntil[n] = DateTime.MinValue;
                        Surface();
                        MessageBox.Show(this, error, "Account " + n + " starten", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    RefreshAsync(false);
                }));
            });
        }

        // Starts laufen strikt in Klick-Reihenfolge nacheinander ab.
        static readonly object startGate = new object();
        static int nextTicket, serving;
        static void WaitTurn(int ticket) { lock (startGate) while (ticket != serving) Monitor.Wait(startGate); }
        static void NextTurn() { lock (startGate) { serving++; Monitor.PulseAll(startGate); } }

        static void WaitForGame(int n, int seconds)
        {
            DateTime end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end)
            {
                foreach (var p in Procs.Query())
                    if (p.Name.Equals("LastWar.exe", StringComparison.OrdinalIgnoreCase) && Accounts.IndexForOwner(p.Owner) == n)
                    {
                        Thread.Sleep(5000); // Spiel legt seine Sperre an
                        return;
                    }
                Thread.Sleep(2000);
            }
        }

        /// <summary>Gibt die Einzelinstanz-Sperre frei, egal welcher Account sie gerade haelt.</summary>
        void ReleaseAllLocks()
        {
            LockTool.ReleaseOwn();
            if (!LockTool.GameLockExists()) return;
            foreach (var p in Procs.Query())
            {
                if (!p.Name.Equals("LastWar.exe", StringComparison.OrdinalIgnoreCase)) continue;
                int i = Accounts.IndexForOwner(p.Owner);
                if (i < 2 || !Accounts.HasSavedCred(p.Owner)) continue;
                Accounts.Run("runas.exe", Accounts.RunasArgs(p.Owner, "--release"), 20000);
            }
            for (int t = 0; t < 40 && LockTool.GameLockExists(); t++) Thread.Sleep(250);
        }

        string StartAs(string user, bool needsPassword)
        {
            string args = Accounts.RunasArgs(user, "--inner " + Paths.Q(Paths.GameRoot) + " " + Paths.Q(Paths.OwnData));
            if (!needsPassword)
            {
                int code;
                string output = Accounts.Run("runas.exe", args, 30000, out code);
                if (code == 0) return null;
                // gespeichertes Passwort ungueltig -> sichtbar neu abfragen
            }
            using (var p = Process.Start(new ProcessStartInfo("runas.exe", args) { UseShellExecute = true }))
            {
                p.WaitForExit();
                if (p.ExitCode != 0)
                    return "Windows konnte nicht als " + user + " starten (Passwort falsch?).\nBitte noch einmal auf Starten klicken.";
            }
            return null;
        }

        void RunSetup(string user, int n)
        {
            string script = Path.Combine(Paths.AppDir, "Setup-Account.ps1");
            string args = "-NoProfile -ExecutionPolicy Bypass -File " + Paths.Q(script) + " -UserName " + user +
                " -GameRoot " + Paths.Q(Paths.GameRoot) + " -DataRoot " + Paths.Q(Paths.OwnData);
            busy[n] = true; UpdateRows(null);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo("powershell.exe", args) { UseShellExecute = true, Verb = "runas" }))
                        p.WaitForExit();
                }
                catch { } // UAC abgelehnt
                BeginInvoke((Action)(() => { busy[n] = false; RefreshAsync(true); }));
            });
        }
    }

    static class LayoutDialog
    {
        static ComboBox Combo(int x, int y, int w)
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Location = new Point(x, y), Width = w,
                BackColor = Theme.Card, ForeColor = Theme.Text };
        }
        static Label Lbl(string text, int x, int y, Color c)
        {
            return new Label { Text = text, Location = new Point(x, y + 3), AutoSize = true, ForeColor = c, BackColor = Theme.Bg };
        }

        /// <summary>Dialog fuer Spalten, Monitor und Platz je Account. true = gespeichert.</summary>
        public static bool Show(IWin32Window owner, Config cfg)
        {
            using (var f = new Form())
            {
                f.Text = "Anordnung der Spielfenster – " + (cfg.Event ? "Event-Modus" : "Normal"); f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MinimizeBox = false; f.MaximizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent; f.ShowInTaskbar = false;
                f.BackColor = Theme.Bg; f.ForeColor = Theme.Text; f.Font = new Font("Segoe UI", 9.75f);
                int y = 16;
                f.Controls.Add(Lbl("Bildschirm aufteilen in", 16, y, Theme.Text));
                var cols = Combo(224, y, 180);
                for (int i = 1; i <= 6; i++) cols.Items.Add(i == 1 ? "1 Spalte" : i + " Spalten");
                cols.SelectedIndex = cfg.Columns - 1;
                f.Controls.Add(cols);
                y += 38;

                // Hauptmonitor zuerst - gleiche Reihenfolge wie WindowTool.Monitors()
                var screens = new List<Screen>(Screen.AllScreens);
                screens.Sort((a, b) => b.Primary.CompareTo(a.Primary));
                screens = new List<Screen>(screens);
                ComboBox mon = null;
                if (screens.Count > 1)
                {
                    f.Controls.Add(Lbl("Monitor", 16, y, Theme.Text));
                    mon = Combo(224, y, 180);
                    for (int i = 0; i < screens.Count; i++)
                        mon.Items.Add("Monitor " + (i + 1) + (screens[i].Primary ? " (Haupt)" : "") + "  " + screens[i].Bounds.Width + "×" + screens[i].Bounds.Height);
                    mon.SelectedIndex = Math.Min(cfg.Monitor, screens.Count - 1);
                    f.Controls.Add(mon);
                    y += 38;
                }

                f.Controls.Add(Lbl("Platz der Spiele (Spalten von links gezählt):", 16, y + 4, Theme.Muted));
                y += 34;
                var slots = new ComboBox[cfg.Count + 1];
                for (int n = 1; n <= cfg.Count; n++)
                {
                    f.Controls.Add(Lbl(cfg.NameFor(n), 16, y, Theme.Text));
                    slots[n] = Combo(224, y, 180);
                    f.Controls.Add(slots[n]);
                    y += 34;
                }
                Action fill = () =>
                {
                    int c = cols.SelectedIndex + 1;
                    for (int n = 1; n <= cfg.Count; n++)
                    {
                        int keep = slots[n].Items.Count == 0 ? cfg.SlotFor(n) : (slots[n].SelectedIndex == slots[n].Items.Count - 1 ? 0 : slots[n].SelectedIndex + 1);
                        slots[n].Items.Clear();
                        for (int i = 1; i <= c; i++) slots[n].Items.Add("Spalte " + i + (i == 1 ? " (links)" : i == c ? " (rechts)" : ""));
                        slots[n].Items.Add("nicht anordnen");
                        slots[n].SelectedIndex = keep == 0 ? c : Math.Min(keep, c) - 1;
                    }
                };
                fill();
                cols.SelectedIndexChanged += (s, e) => fill();

                var auto = new CheckBox { Text = "Beim Starten automatisch anordnen", Checked = cfg.AutoArrange, Location = new Point(16, y + 6), AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg };
                f.Controls.Add(auto);
                y += 40;
                f.Controls.Add(Lbl("Mehrere Spiele in einer Spalte werden übereinander gestapelt.", 16, y, Theme.Muted));
                y += 34;

                var ok = new FlatButton { Text = "Speichern", Size = new Size(110, 34), Location = new Point(294, y), BackColor = Theme.Bg };
                var cancel = new FlatButton { Text = "Abbrechen", Size = new Size(110, 34), Location = new Point(176, y), BackColor = Theme.Bg, Fill = Theme.Card, FillHover = Theme.CardHover, ForeColor = Theme.Text };
                ok.Click += (s, e) => { f.DialogResult = DialogResult.OK; f.Close(); };
                cancel.Click += (s, e) => { f.DialogResult = DialogResult.Cancel; f.Close(); };
                f.Controls.Add(ok); f.Controls.Add(cancel);
                f.ClientSize = new Size(420, y + 34 + 16);

                if (f.ShowDialog(owner) != DialogResult.OK) return false;
                cfg.Columns = cols.SelectedIndex + 1;
                if (mon != null) cfg.Monitor = mon.SelectedIndex;
                cfg.AutoArrange = auto.Checked;
                for (int n = 1; n <= cfg.Count; n++)
                    cfg.Slots[n] = slots[n].SelectedIndex == slots[n].Items.Count - 1 ? 0 : slots[n].SelectedIndex + 1;
                return true;
            }
        }
    }

    static class Prompt
    {
        public static string Show(IWin32Window owner, string title, string value)
        {
            using (var f = new Form())
            {
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MinimizeBox = false; f.MaximizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent; f.ClientSize = new Size(340, 112);
                f.BackColor = Theme.Bg; f.ForeColor = Theme.Text; f.Font = new Font("Segoe UI", 9.75f); f.ShowInTaskbar = false;
                var tb = new TextBox { Text = value, Location = new Point(16, 18), Width = 308, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                var ok = new FlatButton { Text = "Speichern", Size = new Size(100, 32), Location = new Point(224, 64), BackColor = Theme.Bg };
                var cancel = new FlatButton { Text = "Abbrechen", Size = new Size(100, 32), Location = new Point(116, 64), BackColor = Theme.Bg, Fill = Theme.Card, FillHover = Theme.CardHover, ForeColor = Theme.Text };
                ok.Click += (s, e) => { f.DialogResult = DialogResult.OK; f.Close(); };
                cancel.Click += (s, e) => { f.DialogResult = DialogResult.Cancel; f.Close(); };
                tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { f.DialogResult = DialogResult.OK; f.Close(); } else if (e.KeyCode == Keys.Escape) f.Close(); };
                f.Controls.Add(tb); f.Controls.Add(ok); f.Controls.Add(cancel);
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text : null;
            }
        }
    }
}


// ASCII Planets: spinning ASCII-art worlds as a live desktop wallpaper.
// Everything (the player and all the worlds) is in this one exe. Run it once to install.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Info
{
    public const string Name = "ASCII Planets";
    public const string Version = "2.6";
    public const string Publisher = "Chance Shepherd";
    public const string Url = "https://github.com/chanceashepherd-cell/ascii-spin-wallpapers";
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
    public static readonly string InstallExe = Path.Combine(InstallDir, "AsciiPlanets.exe");
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);
    public static readonly string SettingsFile = Path.Combine(DataDir, "settings.ini");
    public static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AsciiPlanets";
    public static string ExePath { get { return Path.GetFullPath(Application.ExecutablePath); } }
    public static bool RunningInstalled { get { return string.Equals(ExePath, Path.GetFullPath(InstallExe), StringComparison.OrdinalIgnoreCase); } }
}

/// A small text log in %APPDATA%\ASCII Planets\log.txt, so problems can be traced after the fact.
static class Log
{
    static readonly string File_ = Path.Combine(Info.DataDir, "log.txt");
    static readonly object gate = new object();
    public static void Write(string line)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Info.DataDir);
                var fi = new FileInfo(File_);
                if (fi.Exists && fi.Length > 256 * 1024)  // keep it small: start over, keeping the last bit
                {
                    string keep = File.ReadAllText(File_);
                    File.WriteAllText(File_, keep.Substring(keep.Length - 32 * 1024));
                }
                File.AppendAllText(File_, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
            }
        }
        catch { }
    }
}

// ---------------------------------------------------------------------------------- the worlds

class WorldFile { public string Body, Resource, FilePath; public int W, H; }

/// All the worlds this exe knows: built in as resources, plus any extra .asciiloop files next to the exe.
static class Library
{
    public static readonly string[] Order = { "sun", "mercury", "venus", "earth", "moon", "mars", "jupiter", "saturn", "uranus", "neptune", "pluto" };
    static readonly Regex FileRx = new Regex(@"^(.+)_(\d+)x(\d+)\.asciiloop$", RegexOptions.IgnoreCase);
    static readonly Regex ThumbRx = new Regex(@"^thumb_(.+)\.png$", RegexOptions.IgnoreCase);
    public static readonly Dictionary<string, List<WorldFile>> Worlds = new Dictionary<string, List<WorldFile>>(StringComparer.OrdinalIgnoreCase);
    public static readonly Dictionary<string, Image> Thumbs = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
    public static readonly List<string> Names = new List<string>();

    public static void Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var res in asm.GetManifestResourceNames())
        {
            var m = FileRx.Match(res);
            if (m.Success) Add(new WorldFile { Body = m.Groups[1].Value.ToLowerInvariant(), Resource = res, W = int.Parse(m.Groups[2].Value), H = int.Parse(m.Groups[3].Value) });
            var t = ThumbRx.Match(res);
            if (t.Success) using (var s = asm.GetManifestResourceStream(res)) Thumbs[t.Groups[1].Value] = new Bitmap(Image.FromStream(s));
        }
        string dir = Path.GetDirectoryName(Info.ExePath);
        foreach (var f in Directory.GetFiles(dir, "*.asciiloop"))
        {
            var m = FileRx.Match(Path.GetFileName(f));
            if (m.Success) Add(new WorldFile { Body = m.Groups[1].Value.ToLowerInvariant(), FilePath = f, W = int.Parse(m.Groups[2].Value), H = int.Parse(m.Groups[3].Value) });
        }
        foreach (var f in Directory.GetFiles(dir, "thumb_*.png"))
            try { using (var img = Image.FromFile(f)) Thumbs[ThumbRx.Match(Path.GetFileName(f)).Groups[1].Value] = new Bitmap(img); } catch { }
        foreach (var b in Order) if (Worlds.ContainsKey(b)) Names.Add(b);
        var rest = new List<string>(Worlds.Keys); rest.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var b in rest) if (!Names.Contains(b)) Names.Add(b);
    }

    static void Add(WorldFile f)
    {
        if (!Worlds.ContainsKey(f.Body)) Worlds[f.Body] = new List<WorldFile>();
        Worlds[f.Body].Add(f);
    }

    public static string Title(string body) { return body.Length == 0 ? body : char.ToUpperInvariant(body[0]) + body.Substring(1); }

    /// The render whose shape best matches the monitor (the player scales it to the exact size).
    public static WorldFile Best(string body, Rectangle mon)
    {
        List<WorldFile> files;
        if (!Worlds.TryGetValue(body, out files)) return null;
        double want = Math.Log((double)mon.Width / mon.Height);
        WorldFile best = null; double score = double.MaxValue;
        foreach (var f in files)
        {
            double s = Math.Abs(Math.Log((double)f.W / f.H) - want) * 10 + Math.Abs(Math.Log((double)f.H / mon.Height));
            if (s < score) { score = s; best = f; }
        }
        return best;
    }

    public static byte[] Read(WorldFile f)
    {
        if (f.FilePath != null) return File.ReadAllBytes(f.FilePath);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(f.Resource))
        using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }
}

// ---------------------------------------------------------------------------------- settings

class Settings
{
    public readonly Dictionary<string, string> Assign = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // DISPLAYn -> body | none
    public string Pause = "hidden";  // hidden | focus | maximized | never
    public bool Colors = true;
    public bool LockScreen = false;  // also put the still on the lock screen
    // bookkeeping, kept as written: "still.<screen>" = what's on that screen's wallpaper, "orig.<screen>" /
    // "orig.lock" = backups of the original wallpaper and lock screen to restore later
    public readonly Dictionary<string, string> Extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public double Speed = 1.0;
    public bool Existed;

    public static Settings Load()
    {
        var s = new Settings();
        if (!File.Exists(Info.SettingsFile)) return s;
        s.Existed = true;
        foreach (string raw in File.ReadAllLines(Info.SettingsFile))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
            switch (key.ToLowerInvariant())
            {
                case "pause": s.Pause = val.ToLowerInvariant(); break;
                case "colors": s.Colors = !(val.Equals("off", StringComparison.OrdinalIgnoreCase) || val == "0"); break;
                case "speed":
                    double sp;
                    if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sp) && sp > 0) s.Speed = sp;
                    break;
                case "lockscreen": s.LockScreen = val.Equals("on", StringComparison.OrdinalIgnoreCase) || val == "1"; break;
                default:
                    if (key.Contains(".")) s.Extra[key] = val; else s.Assign[key] = val.ToLowerInvariant();
                    break;
            }
        }
        return s;
    }

    public void Save()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# ASCII Planets settings (easiest to change from the tray icon).");
        sb.AppendLine("# <monitor> = " + string.Join(" | ", Library.Names) + " | none");
        foreach (var kv in Assign) sb.AppendLine(kv.Key + " = " + kv.Value);
        sb.AppendLine("# pause = hidden (only when windows cover it) | focus (whenever another app is in use) | maximized | never");
        sb.AppendLine("pause = " + Pause);
        sb.AppendLine("colors = " + (Colors ? "on" : "off"));
        sb.AppendLine("lockscreen = " + (LockScreen ? "on" : "off"));
        foreach (var kv in Extra) sb.AppendLine(kv.Key + " = " + kv.Value);
        sb.AppendLine("speed = " + Speed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try { Directory.CreateDirectory(Info.DataDir); File.WriteAllText(Info.SettingsFile, sb.ToString()); } catch { }
    }
}

// ---------------------------------------------------------------------------------- install / uninstall

static class Installer
{
    public static bool StartupEnabled
    {
        get { using (var k = Registry.CurrentUser.OpenSubKey(Info.RunKey)) return k != null && k.GetValue(Info.Name) != null; }
    }

    public static void SetStartup(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Info.RunKey))
        {
            if (on) k.SetValue(Info.Name, StartupCommand(Info.ExePath));
            else k.DeleteValue(Info.Name, false);
        }
        if (on) CreateLogonTask(Info.ExePath); else DeleteLogonTask();
    }

    static string StartupCommand(string exe) { return "\"" + exe + "\" --startup"; }

    const string TaskName = "ASCII Planets";

    static int Schtasks(string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            p.WaitForExit(10000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch { return -1; }
    }

    /// A task that runs the moment you log in. The normal startup list is held back by Windows for a while
    /// after login; a logon task isn't, so the planet is up much sooner. (The startup entry stays as a fallback.)
    public static void CreateLogonTask(string exe)
    {
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            "<RegistrationInfo><Description>Starts ASCII Planets when you log in.</Description></RegistrationInfo>" +
            "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId></LogonTrigger></Triggers>" +
            "<Principals><Principal id=\"Author\"><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
            "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>" +
            "<Actions Context=\"Author\"><Exec><Command>\"" + System.Security.SecurityElement.Escape(exe) + "\"</Command><Arguments>--startup</Arguments></Exec></Actions></Task>";
        string tmp = Path.Combine(Path.GetTempPath(), "asciiplanets_task.xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            int code = Schtasks("/create /tn \"" + TaskName + "\" /xml \"" + tmp + "\" /f");
            Log.Write(code == 0 ? "logon task set up" : "couldn't set up logon task (" + code + "), the startup entry still works");
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public static void DeleteLogonTask() { Schtasks("/delete /tn \"" + TaskName + "\" /f"); }
    static bool LogonTaskExists() { return Schtasks("/query /tn \"" + TaskName + "\"") == 0; }

    /// Bring older installs up to date: --startup on the startup entry, and the logon task.
    public static void UpgradeStartupEntry()
    {
        if (!Info.RunningInstalled) return;
        try
        {
            bool enabled;
            using (var k = Registry.CurrentUser.OpenSubKey(Info.RunKey, true))
            {
                var v = k == null ? null : k.GetValue(Info.Name) as string;
                enabled = v != null;
                if (v != null && v.IndexOf("--startup", StringComparison.OrdinalIgnoreCase) < 0) k.SetValue(Info.Name, StartupCommand(Info.InstallExe));
            }
            if (enabled && !LogonTaskExists()) CreateLogonTask(Info.InstallExe);
        }
        catch { }
    }

    /// Ask a running copy to quit (and wait for it), e.g. before replacing its exe.
    public static void StopRunning()
    {
        try { using (var quit = EventWaitHandle.OpenExisting("ASCIIPlanets.Quit")) quit.Set(); } catch { }
        int me = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcessesByName("AsciiPlanets"))
            if (p.Id != me)
                try { if (!p.WaitForExit(5000)) p.Kill(); } catch { }
    }

    /// Copy this exe into %LOCALAPPDATA%\Programs, add a Start menu entry and an entry in Settings > Apps.
    public static void Install(bool startWithWindows)
    {
        StopRunning();
        Directory.CreateDirectory(Info.InstallDir);
        if (!Info.RunningInstalled) File.Copy(Info.ExePath, Info.InstallExe, true);
        Shortcut(Info.StartMenuLink, Info.InstallExe, "Spinning ASCII planets on your desktop");
        using (var k = Registry.CurrentUser.CreateSubKey(Info.UninstallKey))
        {
            k.SetValue("DisplayName", Info.Name);
            k.SetValue("DisplayVersion", Info.Version);
            k.SetValue("Publisher", Info.Publisher);
            k.SetValue("DisplayIcon", Info.InstallExe);
            k.SetValue("InstallLocation", Info.InstallDir);
            k.SetValue("URLInfoAbout", Info.Url);
            k.SetValue("UninstallString", "\"" + Info.InstallExe + "\" --uninstall");
            k.SetValue("EstimatedSize", (int)(new FileInfo(Info.InstallExe).Length / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(Info.RunKey))
        {
            if (startWithWindows) k.SetValue(Info.Name, StartupCommand(Info.InstallExe));
            else k.DeleteValue(Info.Name, false);
        }
        if (startWithWindows) CreateLogonTask(Info.InstallExe); else DeleteLogonTask();
    }

    /// Remove everything Install added and put the original wallpaper and lock screen back
    /// (call DeleteFolderAfterExit as the very last step).
    public static void Uninstall()
    {
        try { Backdrop.RestoreAll(Settings.Load()); } catch (Exception e) { Log.Write("restore on uninstall: " + e.Message); }
        DeleteLogonTask();
        using (var k = Registry.CurrentUser.CreateSubKey(Info.RunKey)) k.DeleteValue(Info.Name, false);
        Registry.CurrentUser.DeleteSubKeyTree(Info.UninstallKey, false);
        try { File.Delete(Info.StartMenuLink); } catch { }
        try { if (Directory.Exists(Info.DataDir)) Directory.Delete(Info.DataDir, true); } catch { }
    }

    /// The running exe can't delete its own folder, so a hidden cmd retries for a few seconds after we exit.
    public static void DeleteFolderAfterExit()
    {
        if (!Directory.Exists(Info.InstallDir)) return;
        string d = "\"" + Info.InstallDir + "\"";
        Process.Start(new ProcessStartInfo("cmd.exe", "/c for /l %i in (1,1,20) do (ping 127.0.0.1 -n 2 > nul & rmdir /s /q " + d + " 2> nul & if not exist " + d + " exit)")
        { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    static void Shortcut(string lnk, string target, string description)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(t);
        object s = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
        Type st = s.GetType();
        st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, s, new object[] { target });
        st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, s, new object[] { Path.GetDirectoryName(target) });
        st.InvokeMember("Description", BindingFlags.SetProperty, null, s, new object[] { description });
        st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, s, new object[] { target + ",0" });
        st.InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
        Marshal.FinalReleaseComObject(s); Marshal.FinalReleaseComObject(shell);
    }
}

// ---------------------------------------------------------------------------------- the still wallpaper

/// Puts a still of each screen's world in Windows' own wallpaper (and, optionally, the lock screen), so the
/// planet is there from the moment you log in, before the app has even started. Originals are backed up
/// and put back when a screen is set to off, on exit from the tray, and on uninstall.
static class Backdrop
{
    static readonly string StillDir = Path.Combine(Info.DataDir, "stills"), OrigDir = Path.Combine(Info.DataDir, "original");

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        N.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(int options, uint slideshowTick);
        void GetSlideshowOptions(out int options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorID, int direction);
        int GetStatus();
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }
    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")] class DesktopWallpaperClass { }

    static IDesktopWallpaper Api() { return (IDesktopWallpaper)new DesktopWallpaperClass(); }

    /// Windows' id for the monitor at these bounds (closest match).
    static string MonitorId(IDesktopWallpaper dw, Rectangle b)
    {
        string best = null; long bestD = long.MaxValue;
        uint n = dw.GetMonitorDevicePathCount();
        for (uint i = 0; i < n; i++)
        {
            string id;
            N.RECT r;
            try { id = dw.GetMonitorDevicePathAt(i); r = dw.GetMonitorRECT(id); } catch { continue; }
            long d = Math.Abs((long)r.L - b.Left) + Math.Abs((long)r.T - b.Top) + Math.Abs((long)(r.R - r.L) - b.Width);
            if (d < bestD) { bestD = d; best = id; }
        }
        return best;
    }

    static string Backup(string path, string name)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return path ?? "";
        // never treat one of our own stills as somebody's original wallpaper; fall back to any real backup
        if (path.StartsWith(StillDir, StringComparison.OrdinalIgnoreCase) || path.StartsWith(OrigDir, StringComparison.OrdinalIgnoreCase))
        {
            if (path.StartsWith(OrigDir, StringComparison.OrdinalIgnoreCase)) return path;
            var any = Directory.Exists(OrigDir) ? Directory.GetFiles(OrigDir, "*.*") : new string[0];
            foreach (var f in any) if (!Path.GetFileName(f).StartsWith("lockscreen", StringComparison.OrdinalIgnoreCase)) return f;
            return "";
        }
        Directory.CreateDirectory(OrigDir);
        string copy = Path.Combine(OrigDir, name + Path.GetExtension(path));
        File.Copy(path, copy, true);
        return copy;
    }

    /// Make this screen's Windows wallpaper the still of what it's showing (wall must still be at frame 0).
    public static void ShowStill(Settings s, Screen screen, Wall w, string stillKey)
    {
        string id = PickerForm.Id(screen), cur;
        if (s.Extra.TryGetValue("still." + id, out cur) && cur == stillKey) return;  // already showing this
        Directory.CreateDirectory(StillDir);
        string png = Path.Combine(StillDir, id + "_" + ((uint)stillKey.GetHashCode()).ToString("x8") + ".png");
        w.SaveStill(png);
        var dw = Api();
        string mid = MonitorId(dw, screen.Bounds);
        if (mid == null) { Log.Write("no wallpaper monitor found for " + id); return; }
        if (!s.Extra.ContainsKey("orig." + id)) s.Extra["orig." + id] = Backup(dw.GetWallpaper(mid), id);
        dw.SetWallpaper(mid, png);
        foreach (var f in Directory.GetFiles(StillDir, id + "_*.png"))
            if (!f.Equals(png, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }
        s.Extra["still." + id] = stillKey;
        s.Extra["stillfile." + id] = png;
        if (screen.Primary && s.LockScreen) SetLock(s, png, false);
        s.Save();
        Log.Write("wallpaper on " + id + " is now its still");
    }

    /// Put a screen's original wallpaper back.
    public static void RestoreScreen(Settings s, Screen screen)
    {
        string id = PickerForm.Id(screen), orig;
        if (!s.Extra.TryGetValue("orig." + id, out orig)) return;
        try
        {
            var dw = Api();
            string mid = MonitorId(dw, screen.Bounds);
            if (orig.StartsWith(StillDir, StringComparison.OrdinalIgnoreCase)) orig = Backup(orig, id);  // a still recorded by an older version
            if (mid != null && File.Exists(orig)) dw.SetWallpaper(mid, orig);
        }
        catch (Exception e) { Log.Write("restore wallpaper on " + id + ": " + e.Message); }
        s.Extra.Remove("orig." + id); s.Extra.Remove("still." + id); s.Extra.Remove("stillfile." + id);
        if (screen.Primary) RestoreLock(s, false);
        s.Save();
    }

    public static void RestoreAll(Settings s)
    {
        foreach (var screen in Screen.AllScreens) RestoreScreen(s, screen);
        RestoreLock(s, true);
        s.Save();
    }

    /// Lock screen picture (WinRT, via Windows PowerShell since this exe targets .NET Framework 4).
    public static void SetLock(Settings s, string png, bool wait)
    {
        if (string.IsNullOrEmpty(png) || !File.Exists(png)) return;
        RunLockScript(png, wait);
        s.Extra["lock"] = png;
    }

    public static void ApplyLockFromPrimary(Settings s)
    {
        foreach (var screen in Screen.AllScreens)
        {
            string f;
            if (screen.Primary && s.Extra.TryGetValue("stillfile." + PickerForm.Id(screen), out f)) { SetLock(s, f, false); return; }
        }
    }

    public static void RestoreLock(Settings s, bool wait)
    {
        if (!s.Extra.ContainsKey("lock")) return;
        RunLockScript("", wait);
        s.Extra.Remove("lock");
    }

    static string Q(string v) { return "'" + v.Replace("'", "''") + "'"; }

    /// img = picture to show, or "" to put the backed-up original back. The original is backed up on first use.
    static void RunLockScript(string img, bool wait)
    {
        Directory.CreateDirectory(OrigDir);
        string script =
            "$ErrorActionPreference = 'Stop'\n" +
            "try {\n" +
            "  Add-Type -AssemblyName System.Runtime.WindowsRuntime\n" +
            "  $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]\n" +
            "  $null = [Windows.System.UserProfile.LockScreen, Windows.System.UserProfile, ContentType = WindowsRuntime]\n" +
            "  $m = [System.WindowsRuntimeSystemExtensions].GetMethods()\n" +
            "  $asOp = $m | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1\n" +
            "  $asAct = $m | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1\n" +
            "  $dir = " + Q(OrigDir) + "; $img = " + Q(img) + "\n" +
            "  $orig = Get-ChildItem -LiteralPath $dir -Filter 'lockscreen.*' | Select-Object -First 1\n" +
            "  if ($img -eq '') { if (-not $orig) { exit }; $img = $orig.FullName }\n" +
            "  elseif (-not $orig) { $u = [Windows.System.UserProfile.LockScreen]::OriginalImageFile; if ($u -and $u.IsFile -and (Test-Path -LiteralPath $u.LocalPath)) { Copy-Item -LiteralPath $u.LocalPath -Destination (Join-Path $dir ('lockscreen' + [IO.Path]::GetExtension($u.LocalPath))) } }\n" +
            "  $t = $asOp.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null, @([Windows.Storage.StorageFile]::GetFileFromPathAsync($img))); $t.Wait()\n" +
            "  $a = $asAct.Invoke($null, @([Windows.System.UserProfile.LockScreen]::SetImageFileAsync($t.Result))); $a.Wait()\n" +
            "} catch { Add-Content -LiteralPath " + Q(Path.Combine(Info.DataDir, "log.txt")) + " ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  lock screen: ' + $_.Exception.Message) }\n";
        try
        {
            var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            if (wait) p.WaitForExit(20000);
        }
        catch (Exception e) { Log.Write("lock screen: " + e.Message); }
    }
}

// ---------------------------------------------------------------------------------- look & feel
// Plain text on black, Consolas, lowercase. Buttons are just [ words ].

static class Ui
{
    public static readonly Color Bg = Color.Black, Text = Color.FromArgb(225, 225, 225), Dim = Color.FromArgb(110, 110, 110), Hover = Color.White;
    public static float Scale = 1f;

    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);

    public static void Init()
    {
        try { uint x, y; if (GetDpiForMonitor(MonitorFromPoint(Cursor.Position, 2), 0, out x, out y) == 0) Scale = x / 96f; } catch { }
    }
    public static int S(float v) { return (int)Math.Round(v * Scale); }
    public static Font Mono(float px = 15) { return new Font("Consolas", px * Scale, FontStyle.Regular, GraphicsUnit.Pixel); }
    public static int LineH { get { return S(24); } }

    public static void DarkTitle(Form f)
    {
        int on = 1;
        try { N.DwmSetWindowAttribute(f.Handle, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref on, 4); } catch { }
    }

    public static void Setup(Form f, int width, int height)
    {
        f.Text = "ascii planets"; f.BackColor = Bg; f.ForeColor = Text; f.Font = Mono();
        f.FormBorderStyle = FormBorderStyle.FixedSingle; f.MaximizeBox = false; f.MinimizeBox = false;
        f.StartPosition = FormStartPosition.CenterScreen; f.AutoScaleMode = AutoScaleMode.None; f.KeyPreview = true;
        f.ClientSize = new Size(width, height);
        try { f.Icon = Icon.ExtractAssociatedIcon(Info.ExePath); } catch { }
        f.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
    }

    /// A line of text; with onClick it's a "button" that brightens on hover.
    public static Label Line(Control parent, string text, int x, int y, Color color, Action onClick = null)
    {
        var l = new Label { Text = text, Font = Mono(), ForeColor = color, BackColor = Color.Transparent, AutoSize = true, Location = new Point(x, y), UseMnemonic = false };
        if (onClick != null)
        {
            l.Cursor = Cursors.Hand;
            l.MouseEnter += delegate { l.Tag = l.ForeColor; l.ForeColor = Hover; };
            l.MouseLeave += delegate { if (l.Tag is Color) l.ForeColor = (Color)l.Tag; };
            l.Click += delegate { onClick(); };
        }
        parent.Controls.Add(l);
        return l;
    }
}

/// First run: install, or just try it.
class WelcomeForm : Form
{
    public bool Install, TryIt;
    bool startup = true;

    public WelcomeForm()
    {
        bool upgrading = File.Exists(Info.InstallExe);
        int x = Ui.S(28), y = Ui.S(24), lh = Ui.LineH;
        Ui.Setup(this, Ui.S(430), Ui.S(260));
        Ui.Line(this, "ascii planets", x, y, Ui.Text); y += lh;
        Ui.Line(this, "-------------", x, y, Ui.Dim); y += lh + Ui.S(8);
        Ui.Line(this, "spinning ascii planets on your desktop.", x, y, Ui.Text); y += lh;
        Ui.Line(this, "pick one for each screen.", x, y, Ui.Text); y += lh + Ui.S(14);
        Label box = null;
        box = Ui.Line(this, "[x] start with windows", x, y, Ui.Text, delegate { startup = !startup; box.Text = (startup ? "[x]" : "[ ]") + " start with windows"; });
        y += lh + Ui.S(14);
        Ui.Line(this, upgrading ? "[ update ]" : "[ install ]", x, y, Ui.Hover, delegate { Install = true; Close(); });
        Ui.Line(this, "[ just try it ]", x + Ui.S(upgrading ? 130 : 140), y, Ui.Dim, delegate { TryIt = true; Close(); });
        y += lh + Ui.S(14);
        Ui.Line(this, "no admin needed. remove it from settings > apps.", x, y, Ui.Dim).Font = Ui.Mono(12);
    }

    public bool StartWithWindows { get { return startup; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitle(this); }
}

/// The one window: pick a world for each screen.
class PickerForm : Form
{
    readonly App app;
    readonly List<Screen> screens;
    readonly List<Label> worldLines = new List<Label>(), screenLabels = new List<Label>();
    readonly List<string> names;
    Label colorsLine, startupLine, lockLine;
    int current;

    public PickerForm(App app)
    {
        this.app = app;
        screens = new List<Screen>(Screen.AllScreens);
        screens.Sort((p, q) => p.Bounds.X != q.Bounds.X ? p.Bounds.X.CompareTo(q.Bounds.X) : p.Bounds.Y.CompareTo(q.Bounds.Y));
        current = Math.Max(0, screens.FindIndex(s => s.Bounds.Contains(Cursor.Position)));
        names = new List<string>(Library.Names); names.Add("none");

        int x = Ui.S(28), y = Ui.S(24), lh = Ui.LineH;
        int height = Ui.S(24) + lh * 2 + Ui.S(8) + (screens.Count > 1 ? lh + Ui.S(12) : 0) + names.Count * lh + Ui.S(16) + lh * 3 + Ui.S(16) + lh + Ui.S(24);
        Ui.Setup(this, Ui.S(380), height);

        Ui.Line(this, "ascii planets", x, y, Ui.Text); y += lh;
        Ui.Line(this, "-------------", x, y, Ui.Dim); y += lh + Ui.S(8);

        if (screens.Count > 1)
        {
            Ui.Line(this, "screen", x, y, Ui.Dim);
            int sx = x + Ui.S(80);
            for (int i = 0; i < screens.Count; i++)
            {
                int idx = i;
                screenLabels.Add(Ui.Line(this, " " + (i + 1) + " ", sx, y, Ui.Dim, delegate { current = idx; Refresh(); }));
                sx += Ui.S(44);
            }
            y += lh + Ui.S(12);
        }

        foreach (var n in names)
        {
            string body = n;
            worldLines.Add(Ui.Line(this, "", x, y, Ui.Dim, delegate { app.SetWorld(screens[current], body); Refresh(); }));
            y += lh;
        }
        y += Ui.S(16);

        colorsLine = Ui.Line(this, "", x, y, Ui.Text, delegate { app.SetColors(!app.Settings.Colors); Refresh(); }); y += lh;
        startupLine = Ui.Line(this, "", x, y, Ui.Text, delegate
        {
            if (!Info.RunningInstalled) return;
            Installer.SetStartup(!Installer.StartupEnabled); Refresh();
        });
        y += lh;
        lockLine = Ui.Line(this, "", x, y, Ui.Text, delegate { app.SetLockScreen(!app.Settings.LockScreen); Refresh(); });
        y += lh + Ui.S(16);

        int bx = x;
        bx += Ui.Line(this, "[ random ]", bx, y, Ui.Text, delegate { app.Shuffle(); Refresh(); }).Width + Ui.S(10);
        if (Info.RunningInstalled) bx += Ui.Line(this, "[ uninstall ]", bx, y, Ui.Dim, delegate { app.UninstallFromUi(this); }).Width + Ui.S(10);
        else bx += Ui.Line(this, "[ install ]", bx, y, Ui.Dim, delegate { Close(); app.InstallFromPortable(); }).Width + Ui.S(10);
        Ui.Line(this, "[ close ]", bx, y, Ui.Dim, delegate { Close(); });
        Refresh();
    }

    /// A name for this physical monitor that stays the same across unplug/replug. Windows' own numbering
    /// (DISPLAY1, DISPLAY2) gets reshuffled when monitors come and go; the monitor's hardware id (like
    /// MSI3CA7 or BOE0B74) doesn't. Two identical monitors get the slot number added to tell them apart.
    public static string Id(Screen s)
    {
        string model = Model(s.DeviceName);
        if (model == null) return Slot(s);
        int same = 0;
        foreach (var o in Screen.AllScreens) if (Model(o.DeviceName) == model) same++;
        return same > 1 ? model + "-" + Slot(s) : model;
    }

    public static string Slot(Screen s) { return s.DeviceName.TrimStart('\\', '.'); }  // "\\.\DISPLAY1" -> "DISPLAY1"

    /// This monitor in the current setup, like "BOE0B74 with MSI3CA7" or "BOE0B74 alone". Worlds are
    /// remembered per setup, so the laptop can be earth on its own and the moon next to the big monitor.
    public static string Key(Screen s)
    {
        string me = Id(s);
        var others = new List<string>();
        foreach (var o in Screen.AllScreens) if (o.DeviceName != s.DeviceName) others.Add(Id(o));
        others.Sort(StringComparer.OrdinalIgnoreCase);
        return others.Count == 0 ? me + " alone" : me + " with " + string.Join("+", others);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    static readonly Dictionary<string, string> modelCache = new Dictionary<string, string>();

    /// "\\?\DISPLAY#MSI3CA7#5&115aef22&0&UID4355#{...}" -> "MSI3CA7"
    static string Model(string adapter)
    {
        string m;
        if (modelCache.TryGetValue(adapter, out m)) return m;
        var dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(dd);
        m = null;
        // an output can list a monitor that was there before; take the one that's actually on (ACTIVE)
        for (uint i = 0; i < 8 && EnumDisplayDevices(adapter, i, ref dd, 1 /*EDD_GET_DEVICE_INTERFACE_NAME*/); i++)
        {
            var parts = (dd.DeviceID ?? "").Split('#');
            if (parts.Length < 2 || parts[1].Length == 0) continue;
            if (m == null || (dd.StateFlags & 1) != 0) m = parts[1];
            if ((dd.StateFlags & 1) != 0) break;
            dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(dd);
        }
        modelCache[adapter] = m;
        return m;
    }

    /// Forget cached monitor names (after a display change, a slot may now hold a different monitor).
    public static void ForgetMonitors() { modelCache.Clear(); }

    public override void Refresh()
    {
        string sel = app.WorldOn(screens[current]);
        for (int i = 0; i < names.Count; i++)
        {
            bool on = names[i] == sel;
            worldLines[i].Text = (on ? "> " : "  ") + (names[i] == "none" ? "off" : names[i]);
            worldLines[i].ForeColor = on ? Ui.Hover : Ui.Dim;
        }
        for (int i = 0; i < screenLabels.Count; i++)
        {
            screenLabels[i].Text = i == current ? "[" + (i + 1) + "]" : " " + (i + 1) + " ";
            screenLabels[i].ForeColor = i == current ? Ui.Hover : Ui.Dim;
        }
        colorsLine.Text = (app.Settings.Colors ? "[x]" : "[ ]") + " colors";
        startupLine.Text = Info.RunningInstalled ? (Installer.StartupEnabled ? "[x]" : "[ ]") + " start with windows" : "[ ] start with windows (install first)";
        startupLine.ForeColor = Info.RunningInstalled ? Ui.Text : Ui.Dim;
        lockLine.Text = (app.Settings.LockScreen ? "[x]" : "[ ]") + " lock screen too";
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitle(this); }
}

// ---------------------------------------------------------------------------------- the app

class App : ApplicationContext
{
    readonly List<Wall> walls = new List<Wall>();
    readonly List<Wall> retiring = new List<Wall>();  // replaced walls, kept a moment longer to avoid a flash
    readonly Dictionary<WorldFile, Anim> cache = new Dictionary<WorldFile, Anim>();
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer rebuild = new System.Windows.Forms.Timer();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ToolStripMenuItem pauseItem;
    readonly N.WinEventProc onWinEvent;  // kept alive so the hook isn't garbage-collected
    readonly IntPtr hook;
    readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    readonly Listener listener;
    readonly Control ui = new Control();
    readonly Random rng = new Random();
    readonly List<RegisteredWaitHandle> waits = new List<RegisteredWaitHandle>();
    public readonly Settings Settings;
    PickerForm picker;
    bool manualPause;

    void OnPower(object s, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) { Log.Write("resumed from sleep"); rebuild.Stop(); rebuild.Start(); }
    }

    void OnSession(object s, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock || e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLogon)
        { rebuild.Stop(); rebuild.Start(); }
    }

    public App(bool showPicker, bool startup, EventWaitHandle showEvent, EventWaitHandle quitEvent)
    {
        ui.CreateControl();
        Settings = Settings.Load();
        if (!Settings.Existed) { DefaultWorlds(); Settings.Save(); showPicker = true; }
        MigrateSlotNames();
        Installer.UpgradeStartupEntry();

        tick.Tick += delegate { long now = clock.ElapsedMilliseconds; foreach (var w in walls) w.Tick(now); };
        poll.Tick += delegate
        {
            // watchdog: every screen that should show a world has one, attached to a visible desktop layer
            // Explorer hides the layer when the Windows wallpaper changes (we change it ourselves for the stills):
            // just show it again, no need to rebuild anything
            foreach (var w in walls)
                if (N.IsWindow(w.ParentWindow) && !N.IsWindowVisible(w.ParentWindow)) N.ShowWindow(w.ParentWindow, 4 /*SW_SHOWNOACTIVATE*/);
            bool broken = walls.Count < Expected();
            foreach (var w in walls) if (!w.Alive) broken = true;
            if (broken) { if (!rebuild.Enabled) { Log.Write("watchdog: rebuilding"); rebuild.Start(); } return; }
            if (Settings.Pause == "maximized" || Settings.Pause == "hidden") Evaluate();
        };
        rebuild.Interval = 2500;
        rebuild.Tick += delegate { rebuild.Stop(); Build(); };
        // started at login: Explorer keeps rearranging the desktop for a while (applying the wallpaper etc.),
        // so check again a few times on top of the watchdog
        if (startup)
        {
            int[] at = { 8000, 20000, 45000 };
            int next = 0;
            var settle = new System.Windows.Forms.Timer { Interval = at[0] };
            settle.Tick += delegate
            {
                Build();
                if (++next < at.Length) settle.Interval = at[next] - at[next - 1]; else { settle.Stop(); settle.Dispose(); }
            };
            settle.Start();
        }
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSession;

        menu.Font = Ui.Mono(14);
        menu.ShowImageMargin = false;
        menu.Items.Add(new ToolStripMenuItem("pick a world", null, delegate { ShowPicker(); }));
        pauseItem = new ToolStripMenuItem("pause", null, delegate { manualPause = !manualPause; Evaluate(); UpdateTray(); });
        menu.Items.Add(pauseItem);
        // exiting on purpose puts your own wallpaper and lock screen back (shutting down doesn't, so the
        // still is there at the next login)
        menu.Items.Add(new ToolStripMenuItem("exit", null, delegate
        {
            try { Backdrop.RestoreAll(Settings); } catch (Exception e) { Log.Write("restore on exit: " + e.Message); }
            ExitThread();
        }));
        tray.ContextMenuStrip = menu;
        try { tray.Icon = new Icon(Icon.ExtractAssociatedIcon(Info.ExePath), SystemInformation.SmallIconSize); } catch { tray.Icon = SystemIcons.Application; }
        tray.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) ShowPicker(); };
        tray.Visible = true;

        onWinEvent = delegate { try { Evaluate(); } catch (Exception e) { Log.Write("window event: " + e.Message); } };
        // foreground changes, window move/resize ends, minimize/restore (EVENT_SYSTEM_FOREGROUND .. MINIMIZEEND)
        hook = N.SetWinEventHook(0x03, 0x17, IntPtr.Zero, onWinEvent, 0, 0, 0);
        listener = new Listener(delegate { rebuild.Stop(); rebuild.Start(); });
        waits.Add(ThreadPool.RegisterWaitForSingleObject(showEvent, delegate { ui.BeginInvoke((Action)ShowPicker); }, null, -1, false));
        waits.Add(ThreadPool.RegisterWaitForSingleObject(quitEvent, delegate { ui.BeginInvoke((Action)ExitThread); }, null, -1, true));

        foreach (var name in new[] { "wallpaper32", "wallpaper64", "AsciiWallpaper" })
            if (Process.GetProcessesByName(name).Length > 0)
            {
                tray.ShowBalloonTip(6000, "ascii planets", (name == "AsciiWallpaper" ? "an older ascii wallpaper" : "wallpaper engine") +
                    " is running. quit it so they don't fight.", ToolTipIcon.None);
                break;
            }
        Build();
        if (showPicker) ui.BeginInvoke((Action)ShowPicker);
        else if (!Info.RunningInstalled || Environment.GetCommandLineArgs().Length == 1)
            tray.ShowBalloonTip(4000, "ascii planets", "running. click the @ in the tray to pick a world.", ToolTipIcon.None);
    }

    void DefaultWorlds()
    {
        var picks = new[] { "earth", "moon", "saturn", "jupiter", "mars", "sun" };
        int i = 1;
        foreach (var s in Screen.AllScreens)
            Settings.Assign[PickerForm.Id(s)] = s.Primary ? "earth" : picks[Math.Min(i++, picks.Length - 1)];
    }

    // ---- used by the picker
    /// What this screen shows: what was picked for it in this exact setup, or else the last thing picked
    /// for this monitor anywhere (a setup it's never been in before).
    public string WorldOn(Screen s)
    {
        string b;
        if (Settings.Assign.TryGetValue(PickerForm.Key(s), out b) && !string.IsNullOrEmpty(b)) return b;
        return Settings.Assign.TryGetValue(PickerForm.Id(s), out b) && !string.IsNullOrEmpty(b) ? b : "none";
    }
    /// A pick pins down the whole current setup (every screen as it is now), so changing a world here
    /// never changes what another setup shows.
    void Pin(Screen changed, string body)
    {
        foreach (var s in Screen.AllScreens)
            if (s.DeviceName != changed.DeviceName) Settings.Assign[PickerForm.Key(s)] = WorldOn(s);
        Settings.Assign[PickerForm.Key(changed)] = body;
        Settings.Assign[PickerForm.Id(changed)] = body;
    }
    public void SetWorld(Screen s, string body) { Pin(s, body); Settings.Save(); Build(); }
    public void SetSpeed(double v) { Settings.Speed = v; foreach (var w in walls) w.Speed = v; Settings.Save(); }
    public void SetColors(bool on) { Settings.Colors = on; Settings.Save(); Build(); }
    public void SetLockScreen(bool on)
    {
        Settings.LockScreen = on;
        try { if (on) Backdrop.ApplyLockFromPrimary(Settings); else Backdrop.RestoreLock(Settings, false); }
        catch (Exception e) { Log.Write("lock screen: " + e.Message); }
        Settings.Save();
    }
    public void SetPause(string mode) { Settings.Pause = mode; Settings.Save(); Build(); }

    public void Shuffle()
    {
        var bodies = new List<string>(Library.Names);
        var used = new List<string>();
        foreach (var s in Screen.AllScreens)
        {
            string cur = WorldOn(s);
            var choices = bodies.FindAll(b => b != cur && !used.Contains(b));
            if (choices.Count == 0) choices = bodies;
            string pick = choices[rng.Next(choices.Count)];
            used.Add(pick);
            Pin(s, pick);
        }
        Settings.Save();
        Build();
    }

    public void ShowPicker()
    {
        if (picker != null && !picker.IsDisposed) { picker.Activate(); return; }
        Ui.Init();
        picker = new PickerForm(this);
        picker.FormClosed += delegate { picker = null; };
        picker.Show();
        picker.Activate();
        N.SetForegroundWindow(picker.Handle);
    }

    public void UninstallFromUi(Form owner)
    {
        if (MessageBox.Show(owner, "remove ascii planets?\nyour normal wallpaper comes back.", "ascii planets",
                            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        owner.Close();
        Installer.Uninstall();
        ExitThread();
        Installer.DeleteFolderAfterExit();
    }

    public void InstallFromPortable()
    {
        Installer.Install(true);
        ExitThread();
        Process.Start(Info.InstallExe, "--show");
    }

    void UpdateTray()
    {
        var showing = new List<string>();
        foreach (var s in Screen.AllScreens) { string b = WorldOn(s); if (b != "none") showing.Add(b); }
        string tip = "ascii planets" + (manualPause ? " (paused)" : showing.Count > 0 ? ": " + string.Join(", ", showing) : "");
        tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        pauseItem.Text = manualPause ? "resume" : "pause";
    }

    // ---- wallpapers

    /// The window behind the desktop icons that wallpapers go in, or zero if the desktop isn't ready yet
    /// (right after login Explorer is still building it; attaching to the wrong window then means
    /// drawing into something nobody can see, so we wait and retry instead).
    static IntPtr FindWallpaperLayer()
    {
        IntPtr progman = N.FindWindow("Progman", null), res;
        if (progman == IntPtr.Zero || N.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero) return IntPtr.Zero;
        // ask Explorer to create the WorkerW that sits behind the desktop icons
        N.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
        N.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);
        IntPtr w = N.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null); // Windows 11 24H2+: child of Progman
        if (w != IntPtr.Zero)
        {
            // Explorer hides this layer again after a static wallpaper change; anything in it is then invisible
            if (!N.IsWindowVisible(w)) N.ShowWindow(w, 4 /*SW_SHOWNOACTIVATE*/);
            return w;
        }
        if (Environment.OSVersion.Version.Build >= 26100) return IntPtr.Zero; // 24H2+: the child layer just isn't there yet
        IntPtr found = IntPtr.Zero;                                       // older builds: the top-level WorkerW after the icons
        N.EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            if (N.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                found = N.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// How many screens should be showing a world right now.
    int Expected()
    {
        int n = 0;
        foreach (var s in Screen.AllScreens) { string b = WorldOn(s); if (b != "none" && Library.Best(b, s.Bounds) != null) n++; }
        return n;
    }

    /// Settings from before monitors were remembered by hardware id used slot names (DISPLAY1...).
    /// Move each over to the monitor that's in that slot right now, once.
    void MigrateSlotNames()
    {
        bool changed = false;
        foreach (var screen in Screen.AllScreens)
        {
            string slot = PickerForm.Slot(screen), id = PickerForm.Id(screen), v;
            if (id == slot) continue;
            if (!Settings.Assign.ContainsKey(id) && Settings.Assign.TryGetValue(slot, out v)) { Settings.Assign[id] = v; changed = true; }
            foreach (var prefix in new[] { "still.", "stillfile.", "orig." })
                if (!Settings.Extra.ContainsKey(prefix + id) && Settings.Extra.TryGetValue(prefix + slot, out v)) { Settings.Extra[prefix + id] = v; changed = true; }
        }
        // drop every slot-named entry so a later reshuffle can't apply a stale one
        foreach (var k in new List<string>(Settings.Assign.Keys))
            if (k.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase)) { Settings.Assign.Remove(k); changed = true; }
        foreach (var k in new List<string>(Settings.Extra.Keys))
            if (k.IndexOf(".DISPLAY", StringComparison.OrdinalIgnoreCase) >= 0) { Settings.Extra.Remove(k); changed = true; }
        if (changed) { Settings.Save(); Log.Write("settings now remember monitors by hardware id"); }
    }

    void Build()
    {
        PickerForm.ForgetMonitors();
        IntPtr layer = FindWallpaperLayer();
        if (layer == IntPtr.Zero)
        {
            Log.Write("desktop not ready yet, retrying");
            poll.Enabled = true;
            rebuild.Stop(); rebuild.Interval = 300; rebuild.Start();  // check again quickly: it's usually a moment away
            return;
        }
        rebuild.Interval = 2500;
        // Screens that didn't change keep their wall (and their place in the animation). Changed ones get a
        // new wall built and painted on top first; the old one is removed only after, so nothing flashes.
        var old = new List<Wall>(walls);
        walls.Clear();
        int fps = 1, kept = 0;
        var used = new HashSet<WorldFile>();
        foreach (var screen in Screen.AllScreens)
        {
            string body = WorldOn(screen);
            if (body == "none") { try { Backdrop.RestoreScreen(Settings, screen); } catch (Exception e) { Log.Write("restore: " + e.Message); } continue; }
            var file = Library.Best(body, screen.Bounds);
            if (file == null) continue;
            string look = PickerForm.Id(screen) + "|" + body + "|" + file.W + "x" + file.H + "|" + Settings.Colors + "|" + screen.Bounds;
            string key = look + "|" + layer;
            try
            {
                Anim a;
                if (!cache.TryGetValue(file, out a)) cache[file] = a = Anim.Load(Library.Read(file), body);
                used.Add(file);
                var same = old.Find(w => w.Key == key && w.Alive);
                if (same != null) { old.Remove(same); walls.Add(same); kept++; }
                else
                {
                    var nw = new Wall(a, screen.Bounds, layer, Settings.Colors, Settings.Speed) { Key = key };
                    walls.Add(nw);
                    // still at frame 0: make it Windows' own wallpaper too, so it's there at the next login
                    try { Backdrop.ShowStill(Settings, screen, nw, look); } catch (Exception e) { Log.Write("still wallpaper: " + e.Message); }
                }
                fps = Math.Max(fps, (int)Math.Ceiling(a.Fps * Settings.Speed));
            }
            catch (Exception e)
            {
                Log.Write("couldn't show " + body + " on " + PickerForm.Id(screen) + ": " + e);
            }
        }
        // Windows composites the screen on its own schedule, so a just-painted window can take a frame or two
        // to actually appear. Keep the replaced walls alive underneath for a moment so there's never a gap.
        if (old.Count > 0)
        {
            foreach (var w in old) w.SetPlaying(false, clock.ElapsedMilliseconds);
            retiring.AddRange(old);
            var later = new System.Windows.Forms.Timer { Interval = 250 };
            later.Tick += delegate
            {
                later.Stop(); later.Dispose();
                foreach (var w in old) { w.Dispose(); retiring.Remove(w); }
            };
            later.Start();
        }
        Log.Write("showing " + walls.Count + " of " + Expected() + " (" + kept + " unchanged, layer " + layer + (N.IsWindowVisible(layer) ? ", visible" : ", HIDDEN") + ")");
        foreach (var k in new List<WorldFile>(cache.Keys)) if (!used.Contains(k)) cache.Remove(k); // free what isn't shown
        tick.Interval = Math.Max(10, 1000 / Math.Min(fps, 60));
        poll.Interval = Settings.Pause == "hidden" ? 600 : Settings.Pause == "maximized" ? 1000 : 5000;
        poll.Enabled = true;
        UpdateTray();
        Evaluate();
    }

    static readonly HashSet<string> ShellClasses = new HashSet<string> {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

    bool DesktopFocused()
    {
        IntPtr fg = N.GetForegroundWindow();
        if (fg == IntPtr.Zero) return true;
        uint pid;
        N.GetWindowThreadProcessId(fg, out pid);
        return pid == myPid || ShellClasses.Contains(N.ClassOf(fg));
    }

    /// Ordinary, opaque app windows that are on screen, with their visible frame (no invisible resize borders).
    List<Tuple<IntPtr, Rectangle>> AppWindows()
    {
        var list = new List<Tuple<IntPtr, Rectangle>>();
        N.EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            if (!N.IsWindowVisible(h) || N.IsIconic(h)) return true;
            int cloaked;
            if (N.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return true;
            int ex = N.GetWindowLong(h, -20 /*GWL_EXSTYLE*/);
            if ((ex & 0x20) != 0 || (ex & 0x80) != 0) return true;  // click-through overlays, tool windows
            uint pid;
            N.GetWindowThreadProcessId(h, out pid);
            if (pid == myPid || ShellClasses.Contains(N.ClassOf(h))) return true;
            N.RECT r;
            if (N.DwmGetWindowAttribute(h, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out r, 16) != 0) N.GetWindowRect(h, out r);
            if (r.R - r.L < 8 || r.B - r.T < 8) return true;
            list.Add(Tuple.Create(h, Rectangle.FromLTRB(r.L, r.T, r.R, r.B)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static bool Covered(Rectangle mon, List<Tuple<IntPtr, Rectangle>> wins)
    {
        foreach (var w in wins)
        {
            var c = new Point(w.Item2.Left + w.Item2.Width / 2, w.Item2.Top + w.Item2.Height / 2);
            if (mon.Contains(c) && (N.IsZoomed(w.Item1) || w.Item2.Contains(Rectangle.Inflate(mon, -2, -2)))) return true;
        }
        return false;
    }

    /// Every pixel of this area is under some window, so nothing of the planet can be seen.
    static bool Hidden(Rectangle area, List<Tuple<IntPtr, Rectangle>> wins)
    {
        IntPtr rgn = N.CreateRectRgn(area.Left, area.Top, area.Right, area.Bottom);
        bool hidden = false;
        foreach (var w in wins)
        {
            if (!w.Item2.IntersectsWith(area)) continue;
            IntPtr wr = N.CreateRectRgn(w.Item2.Left, w.Item2.Top, w.Item2.Right, w.Item2.Bottom);
            int res = N.CombineRgn(rgn, rgn, wr, 4 /*RGN_DIFF*/);
            N.DeleteObject(wr);
            if (res == 1 /*NULLREGION*/) { hidden = true; break; }
        }
        N.DeleteObject(rgn);
        return hidden;
    }

    void Evaluate()
    {
        long now = clock.ElapsedMilliseconds;
        string mode = Settings.Pause;
        bool focus = mode == "focus" && DesktopFocused();
        var wins = (mode == "maximized" || mode == "hidden") && walls.Count > 0 ? AppWindows() : null;
        bool any = false;
        foreach (var w in walls)
        {
            bool play = !manualPause && (mode == "never" || focus ||
                        (mode == "maximized" && !Covered(w.Mon, wins)) ||
                        (mode == "hidden" && !Hidden(w.FastArea, wins)));
            w.SetPlaying(play, now);
            any |= play;
        }
        tick.Enabled = any;  // nothing to animate -> no timer, no CPU
    }

    protected override void ExitThreadCore()
    {
        tick.Stop(); poll.Stop();
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
        foreach (var w in waits) w.Unregister(null);
        N.UnhookWinEvent(hook);
        foreach (var w in walls) w.Dispose();
        foreach (var w in retiring) w.Dispose();
        retiring.Clear();
        walls.Clear();
        listener.DestroyHandle();
        tray.Visible = false;
        if (picker != null && !picker.IsDisposed) picker.Close();
        base.ExitThreadCore();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        try { N.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // per-monitor v2: real pixels
        // a hiccup in a timer or a window event shouldn't take the wallpaper down: log it and carry on
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Log.Write("error: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("crash: " + e.ExceptionObject);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var argset = new HashSet<string>(args, StringComparer.OrdinalIgnoreCase);
        Ui.Init();

        if (argset.Contains("--uninstall"))
        {
            if (MessageBox.Show("remove ascii planets?\nyour normal wallpaper comes back.", "ascii planets",
                                MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                Installer.StopRunning();
                Installer.Uninstall();
                MessageBox.Show("removed.", "ascii planets");
                Installer.DeleteFolderAfterExit();
            }
            return;
        }
        if (argset.Contains("--quit")) { Installer.StopRunning(); return; }

        Library.Load();
        if (Library.Names.Count == 0) { MessageBox.Show("no worlds found in this build.", "ascii planets"); return; }

        // Downloaded copy (not the installed one): offer to install. --portable skips this.
        if (!Info.RunningInstalled && !argset.Contains("--portable"))
        {
            var w = new WelcomeForm();
            Application.Run(w);
            if (w.Install)
            {
                try { Installer.Install(w.StartWithWindows); }
                catch (Exception e) { MessageBox.Show("couldn't install: " + e.Message, "ascii planets"); return; }
                Process.Start(Info.InstallExe, "--show");
                return;
            }
            if (!w.TryIt) return;
        }

        bool fresh;
        using (var single = new Mutex(true, "ASCIIPlanets.Instance", out fresh))
        using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, "ASCIIPlanets.Show"))
        using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "ASCIIPlanets.Quit"))
        {
            bool startup = argset.Contains("--startup");
            if (!fresh) { if (!startup) show.Set(); return; }  // already running: just open its window
            Log.Write("start " + Info.Version + (startup ? " (at login)" : "") + ", pid " + Process.GetCurrentProcess().Id +
                      ", windows build " + Environment.OSVersion.Version.Build + ", screens " + Screen.AllScreens.Length);
            Application.Run(new App(argset.Contains("--show"), startup, show, quit));
            Log.Write("exit");
        }
    }
}

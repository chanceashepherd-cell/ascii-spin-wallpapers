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
    public const string Version = "2.0";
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
                default: s.Assign[key] = val.ToLowerInvariant(); break;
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
            if (on) k.SetValue(Info.Name, "\"" + Info.ExePath + "\"");
            else k.DeleteValue(Info.Name, false);
        }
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
            if (startWithWindows) k.SetValue(Info.Name, "\"" + Info.InstallExe + "\"");
            else k.DeleteValue(Info.Name, false);
        }
    }

    /// Remove everything Install added (call DeleteFolderAfterExit as the very last step).
    public static void Uninstall()
    {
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
    Label colorsLine, startupLine;
    int current;

    public PickerForm(App app)
    {
        this.app = app;
        screens = new List<Screen>(Screen.AllScreens);
        screens.Sort((p, q) => p.Bounds.X != q.Bounds.X ? p.Bounds.X.CompareTo(q.Bounds.X) : p.Bounds.Y.CompareTo(q.Bounds.Y));
        current = Math.Max(0, screens.FindIndex(s => s.Bounds.Contains(Cursor.Position)));
        names = new List<string>(Library.Names); names.Add("none");

        int x = Ui.S(28), y = Ui.S(24), lh = Ui.LineH;
        int height = Ui.S(24) + lh * 2 + Ui.S(8) + (screens.Count > 1 ? lh + Ui.S(12) : 0) + names.Count * lh + Ui.S(16) + lh * 2 + Ui.S(16) + lh + Ui.S(24);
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
            worldLines.Add(Ui.Line(this, "", x, y, Ui.Dim, delegate { app.SetWorld(PickerForm.Id(screens[current]), body); Refresh(); }));
            y += lh;
        }
        y += Ui.S(16);

        colorsLine = Ui.Line(this, "", x, y, Ui.Text, delegate { app.SetColors(!app.Settings.Colors); Refresh(); }); y += lh;
        startupLine = Ui.Line(this, "", x, y, Ui.Text, delegate
        {
            if (!Info.RunningInstalled) return;
            Installer.SetStartup(!Installer.StartupEnabled); Refresh();
        });
        y += lh + Ui.S(16);

        int bx = x;
        bx += Ui.Line(this, "[ random ]", bx, y, Ui.Text, delegate { app.Shuffle(); Refresh(); }).Width + Ui.S(10);
        if (Info.RunningInstalled) bx += Ui.Line(this, "[ uninstall ]", bx, y, Ui.Dim, delegate { app.UninstallFromUi(this); }).Width + Ui.S(10);
        else bx += Ui.Line(this, "[ install ]", bx, y, Ui.Dim, delegate { Close(); app.InstallFromPortable(); }).Width + Ui.S(10);
        Ui.Line(this, "[ close ]", bx, y, Ui.Dim, delegate { Close(); });
        Refresh();
    }

    public static string Id(Screen s) { return s.DeviceName.TrimStart('\\', '.'); }

    public override void Refresh()
    {
        string sel = app.WorldOn(Id(screens[current]));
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
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitle(this); }
}

// ---------------------------------------------------------------------------------- the app

class App : ApplicationContext
{
    readonly List<Wall> walls = new List<Wall>();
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

    public App(bool showPicker, EventWaitHandle showEvent, EventWaitHandle quitEvent)
    {
        ui.CreateControl();
        Settings = Settings.Load();
        if (!Settings.Existed) { DefaultWorlds(); Settings.Save(); showPicker = true; }

        tick.Tick += delegate { long now = clock.ElapsedMilliseconds; foreach (var w in walls) w.Tick(now); };
        poll.Tick += delegate
        {
            foreach (var w in walls)
                if (!w.Alive) { if (!rebuild.Enabled) rebuild.Start(); return; }
            if (Settings.Pause == "maximized" || Settings.Pause == "hidden") Evaluate();
        };
        rebuild.Interval = 2500;
        rebuild.Tick += delegate { rebuild.Stop(); Build(); };

        menu.Font = Ui.Mono(14);
        menu.ShowImageMargin = false;
        menu.Items.Add(new ToolStripMenuItem("pick a world", null, delegate { ShowPicker(); }));
        pauseItem = new ToolStripMenuItem("pause", null, delegate { manualPause = !manualPause; Evaluate(); UpdateTray(); });
        menu.Items.Add(pauseItem);
        menu.Items.Add(new ToolStripMenuItem("exit", null, delegate { ExitThread(); }));
        tray.ContextMenuStrip = menu;
        try { tray.Icon = new Icon(Icon.ExtractAssociatedIcon(Info.ExePath), SystemInformation.SmallIconSize); } catch { tray.Icon = SystemIcons.Application; }
        tray.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) ShowPicker(); };
        tray.Visible = true;

        onWinEvent = delegate { Evaluate(); };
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
    public string WorldOn(string id)
    {
        string b;
        return Settings.Assign.TryGetValue(id, out b) && !string.IsNullOrEmpty(b) ? b : "none";
    }
    public void SetWorld(string id, string body) { Settings.Assign[id] = body; Settings.Save(); Build(); }
    public void SetSpeed(double v) { Settings.Speed = v; foreach (var w in walls) w.Speed = v; Settings.Save(); }
    public void SetColors(bool on) { Settings.Colors = on; Settings.Save(); Build(); }
    public void SetPause(string mode) { Settings.Pause = mode; Settings.Save(); Build(); }

    public void Shuffle()
    {
        var bodies = new List<string>(Library.Names);
        var used = new List<string>();
        foreach (var s in Screen.AllScreens)
        {
            string cur = WorldOn(PickerForm.Id(s));
            var choices = bodies.FindAll(b => b != cur && !used.Contains(b));
            if (choices.Count == 0) choices = bodies;
            string pick = choices[rng.Next(choices.Count)];
            used.Add(pick);
            Settings.Assign[PickerForm.Id(s)] = pick;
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
        foreach (var s in Screen.AllScreens) { string b = WorldOn(PickerForm.Id(s)); if (b != "none") showing.Add(b); }
        string tip = "ascii planets" + (manualPause ? " (paused)" : showing.Count > 0 ? ": " + string.Join(", ", showing) : "");
        tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        pauseItem.Text = manualPause ? "resume" : "pause";
    }

    // ---- wallpapers

    static IntPtr FindWallpaperLayer()
    {
        IntPtr progman = N.FindWindow("Progman", null), res;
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
        IntPtr found = IntPtr.Zero;                                       // older builds: top-level sibling
        N.EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            if (N.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                found = N.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        return found != IntPtr.Zero ? found : progman;
    }

    void Build()
    {
        foreach (var w in walls) w.Dispose();
        walls.Clear();
        IntPtr layer = FindWallpaperLayer();
        int fps = 1;
        var used = new HashSet<WorldFile>();
        foreach (var screen in Screen.AllScreens)
        {
            string body = WorldOn(PickerForm.Id(screen));
            if (body == "none") continue;
            var file = Library.Best(body, screen.Bounds);
            if (file == null) continue;
            try
            {
                Anim a;
                if (!cache.TryGetValue(file, out a)) cache[file] = a = Anim.Load(Library.Read(file), body);
                used.Add(file);
                walls.Add(new Wall(a, screen.Bounds, layer, Settings.Colors, Settings.Speed));
                fps = Math.Max(fps, (int)Math.Ceiling(a.Fps * Settings.Speed));
            }
            catch (Exception e)
            {
                tray.ShowBalloonTip(8000, Info.Name, Library.Title(body) + ": " + e.Message, ToolTipIcon.Error);
            }
        }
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
        foreach (var w in waits) w.Unregister(null);
        N.UnhookWinEvent(hook);
        foreach (var w in walls) w.Dispose();
        walls.Clear();
        listener.DestroyHandle();
        tray.Visible = false;
        if (picker != null && !picker.IsDisposed) picker.Close();
        // re-apply the current static wallpaper so Explorer repaints the desktop behind us
        var sb = new StringBuilder(520);
        if (N.SystemParametersInfo(0x0073 /*SPI_GETDESKWALLPAPER*/, 520, sb, 0) && sb.Length > 0)
            N.SystemParametersInfo(0x0014 /*SPI_SETDESKWALLPAPER*/, 0, sb.ToString(), 0);
        base.ExitThreadCore();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        try { N.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // per-monitor v2: real pixels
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
            if (!fresh) { show.Set(); return; }  // already running: just open its window
            Application.Run(new App(argset.Contains("--show"), show, quit));
        }
    }
}

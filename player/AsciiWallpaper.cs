// AsciiWallpaper: plays .asciiloop animations as a live desktop wallpaper, one per monitor.
//
// Low-cost by design: frames are pre-rendered as character grids and stored as deltas, so each
// tick only blits the few hundred character cells that changed, from a tiny pre-drawn glyph atlas.
// When paused (another app focused, or a maximized window, see wallpaper.ini) the timer stops
// and the process uses no CPU at all.
//
// Build: build.bat (uses the C# compiler that ships with Windows / .NET Framework 4.x)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class N
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc; public int fErase; public RECT rc; public int fRestore; public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int MapWindowPoints(IntPtr from, IntPtr to, ref RECT r, int n);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr h, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr h, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc f, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfo(uint a, uint b, StringBuilder c, uint d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfo(uint a, uint b, string c, uint d);
    [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, ref RECT r, bool erase);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] public static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFont(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike,
        uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll")] public static extern uint SetTextColor(IntPtr dc, uint c);
    [DllImport("gdi32.dll")] public static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] public static extern uint SetTextAlign(IntPtr dc, uint align);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern bool ExtTextOut(IntPtr dc, int x, int y, uint opts, ref RECT r, string s, uint n, IntPtr dx);

    public const uint SRCCOPY = 0x00CC0020, BLACKNESS = 0x00000042;

    public static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, 256);
        return sb.ToString();
    }
}

/// A pre-rendered animation: frame 0 plus one delta per frame (the last delta wraps back to frame 0).
class Anim
{
    public int Cols, Rows, CW, CH, FontPx, Fps, Frames, Baseline;
    public Rectangle Box;     // cells around the sphere: redrawn every frame (the sky outside only now and then)
    public string Chars;
    public byte[] C0, G0, Body;
    public int[] DOff, DCount;
    public bool[] Urgent;     // a shooting star is moving: redraw the sky at full rate too

    public static Anim Load(string path)
    {
        byte[] f = File.ReadAllBytes(path);
        string name = Path.GetFileName(path);
        if (f.Length < 38 || Encoding.ASCII.GetString(f, 0, 4) != "ASCL") throw new Exception(name + " is not an .asciiloop file");
        Func<int, int> u16 = o => BitConverter.ToUInt16(f, o);
        if (u16(4) != 3) throw new Exception(name + " is from a different version of ascii_spin.py; re-export it");
        var a = new Anim();
        a.Cols = u16(6); a.Rows = u16(8); a.CW = u16(10); a.CH = u16(12); a.FontPx = u16(14); a.Fps = u16(16);
        int nchars = u16(22);
        a.Baseline = u16(24);
        a.Box = Rectangle.FromLTRB(u16(26), u16(28), u16(30), u16(32));
        a.Frames = (int)BitConverter.ToUInt32(f, 34);
        a.Chars = Encoding.Unicode.GetString(f, 38, nchars * 2);
        int start = 38 + nchars * 2;
        using (var ds = new DeflateStream(new MemoryStream(f, start, f.Length - start), CompressionMode.Decompress))
        using (var ms = new MemoryStream())
        {
            ds.CopyTo(ms);
            a.Body = ms.ToArray();
        }
        int cells = a.Cols * a.Rows;
        a.C0 = new byte[cells]; a.G0 = new byte[cells];
        Buffer.BlockCopy(a.Body, 0, a.C0, 0, cells);
        Buffer.BlockCopy(a.Body, cells, a.G0, 0, cells);
        a.DOff = new int[a.Frames]; a.DCount = new int[a.Frames]; a.Urgent = new bool[a.Frames];
        int p = 2 * cells;
        for (int k = 0; k < a.Frames; k++)
        {
            int v = BitConverter.ToUInt16(a.Body, p);
            a.DCount[k] = v & 0x7FFF;
            a.Urgent[k] = (v & 0x8000) != 0;
            a.DOff[k] = p + 2;
            p += 2 + 4 * a.DCount[k];
        }
        return a;
    }
}

/// A layered child window in the desktop's wallpaper layer, showing one rectangle of a Wall's back buffer.
/// On Windows 11 24H2+ the desktop is composited without a redirection bitmap, so a plain GDI child would
/// be invisible; a layered child gets its own surface. Windows copies that whole surface on every update,
/// so updates cost roughly in proportion to the window's size: hence a small, busy globe layer on top of
/// a big, mostly idle sky layer. (Layered child windows need the Windows 8+ <supportedOS> in app.manifest.)
class Layer : NativeWindow
{
    readonly Wall wall;
    public readonly Rectangle Rect; // monitor pixels
    readonly int[] rowMin, rowMax;  // dirty cell span per text row

    public Layer(Wall w, Rectangle rect, IntPtr parent, Point origin)
    {
        wall = w; Rect = rect;
        rowMin = new int[w.A.Rows]; rowMax = new int[w.A.Rows];
        Clear();
        var cp = new CreateParams();
        cp.Caption = "AsciiWallpaper";
        cp.Style = 0x40000000 | 0x10000000 | 0x04000000;  // WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS
        cp.ExStyle = 0x08000000 | 0x00080000;             // WS_EX_NOACTIVATE | WS_EX_LAYERED
        cp.Parent = parent;
        cp.X = origin.X + rect.X; cp.Y = origin.Y + rect.Y; cp.Width = rect.Width; cp.Height = rect.Height;
        CreateHandle(cp);
        N.SetLayeredWindowAttributes(Handle, 0, 255, 2 /*LWA_ALPHA*/);
        N.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOP, no size/move/activate
    }

    public bool Dirty;

    public void Mark(int row, int col)
    {
        if (col < rowMin[row]) rowMin[row] = col;
        if (col > rowMax[row]) rowMax[row] = col;
        Dirty = true;
    }

    void Clear()
    {
        for (int r = 0; r < rowMin.Length; r++) { rowMin[r] = int.MaxValue; rowMax[r] = -1; }
        Dirty = false;
    }

    /// Invalidate runs of consecutive dirty rows as one rectangle each; Windows paints them in one WM_PAINT.
    public void Flush()
    {
        var A = wall.A;
        for (int r = 0; r < A.Rows; r++)
        {
            if (rowMax[r] < 0) continue;
            int r2 = r, lo = rowMin[r], hi = rowMax[r];
            while (r2 + 1 < A.Rows && rowMax[r2 + 1] >= 0)
            {
                r2++;
                lo = Math.Min(lo, rowMin[r2]); hi = Math.Max(hi, rowMax[r2]);
            }
            var rc = new N.RECT
            {
                L = wall.OffX + lo * A.CW - Rect.X, T = wall.OffY + r * A.CH - Rect.Y,
                R = wall.OffX + (hi + 1) * A.CW - Rect.X, B = wall.OffY + (r2 + 1) * A.CH - Rect.Y
            };
            N.InvalidateRect(Handle, ref rc, false);
            r = r2;
        }
        Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0014) { m.Result = (IntPtr)1; return; } // WM_ERASEBKGND: we paint everything
        if (m.Msg == 0x000F)                                     // WM_PAINT: copy the dirty area from the back buffer
        {
            N.PAINTSTRUCT ps;
            IntPtr dc = N.BeginPaint(Handle, out ps);
            var p = ps.rc;
            N.BitBlt(dc, p.L, p.T, p.R - p.L, p.B - p.T, wall.BackDC, p.L + Rect.X, p.T + Rect.Y, N.SRCCOPY);
            N.EndPaint(Handle, ref ps);
            return;
        }
        base.WndProc(ref m);
    }
}

/// One monitor's wallpaper: a back buffer holding the current frame, shown through two layers.
class Wall : IDisposable
{
    const int SkyIntervalMs = 500;  // twinkling stars only need a couple of updates per second

    public readonly Anim A;
    public readonly Rectangle Mon;
    public readonly int OffX, OffY;
    public bool Playing;
    public IntPtr BackDC;
    readonly byte[] cc, cg;
    readonly IntPtr parent;
    readonly Layer sky, globe;
    IntPtr atlasDC, atlasBmp, atlasOldBmp, font, atlasOldFont, atlasBits;
    IntPtr backBmp, backOldBmp, backBits;
    int atlasW, frame;
    double pos;
    long lastMs, lastSkyMs;
    bool skyUrgent;

    public Wall(Anim a, Rectangle mon, IntPtr worker)
    {
        A = a; Mon = mon; parent = worker;
        cc = (byte[])a.C0.Clone(); cg = (byte[])a.G0.Clone();
        OffX = (mon.Width - a.Cols * a.CW) / 2;
        OffY = (mon.Height - a.Rows * a.CH) / 2;
        BuildAtlas();

        IntPtr screen = N.GetDC(IntPtr.Zero);
        BackDC = N.CreateCompatibleDC(screen);
        N.ReleaseDC(IntPtr.Zero, screen);
        var bi = new N.BITMAPINFOHEADER { biWidth = mon.Width, biHeight = -mon.Height, biPlanes = 1, biBitCount = 32 };
        bi.biSize = Marshal.SizeOf(bi);
        backBmp = N.CreateDIBSection(BackDC, ref bi, 0, out backBits, IntPtr.Zero, 0);
        backOldBmp = N.SelectObject(BackDC, backBmp);
        N.PatBlt(BackDC, 0, 0, mon.Width, mon.Height, N.BLACKNESS);
        N.GdiFlush();
        for (int i = 0; i < cc.Length; i++) if (cg[i] != 0) Blit(i);

        var r = new N.RECT { L = mon.Left, T = mon.Top, R = mon.Right, B = mon.Bottom };
        N.MapWindowPoints(IntPtr.Zero, worker, ref r, 2);  // screen -> wallpaper-layer coordinates
        var origin = new Point(r.L, r.T);
        var box = Rectangle.FromLTRB(OffX + a.Box.Left * a.CW, OffY + a.Box.Top * a.CH,
                                     OffX + a.Box.Right * a.CW, OffY + a.Box.Bottom * a.CH);
        box.Intersect(new Rectangle(0, 0, mon.Width, mon.Height));
        sky = new Layer(this, new Rectangle(0, 0, mon.Width, mon.Height), worker, origin);
        globe = new Layer(this, box, worker, origin);  // created last, so it sits on top
    }

    /// Still attached to the desktop? (Explorer can tear the wallpaper layer down, e.g. on a wallpaper change)
    public bool Alive
    {
        get
        {
            return N.IsWindow(parent) && sky.Handle != IntPtr.Zero && globe.Handle != IntPtr.Zero &&
                   N.GetParent(sky.Handle) == parent && N.GetParent(globe.Handle) == parent;
        }
    }

    void BuildAtlas()
    {
        int n = A.Chars.Length;
        atlasW = n * A.CW;
        IntPtr screen = N.GetDC(IntPtr.Zero);
        atlasDC = N.CreateCompatibleDC(screen);
        N.ReleaseDC(IntPtr.Zero, screen);
        var bi = new N.BITMAPINFOHEADER { biWidth = atlasW, biHeight = -16 * A.CH, biPlanes = 1, biBitCount = 32 };
        bi.biSize = Marshal.SizeOf(bi);
        atlasBmp = N.CreateDIBSection(atlasDC, ref bi, 0, out atlasBits, IntPtr.Zero, 0);
        atlasOldBmp = N.SelectObject(atlasDC, atlasBmp);
        N.PatBlt(atlasDC, 0, 0, atlasW, 16 * A.CH, N.BLACKNESS);
        // Consolas at the same pixel size the frames were laid out with; grayscale anti-aliasing
        font = N.CreateFont(-A.FontPx, 0, 0, 0, 400, 0, 0, 0, 1, 4, 0, 4, 0x31, "Consolas");
        atlasOldFont = N.SelectObject(atlasDC, font);
        N.SetBkMode(atlasDC, 1);      // transparent
        N.SetTextAlign(atlasDC, 24);  // TA_BASELINE: match the renderer's baseline exactly
        for (int g = 1; g < 16; g++)
        {
            uint v = (uint)Math.Round(g * 255.0 / 15);
            N.SetTextColor(atlasDC, v | (v << 8) | (v << 16));
            for (int c = 1; c < n; c++)
            {
                var rc = new N.RECT { L = c * A.CW, T = g * A.CH, R = (c + 1) * A.CW, B = (g + 1) * A.CH };
                N.ExtTextOut(atlasDC, rc.L, rc.T + A.Baseline, 4 /*ETO_CLIPPED*/, ref rc, A.Chars[c].ToString(), 1, IntPtr.Zero);
            }
        }
        N.GdiFlush();
    }

    /// Copy one glyph tile (char cc[i], gray cg[i]) from the atlas into the back buffer: plain memory copy.
    unsafe void Blit(int i)
    {
        int x = OffX + (i % A.Cols) * A.CW, y = OffY + (i / A.Cols) * A.CH;
        if (x < 0 || y < 0 || x + A.CW > Mon.Width || y + A.CH > Mon.Height) return;
        int* src = (int*)atlasBits + (cg[i] * A.CH) * atlasW + cc[i] * A.CW;
        int* dst = (int*)backBits + y * Mon.Width + x;
        for (int row = 0; row < A.CH; row++, src += atlasW, dst += Mon.Width)
            for (int k = 0; k < A.CW; k++) dst[k] = src[k];
    }

    public void SetPlaying(bool play, long nowMs)
    {
        if (play && !Playing) lastMs = nowMs;
        Playing = play;
    }

    /// Advance to wall-clock time; redraws only the cells that changed.
    public void Tick(long nowMs)
    {
        if (!Playing) return;
        pos += (nowMs - lastMs) * A.Fps / 1000.0;
        lastMs = nowMs;
        int steps = (int)pos;
        if (steps <= 0) return;
        pos -= steps;
        steps %= A.Frames;
        byte[] b = A.Body;
        Rectangle box = A.Box;
        for (int s = 0; s < steps; s++)
        {
            skyUrgent |= A.Urgent[frame];
            int o = A.DOff[frame], cnt = A.DCount[frame];
            for (int j = 0; j < cnt; j++, o += 4)
            {
                int i = b[o] | (b[o + 1] << 8);
                cc[i] = b[o + 2]; cg[i] = b[o + 3];
                Blit(i);
                int row = i / A.Cols, col = i % A.Cols;
                if (col >= box.Left && col < box.Right && row >= box.Top && row < box.Bottom) globe.Mark(row, col);
                else sky.Mark(row, col);
            }
            frame = (frame + 1) % A.Frames;
        }
        if (globe.Dirty) globe.Flush();
        if (sky.Dirty && (skyUrgent || nowMs - lastSkyMs >= SkyIntervalMs))
        {
            sky.Flush();
            lastSkyMs = nowMs;
            skyUrgent = false;
        }
    }

    public void Dispose()
    {
        if (globe.Handle != IntPtr.Zero) globe.DestroyHandle();
        if (sky.Handle != IntPtr.Zero) sky.DestroyHandle();
        if (atlasDC != IntPtr.Zero)
        {
            N.SelectObject(atlasDC, atlasOldFont); N.SelectObject(atlasDC, atlasOldBmp);
            N.DeleteObject(font); N.DeleteObject(atlasBmp); N.DeleteDC(atlasDC);
            atlasDC = IntPtr.Zero;
        }
        if (BackDC != IntPtr.Zero)
        {
            N.SelectObject(BackDC, backOldBmp); N.DeleteObject(backBmp); N.DeleteDC(BackDC);
            BackDC = IntPtr.Zero;
        }
    }
}

/// Hidden top-level window: hears Explorer restarts and display changes.
class Listener : NativeWindow
{
    readonly uint taskbarCreated = N.RegisterWindowMessage("TaskbarCreated");
    readonly Action onChange;
    public Listener(Action onChange) { this.onChange = onChange; CreateHandle(new CreateParams()); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x007E /*WM_DISPLAYCHANGE*/ || (uint)m.Msg == taskbarCreated ||
            (m.Msg == 0x001A /*WM_SETTINGCHANGE*/ && m.WParam == (IntPtr)0x0014 /*SPI_SETDESKWALLPAPER*/)) onChange();
        base.WndProc(ref m);
    }
}

class App : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string dir = AppDomain.CurrentDomain.BaseDirectory;
    readonly List<Wall> walls = new List<Wall>();
    readonly Dictionary<string, Anim> cache = new Dictionary<string, Anim>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer rebuild = new System.Windows.Forms.Timer();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ToolStripMenuItem pauseItem, startupItem;
    readonly N.WinEventProc onForeground;  // kept alive so the hook isn't garbage-collected
    readonly IntPtr hook;
    readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    readonly Listener listener;
    string mode = "focus";
    bool manualPause;

    public App()
    {
        tick.Tick += delegate { long now = clock.ElapsedMilliseconds; foreach (var w in walls) w.Tick(now); };
        poll.Tick += delegate
        {
            foreach (var w in walls)
                if (!w.Alive) { if (!rebuild.Enabled) rebuild.Start(); return; }
            if (mode == "maximized") Evaluate();
        };
        rebuild.Interval = 2500;
        rebuild.Tick += delegate { rebuild.Stop(); Build(); };

        var menu = new ContextMenuStrip();
        pauseItem = new ToolStripMenuItem("Pause", null, delegate { manualPause = !manualPause; pauseItem.Checked = manualPause; Evaluate(); });
        startupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
        startupItem.Checked = StartupEnabled();
        menu.Items.Add(pauseItem);
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripMenuItem("Edit settings", null, delegate { Process.Start("notepad.exe", "\"" + Path.Combine(dir, "wallpaper.ini") + "\""); }));
        menu.Items.Add(new ToolStripMenuItem("Reload", null, delegate { Build(); }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { ExitThread(); }));
        tray.ContextMenuStrip = menu;
        tray.Icon = MakeIcon();
        tray.Text = "ASCII Wallpaper";
        tray.Visible = true;

        onForeground = delegate { Evaluate(); };
        hook = N.SetWinEventHook(3, 3, IntPtr.Zero, onForeground, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND, out-of-context
        listener = new Listener(delegate { rebuild.Stop(); rebuild.Start(); });

        foreach (var name in new[] { "wallpaper32", "wallpaper64" })
            if (Process.GetProcessesByName(name).Length > 0)
            {
                tray.ShowBalloonTip(6000, "ASCII Wallpaper", "Wallpaper Engine is running and may draw over this. Quit it from its tray icon.", ToolTipIcon.Info);
                break;
            }
        Build();
    }

    static Icon MakeIcon()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        using (var f = new Font("Consolas", 22, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString("@", f, Brushes.White, 2, 1);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    Dictionary<string, string> ReadConfig()
    {
        var cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(dir, "wallpaper.ini");
        if (!File.Exists(path)) return cfg;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq > 0) cfg[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        return cfg;
    }

    static IntPtr FindWallpaperLayer()
    {
        IntPtr progman = N.FindWindow("Progman", null), res;
        // ask Explorer to create the WorkerW that sits behind the desktop icons
        N.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
        N.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);
        IntPtr w = N.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null); // Windows 11 24H2+: child of Progman
        if (w != IntPtr.Zero) return w;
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
        var cfg = ReadConfig();
        string m;
        mode = cfg.TryGetValue("pause", out m) ? m.ToLowerInvariant() : "focus";
        IntPtr layer = FindWallpaperLayer();
        int fps = 1;
        foreach (var screen in Screen.AllScreens)
        {
            string id = screen.DeviceName.TrimStart('\\', '.');  // "\\.\DISPLAY1" -> "DISPLAY1"
            string file;
            if (!cfg.TryGetValue(id, out file) && !(screen.Primary && cfg.TryGetValue("primary", out file))) continue;
            if (string.IsNullOrEmpty(file) || file.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
            string path = Path.IsPathRooted(file) ? file : Path.Combine(dir, file);
            try
            {
                Anim a;
                if (!cache.TryGetValue(path, out a)) cache[path] = a = Anim.Load(path);
                walls.Add(new Wall(a, screen.Bounds, layer));
                fps = Math.Max(fps, a.Fps);
            }
            catch (Exception e)
            {
                tray.ShowBalloonTip(8000, "ASCII Wallpaper", id + ": " + e.Message, ToolTipIcon.Error);
            }
        }
        tick.Interval = Math.Max(10, 1000 / fps);
        // maximized mode re-checks window coverage every second; otherwise just a cheap health check every 5 s
        poll.Interval = mode == "maximized" ? 1000 : 5000;
        poll.Enabled = true;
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

    bool Covered(Rectangle mon)
    {
        bool covered = false;
        N.EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            if (!N.IsWindowVisible(h) || N.IsIconic(h)) return true;
            int cloaked;
            if (N.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return true;
            uint pid;
            N.GetWindowThreadProcessId(h, out pid);
            if (pid == myPid || ShellClasses.Contains(N.ClassOf(h))) return true;
            N.RECT r;
            N.GetWindowRect(h, out r);
            var rect = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            var c = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            if (mon.Contains(c) && (N.IsZoomed(h) || rect.Contains(mon))) { covered = true; return false; }
            return true;
        }, IntPtr.Zero);
        return covered;
    }

    void Evaluate()
    {
        long now = clock.ElapsedMilliseconds;
        bool focus = mode == "focus" && DesktopFocused();
        bool any = false;
        foreach (var w in walls)
        {
            bool play = !manualPause && (mode == "never" || focus || (mode == "maximized" && !Covered(w.Mon)));
            w.SetPlaying(play, now);
            any |= play;
        }
        tick.Enabled = any;  // nothing to animate -> no timer, no CPU
    }

    bool StartupEnabled()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("AsciiWallpaper") != null;
    }

    void ToggleStartup()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (StartupEnabled()) k.DeleteValue("AsciiWallpaper", false);
            else k.SetValue("AsciiWallpaper", "\"" + Application.ExecutablePath + "\"");
        }
        startupItem.Checked = StartupEnabled();
    }

    protected override void ExitThreadCore()
    {
        tick.Stop(); poll.Stop();
        N.UnhookWinEvent(hook);
        foreach (var w in walls) w.Dispose();
        walls.Clear();
        listener.DestroyHandle();
        tray.Visible = false;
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
    static void Main()
    {
        try { N.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // per-monitor v2: real pixels
        bool fresh;
        using (new Mutex(true, "AsciiWallpaper.SingleInstance", out fresh))
        {
            if (!fresh) return;
            Application.EnableVisualStyles();
            Application.Run(new App());
        }
    }
}

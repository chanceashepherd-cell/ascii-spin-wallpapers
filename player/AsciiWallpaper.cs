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
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT v, int size);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);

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
    public Color[] Palette;   // up to 16 colors; each cell's color byte is palette << 4 | gray level
    public string Chars;
    public byte[] C0, G0, Body;
    public int[] DOff, DCount;
    public bool[] Urgent;     // a shooting star is moving: redraw the sky at full rate too

    public static Anim Load(string path)
    {
        byte[] f = File.ReadAllBytes(path);
        string name = Path.GetFileName(path);
        if (f.Length < 40 || Encoding.ASCII.GetString(f, 0, 4) != "ASCL") throw new Exception(name + " is not an .asciiloop file");
        Func<int, int> u16 = o => BitConverter.ToUInt16(f, o);
        if (u16(4) != 5) throw new Exception(name + " is from a different version of ascii_spin.py; re-export it");
        var a = new Anim();
        a.Cols = u16(6); a.Rows = u16(8); a.CW = u16(10); a.CH = u16(12); a.FontPx = u16(14); a.Fps = u16(16);
        int nchars = u16(22);
        a.Baseline = u16(24);
        a.Box = Rectangle.FromLTRB(u16(26), u16(28), u16(30), u16(32));
        int npal = u16(34);
        a.Frames = (int)BitConverter.ToUInt32(f, 36);
        a.Chars = Encoding.Unicode.GetString(f, 40, nchars * 2);
        int pp = 40 + nchars * 2;
        a.Palette = new Color[npal];
        for (int i = 0; i < npal; i++) a.Palette[i] = Color.FromArgb(f[pp + 3 * i], f[pp + 3 * i + 1], f[pp + 3 * i + 2]);
        int start = pp + 3 * npal;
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
    // dirty tracking in small tiles of cells, so a moon far from its planet doesn't drag a long strip
    // of empty space into every repaint
    const int TW = 6, TH = 2;
    readonly int tcols, trows;
    readonly bool[] tile;

    public Layer(Wall w, Rectangle rect, IntPtr parent, Point origin)
    {
        wall = w; Rect = rect;
        tcols = (w.A.Cols + TW - 1) / TW; trows = (w.A.Rows + TH - 1) / TH;
        tile = new bool[tcols * trows];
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
        tile[(row / TH) * tcols + col / TW] = true;
        Dirty = true;
    }

    /// Invalidate each run of dirty tiles along a tile row as one rectangle; Windows paints them in one WM_PAINT.
    /// (Measured: about as cheap as row strips, and far cheaper than one bounding box, since repaint cost
    /// follows the painted area.)
    public void Flush()
    {
        var A = wall.A;
        for (int tr = 0; tr < trows; tr++)
        {
            int baseI = tr * tcols;
            for (int tc = 0; tc < tcols; tc++)
            {
                if (!tile[baseI + tc]) continue;
                int tc2 = tc;
                while (tc2 + 1 < tcols && tile[baseI + tc2 + 1]) tc2++;
                var rc = new N.RECT
                {
                    L = wall.OffX + tc * TW * A.CW - Rect.X, T = wall.OffY + tr * TH * A.CH - Rect.Y,
                    R = wall.OffX + Math.Min((tc2 + 1) * TW, A.Cols) * A.CW - Rect.X,
                    B = wall.OffY + Math.Min((tr + 1) * TH, A.Rows) * A.CH - Rect.Y
                };
                N.InvalidateRect(Handle, ref rc, false);
                for (int k = tc; k <= tc2; k++) tile[baseI + k] = false;
                tc = tc2;
            }
        }
        Dirty = false;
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
    public readonly Rectangle FastArea;  // where the planet, rings and moons are, in screen pixels
    public bool Playing;
    public double Speed = 1.0;
    public IntPtr BackDC;
    readonly byte[] cc, cg;
    readonly IntPtr parent;
    readonly Layer sky, globe;
    readonly bool color;
    IntPtr atlasDC, atlasBmp, atlasOldBmp, font, atlasOldFont, atlasBits;
    IntPtr backBmp, backOldBmp, backBits;
    int atlasW, frame;
    double pos;
    long lastMs, lastSkyMs;
    bool skyUrgent;

    public Wall(Anim a, Rectangle mon, IntPtr worker, bool color, double speed)
    {
        A = a; Mon = mon; parent = worker; this.color = color; Speed = speed;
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
        FastArea = new Rectangle(mon.X + box.X, mon.Y + box.Y, box.Width, box.Height);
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
        int npal = A.Palette.Length, atlasH = npal * 16 * A.CH;  // one row of glyphs per (color, gray level)
        var bi = new N.BITMAPINFOHEADER { biWidth = atlasW, biHeight = -atlasH, biPlanes = 1, biBitCount = 32 };
        bi.biSize = Marshal.SizeOf(bi);
        atlasBmp = N.CreateDIBSection(atlasDC, ref bi, 0, out atlasBits, IntPtr.Zero, 0);
        atlasOldBmp = N.SelectObject(atlasDC, atlasBmp);
        N.PatBlt(atlasDC, 0, 0, atlasW, atlasH, N.BLACKNESS);
        // Consolas at the same pixel size the frames were laid out with; grayscale anti-aliasing
        font = N.CreateFont(-A.FontPx, 0, 0, 0, 400, 0, 0, 0, 1, 4, 0, 4, 0x31, "Consolas");
        atlasOldFont = N.SelectObject(atlasDC, font);
        N.SetBkMode(atlasDC, 1);      // transparent
        N.SetTextAlign(atlasDC, 24);  // TA_BASELINE: match the renderer's baseline exactly
        for (int p = 0; p < npal; p++)
            for (int g = 1; g < 16; g++)
            {
                Color t = color ? A.Palette[p] : Color.FromArgb(236, 239, 246);
                uint rr = (uint)Math.Round(t.R * g / 15.0), gg = (uint)Math.Round(t.G * g / 15.0), bb = (uint)Math.Round(t.B * g / 15.0);
                N.SetTextColor(atlasDC, rr | (gg << 8) | (bb << 16));
                int row = p * 16 + g;
                for (int c = 1; c < n; c++)
                {
                    var rc = new N.RECT { L = c * A.CW, T = row * A.CH, R = (c + 1) * A.CW, B = (row + 1) * A.CH };
                    N.ExtTextOut(atlasDC, rc.L, rc.T + A.Baseline, 4 /*ETO_CLIPPED*/, ref rc, A.Chars[c].ToString(), 1, IntPtr.Zero);
                }
            }
        N.GdiFlush();
    }

    /// Copy one glyph tile (char cc[i], color byte cg[i] = palette << 4 | level) from the atlas into the
    /// back buffer: plain memory copy. The atlas rows are laid out so the color byte is the row index.
    unsafe void Blit(int i)
    {
        int x = OffX + (i % A.Cols) * A.CW, y = OffY + (i / A.Cols) * A.CH;
        if (x < 0 || y < 0 || x + A.CW > Mon.Width || y + A.CH > Mon.Height) return;
        int glyphRow = cg[i] < A.Palette.Length * 16 ? cg[i] : 0;
        int* src = (int*)atlasBits + (glyphRow * A.CH) * atlasW + cc[i] * A.CW;
        int* dst = (int*)backBits + y * Mon.Width + x;
        for (int py = 0; py < A.CH; py++, src += atlasW, dst += Mon.Width)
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
        pos += (nowMs - lastMs) * A.Fps * Speed / 1000.0;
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
    // menu order; any other <name>_<W>x<H>.asciiloop files in the folder are listed after these
    static readonly string[] Order = { "sun", "mercury", "venus", "earth", "moon", "mars", "jupiter", "saturn", "uranus", "neptune", "pluto" };
    static readonly System.Text.RegularExpressions.Regex FileRx =
        new System.Text.RegularExpressions.Regex(@"^(.+)_(\d+)x(\d+)\.asciiloop$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    readonly string dir = AppDomain.CurrentDomain.BaseDirectory;
    readonly List<Wall> walls = new List<Wall>();
    readonly Dictionary<string, Anim> cache = new Dictionary<string, Anim>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer rebuild = new System.Windows.Forms.Timer();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly N.WinEventProc onForeground;  // kept alive so the hook isn't garbage-collected
    readonly IntPtr hook;
    readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    readonly Listener listener;
    readonly Random rng = new Random();

    // settings (wallpaper.ini)
    readonly Dictionary<string, string> assign = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // DISPLAYn -> body
    string mode = "hidden";
    bool colors = true;
    double speed = 1.0;
    bool manualPause;

    public App()
    {
        tick.Tick += delegate { long now = clock.ElapsedMilliseconds; foreach (var w in walls) w.Tick(now); };
        poll.Tick += delegate
        {
            foreach (var w in walls)
                if (!w.Alive) { if (!rebuild.Enabled) rebuild.Start(); return; }
            if (mode == "maximized" || mode == "hidden") Evaluate();
        };
        rebuild.Interval = 2500;
        rebuild.Tick += delegate { rebuild.Stop(); Build(); };

        LoadConfig();
        menu.Opening += (s, e) => { PopulateMenu(); e.Cancel = false; };
        PopulateMenu();
        tray.ContextMenuStrip = menu;
        tray.Icon = MakeIcon();
        tray.Text = "ASCII Wallpaper";
        tray.Visible = true;

        onForeground = delegate { Evaluate(); };
        // foreground changes, window move/resize ends, minimize/restore (EVENT_SYSTEM_FOREGROUND .. MINIMIZEEND)
        hook = N.SetWinEventHook(0x03, 0x17, IntPtr.Zero, onForeground, 0, 0, 0);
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

    // ------------------------------------------------------------------ settings

    static string Id(Screen s) { return s.DeviceName.TrimStart('\\', '.'); } // "\\.\DISPLAY1" -> "DISPLAY1"

    static string Title(string body) { return body.Length == 0 ? body : char.ToUpperInvariant(body[0]) + body.Substring(1); }

    void LoadConfig()
    {
        assign.Clear();
        string path = Path.Combine(dir, "wallpaper.ini");
        if (!File.Exists(path)) return;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
            int hash = val.IndexOf(" #");
            if (hash >= 0) val = val.Substring(0, hash).Trim();
            switch (key.ToLowerInvariant())
            {
                case "pause": mode = val.ToLowerInvariant(); break;
                case "colors": colors = !val.Equals("off", StringComparison.OrdinalIgnoreCase) && val != "0" && !val.Equals("false", StringComparison.OrdinalIgnoreCase); break;
                case "speed": double sp; if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sp) && sp > 0) speed = sp; break;
                default:
                    var mm = FileRx.Match(Path.GetFileName(val));  // older configs name the file; keep just the body
                    assign[key] = mm.Success ? mm.Groups[1].Value.ToLowerInvariant() : val.ToLowerInvariant();
                    break;
            }
        }
    }

    void SaveConfig()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# ASCII Wallpaper settings. Easiest to change from the @ tray icon; edits here apply on Reload.");
        sb.AppendLine("#");
        sb.AppendLine("# Which body goes on which monitor: " + string.Join(", ", Available().Keys) + ", or none.");
        sb.AppendLine("# The player picks the <body>_<W>x<H>.asciiloop file closest to that monitor's resolution.");
        foreach (var kv in assign) sb.AppendLine(kv.Key + " = " + kv.Value);
        sb.AppendLine();
        sb.AppendLine("# When to pause (paused = zero CPU): hidden = only when windows completely cover the planet,");
        sb.AppendLine("# maximized = while a maximized/fullscreen window covers that monitor, focus = whenever another app");
        sb.AppendLine("# is focused, never = always animate");
        sb.AppendLine("pause = " + mode);
        sb.AppendLine("colors = " + (colors ? "on" : "off"));
        sb.AppendLine("speed = " + speed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try { File.WriteAllText(Path.Combine(dir, "wallpaper.ini"), sb.ToString()); }
        catch (Exception e) { tray.ShowBalloonTip(6000, "ASCII Wallpaper", "Couldn't save settings: " + e.Message, ToolTipIcon.Warning); }
    }

    /// body name -> its rendered files (path, width, height), in menu order
    Dictionary<string, List<Tuple<string, int, int>>> Available()
    {
        var found = new Dictionary<string, List<Tuple<string, int, int>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(dir, "*.asciiloop"))
        {
            var m = FileRx.Match(Path.GetFileName(f));
            if (!m.Success) continue;
            string body = m.Groups[1].Value.ToLowerInvariant();
            if (!found.ContainsKey(body)) found[body] = new List<Tuple<string, int, int>>();
            found[body].Add(Tuple.Create(f, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));
        }
        var ordered = new Dictionary<string, List<Tuple<string, int, int>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in Order) if (found.ContainsKey(b)) ordered[b] = found[b];
        var rest = new List<string>(found.Keys);
        rest.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var b in rest) if (!ordered.ContainsKey(b)) ordered[b] = found[b];
        return ordered;
    }

    /// The file for this body that best matches the monitor (exact resolution, else the closest one).
    static string BestFile(List<Tuple<string, int, int>> files, Rectangle mon)
    {
        string best = null; long score = long.MaxValue;
        foreach (var f in files)
        {
            long s = Math.Abs((long)f.Item3 - mon.Height) * 4 + Math.Abs((long)f.Item2 - mon.Width);
            if (s < score) { score = s; best = f.Item1; }
        }
        return best;
    }

    // ------------------------------------------------------------------ menu

    void PopulateMenu()
    {
        menu.Items.Clear();
        var avail = Available();
        var screens = new List<Screen>(Screen.AllScreens);
        screens.Sort((p, q) => p.Bounds.X != q.Bounds.X ? p.Bounds.X.CompareTo(q.Bounds.X) : p.Bounds.Y.CompareTo(q.Bounds.Y));
        foreach (var screen in screens)
        {
            string id = Id(screen), current;
            assign.TryGetValue(id, out current);
            string num = id.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase) ? id.Substring(7) : id;
            string label = "Monitor " + num + "  Ã‚Â·  " + screen.Bounds.Width + "Ãƒâ€”" + screen.Bounds.Height + (screen.Primary ? "  (main)" : "") +
                           (string.IsNullOrEmpty(current) || current == "none" ? "" : "  Ã¢â‚¬â€  " + Title(current));
            var sub = new ToolStripMenuItem(label);
            foreach (var body in avail.Keys)
            {
                string b = body;
                var item = new ToolStripMenuItem(Title(b), null, delegate { assign[id] = b; SaveConfig(); Build(); });
                item.Checked = b.Equals(current, StringComparison.OrdinalIgnoreCase);
                sub.DropDownItems.Add(item);
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            var none = new ToolStripMenuItem("None (normal wallpaper)", null, delegate { assign[id] = "none"; SaveConfig(); Build(); });
            none.Checked = string.IsNullOrEmpty(current) || current == "none";
            sub.DropDownItems.Add(none);
            menu.Items.Add(sub);
        }
        menu.Items.Add(new ToolStripMenuItem("Surprise me", null, delegate { Shuffle(); }));
        menu.Items.Add(new ToolStripSeparator());

        var colorItem = new ToolStripMenuItem("Colors", null, delegate { colors = !colors; SaveConfig(); Build(); });
        colorItem.Checked = colors;
        menu.Items.Add(colorItem);

        var speedMenu = new ToolStripMenuItem("Spin speed");
        foreach (var opt in new[] { Tuple.Create("Slow  (Ã‚Â½Ãƒâ€”)", 0.5), Tuple.Create("Normal", 1.0), Tuple.Create("Fast  (2Ãƒâ€”)", 2.0), Tuple.Create("Ludicrous  (4Ãƒâ€”)", 4.0) })
        {
            double v = opt.Item2;
            var it = new ToolStripMenuItem(opt.Item1, null, delegate { speed = v; foreach (var w in walls) w.Speed = v; SaveConfig(); });
            it.Checked = Math.Abs(speed - v) < 1e-6;
            speedMenu.DropDownItems.Add(it);
        }
        menu.Items.Add(speedMenu);

        var pauseMenu = new ToolStripMenuItem("Pause when");
        foreach (var opt in new[] { Tuple.Create("Windows completely cover it (recommended)", "hidden"),
                                    Tuple.Create("A window is maximized or fullscreen", "maximized"),
                                    Tuple.Create("Another app is focused", "focus"),
                                    Tuple.Create("Never (always animate)", "never") })
        {
            string v = opt.Item2;
            var it = new ToolStripMenuItem(opt.Item1, null, delegate
            {
                mode = v; SaveConfig();
                poll.Interval = mode == "hidden" ? 600 : mode == "maximized" ? 1000 : 5000;
                Evaluate();
            });
            it.Checked = mode == v;
            pauseMenu.DropDownItems.Add(it);
        }
        menu.Items.Add(pauseMenu);

        var pauseNow = new ToolStripMenuItem("Pause now", null, delegate { manualPause = !manualPause; Evaluate(); });
        pauseNow.Checked = manualPause;
        menu.Items.Add(pauseNow);
        menu.Items.Add(new ToolStripSeparator());

        var startup = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
        startup.Checked = StartupEnabled();
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripMenuItem("Open folder", null, delegate { Process.Start("explorer.exe", "\"" + dir + "\""); }));
        menu.Items.Add(new ToolStripMenuItem("Reload", null, delegate { LoadConfig(); Build(); }));
        menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { ExitThread(); }));
    }

    /// Random bodies, all different, on every monitor.
    void Shuffle()
    {
        var bodies = new List<string>(Available().Keys);
        if (bodies.Count == 0) return;
        foreach (var screen in Screen.AllScreens)
        {
            string current; assign.TryGetValue(Id(screen), out current);
            var choices = bodies.FindAll(b => b != current && !assign.ContainsValue(b));
            if (choices.Count == 0) choices = bodies;
            assign[Id(screen)] = choices[rng.Next(choices.Count)];
        }
        SaveConfig();
        Build();
    }

    // ------------------------------------------------------------------ wallpapers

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
        var avail = Available();
        IntPtr layer = FindWallpaperLayer();
        int fps = 1;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var showing = new List<string>();
        foreach (var screen in Screen.AllScreens)
        {
            string id = Id(screen), body;
            if (!assign.TryGetValue(id, out body) && !(screen.Primary && assign.TryGetValue("primary", out body))) continue;
            if (string.IsNullOrEmpty(body) || body == "none") continue;
            string path;
            if (body.EndsWith(".asciiloop", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(dir, body);
            else if (avail.ContainsKey(body)) path = BestFile(avail[body], screen.Bounds);
            else { tray.ShowBalloonTip(6000, "ASCII Wallpaper", "No animation files for '" + body + "' in " + dir, ToolTipIcon.Warning); continue; }
            try
            {
                Anim a;
                if (!cache.TryGetValue(path, out a)) cache[path] = a = Anim.Load(path);
                used.Add(path);
                walls.Add(new Wall(a, screen.Bounds, layer, colors, speed));
                fps = Math.Max(fps, (int)Math.Ceiling(a.Fps * speed));
                showing.Add(Title(body));
            }
            catch (Exception e)
            {
                tray.ShowBalloonTip(8000, "ASCII Wallpaper", id + ": " + e.Message, ToolTipIcon.Error);
            }
        }
        foreach (var k in new List<string>(cache.Keys)) if (!used.Contains(k)) cache.Remove(k); // free what isn't shown
        string tip = "ASCII Wallpaper" + (showing.Count > 0 ? ": " + string.Join(" Ã‚Â· ", showing) : "");
        tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        tick.Interval = Math.Max(10, 1000 / Math.Min(fps, 60));
        // maximized mode re-checks window coverage every second; otherwise just a cheap health check every 5 s
        poll.Interval = mode == "hidden" ? 600 : mode == "maximized" ? 1000 : 5000;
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

    /// A maximized or fullscreen window covers this monitor.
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

// ASCII Planets: the wallpaper engine.
//
// Low-cost by design: frames are pre-rendered as character grids and stored as deltas, so each
// tick only copies the few hundred character cells that changed, from a small pre-drawn glyph
// atlas, and repaints just the tiles around them. When paused the timer stops entirely.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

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
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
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
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr h);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT v, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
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
    public int Cols, Rows, CW, CH, FontPx, Fps, Frames, Baseline, DesignW, DesignH;
    public Rectangle Box;     // cells around the body: redrawn every frame (the sky outside only now and then)
    public Color[] Palette;   // up to 16 colors; each cell's color byte is palette << 4 | gray level
    public string Chars;
    public byte[] C0, G0, Body;
    public int[] DOff, DCount;
    public bool[] Urgent;     // a shooting star is moving: redraw the sky at full rate too

    public static Anim Load(byte[] f, string name)
    {
        if (f.Length < 40 || Encoding.ASCII.GetString(f, 0, 4) != "ASCL") throw new Exception(name + " is not an .asciiloop file");
        Func<int, int> u16 = o => BitConverter.ToUInt16(f, o);
        if (u16(4) != 5) throw new Exception(name + " is from a different version of ascii_spin.py; re-export it");
        var a = new Anim();
        a.Cols = u16(6); a.Rows = u16(8); a.CW = u16(10); a.CH = u16(12); a.FontPx = u16(14); a.Fps = u16(16);
        a.DesignW = u16(18); a.DesignH = u16(20);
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
/// be invisible; a layered child gets its own surface. Repaint cost follows the painted area, hence a
/// busy layer around the planet on top of a big, mostly idle sky layer, and repaints in small tiles.
/// (Layered child windows need the Windows 8+ <supportedOS> entry in app.manifest.)
class Layer : NativeWindow
{
    const int TW = 6, TH = 2;  // dirty-tracking tile, in character cells
    readonly Wall wall;
    public readonly Rectangle Rect; // monitor pixels
    readonly int tcols, trows;
    readonly bool[] tile;
    public bool Dirty;

    public Layer(Wall w, Rectangle rect, IntPtr parent, Point origin)
    {
        wall = w; Rect = rect;
        tcols = (w.A.Cols + TW - 1) / TW; trows = (w.A.Rows + TH - 1) / TH;
        tile = new bool[tcols * trows];
        var cp = new CreateParams();
        cp.Caption = "ASCII Planets";
        cp.Style = 0x40000000 | 0x10000000 | 0x04000000;  // WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS
        cp.ExStyle = 0x08000000 | 0x00080000;             // WS_EX_NOACTIVATE | WS_EX_LAYERED
        cp.Parent = parent;
        cp.X = origin.X + rect.X; cp.Y = origin.Y + rect.Y; cp.Width = rect.Width; cp.Height = rect.Height;
        CreateHandle(cp);
        N.SetLayeredWindowAttributes(Handle, 0, 255, 2 /*LWA_ALPHA*/);
        N.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOP, no size/move/activate
    }

    public void Mark(int row, int col)
    {
        tile[(row / TH) * tcols + col / TW] = true;
        Dirty = true;
    }

    /// Invalidate each run of dirty tiles along a tile row as one rectangle; Windows paints them in one WM_PAINT.
    public void Flush()
    {
        int cw = wall.CW, ch = wall.CH, cols = wall.A.Cols, rows = wall.A.Rows;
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
                    L = wall.OffX + tc * TW * cw - Rect.X, T = wall.OffY + tr * TH * ch - Rect.Y,
                    R = wall.OffX + Math.Min((tc2 + 1) * TW, cols) * cw - Rect.X,
                    B = wall.OffY + Math.Min((tr + 1) * TH, rows) * ch - Rect.Y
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
/// The animation's character grid is scaled to the monitor (font and cell size), so one render
/// fits any resolution with the same aspect ratio.
class Wall : IDisposable
{
    const int SkyIntervalMs = 500;  // twinkling stars only need a couple of updates per second

    public readonly Anim A;
    public readonly Rectangle Mon;
    public readonly int OffX, OffY, CW, CH;
    public readonly Rectangle FastArea;  // where the body, rings and moons are, in screen pixels
    public bool Playing;
    public double Speed = 1.0;
    public IntPtr BackDC;
    readonly byte[] cc, cg;
    readonly IntPtr parent;
    readonly Layer sky, globe;
    readonly bool color;
    readonly int fontPx, baseline;
    IntPtr atlasDC, atlasBmp, atlasOldBmp, font, atlasOldFont, atlasBits;
    IntPtr backBmp, backOldBmp, backBits;
    int atlasW, frame;
    double pos;
    long lastMs, lastSkyMs;
    bool skyUrgent;

    public Wall(Anim a, Rectangle mon, IntPtr worker, bool color, double speed)
    {
        A = a; Mon = mon; parent = worker; this.color = color; Speed = speed;
        double s = (double)mon.Height / a.DesignH;               // scale the character grid to this monitor
        CW = Math.Max(3, (int)Math.Round(a.CW * s)); CH = Math.Max(6, (int)Math.Round(a.CH * s));
        fontPx = Math.Max(6, (int)Math.Round(a.FontPx * s)); baseline = (int)Math.Round(a.Baseline * s);
        cc = (byte[])a.C0.Clone(); cg = (byte[])a.G0.Clone();
        OffX = (mon.Width - a.Cols * CW) / 2;
        OffY = (mon.Height - a.Rows * CH) / 2;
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
        var box = Rectangle.FromLTRB(OffX + a.Box.Left * CW, OffY + a.Box.Top * CH,
                                     OffX + a.Box.Right * CW, OffY + a.Box.Bottom * CH);
        box.Intersect(new Rectangle(0, 0, mon.Width, mon.Height));
        sky = new Layer(this, new Rectangle(0, 0, mon.Width, mon.Height), worker, origin);
        globe = new Layer(this, box, worker, origin);  // created last, so it sits on top
        FastArea = new Rectangle(mon.X + box.X, mon.Y + box.Y, box.Width, box.Height);
        // paint now, so the new world is fully on screen before whatever was there before is removed
        N.UpdateWindow(sky.Handle);
        N.UpdateWindow(globe.Handle);
    }

    /// What this wall shows (screen, render, colors, layer); an identical one can be kept instead of rebuilt.
    public string Key;

    /// Save what's on screen as a picture. Called before the first tick, so it's exactly frame 0: set as the
    /// normal Windows wallpaper, it's what you see at login until the animation starts, from the same frame.
    public void SaveStill(string path)
    {
        N.GdiFlush();
        using (var bmp = new Bitmap(Mon.Width, Mon.Height, Mon.Width * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, backBits))
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    public IntPtr ParentWindow { get { return parent; } }

    /// Still attached to the desktop? (Explorer can tear the wallpaper layer down, e.g. on a wallpaper change)
    public bool Alive
    {
        get
        {
            return N.IsWindow(parent) && N.IsWindowVisible(parent) && sky.Handle != IntPtr.Zero && globe.Handle != IntPtr.Zero &&
                   N.GetParent(sky.Handle) == parent && N.GetParent(globe.Handle) == parent;
        }
    }

    void BuildAtlas()
    {
        int n = A.Chars.Length;
        atlasW = n * CW;
        IntPtr screen = N.GetDC(IntPtr.Zero);
        atlasDC = N.CreateCompatibleDC(screen);
        N.ReleaseDC(IntPtr.Zero, screen);
        int npal = A.Palette.Length, atlasH = npal * 16 * CH;  // one row of glyphs per (color, gray level)
        var bi = new N.BITMAPINFOHEADER { biWidth = atlasW, biHeight = -atlasH, biPlanes = 1, biBitCount = 32 };
        bi.biSize = Marshal.SizeOf(bi);
        atlasBmp = N.CreateDIBSection(atlasDC, ref bi, 0, out atlasBits, IntPtr.Zero, 0);
        atlasOldBmp = N.SelectObject(atlasDC, atlasBmp);
        N.PatBlt(atlasDC, 0, 0, atlasW, atlasH, N.BLACKNESS);
        // Consolas at the scaled pixel size; grayscale anti-aliasing
        font = N.CreateFont(-fontPx, 0, 0, 0, 400, 0, 0, 0, 1, 4, 0, 4, 0x31, "Consolas");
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
                    var rc = new N.RECT { L = c * CW, T = row * CH, R = (c + 1) * CW, B = (row + 1) * CH };
                    N.ExtTextOut(atlasDC, rc.L, rc.T + baseline, 4 /*ETO_CLIPPED*/, ref rc, A.Chars[c].ToString(), 1, IntPtr.Zero);
                }
            }
        N.GdiFlush();
    }

    /// Copy one glyph tile (char cc[i], color byte cg[i] = palette << 4 | level) from the atlas into the
    /// back buffer: plain memory copy. The atlas rows are laid out so the color byte is the row index.
    unsafe void Blit(int i)
    {
        int x = OffX + (i % A.Cols) * CW, y = OffY + (i / A.Cols) * CH;
        if (x < 0 || y < 0 || x + CW > Mon.Width || y + CH > Mon.Height) return;
        int glyphRow = cg[i] < A.Palette.Length * 16 ? cg[i] : 0;
        int* src = (int*)atlasBits + (glyphRow * CH) * atlasW + cc[i] * CW;
        int* dst = (int*)backBits + y * Mon.Width + x;
        for (int py = 0; py < CH; py++, src += atlasW, dst += Mon.Width)
            for (int k = 0; k < CW; k++) dst[k] = src[k];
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

/// Hidden top-level window: hears Explorer restarts, display changes and wallpaper changes.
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

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace P22Display
{
    /// <summary>
    /// Generates a static, dreamy blurred 540x540 backdrop from the active fullscreen game's
    /// official cover artwork (Steam library cache) or 256x256 HD executable icon (SHIL_JUMBO).
    /// Computed ONCE per game launch (zero ongoing CPU during gameplay) and disposed immediately on exit.
    /// </summary>
    sealed class GameBackdropProvider : IDisposable
    {
        private const uint SHGFI_SYSICONINDEX = 0x000004000;
        private const int SHIL_JUMBO = 0x4; // 256x256
        private const int SHIL_EXTRALARGE = 0x2; // 48x48
        private const uint ILD_TRANSPARENT = 0x00000001;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
            [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            [PreserveSig] int Draw(IntPtr pimldp);
            [PreserveSig] int Remove(int i);
            [PreserveSig] int GetIcon(int i, uint flags, out IntPtr picon);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", EntryPoint = "#727")]
        private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW", SetLastError = true)]
        private static extern IntPtr GetClassLongPtrW(IntPtr hWnd, int nIndex);

        private const uint WM_GETICON = 0x007F;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const int GCLP_HICON = -14;
        private const int GCLP_HICONSM = -34;

        private Bitmap _rawBlurred540;
        private Bitmap _backdrop540;
        private string _cachedExePath = "";
        private int _cachedBrightness = -1;
        private bool _resolvedForKey;
        private int _revision;

        public int Revision { get { return _revision; } }
        public bool HasBackdrop { get { return _backdrop540 != null; } }
        public Bitmap CurrentBackdrop { get { return _backdrop540; } }

        public void Clear()
        {
            bool had = (_backdrop540 != null || _rawBlurred540 != null);
            if (_backdrop540 != null) { _backdrop540.Dispose(); _backdrop540 = null; }
            if (_rawBlurred540 != null) { _rawBlurred540.Dispose(); _rawBlurred540 = null; }
            if (had) _revision++;
            _cachedExePath = "";
            _cachedBrightness = -1;
            _resolvedForKey = false;
        }

        public Bitmap GetOrBuildForGame(string gameExePath, IntPtr gameHwnd, int brightnessPct)
        {
            string key = !string.IsNullOrEmpty(gameExePath)
                ? gameExePath
                : (gameHwnd != IntPtr.Zero ? ("hwnd:" + gameHwnd.ToInt64()) : "");
            int clampedBright = Math.Max(20, Math.Min(100, brightnessPct));
            bool sameKey = _resolvedForKey && _cachedExePath.Equals(key, StringComparison.OrdinalIgnoreCase);

            if (sameKey && _cachedBrightness == clampedBright)
                return _backdrop540;

            if (!sameKey)
            {
                if (_backdrop540 != null) { _backdrop540.Dispose(); _backdrop540 = null; }
                if (_rawBlurred540 != null) { _rawBlurred540.Dispose(); _rawBlurred540 = null; }
                _cachedExePath = key;
                _cachedBrightness = -1;
                _resolvedForKey = true;

                if (string.IsNullOrEmpty(key)) return null;
                _rawBlurred540 = BuildRawBlurredBackdrop(gameExePath, gameHwnd);
            }

            if (_backdrop540 != null) { _backdrop540.Dispose(); _backdrop540 = null; }
            _cachedBrightness = clampedBright;

            if (_rawBlurred540 != null)
            {
                _backdrop540 = ApplyBrightnessVeil(_rawBlurred540, clampedBright);
                _revision++;
            }
            return _backdrop540;
        }

        private static Bitmap BuildRawBlurredBackdrop(string exePath, IntPtr hwnd)
        {
            if (!string.IsNullOrEmpty(exePath))
            {
                // 1. Official Steam cover art (if launched from steamapps\common\...)
                string steamImg = TryFindSteamArtwork(exePath);
                if (!string.IsNullOrEmpty(steamImg))
                {
                    try
                    {
                        byte[] raw = File.ReadAllBytes(steamImg);
                        using (var ms = new MemoryStream(raw))
                        using (var img = Image.FromStream(ms))
                        {
                            return BuildBlurredBase(img, false);
                        }
                    }
                    catch { }
                }

                // 2. Local cover/splash artwork inside game directory (if present)
                string localArt = TryFindLocalGameArtwork(exePath);
                if (!string.IsNullOrEmpty(localArt))
                {
                    try
                    {
                        byte[] raw = File.ReadAllBytes(localArt);
                        using (var ms = new MemoryStream(raw))
                        using (var img = Image.FromStream(ms))
                        {
                            return BuildBlurredBase(img, false);
                        }
                    }
                    catch { }
                }

                // 3. 256x256 HD Jumbo executable icon (works for ALL games: LoL, Valorant, Genshin, WeGame, Epic, standalone)
                using (Bitmap iconBmp = ExtractHighResIconBitmap(exePath))
                {
                    if (iconBmp != null)
                        return BuildBlurredBase(iconBmp, true);
                }
            }

            // 4. Fallback for kernel anti-cheat protected processes where OpenProcess/exePath is blocked:
            // read window icon directly via SendMessageTimeout(WM_GETICON) / GetClassLongPtrW
            if (hwnd != IntPtr.Zero)
            {
                using (Bitmap hwndIcon = ExtractWindowIconBitmap(hwnd))
                {
                    if (hwndIcon != null)
                        return BuildBlurredBase(hwndIcon, true);
                }
            }

            return null;
        }

        private static Bitmap ExtractWindowIconBitmap(IntPtr hwnd)
        {
            try
            {
                IntPtr hIcon = IntPtr.Zero;
                IntPtr res;
                if (SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(1), IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res) != IntPtr.Zero && res != IntPtr.Zero)
                    hIcon = res;
                if (hIcon == IntPtr.Zero)
                    hIcon = GetClassLongPtrW(hwnd, GCLP_HICON);
                if (hIcon == IntPtr.Zero && SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(2), IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res) != IntPtr.Zero && res != IntPtr.Zero)
                    hIcon = res;
                if (hIcon == IntPtr.Zero)
                    hIcon = GetClassLongPtrW(hwnd, GCLP_HICONSM);

                if (hIcon != IntPtr.Zero)
                {
                    // Icon.FromHandle does NOT take ownership of hIcon (safe for window-owned icon handles)
                    using (Icon ico = Icon.FromHandle(hIcon))
                        return RenderIconOnRichDarkCanvas(ico, 128);
                }
            }
            catch { }
            return null;
        }

        private static Bitmap ExtractHighResIconBitmap(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;

            // Try Windows Shell 256x256 Jumbo icon first
            try
            {
                var shfi = new SHFILEINFO();
                IntPtr res = SHGetFileInfoW(exePath, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_SYSICONINDEX);
                if (res != IntPtr.Zero && shfi.iIcon >= 0)
                {
                    Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                    foreach (int listType in new[] { SHIL_JUMBO, SHIL_EXTRALARGE })
                    {
                        IImageList imgList = null;
                        try
                        {
                            if (SHGetImageList(listType, ref iid, out imgList) == 0 && imgList != null)
                            {
                                IntPtr hIcon = IntPtr.Zero;
                                if (imgList.GetIcon(shfi.iIcon, ILD_TRANSPARENT, out hIcon) == 0 && hIcon != IntPtr.Zero)
                                {
                                    try
                                    {
                                        using (Icon ico = Icon.FromHandle(hIcon))
                                            return RenderIconOnRichDarkCanvas(ico, 256);
                                    }
                                    finally { DestroyIcon(hIcon); }
                                }
                            }
                        }
                        finally
                        {
                            if (imgList != null) try { Marshal.ReleaseComObject(imgList); } catch { }
                        }
                    }
                }
            }
            catch { }

            // Fallback to standard associated icon
            try
            {
                using (Icon ico = Icon.ExtractAssociatedIcon(exePath))
                {
                    if (ico != null)
                        return RenderIconOnRichDarkCanvas(ico, 128);
                }
            }
            catch { }

            return null;
        }

        private static Bitmap RenderIconOnRichDarkCanvas(Icon ico, int size)
        {
            using (Bitmap raw = ico.ToBitmap())
            {
                // Trim transparent padding around icon so its colors fill the whole circular frame richly!
                Rectangle crop = FindNonTransparentBounds(raw);
                var dst = new Bitmap(size, size, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.FromArgb(14, 14, 18));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    // Draw slightly zoomed so icon fills edge-to-edge when blurred
                    int pad = -(int)(size * 0.08f);
                    g.DrawImage(raw, new Rectangle(pad, pad, size - pad * 2, size - pad * 2), crop, GraphicsUnit.Pixel);
                }
                return dst;
            }
        }

        private static Rectangle FindNonTransparentBounds(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] px = new byte[bd.Stride * h];
                Marshal.Copy(bd.Scan0, px, 0, px.Length);
                for (int y = 0; y < h; y++)
                {
                    int row = y * bd.Stride;
                    for (int x = 0; x < w; x++)
                    {
                        if (px[row + x * 4 + 3] > 24)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }

            if (maxX <= minX || maxY <= minY)
                return new Rectangle(0, 0, w, h);

            int cw = maxX - minX + 1;
            int ch = maxY - minY + 1;
            int side = Math.Max(cw, ch);
            int cx = minX + cw / 2;
            int cy = minY + ch / 2;
            int rx = Math.Max(0, Math.Min(w - side, cx - side / 2));
            int ry = Math.Max(0, Math.Min(h - side, cy - side / 2));
            int rSide = Math.Min(side, Math.Min(w - rx, h - ry));
            return new Rectangle(rx, ry, Math.Max(1, rSide), Math.Max(1, rSide));
        }

        public static Bitmap BuildBlurredBitmap(Image src, int brightnessPct, bool strongerBlur)
        {
            using (Bitmap raw = BuildBlurredBase(src, strongerBlur))
                return ApplyBrightnessVeil(raw, brightnessPct);
        }

        private static Bitmap BuildBlurredBase(Image src, bool strongerBlur)
        {
            int side = Math.Min(src.Width, src.Height);
            int sx = (src.Width - side) / 2;
            int sy = (src.Height - side) / 2;

            // Cover art: medium blur (28px -> 540px) so the game artwork silhouette stays recognizable yet dreamy!
            // Icon: slightly softer blur (18px -> 540px) so it glows smoothly behind telemetry.
            int stage1 = strongerBlur ? 36 : 56;
            int stage2 = strongerBlur ? 18 : 28;

            using (var tiny1 = new Bitmap(stage1, stage1, PixelFormat.Format24bppRgb))
            using (var tiny2 = new Bitmap(stage2, stage2, PixelFormat.Format24bppRgb))
            {
                using (var g1 = Graphics.FromImage(tiny1))
                {
                    g1.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g1.DrawImage(src, new Rectangle(0, 0, stage1, stage1), new Rectangle(sx, sy, side, side), GraphicsUnit.Pixel);
                }
                using (var g2 = Graphics.FromImage(tiny2))
                {
                    g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g2.DrawImage(tiny1, 0, 0, stage2, stage2);
                }
                var dst = new Bitmap(FrameRenderer.Size, FrameRenderer.Size, PixelFormat.Format24bppRgb);
                using (var g3 = Graphics.FromImage(dst))
                {
                    g3.SmoothingMode = SmoothingMode.AntiAlias;
                    g3.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g3.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g3.DrawImage(tiny2, -16, -16, FrameRenderer.Size + 32, FrameRenderer.Size + 32);
                }
                return dst;
            }
        }

        private static Bitmap ApplyBrightnessVeil(Bitmap rawBlurred, int brightnessPct)
        {
            float bright = Math.Max(0.20f, Math.Min(1.00f, brightnessPct / 100f));
            float dim = 1.0f - bright; // 100% -> 0.00 veil, 75% -> 0.25 veil, 20% -> 0.80 veil

            var dst = new Bitmap(FrameRenderer.Size, FrameRenderer.Size, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawImageUnscaled(rawBlurred, 0, 0);

                int dimAlpha = Math.Max(0, Math.Min(215, (int)Math.Round(dim * 235f)));
                if (dimAlpha > 0)
                {
                    using (var veil = new SolidBrush(Color.FromArgb(dimAlpha, 8, 8, 12)))
                        g.FillRectangle(veil, 0, 0, FrameRenderer.Size, FrameRenderer.Size);
                }

                // Gentle edge vignette proportional to dimness so bright settings stay vivid
                int vigAlpha = Math.Max(20, Math.Min(100, (int)Math.Round(22f + dim * 88f)));
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(-20, -20, FrameRenderer.Size + 40, FrameRenderer.Size + 40);
                    using (var pgb = new PathGradientBrush(path))
                    {
                        pgb.CenterColor = Color.FromArgb(0, 0, 0, 0);
                        pgb.SurroundColors = new[] { Color.FromArgb(vigAlpha, 4, 4, 6) };
                        g.FillRectangle(pgb, 0, 0, FrameRenderer.Size, FrameRenderer.Size);
                    }
                }
            }
            return dst;
        }

        private static string TryFindLocalGameArtwork(string exePath)
        {
            try
            {
                string dir = Path.GetDirectoryName(exePath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
                string[] names = { "cover.jpg", "cover.png", "poster.jpg", "poster.png", "splash.png", "splash.jpg", "splash.bmp", "header.jpg" };
                for (int level = 0; level < 2 && !string.IsNullOrEmpty(dir); level++)
                {
                    foreach (string n in names)
                    {
                        string p = Path.Combine(dir, n);
                        if (File.Exists(p)) return p;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

        private static string TryFindSteamArtwork(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            try
            {
                int idx = exePath.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return null;

                string steamAppsDir = exePath.Substring(0, idx + @"\steamapps".Length);
                string rest = exePath.Substring(idx + @"\steamapps\common\".Length);
                int slash = rest.IndexOf('\\');
                string gameFolder = slash > 0 ? rest.Substring(0, slash) : rest;
                if (string.IsNullOrEmpty(gameFolder)) return null;

                string appId = null;
                foreach (string acf in Directory.GetFiles(steamAppsDir, "appmanifest_*.acf"))
                {
                    string txt = File.ReadAllText(acf);
                    if (txt.IndexOf("\"" + gameFolder + "\"", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var m = Regex.Match(txt, "\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
                        if (m.Success) { appId = m.Groups[1].Value; break; }
                    }
                }
                if (string.IsNullOrEmpty(appId)) return null;

                string steamRegCache = null;
                try
                {
                    using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    {
                        string sp = rk != null ? (rk.GetValue("SteamPath") as string) : null;
                        if (!string.IsNullOrEmpty(sp))
                            steamRegCache = Path.Combine(sp.Replace('/', '\\'), @"appcache\librarycache");
                    }
                }
                catch { }

                string[] cacheRoots =
                {
                    Path.Combine(Path.GetDirectoryName(steamAppsDir) ?? "", @"appcache\librarycache"),
                    steamRegCache ?? "",
                    @"C:\Program Files (x86)\Steam\appcache\librarycache",
                    @"C:\Program Files\Steam\appcache\librarycache"
                };

                foreach (string cache in cacheRoots)
                {
                    if (string.IsNullOrEmpty(cache) || !Directory.Exists(cache)) continue;
                    string[] candidates =
                    {
                        Path.Combine(cache, appId + "_library_600x900.jpg"),
                        Path.Combine(cache, appId + "_library_hero.jpg"),
                        Path.Combine(cache, appId + "_header.jpg"),
                        Path.Combine(cache, appId, "library_600x900.jpg"),
                        Path.Combine(cache, appId, "library_hero.jpg"),
                        Path.Combine(cache, appId, "header.jpg")
                    };
                    foreach (string c in candidates)
                        if (File.Exists(c)) return c;
                }
            }
            catch { }
            return null;
        }

        public void Dispose()
        {
            Clear();
        }
    }
}

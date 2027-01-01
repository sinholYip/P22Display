using System;
using System.Collections.Generic;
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
    /// Zero-Touch Game Backdrop Provider:
    /// Resolves game cover art or 256x256 HD executable icon purely from passive disk/registry metadata
    /// (Steam libraryfolders.vdf + appmanifest_*.acf + librarycache, Windows Shell MuiCache, Uninstall registry).
    /// NEVER calls OpenProcess, NEVER sends WM_GETICON / SendMessage to any game window — 100% anti-cheat safe.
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

        private sealed class SteamGameEntry
        {
            public string AppId;
            public string SteamRoot;
            public string ExePath;
        }

        // Shared passive Steam game index (built once per session from local VDF/ACF files — zero process contact)
        private static readonly object SteamIndexLock = new object();
        private static bool _steamIndexBuilt;
        private static Dictionary<string, SteamGameEntry> _steamExeMap;
        private static string _steamInstallRoot = "";

        private Bitmap _rawBlurred540;
        private Bitmap _backdrop540;
        private string _cachedProcName = "";
        private int _cachedBrightness = -1;
        private bool _resolvedForKey;
        private int _revision;

        public int Revision { get { return _revision; } }
        public bool HasBackdrop { get { return _backdrop540 != null; } }
        public Bitmap CurrentBackdrop { get { return _backdrop540; } }

        public static bool IsIndexedSteamGame(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            EnsureSteamIndex();
            return _steamExeMap != null && _steamExeMap.ContainsKey(procName);
        }

        public void Clear()
        {
            bool had = (_backdrop540 != null || _rawBlurred540 != null);
            if (_backdrop540 != null) { _backdrop540.Dispose(); _backdrop540 = null; }
            if (_rawBlurred540 != null) { _rawBlurred540.Dispose(); _rawBlurred540 = null; }
            if (had) _revision++;
            _cachedProcName = "";
            _cachedBrightness = -1;
            _resolvedForKey = false;
        }

        public Bitmap GetOrBuildForGame(string procName, int brightnessPct)
        {
            string key = (procName ?? "").Trim();
            int clampedBright = Math.Max(20, Math.Min(100, brightnessPct));
            bool sameKey = _resolvedForKey && _cachedProcName.Equals(key, StringComparison.OrdinalIgnoreCase);

            if (sameKey && _cachedBrightness == clampedBright)
                return _backdrop540;

            if (!sameKey)
            {
                if (_backdrop540 != null) { _backdrop540.Dispose(); _backdrop540 = null; }
                if (_rawBlurred540 != null) { _rawBlurred540.Dispose(); _rawBlurred540 = null; }
                _cachedProcName = key;
                _cachedBrightness = -1;
                _resolvedForKey = true;

                if (string.IsNullOrEmpty(key)) return null;
                _rawBlurred540 = BuildRawBlurredBackdropByProcName(key);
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

        private static Bitmap BuildRawBlurredBackdropByProcName(string procName)
        {
            EnsureSteamIndex();

            // 1. Official Steam cover art (from passive libraryfolders.vdf + appmanifest_*.acf index)
            SteamGameEntry steamEntry = null;
            if (_steamExeMap != null && _steamExeMap.TryGetValue(procName, out steamEntry) && steamEntry != null)
            {
                string steamImg = FindSteamCacheArt(steamEntry.AppId, steamEntry.SteamRoot);
                if (!string.IsNullOrEmpty(steamImg))
                {
                    Bitmap cover = LoadAndBlurImageFile(steamImg, false);
                    if (cover != null) return cover;
                }
            }

            // 2. Resolve static .exe path purely from passive Steam index / Windows MuiCache / Uninstall Registry
            string exePath = steamEntry != null ? steamEntry.ExePath : null;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                exePath = TryFindExePathPassively(procName);

            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                // 2a. Local cover/splash artwork inside game directory
                string localArt = TryFindLocalGameArtwork(exePath);
                if (!string.IsNullOrEmpty(localArt))
                {
                    Bitmap art = LoadAndBlurImageFile(localArt, false);
                    if (art != null) return art;
                }

                // 2b. 256x256 HD Jumbo executable icon from the static .exe file on disk
                using (Bitmap iconBmp = ExtractHighResIconBitmap(exePath))
                {
                    if (iconBmp != null)
                        return BuildBlurredBase(iconBmp, true);
                }
            }

            return null;
        }

        private static Bitmap LoadAndBlurImageFile(string path, bool strongerBlur)
        {
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(raw))
                using (var img = Image.FromStream(ms))
                    return BuildBlurredBase(img, strongerBlur);
            }
            catch { return null; }
        }

        // Non-game Steam apps (utilities, capture tools, creative software, runtimes, benchmarks) — NEVER index as games!
        private static readonly HashSet<string> NonGameSteamAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "1905180", // OBS Studio
            "431960",  // Wallpaper Engine
            "993090",  // Lossless Scaling
            "629520",  // Soundpad
            "365670",  // Blender
            "431730",  // Aseprite
            "1325860", // VTube Studio
            "223850",  // 3DMark
            "1366800", // Crosshair X
            "388080",  // Borderless Gaming
            "966610",  // FPS Monitor
            "250820",  // SteamVR
            "1068820", // OVR Toolkit
            "382110",  // Virtual Desktop
            "228980",  // Steamworks Common Redistributables
            "227260",  // DisplayFusion
            "400040",  // ShareX
            "1757300", // Desktop+
            "1070560", "1391110", "1628350", "1493710", "1887720", "2348590", "1007"
        };

        private static bool IsNonGameSteamInstallDir(string installDir)
        {
            if (string.IsNullOrEmpty(installDir)) return true;
            string s = installDir.ToLowerInvariant();
            return s.Contains("obs studio") || s.Contains("wallpaper_engine") || s.Contains("wallpaper engine") ||
                   s.Contains("lossless scaling") || s.Contains("soundpad") || s.Contains("blender") ||
                   s.Contains("aseprite") || s.Contains("vtube studio") || s.Contains("3dmark") ||
                   s.Contains("crosshair") || s.Contains("borderless gaming") || s.Contains("fps monitor") ||
                   s.Contains("steamvr") || s.Contains("steamworks") || s.Contains("proton") ||
                   s.Contains("sharex") || s.Contains("krita") || s.Contains("displayfusion") ||
                   s.Contains("virtual desktop") || s.Contains("ovr toolkit") || s.Contains("translucenttb") ||
                   s.Contains("magpie") || s.Contains("lively") || s.Contains("driver booster");
        }

        private static void EnsureSteamIndex()
        {
            if (_steamIndexBuilt) return;
            lock (SteamIndexLock)
            {
                if (_steamIndexBuilt) return;
                _steamIndexBuilt = true;
                var map = new Dictionary<string, SteamGameEntry>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    string steamRoot = "";
                    try
                    {
                        using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                        {
                            string sp = rk != null ? (rk.GetValue("SteamPath") as string) : null;
                            if (!string.IsNullOrEmpty(sp)) steamRoot = sp.Replace('/', '\\').TrimEnd('\\');
                        }
                    }
                    catch { }
                    if (string.IsNullOrEmpty(steamRoot))
                    {
                        if (Directory.Exists(@"C:\Program Files (x86)\Steam")) steamRoot = @"C:\Program Files (x86)\Steam";
                        else if (Directory.Exists(@"C:\Program Files\Steam")) steamRoot = @"C:\Program Files\Steam";
                    }
                    _steamInstallRoot = steamRoot;
                    if (string.IsNullOrEmpty(steamRoot) || !Directory.Exists(steamRoot))
                    {
                        _steamExeMap = map;
                        return;
                    }

                    // Collect all Steam library roots from steamapps\libraryfolders.vdf
                    var libRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };
                    string vdfPath = Path.Combine(steamRoot, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdfPath))
                    {
                        string vdf = File.ReadAllText(vdfPath);
                        foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                        {
                            string p = m.Groups[1].Value.Replace(@"\\", @"\").TrimEnd('\\');
                            if (Directory.Exists(p)) libRoots.Add(p);
                        }
                    }

                    foreach (string libRoot in libRoots)
                    {
                        string steamApps = Path.Combine(libRoot, "steamapps");
                        if (!Directory.Exists(steamApps)) continue;
                        string commonDir = Path.Combine(steamApps, "common");
                        if (!Directory.Exists(commonDir)) continue;

                        foreach (string acf in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
                        {
                            try
                            {
                                string txt = File.ReadAllText(acf);
                                var mId = Regex.Match(txt, "\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
                                var mDir = Regex.Match(txt, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                                if (!mId.Success || !mDir.Success) continue;

                                string appId = mId.Groups[1].Value;
                                string installDir = mDir.Groups[1].Value;
                                if (NonGameSteamAppIds.Contains(appId) || IsNonGameSteamInstallDir(installDir)) continue;

                                string gameDir = Path.Combine(commonDir, installDir);
                                if (!Directory.Exists(gameDir)) continue;

                                IndexExesShallow(gameDir, 0, 3, appId, libRoot, map);
                            }
                            catch { }
                        }
                    }
                }
                catch { }

                _steamExeMap = map;
            }
        }

        private static void IndexExesShallow(string dir, int depth, int maxDepth, string appId, string libRoot, Dictionary<string, SteamGameEntry> map)
        {
            if (depth > maxDepth) return;
            try
            {
                foreach (string exe in Directory.GetFiles(dir, "*.exe"))
                {
                    string name = Path.GetFileNameWithoutExtension(exe);
                    if (string.IsNullOrEmpty(name)) continue;
                    string low = name.ToLowerInvariant();
                    if (low.Contains("unins") || low.Contains("setup") || low.Contains("redist") ||
                        low.Contains("crash") || low.Contains("vcredist") || low.Contains("dxsetup") ||
                        low.Contains("webhelper") || low.Contains("cefsubprocess") || low.Contains("anticheat") ||
                        low.Contains("battleye") || low.Contains("launcher") || low.Contains("updater") ||
                        low.Contains("prereq") || low.Contains("bugreport") || low.Contains("dedicated") ||
                        low.Contains("qtwebengine") || low.Contains("physx") || low.Contains("openal") ||
                        low.Contains("installer") || low.Contains("vulkanrt") || low.Contains("checkenv") ||
                        low.Contains("resourcecompiler") || low.Contains("resourcecopy") || low.Contains("resourceinfo") ||
                        low.Contains("dmxconvert") || low.Contains("source1import") || low.Contains("vconsole") ||
                        low.Contains("import_map") || low.Contains("build_econ") || low.Contains("cs_mdl_import") ||
                        low.Contains("inject-helper") || low.Contains("get-graphics-offsets") || low.Contains("obs-") ||
                        low.Contains("socialclub") || low.Contains("uplay") || low.Contains("activationui") ||
                        low.EndsWith("_be") || low == "csgocfg" || low == "vrad3" || low == "vvis" || low == "vbsp" ||
                        low == "node" || low == "python" || low == "pythonw" || low == "java" || low == "javaw" ||
                        low == "dotnet" || low == "ffmpeg" || low == "ffprobe" || low == "7z" || low == "7za" ||
                        low == "adb" || low == "git" || low == "bash" || low == "curl" || low == "wget" ||
                        low == "oalinst" || low == "server" || low == "editor" || low == "steamcmd" ||
                        low == "helper" || low == "service" || low == "daemon" || low == "agent" || low == "client" ||
                        low == "app" || low == "main" || low == "browser" || low == "viewer" || low == "player" ||
                        low == "wallpaper32" || low == "wallpaper64" || low == "ui32" || low == "obs64" || low == "obs32" ||
                        low == "losslessscaling" || low == "soundpad" || low == "crosshairx" || low == "3dmark")
                        continue;

                    if (!map.ContainsKey(name))
                    {
                        map[name] = new SteamGameEntry { AppId = appId, SteamRoot = libRoot, ExePath = exe };
                    }
                }

                if (depth < maxDepth)
                {
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        string subName = Path.GetFileName(sub).ToLowerInvariant();
                        if (subName == "_commonredist" || subName == "redist" || subName == "redistributables" ||
                            subName == "directx" || subName == "vcredist" || subName == "easyanticheat" ||
                            subName == "battleye" || subName == "crashreportclient" || subName == "locales" ||
                            subName == "logs" || subName == "import_scripts" || subName == "win-capture")
                            continue;
                        IndexExesShallow(sub, depth + 1, maxDepth, appId, libRoot, map);
                    }
                }
            }
            catch { }
        }

        private static string FindSteamCacheArt(string appId, string libRoot)
        {
            if (string.IsNullOrEmpty(appId)) return null;
            string[] cacheRoots =
            {
                !string.IsNullOrEmpty(_steamInstallRoot) ? Path.Combine(_steamInstallRoot, @"appcache\librarycache") : "",
                !string.IsNullOrEmpty(libRoot) ? Path.Combine(libRoot, @"appcache\librarycache") : "",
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
            return null;
        }

        /// <summary>
        /// Passively resolves an executable's full disk path using Windows Shell MuiCache and Uninstall registry entries
        /// without ever opening a handle to the running game process.
        /// </summary>
        private static string TryFindExePathPassively(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return null;
            string suffix = "\\" + procName + ".exe";

            // 1. Windows Shell MuiCache (records every .exe path run by the user)
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache"))
                {
                    if (rk != null)
                    {
                        foreach (string valName in rk.GetValueNames())
                        {
                            int exeIdx = valName.IndexOf(suffix, StringComparison.OrdinalIgnoreCase);
                            if (exeIdx > 0)
                            {
                                string candidate = valName.Substring(0, exeIdx + suffix.Length);
                                if (File.Exists(candidate)) return candidate;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Windows App Compatibility Store (Persisted exe paths without touching live processes)
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store"))
                {
                    if (rk != null)
                    {
                        foreach (string valName in rk.GetValueNames())
                        {
                            if (valName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && File.Exists(valName))
                                return valName;
                        }
                    }
                }
            }
            catch { }

            // 3. Uninstall DisplayIcon / InstallLocation registry entries (covers Riot, Hoyoverse, Blizzard, WeGame, Epic, etc.)
            string[] uninstallRoots =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string subPath in uninstallRoots)
                {
                    try
                    {
                        using (var root = hive.OpenSubKey(subPath))
                        {
                            if (root == null) continue;
                            foreach (string sub in root.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var k = root.OpenSubKey(sub))
                                    {
                                        if (k == null) continue;
                                        string dispIcon = k.GetValue("DisplayIcon") as string;
                                        if (!string.IsNullOrEmpty(dispIcon))
                                        {
                                            string cleaned = CleanIconPath(dispIcon);
                                            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && File.Exists(cleaned))
                                                return cleaned;
                                        }
                                        string loc = k.GetValue("InstallLocation") as string;
                                        if (!string.IsNullOrEmpty(loc))
                                        {
                                            string direct = Path.Combine(loc.Trim('"'), procName + ".exe");
                                            if (File.Exists(direct)) return direct;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            return null;
        }

        private static string CleanIconPath(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            int comma = s.LastIndexOf(',');
            if (comma > 0) s = s.Substring(0, comma);
            return s.Trim().Trim('"');
        }

        private static Bitmap ExtractHighResIconBitmap(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;

            // Try Windows Shell 256x256 Jumbo icon from the static .exe file on disk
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
                Rectangle crop = FindNonTransparentBounds(raw);
                var dst = new Bitmap(size, size, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.FromArgb(14, 14, 18));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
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
            float dim = 1.0f - bright;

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

        public void Dispose()
        {
            Clear();
        }
    }
}

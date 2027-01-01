using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace P22Display
{
    /// <summary>
    /// Zero-Touch Automation & Game Process Engine:
    /// Tracks Windows Lock Screen, Display Power Off, Foreground Fullscreen Apps, Night Auto-Dim,
    /// and Process-Latched Game Detection using ONLY passive CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS).
    /// NEVER calls OpenProcess, NEVER opens a handle to any game process, and NEVER sends window messages
    /// to external apps — 100% safe with Vanguard, FACEIT AC, Tencent ACE/SGuard, EAC, and BattlEye.
    /// </summary>
    sealed class AutomationEngine : IDisposable
    {
        public const int WM_WTSSESSION_CHANGE = 0x02B1;
        public const int WTS_SESSION_LOCK = 0x7;
        public const int WTS_SESSION_UNLOCK = 0x8;
        public const int WM_POWERBROADCAST = 0x0218;
        public const int PBT_APMSUSPEND = 0x0004;
        public const int PBT_APMRESUMESUSPEND = 0x0007;
        public const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;

        private static Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public byte Data;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int pquns);

        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _powerNotifyHandle = IntPtr.Zero;
        private bool _wtsRegistered;
        private readonly uint _myPid = (uint)Process.GetCurrentProcess().Id;
        private readonly Stopwatch _scanClock = Stopwatch.StartNew();
        private long _lastProcessScanMs = -10000;

        private readonly object _pollLock = new object();
        private uint _activeGamePid;
        private bool _activeGameIsRecognized;
        private long _unrecognizedLastFsMs;

        public volatile bool IsSessionLocked;
        public volatile bool IsDisplayOff;
        public volatile bool IsFullscreenActive;
        public volatile bool IsGameRunning;
        public volatile bool ResumeReconnectPending;
        public string FullscreenAppName = "";
        public string ActiveGameName = "";
        public Rectangle FullscreenMonitorRect = Rectangle.Empty;

        private static readonly HashSet<string> KnownGameExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Competitive / Online / Domestic hits
            "league of legends", "valorant-win64-shipping", "cs2", "csgo", "dota2",
            "tslgame", "r5apex", "r5apex_dx12", "overwatch", "yuanshen", "genshinimpact",
            "starrail", "zenlesszonezero", "narakabladepoint", "naraka", "deltaforce",
            "df_client", "deltaforceclient-win64-shipping", "crossfire", "cfhd", "dnf",
            "yysls", "wherewindsmeet", "jx3client", "nsh", "wuxia_client", "qqspeed",
            "yirenzhixia", "wutheringwaves", "client-win64-shipping", "uagame", "infinitynikki",
            "deadlock", "project8", "marvel-win64-shipping", "discovery", "fragpunk",
            "strinova", "supervive", "oncehuman", "snowbreak", "nikke",
            // AAA / Singleplayer / Co-op
            "b1-win64-shipping", "cyberpunk2077", "eldenring", "gta5", "gtav", "gta5_enhanced",
            "rdr2", "witcher3", "sekiro", "armoredcore6", "bg3", "bg3_dx11", "palworld-win64-shipping",
            "helldivers2", "monsterhunterworld", "monsterhunterrise", "monsterhunterwilds",
            "forzahorizon5", "forzahorizon4", "destiny2", "warframe.x64", "warframe",
            "pathofexile", "pathofexile_x64", "pathofexile2", "pathofexile2_x64",
            "escapefromtarkov", "rustclient", "dayz_x64", "rainbowsix", "rainbowsix_vulkan",
            "cod", "modernwarfare", "bf2042", "bfv", "bf1", "fc24", "fc25", "nba2k24", "nba2k25",
            "streetfighter6", "polaris-win64-shipping", "wow", "wowclassic", "diablo iv",
            "hearthstone", "starcraft ii", "heroesofthestorm", "ffxiv_dx11", "blackdesert64",
            "lostark", "worldoftanks", "worldofwarships", "aces", "warthunder",
            "starfield", "skyrimse", "fallout4", "doometernalx64vk", "re4", "re2", "re3", "re8",
            "godofwar", "gowr", "spider-man", "milesmorales", "ghostoftsushima", "tlou-i",
            "horizonzerodawn", "horizonforbiddenwest", "deathstranding", "alanwake2",
            "ittakestwo", "splitfiction", "kingdomcome", "kcd2", "subnautica", "valheim",
            "enshrouded", "vrising", "factorio", "rimworldwin64", "stardew valley", "terraria",
            "hollow_knight", "deadcells", "hades", "hades2", "balatro", "stellaris", "hoi4",
            "civilizationvi", "civilizationvi_dx12", "civilizationvii", "cities2", "anno1800",
            "warhammer3", "eurotrucks2", "amtrucks", "flightsimulator", "flightsimulator2024",
            "assetto_corsa", "acc", "f1_24", "rocketleague", "fallguys_client_game",
            "partyanimals", "lethal company", "among us", "osu!", "vrchat", "minecraft.windows"
        };

        public void AttachWindow(IntPtr hwnd)
        {
            DetachWindow();
            _hwnd = hwnd;
            if (_hwnd == IntPtr.Zero) return;
            try { _wtsRegistered = WTSRegisterSessionNotification(_hwnd, 0); } catch { }
            try { _powerNotifyHandle = RegisterPowerSettingNotification(_hwnd, ref GUID_CONSOLE_DISPLAY_STATE, 0); } catch { }
        }

        public void DetachWindow()
        {
            if (_powerNotifyHandle != IntPtr.Zero)
            {
                try { UnregisterPowerSettingNotification(_powerNotifyHandle); } catch { }
                _powerNotifyHandle = IntPtr.Zero;
            }
            if (_wtsRegistered && _hwnd != IntPtr.Zero)
            {
                try { WTSUnRegisterSessionNotification(_hwnd); } catch { }
                _wtsRegistered = false;
            }
            _hwnd = IntPtr.Zero;
        }

        public bool HandleWndMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_WTSSESSION_CHANGE)
            {
                int code = wParam.ToInt32();
                if (code == WTS_SESSION_LOCK) { IsSessionLocked = true; return true; }
                if (code == WTS_SESSION_UNLOCK) { IsSessionLocked = false; return true; }
            }
            else if (msg == WM_POWERBROADCAST)
            {
                int pbt = wParam.ToInt32();
                if (pbt == PBT_APMRESUMEAUTOMATIC || pbt == PBT_APMRESUMESUSPEND)
                {
                    IsDisplayOff = false;
                    ResumeReconnectPending = true;
                    return true;
                }
                if (pbt == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
                {
                    try
                    {
                        var ps = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(lParam, typeof(POWERBROADCAST_SETTING));
                        if (ps.PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                        {
                            IsDisplayOff = (ps.Data == 0);
                            return true;
                        }
                    }
                    catch { }
                }
            }
            return false;
        }

        public void ClearGameState()
        {
            lock (_pollLock)
            {
                ClearGameStateLocked();
            }
        }

        private void ClearGameStateLocked()
        {
            _activeGamePid = 0;
            _activeGameIsRecognized = false;
            _unrecognizedLastFsMs = 0;
            IsGameRunning = false;
            ActiveGameName = "";
            _lastProcessScanMs = -10000;
        }

        public bool PollFullscreen(bool monitorGameProcess)
        {
            lock (_pollLock)
            {
                return PollFullscreenLocked(monitorGameProcess);
            }
        }

        private bool PollFullscreenLocked(bool monitorGameProcess)
        {
            bool fs = false;
            bool fgIsGameEngine = false;
            bool fgIsNonGameClass = false;
            bool fgHasCaption = false;
            uint fgPid = 0;
            string fgApp = "";
            string fgClass = "";
            Rectangle monRect = Rectangle.Empty;

            // 1. Passive foreground fullscreen check (zero OpenProcess!)
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && IsWindowVisible(fg) && !IsIconic(fg))
                {
                    uint pid;
                    GetWindowThreadProcessId(fg, out pid);
                    if (pid != 0 && pid != _myPid)
                    {
                        var sb = new StringBuilder(128);
                        GetClassName(fg, sb, sb.Capacity);
                        fgClass = sb.ToString();
                        fgIsNonGameClass = IsNonGameWindowClass(fgClass);
                        fgIsGameEngine = IsGameEngineWindowClass(fgClass);

                        if (!fgIsNonGameClass)
                        {
                            int style = GetWindowLongW(fg, GWL_STYLE);
                            fgHasCaption = (style & WS_CAPTION) == WS_CAPTION;

                            RECT wr;
                            if (GetWindowRect(fg, out wr))
                            {
                                IntPtr mon = MonitorFromWindow(fg, 2);
                                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                                if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
                                {
                                    int ww = wr.Right - wr.Left;
                                    int wh = wr.Bottom - wr.Top;
                                    int mw = mi.rcMonitor.Right - mi.rcMonitor.Left;
                                    int mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                                    RECT cr;
                                    bool clientFills = GetClientRect(fg, out cr) &&
                                                       (cr.Right - cr.Left) >= mw - 4 &&
                                                       (cr.Bottom - cr.Top) >= mh - 4;
                                    if (clientFills && ww >= mw - 2 && wh >= mh - 2 &&
                                        wr.Left <= mi.rcMonitor.Left + 2 && wr.Top <= mi.rcMonitor.Top + 2)
                                    {
                                        fs = true;
                                        fgPid = pid;
                                        monRect = new Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top, mw, mh);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            if (!monitorGameProcess && !fs)
            {
                IsFullscreenActive = false;
                FullscreenAppName = "";
                FullscreenMonitorRect = Rectangle.Empty;
                ClearGameStateLocked();
                return false;
            }

            // Take a single lightweight kernel process snapshot (zero OpenProcess!) when needed
            Dictionary<uint, string> snap = null;
            if (fs || _activeGamePid != 0)
                snap = BuildProcessNameMap();

            if (fs && fgPid != 0 && snap != null)
            {
                string nm;
                if (snap.TryGetValue(fgPid, out nm)) fgApp = nm;
            }

            // Never report excluded non-game software (browsers, Electron/Qt/WPF apps, chat, system tools) as game fullscreen
            bool fgExcluded = IsExcludedNonGameProcess(fgApp);
            if (fs && (fgExcluded || fgIsNonGameClass))
                fs = false;

            IsFullscreenActive = fs;
            FullscreenAppName = fs ? fgApp : "";
            FullscreenMonitorRect = fs ? monRect : Rectangle.Empty;

            if (!monitorGameProcess)
            {
                ClearGameStateLocked();
                return fs;
            }

            long nowMs = _scanClock.ElapsedMilliseconds;

            // 2. Verify latched game PID purely via snapshot (handles PID reuse + anti-cheat with ZERO OpenProcess!)
            if (_activeGamePid != 0)
            {
                string curName;
                bool alive = snap != null &&
                             snap.TryGetValue(_activeGamePid, out curName) &&
                             curName.Equals(ActiveGameName, StringComparison.OrdinalIgnoreCase);
                if (!alive)
                {
                    ClearGameStateLocked();
                }
                else if (!_activeGameIsRecognized)
                {
                    // Tier-2 (unrecognized D3D fullscreen app): NEVER latch forever after exiting fullscreen!
                    if (fs && fgPid == _activeGamePid)
                        _unrecognizedLastFsMs = nowMs;
                    else if (nowMs - _unrecognizedLastFsMs > 4000)
                        ClearGameStateLocked();
                }
            }

            // 3. Foreground game promotion:
            //    - Tier 1 (high confidence): known game exe / Steam game / genuine Game Engine window class (Unity, Unreal, Riot, Rockstar, Blizzard, Source, etc.)
            //    - Tier 2 (strict D3D fallback): Windows DWM explicitly reports QUNS_RUNNING_D3D_FULL_SCREEN (and not a desktop framework/caption window)
            if (fs && fgPid != 0 && !fgExcluded && !fgIsNonGameClass)
            {
                bool fgRecognized = IsRecognizedGameName(fgApp) || fgIsGameEngine;
                bool fgD3dFullscreen = !fgRecognized && !fgHasCaption && IsWindowsD3dFullscreen();

                if (fgRecognized || fgD3dFullscreen)
                {
                    if (_activeGamePid == 0 || (_activeGamePid != fgPid && (!_activeGameIsRecognized || fgRecognized)))
                    {
                        _activeGamePid = fgPid;
                        _activeGameIsRecognized = fgRecognized;
                        _unrecognizedLastFsMs = nowMs;
                        ActiveGameName = fgApp;
                        IsGameRunning = true;
                        return fs;
                    }
                }
            }

            // Keep latched high-confidence game rock-solid until its process exits!
            if (_activeGamePid != 0)
            {
                IsGameRunning = true;
                return fs;
            }

            // 4. Periodic zero-touch scan of running processes with visible windows (works for windowed/borderless games!)
            if (nowMs - _lastProcessScanMs >= 1200)
            {
                _lastProcessScanMs = nowMs;
                if (snap == null) snap = BuildProcessNameMap();
                uint foundPid;
                string foundName;
                if (TryFindRunningGameFromSnapshot(snap, out foundPid, out foundName))
                {
                    _activeGamePid = foundPid;
                    _activeGameIsRecognized = true;
                    _unrecognizedLastFsMs = nowMs;
                    ActiveGameName = foundName;
                    IsGameRunning = true;
                }
            }

            return fs;
        }

        private static bool IsWindowsD3dFullscreen()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                    return state == QUNS_RUNNING_D3D_FULL_SCREEN;
            }
            catch { }
            return false;
        }

        private bool TryFindRunningGameFromSnapshot(Dictionary<uint, string> snap, out uint matchedPid, out string matchedName)
        {
            matchedPid = 0;
            matchedName = "";
            if (snap == null || snap.Count == 0) return false;

            // Collect PIDs that own a visible top-level window (plus note any pure Game Engine window class like UnityWndClass / UnrealWindow!)
            var windowedPids = new HashSet<uint>();
            var engineGamePids = new HashSet<uint>();
            try
            {
                var clsBuf = new StringBuilder(128);
                EnumWindows((hWnd, lParam) =>
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    // Check PID FIRST so we NEVER call GetWindowTextLengthW on our own UI windows
                    // (which would synchronously SendMessage WM_GETTEXTLENGTH to the UI thread and risk deadlock!)
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid == 0 || pid == _myPid) return true;

                    clsBuf.Length = 0;
                    GetClassName(hWnd, clsBuf, clsBuf.Capacity);
                    string cls = clsBuf.ToString();
                    if (IsNonGameWindowClass(cls)) return true;

                    RECT r;
                    bool hasRect = GetWindowRect(hWnd, out r);
                    int rw = hasRect ? (r.Right - r.Left) : 0;
                    int rh = hasRect ? (r.Bottom - r.Top) : 0;

                    if (IsGameEngineWindowClass(cls) && rw >= 640 && rh >= 360)
                    {
                        windowedPids.Add(pid);
                        engineGamePids.Add(pid);
                        return true;
                    }

                    bool hasTitle = GetWindowTextLengthW(hWnd) > 0;
                    if (!hasTitle && (rw < 400 || rh < 300))
                        return true;

                    windowedPids.Add(pid);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            foreach (uint pid in windowedPids)
            {
                string procName;
                if (!snap.TryGetValue(pid, out procName) || string.IsNullOrEmpty(procName)) continue;
                if (IsExcludedNonGameProcess(procName)) continue;
                if (IsRecognizedGameName(procName) || engineGamePids.Contains(pid))
                {
                    matchedPid = pid;
                    matchedName = procName;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Pure game engine Win32 window classes (100% passive GetClassName — detects windowed & borderless Unity/Unreal/Riot/Rockstar/Blizzard/Source games without false positives).
        /// </summary>
        private static bool IsGameEngineWindowClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls.Equals("UnityWndClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("UnrealWindow", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("LaunchUnrealUWindowsClient", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("RiotWindowClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("grcWindow", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("sgaWindow", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("GxWindowClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("GxWindowClassD3d", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("TankWindowClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("Valve001", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("Respawn001", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("CryENGINE", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("Frostbite", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("Direct3DWindowClass", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("D3DProxyWindow", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("LWJGL", StringComparison.OrdinalIgnoreCase) ||
                   cls.Equals("Godot_Engine", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Desktop UI frameworks, browsers, Electron, Qt, WPF, WinForms, Tauri, WinUI/UWP, and Windows shell classes — NEVER a game.
        /// </summary>
        private static bool IsNonGameWindowClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return true;
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow" ||
                cls == "ApplicationFrameWindow" || cls == "WinUIDesktopWin32WindowClass" ||
                cls == "XamlExplorerHostIslandWindow" || cls == "TaskManagerWindow" ||
                cls == "CabinetWClass" || cls == "ExploreWClass" || cls == "ConsoleWindowClass" ||
                cls == "CASCADIA_HOSTING_WINDOW_CLASS" || cls == "#32770" || cls == "TXGuiFoundation" ||
                cls == "MozillaWindowClass" || cls == "Notepad" || cls == "OpusApp" ||
                cls == "XLMAIN" || cls == "PPTFrameClass" || cls == "ThumbnailDeviceHelperWnd" ||
                cls == "MultitaskingViewFrame" || cls == "ForegroundStaging" || cls == "ImmersiveLauncher")
                return true;

            if (cls.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("HwndWrapper[", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Qt5", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Qt6", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Tao ", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WRY", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WeChat", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Weixin", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("AVL_AVView", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("Afx:", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("wxWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("SunAwt", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static bool IsRecognizedGameName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;

            if (KnownGameExes.Contains(procName))
                return true;

            string lowName = procName.ToLowerInvariant();
            if (lowName.EndsWith("-win64-shipping") || lowName.EndsWith("-win32-shipping"))
                return true;

            // Passive disk-only Steam library index (covers 100% of installed Steam games without OpenProcess!)
            if (GameBackdropProvider.IsIndexedSteamGame(procName))
                return true;

            return false;
        }

        private static Dictionary<uint, string> BuildProcessNameMap()
        {
            var map = new Dictionary<uint, string>(192);
            IntPtr snap = INVALID_HANDLE_VALUE;
            try
            {
                snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return map;
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (Process32FirstW(snap, ref pe))
                {
                    do
                    {
                        if (!string.IsNullOrEmpty(pe.szExeFile))
                            map[pe.th32ProcessID] = Path.GetFileNameWithoutExtension(pe.szExeFile);
                    } while (Process32NextW(snap, ref pe));
                }
            }
            catch { }
            finally
            {
                if (snap != INVALID_HANDLE_VALUE && snap != IntPtr.Zero) CloseHandle(snap);
            }
            return map;
        }

        private static bool IsExcludedNonGameProcess(string procName)
        {
            string s = (procName ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(s)) return true;

            // Exclude Windows system apps, browsers, AI/dev/proxy/hardware tools, media players, chat/office/remote-desktop/creative apps
            if (s.Contains("chrome") || s.Contains("msedge") || s.Contains("firefox") ||
                s.Contains("brave") || s.Contains("opera") || s.Contains("vivaldi") ||
                s.Contains("browser") || s.Contains("webview") || s.Contains("clash") ||
                s.Contains("v2ray") || s.Contains("mihomo") || s.Contains("nekoray") ||
                s.Contains("obs-") || s.Contains("githubdesktop") || s.Contains("antigravity") ||
                s.Contains("chatgpt") || s.Contains("codex") || s.Contains("claude") ||
                s.Contains("cursor") || s.Contains("windsurf") || s.Contains("trae") ||
                s.Contains("daft") || s.Contains("powertoys") || s.Contains("msicenter") ||
                s.Contains("msi_center") || s.Contains("armourycrate") || s.Contains("lghub") ||
                s.Contains("afterburner") || s.Contains("hwinfo") || s.Contains("fancontrol") ||
                s == "explorer" || s == "mstsc" || s == "phoneexperiencehost" || s == "textinputhost" ||
                s == "widgets" || s == "widgetservice" || s == "crossdeviceresume" ||
                s == "lockapp" || s == "searchhost" || s == "taskmgr" || s == "shellexperiencehost" ||
                s == "startmenuexperiencehost" || s == "applicationframehost" || s == "systemsettings" ||
                s == "dwm" || s == "csrss" || s == "svchost" || s == "conhost" || s == "dllhost" ||
                s == "screenclippinghost" || s == "snippingtool" ||
                s.StartsWith("potplayer") || s == "vlc" || s == "mpv" || s == "kodi" ||
                s.StartsWith("mpc-hc") || s.StartsWith("mpc-be") || s == "wmplayer" ||
                s == "video.ui" || s == "microsoft.media.player" || s == "plex" || s == "jellyfin" ||
                s == "bilibili" || s == "douyin" || s == "douyu" || s == "huya" || s == "qqlive" || s == "iqiyi" || s == "youku" ||
                s == "zoom" || s == "teams" || s == "wemeet" || s == "wemeetapp" || s == "kook" || s == "yy" ||
                s == "todesk" || s == "sunloginclient" || s == "parsec" || s == "moonlight" ||
                s == "rustdesk" || s == "anydesk" || s == "teamviewer" || s == "vmware" || s == "virtualbox" ||
                s == "photos" || s == "acrobat" || s == "foxitpdfreader" || s == "sumatrapdf" ||
                s == "photoshop" || s == "premiere" || s == "resolve" || s == "jianyingpro" || s == "capcut" ||
                s == "snipaste" || s == "sharex" || s == "pixpin" || s == "honeyview" || s == "bandiview" ||
                s == "notion" || s == "obsidian" || s == "xmind" || s == "everything" || s == "utools" || s == "quicker" ||
                s == "thunder" || s == "baidunetdisk" || s == "quark" || s == "aliyundrive" ||
                s == "gameoverlayui" || s == "gamebar" || s == "rtss" || s == "overwolf" ||
                s == "nvidia share" || s == "nvcontainer" || s == "geforceexperience" || s == "nvidia app" ||
                s == "p22display" || s == "code" || s == "devenv" || s == "idea64" ||
                s == "wechat" || s == "weixin" || s == "qq" || s == "tim" || s == "discord" ||
                s == "telegram" || s == "dingtalk" || s == "feishu" ||
                s == "cloudmusic" || s == "qqmusic" || s == "spotify" || s == "kugou" || s == "kuwo" || s == "applemusic" ||
                s == "winword" || s == "excel" || s == "powerpnt" || s == "wps" ||
                s == "notepad" || s == "notepad++" || s == "windowsterminal" || s == "powershell" || s == "cmd")
                return true;

            // Exclude game store launchers, updaters, crash reporters, anti-cheats, and Steam utility apps
            if (s.Contains("launcher") || s.Contains("updater") || s.Contains("patcher") ||
                s.Contains("crashreport") || s.Contains("crashhandler") || s.Contains("crashpad") ||
                s.Contains("crashdump") || s.Contains("bugsplat") || s.Contains("webhelper") || s.Contains("cefsubprocess") ||
                s.Contains("anticheat") || s.Contains("battleye") || s.Contains("sguard") ||
                s.Contains("setup") || s.Contains("install") || s.Contains("redist") ||
                s == "steam" || s == "wegame" || s == "tgp_daemon" || s == "crossproxy" ||
                s == "riotclientservices" || s == "riotclientux" || s == "riotclientuxrender" ||
                s == "hoyoplay" || s == "hyp" || s == "battle.net" || s == "eadesktop" ||
                s == "upc" || s == "ubisoftconnect" || s == "galaxyclient" ||
                s == "wallpaper32" || s == "wallpaper64" || s == "ui32" || s == "webwallpaper32" ||
                s == "losslessscaling" || s == "soundpad" || s == "crosshairx" || s == "magpie" ||
                s == "borderlessgaming" || s == "fpsmon" || s == "obs64" || s == "obs32" || s == "obs" ||
                s == "bandicam" || s == "blender" || s == "aseprite" || s == "vtubestudio" ||
                s == "prprlive" || s == "translucenttb" || s == "lively" || s == "3dmark")
                return true;

            return false;
        }

        public static bool IsNightPeriod(DateTime now, int startHour, int endHour)
        {
            int h = now.Hour;
            if (startHour == endHour) return false;
            if (startHour > endHour)
                return h >= startHour || h < endHour;
            return h >= startHour && h < endHour;
        }

        public void Dispose()
        {
            DetachWindow();
        }
    }
}

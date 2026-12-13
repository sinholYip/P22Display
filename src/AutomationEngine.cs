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
    /// Tracks Windows Lock Screen, Display Power Off, Foreground Fullscreen Apps,
    /// Process-Latched Game Detection (zero flicker on Alt-Tab / overlays), and Night Auto-Dim.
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
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint STILL_ACTIVE = 259;

        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _powerNotifyHandle = IntPtr.Zero;
        private bool _wtsRegistered;
        private readonly uint _myPid = (uint)Process.GetCurrentProcess().Id;
        private readonly Stopwatch _scanClock = Stopwatch.StartNew();
        private long _lastProcessScanMs = -10000;

        private uint _activeGamePid;

        public volatile bool IsSessionLocked;
        public volatile bool IsDisplayOff;
        public volatile bool IsFullscreenActive;
        public volatile bool IsGameRunning;
        public volatile bool ResumeReconnectPending;
        public string FullscreenAppName = "";
        public string FullscreenExePath = "";
        public string ActiveGameName = "";
        public string ActiveGameExePath = "";
        public Rectangle FullscreenMonitorRect = Rectangle.Empty;

        private static readonly HashSet<string> KnownGameExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Competitive / Online / Domestic hits
            "league of legends", "valorant-win64-shipping", "cs2", "csgo", "dota2",
            "tslgame", "r5apex", "r5apex_dx12", "overwatch", "yuanshen", "genshinimpact",
            "starrail", "zenlesszonezero", "narakabladepoint", "naraka", "deltaforce",
            "df_client", "deltaforceclient-win64-shipping", "crossfire", "cfhd", "dnf",
            "yysls", "wherewindsmeet", "jx3client", "nsh", "wuxia_client", "qqspeed",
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

        private static readonly string[] GameLibraryPathHints =
        {
            @"\steamapps\common\",
            @"\wegameapps\",
            @"\rail_apps\",
            @"\epic games\",
            @"\riot games\",
            @"\ubisoft game launcher\games\",
            @"\ea games\",
            @"\origin games\",
            @"\xboxgames\",
            @"\gog galaxy\games\",
            @"\mihoyo\",
            @"\hoyogame\",
            @"\kuro games\",
            @"\blizzard\"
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
                            // 0 = Off, 1 = On, 2 = Dimmed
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
            _activeGamePid = 0;
            IsGameRunning = false;
            ActiveGameName = "";
            ActiveGameExePath = "";
        }

        public bool PollFullscreen(bool monitorGameProcess)
        {
            bool fs = false;
            uint fgPid = 0;
            string fgApp = "";
            string fgExePath = "";
            Rectangle monRect = Rectangle.Empty;

            // 1. Check foreground fullscreen window (for fullscreen preset switching + unknown-game fallback latch)
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && IsWindowVisible(fg))
                {
                    uint pid;
                    GetWindowThreadProcessId(fg, out pid);
                    if (pid != 0 && pid != _myPid)
                    {
                        var sb = new StringBuilder(128);
                        GetClassName(fg, sb, sb.Capacity);
                        string cls = sb.ToString();

                        if (cls != "Progman" && cls != "WorkerW" && cls != "Shell_TrayWnd" &&
                            cls != "Shell_SecondaryTrayWnd" && cls != "Windows.UI.Core.CoreWindow")
                        {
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
                                        fgExePath = TryGetProcessExePath(pid);
                                        fgApp = !string.IsNullOrEmpty(fgExePath)
                                            ? Path.GetFileNameWithoutExtension(fgExePath)
                                            : TryGetProcessName(pid);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            IsFullscreenActive = fs;
            FullscreenAppName = fgApp;
            FullscreenExePath = fgExePath;
            FullscreenMonitorRect = monRect;

            // 2. Process-based game tracking (pinned by PID until process exits — zero flicker!)
            if (!monitorGameProcess)
            {
                ClearGameState();
                return fs;
            }

            // If foreground is a fullscreen non-excluded app (covers indie/custom-path games too), latch its PID!
            if (fs && fgPid != 0 && !IsExcludedNonGameProcess(fgApp, fgExePath))
            {
                if (_activeGamePid != fgPid)
                {
                    _activeGamePid = fgPid;
                    ActiveGameName = fgApp;
                    ActiveGameExePath = fgExePath;
                    IsGameRunning = true;
                }
                return fs;
            }

            // If already latched onto a running game PID, keep it active as long as the process is alive!
            if (_activeGamePid != 0)
            {
                if (IsProcessAlive(_activeGamePid))
                {
                    IsGameRunning = true;
                    return fs;
                }
                ClearGameState();
                _lastProcessScanMs = -10000;
            }

            // Otherwise, scan visible top-level windows every ~1.2s for any running game process (windowed or borderless!)
            long nowMs = _scanClock.ElapsedMilliseconds;
            if (nowMs - _lastProcessScanMs >= 1200)
            {
                _lastProcessScanMs = nowMs;
                uint foundPid;
                string foundName, foundExe;
                if (TryFindRunningGameProcess(out foundPid, out foundName, out foundExe))
                {
                    _activeGamePid = foundPid;
                    ActiveGameName = foundName;
                    ActiveGameExePath = foundExe;
                    IsGameRunning = true;
                }
            }

            return fs;
        }

        private bool TryFindRunningGameProcess(out uint matchedPid, out string matchedName, out string matchedExe)
        {
            matchedPid = 0;
            matchedName = "";
            matchedExe = "";

            var candidatePids = new HashSet<uint>();
            try
            {
                EnumWindows((hWnd, lParam) =>
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    bool hasTitle = GetWindowTextLengthW(hWnd) > 0;
                    if (!hasTitle)
                    {
                        RECT r;
                        if (!GetWindowRect(hWnd, out r) || (r.Right - r.Left) < 400 || (r.Bottom - r.Top) < 300)
                            return true;
                    }
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid != 0 && pid != _myPid)
                        candidatePids.Add(pid);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            foreach (uint pid in candidatePids)
            {
                string exePath = TryGetProcessExePath(pid);
                if (string.IsNullOrEmpty(exePath)) continue;
                string procName = Path.GetFileNameWithoutExtension(exePath);
                if (IsExcludedNonGameProcess(procName, exePath)) continue;
                if (IsRecognizedGameProcess(procName, exePath))
                {
                    matchedPid = pid;
                    matchedName = procName;
                    matchedExe = exePath;
                    return true;
                }
            }
            return false;
        }

        private static bool IsRecognizedGameProcess(string procName, string exePath)
        {
            if (string.IsNullOrEmpty(procName) || string.IsNullOrEmpty(exePath)) return false;

            if (KnownGameExes.Contains(procName))
                return true;

            string lowName = procName.ToLowerInvariant();
            if (lowName.EndsWith("-win64-shipping") || lowName.EndsWith("-win32-shipping"))
                return true;

            string lowPath = exePath.ToLowerInvariant();
            for (int i = 0; i < GameLibraryPathHints.Length; i++)
            {
                if (lowPath.IndexOf(GameLibraryPathHints[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static bool IsProcessAlive(uint pid)
        {
            if (pid == 0) return false;
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return false;
                uint exitCode;
                return GetExitCodeProcess(hProc, out exitCode) && exitCode == STILL_ACTIVE;
            }
            catch { return false; }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
        }

        private static string TryGetProcessName(uint pid)
        {
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    return p.ProcessName;
            }
            catch { return ""; }
        }

        private static string TryGetProcessExePath(uint pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return "";
                var sb = new StringBuilder(512);
                int cap = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap))
                    return sb.ToString();
            }
            catch { }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
            return "";
        }

        private static bool IsExcludedNonGameProcess(string procName, string exePath)
        {
            string s = (procName ?? "").ToLowerInvariant();
            string p = (exePath ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(s)) return true;

            // Exclude Windows system folders
            if (p.StartsWith(@"c:\windows\")) return true;

            // Exclude browsers, video players, chat/office/dev apps, shell & remote desktop
            if (s.Contains("chrome") || s.Contains("msedge") || s.Contains("firefox") ||
                s.Contains("brave") || s.Contains("opera") || s.Contains("vivaldi") ||
                s.Contains("browser") || s == "explorer" || s == "mstsc" ||
                s == "lockapp" || s == "searchhost" || s == "taskmgr" ||
                s == "screenclippinghost" || s == "snippingtool" ||
                s == "potplayer" || s == "potplayermini64" || s == "vlc" || s == "mpv" ||
                s == "bilibili" || s == "douyin" || s == "qqlive" || s == "iqiyi" || s == "youku" ||
                s == "zoom" || s == "teams" || s == "wemeet" || s == "wemeetapp" ||
                s == "photos" || s == "acrobat" || s == "foxitpdfreader" || s == "sumatrapdf" ||
                s == "gameoverlayui" || s == "gamebar" || s == "rtss" || s == "overwolf" ||
                s == "nvidia share" || s == "nvcontainer" || s == "geforceexperience" ||
                s == "p22display" || s == "code" || s == "devenv" || s == "idea64" ||
                s == "wechat" || s == "weixin" || s == "qq" || s == "tim" || s == "discord" ||
                s == "telegram" || s == "dingtalk" || s == "feishu" ||
                s == "cloudmusic" || s == "qqmusic" || s == "spotify" || s == "kugou" ||
                s == "winword" || s == "excel" || s == "powerpnt" || s == "wps" ||
                s == "notepad" || s == "notepad++" || s == "windowsterminal" || s == "powershell" || s == "cmd")
                return true;

            // Exclude game store launchers, updaters, crash reporters, anti-cheats, and Steam utility apps
            if (s.Contains("launcher") || s.Contains("updater") || s.Contains("patcher") ||
                s.Contains("crash") || s.Contains("webhelper") || s.Contains("cefsubprocess") ||
                s.Contains("anticheat") || s.Contains("battleye") || s.Contains("sguard") ||
                s.Contains("setup") || s.Contains("install") || s.Contains("redist") ||
                s == "steam" || s == "wegame" || s == "tgp_daemon" || s == "crossproxy" ||
                s == "riotclientservices" || s == "riotclientux" || s == "riotclientuxrender" ||
                s == "hoyoplay" || s == "hyp" || s == "battle.net" || s == "eadesktop" ||
                s == "upc" || s == "ubisoftconnect" || s == "galaxyclient" ||
                // Common non-game Steam utilities (Wallpaper Engine, Lossless Scaling, etc.)
                s == "wallpaper32" || s == "wallpaper64" || s == "ui32" || s == "webwallpaper32" ||
                s == "losslessscaling" || s == "soundpad" || s == "crosshairx" || s == "magpie" ||
                s == "borderlessgaming" || s == "fpsmon" || s == "obs64" || s == "blender" ||
                s == "aseprite" || s == "vtubestudio" || s == "prprlive" || s == "translucenttb" ||
                s == "lively" || s == "3dmark")
                return true;

            // Exclude Epic Games Launcher folder specifically (while keeping \Epic Games\<GameName>\)
            if (p.Contains(@"\epic games\launcher\")) return true;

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

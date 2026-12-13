using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace P22Display
{
    /// <summary>
    /// Tracks Windows Lock Screen, Display Power Off, Foreground Fullscreen Apps/Games, and Night Auto-Dim schedule.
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
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);

        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _powerNotifyHandle = IntPtr.Zero;
        private bool _wtsRegistered;
        private readonly uint _myPid = (uint)Process.GetCurrentProcess().Id;

        public volatile bool IsSessionLocked;
        public volatile bool IsDisplayOff;
        public volatile bool IsFullscreenActive;
        public volatile bool ResumeReconnectPending;
        public string FullscreenAppName = "";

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

        public bool PollFullscreen()
        {
            bool fs = false;
            string app = "";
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

                        // Ignore desktop shell windows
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
                                    if (ww >= mw - 2 && wh >= mh - 2 &&
                                        wr.Left <= mi.rcMonitor.Left + 2 && wr.Top <= mi.rcMonitor.Top + 2)
                                    {
                                        fs = true;
                                        try
                                        {
                                            using (var p = Process.GetProcessById((int)pid))
                                                app = p.ProcessName;
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            IsFullscreenActive = fs;
            FullscreenAppName = app;
            return fs;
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

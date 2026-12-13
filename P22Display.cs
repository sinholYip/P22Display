using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("P22 Display")]
[assembly: AssemblyDescription("MSI MPG CORELIQUID P22 同屏显示控制工具（时间 / CPU / GPU）")]
[assembly: AssemblyProduct("P22 Display")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]

namespace P22Display
{
    static class DataPaths
    {
        public static string GetDataDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            bool inProgramFiles =
                (!string.IsNullOrEmpty(pf) && exeDir.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(pf86) && exeDir.StartsWith(pf86, StringComparison.OrdinalIgnoreCase));

            if (inProgramFiles)
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "P22Display");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
            return exeDir;
        }
    }

    static class Program
    {
        private const string MutexName = "Global\\MSI_P22_CustomDisplay_GUI_v8";
        public static readonly uint WM_SHOWME = RegisterWindowMessage("WM_MSI_P22_CUSTOMDISPLAY_SHOWME");
        public static readonly uint WM_TASKBARCREATED = RegisterWindowMessage("TaskbarCreated");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

        private static void DisableBackgroundPowerThrottling()
        {
            try
            {
                // Disable Windows 11 EcoQoS execution throttling & timer coalescing when minimized to tray
                var state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = 0x1 | 0x4, // EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION
                    StateMask = 0
                };
                SetProcessInformation(GetCurrentProcess(), 4, ref state, (uint)Marshal.SizeOf(state));
            }
            catch { }
        }

        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            DisableBackgroundPowerThrottling();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool startMinimized = false;
            bool uninstallCleanup = false;
            string guiPreviewOut = null;
            string testVideoPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--minimized" || a == "-m") startMinimized = true;
                else if (a == "--uninstall-cleanup") uninstallCleanup = true;
                else if (a == "--gui-preview" && i + 1 < args.Length) guiPreviewOut = args[++i];
                else if (a == "--test-video" && i + 1 < args.Length) testVideoPath = args[++i];
            }

            if (uninstallCleanup)
            {
                RunUninstallCleanup();
                return;
            }

            string dataDir = DataPaths.GetDataDir();
            string configPath = Path.Combine(dataDir, "config.ini");
            AppConfig config = AppConfig.LoadOrCreate(configPath);
            PresetManager.EnsureDefaultPresets(dataDir);

            if (guiPreviewOut != null)
            {
                if (!string.IsNullOrEmpty(testVideoPath)) config.BackgroundImage = testVideoPath;
                using (var form = new MainForm(dataDir, configPath, config, false, true))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-2400, -2400);
                    form.Show();
                    form.RenderSamplePreviewForScreenshot();
                    Application.DoEvents();
                    form.Refresh();
                    using (var bmp = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        bmp.Save(guiPreviewOut, ImageFormat.Png);
                    }
                    form.Close();
                }
                return;
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    PostMessage(HWND_BROADCAST, WM_SHOWME, IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                CleanupOldVersionProcess();
                TryCloseOfficialApp();

                using (var form = new MainForm(dataDir, configPath, config, startMinimized, false))
                {
                    Application.Run(form);
                }
            }
        }

        private static void RunUninstallCleanup()
        {
            CleanupOldVersionProcess();
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"MSI_P22_CustomDisplay\" /F")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
            }
            catch { }
        }

        private static void CleanupOldVersionProcess()
        {
            try
            {
                int myPid = Process.GetCurrentProcess().Id;
                foreach (string name in new[] { "P22Display", "P22Display.old" })
                {
                    Process[] procs = Process.GetProcessesByName(name);
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.Id == myPid) continue;
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                string oldFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "P22Display.old.exe");
                if (File.Exists(oldFile))
                {
                    Thread.Sleep(250);
                    try { File.Delete(oldFile); } catch { }
                }
            }
            catch { }
        }

        private static void TryCloseOfficialApp()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("MSI_EZ_Display_P22");
                if (procs.Length > 0)
                {
                    try
                    {
                        var res = MessageBox.Show(
                            "检测到官方 MSI EZ Display_P22 正在运行，它会独占水冷屏的 USB 接口。\n\n是否自动关闭官方软件并立即接管屏幕显示？",
                            "P22 同屏显示",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);
                        if (res == DialogResult.Yes)
                        {
                            foreach (var p in procs)
                            {
                                try { p.Kill(); p.WaitForExit(3000); } catch { }
                            }
                            Thread.Sleep(400);
                        }
                    }
                    finally
                    {
                        foreach (var p in procs) { try { p.Dispose(); } catch { } }
                    }
                }
            }
            catch { }
        }
    }

    sealed class AppConfig
    {
        public string ActivePreset = "极简黑白";
        public bool ScreenOn = true;
        public int Brightness = 99;
        public int Rotation = 0; // 0, 1, 2, 3 => 0, 90, 180, 270
        public int SleepMode = 0;
        public int RefreshMs = 500;
        public bool ShowSeconds = false;
        public bool ShowDate = true;
        public bool ShowRing = true;
        public bool ShowTempBars = true;
        public bool MinimizeToTray = true;
        public bool AutoStartInitialized = false;
        public string FontFamily = "Bahnschrift";
        public string TimeColor = "#FFFFFF";
        public string DateColor = "#9CA3AF";
        public string CpuLabelColor = "#E5E7EB";
        public string GpuLabelColor = "#D4D4D8";
        public bool DynamicTempColor = true;
        public string BackgroundImage = "";
        public float BackgroundDim = 0.40f;
        public string CpuSensorMatch = "CPU (Tctl/Tdie)";
        public int JpegQuality = 95;

        public AppConfig Clone()
        {
            return (AppConfig)MemberwiseClone();
        }

        public static AppConfig LoadOrCreate(string path)
        {
            var cfg = new AppConfig();
            if (!File.Exists(path))
            {
                cfg.Save(path);
                return cfg;
            }
            cfg.LoadFromFile(path);
            return cfg;
        }

        public void LoadFromFile(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("["))
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    switch (key.ToLowerInvariant())
                    {
                        case "activepreset": ActivePreset = val; break;
                        case "screenon": ScreenOn = ParseBool(val, true); break;
                        case "brightness": Brightness = Clamp(ParseInt(val, 99), 0, 100); break;
                        case "rotation": Rotation = Clamp(ParseInt(val, 0), 0, 3); break;
                        case "sleepmode": SleepMode = Clamp(ParseInt(val, 0), 0, 1); break;
                        case "refreshms": RefreshMs = Clamp(ParseInt(val, 500), 100, 5000); break;
                        case "showseconds": ShowSeconds = ParseBool(val, false); break;
                        case "showdate": ShowDate = ParseBool(val, true); break;
                        case "showring": ShowRing = ParseBool(val, true); break;
                        case "showtempbars": ShowTempBars = ParseBool(val, true); break;
                        case "minimizetotray": MinimizeToTray = ParseBool(val, true); break;
                        case "autostartinitialized": AutoStartInitialized = ParseBool(val, false); break;
                        case "fontfamily": if (!string.IsNullOrEmpty(val)) FontFamily = val; break;
                        case "timecolor": if (!string.IsNullOrEmpty(val)) TimeColor = val; break;
                        case "datecolor": if (!string.IsNullOrEmpty(val)) DateColor = val; break;
                        case "cpulabelcolor": if (!string.IsNullOrEmpty(val)) CpuLabelColor = val; break;
                        case "gpulabelcolor": if (!string.IsNullOrEmpty(val)) GpuLabelColor = val; break;
                        case "dynamictempcolor": DynamicTempColor = ParseBool(val, true); break;
                        case "backgroundimage": BackgroundImage = val; break;
                        case "backgrounddim": BackgroundDim = ClampFloat(ParseFloat(val, 0.40f), 0f, 0.9f); break;
                        case "cpusensormatch": if (!string.IsNullOrEmpty(val)) CpuSensorMatch = val; break;
                        case "jpegquality": JpegQuality = Clamp(ParseInt(val, 95), 50, 100); break;
                    }
                }
            }
            catch { }
        }

        public void Save(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; MSI MPG CORELIQUID P22 自定义同屏显示配置文件");
            sb.AppendLine("[Display]");
            sb.AppendLine("ActivePreset=" + (ActivePreset ?? ""));
            sb.AppendLine("ScreenOn=" + (ScreenOn ? "true" : "false"));
            sb.AppendLine("Brightness=" + Brightness);
            sb.AppendLine("Rotation=" + Rotation);
            sb.AppendLine("SleepMode=" + SleepMode);
            sb.AppendLine("RefreshMs=" + RefreshMs);
            sb.AppendLine("ShowSeconds=" + (ShowSeconds ? "true" : "false"));
            sb.AppendLine("ShowDate=" + (ShowDate ? "true" : "false"));
            sb.AppendLine("ShowRing=" + (ShowRing ? "true" : "false"));
            sb.AppendLine("ShowTempBars=" + (ShowTempBars ? "true" : "false"));
            sb.AppendLine("MinimizeToTray=" + (MinimizeToTray ? "true" : "false"));
            sb.AppendLine("AutoStartInitialized=" + (AutoStartInitialized ? "true" : "false"));
            sb.AppendLine("FontFamily=" + FontFamily);
            sb.AppendLine("TimeColor=" + TimeColor);
            sb.AppendLine("DateColor=" + DateColor);
            sb.AppendLine("CpuLabelColor=" + CpuLabelColor);
            sb.AppendLine("GpuLabelColor=" + GpuLabelColor);
            sb.AppendLine("DynamicTempColor=" + (DynamicTempColor ? "true" : "false"));
            sb.AppendLine("BackgroundImage=" + (BackgroundImage ?? ""));
            sb.AppendLine("BackgroundDim=" + BackgroundDim.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("CpuSensorMatch=" + CpuSensorMatch);
            sb.AppendLine("JpegQuality=" + JpegQuality);

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public void ApplyDisplayPresetFrom(AppConfig src, string presetName)
        {
            ActivePreset = presetName;
            Brightness = src.Brightness;
            Rotation = src.Rotation;
            SleepMode = src.SleepMode;
            RefreshMs = src.RefreshMs;
            ShowSeconds = src.ShowSeconds;
            ShowDate = src.ShowDate;
            ShowRing = src.ShowRing;
            ShowTempBars = src.ShowTempBars;
            FontFamily = src.FontFamily;
            TimeColor = src.TimeColor;
            DateColor = src.DateColor;
            CpuLabelColor = src.CpuLabelColor;
            GpuLabelColor = src.GpuLabelColor;
            DynamicTempColor = src.DynamicTempColor;
            BackgroundImage = src.BackgroundImage;
            BackgroundDim = src.BackgroundDim;
        }

        private static bool ParseBool(string s, bool def)
        {
            if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            return def;
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static float ParseFloat(string s, float def)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static int Clamp(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
        private static float ClampFloat(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }

        public static Color ParseColor(string hex, Color fallback)
        {
            try { return string.IsNullOrEmpty(hex) ? fallback : ColorTranslator.FromHtml(hex); }
            catch { return fallback; }
        }

        public static string ColorToHex(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }
    }

    static class PresetManager
    {
        public static string GetPresetsDir(string appDir)
        {
            return Path.Combine(appDir, "presets");
        }

        public static void EnsureDefaultPresets(string appDir)
        {
            string dir = GetPresetsDir(appDir);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string[] existing = Directory.GetFiles(dir, "*.ini");
            if (existing.Length > 0) return;

            // Starter preset 1: Pure B&W
            var mono = new AppConfig
            {
                ActivePreset = "极简黑白",
                TimeColor = "#FFFFFF",
                DateColor = "#9CA3AF",
                CpuLabelColor = "#E5E7EB",
                GpuLabelColor = "#D4D4D8",
                BackgroundImage = "",
                BackgroundDim = 0.40f
            };
            mono.Save(Path.Combine(dir, "极简黑白.ini"));

            // Starter preset 2: Original MSI MP4 animated background (if present)
            string msiMp4 = @"C:\Program Files (x86)\MSI_EZ_Display_P22\Default\defaultbgHW04H.mp4";
            if (File.Exists(msiMp4))
            {
                var mp4Preset = mono.Clone();
                mp4Preset.ActivePreset = "黑白 + 原版动态背景";
                mp4Preset.BackgroundImage = msiMp4;
                mp4Preset.BackgroundDim = 0.25f;
                mp4Preset.Save(Path.Combine(dir, "黑白 + 原版动态背景.ini"));
            }

            // Starter preset 3: Cyan/Violet accent
            var accent = mono.Clone();
            accent.ActivePreset = "青紫赛博";
            accent.DateColor = "#94A3B8";
            accent.CpuLabelColor = "#1CFFED";
            accent.GpuLabelColor = "#C084FC";
            accent.Save(Path.Combine(dir, "青紫赛博.ini"));
        }

        public static string[] ListPresets(string appDir)
        {
            string dir = GetPresetsDir(appDir);
            if (!Directory.Exists(dir)) return new string[0];
            var files = Directory.GetFiles(dir, "*.ini");
            var names = new List<string>();
            foreach (string f in files)
                names.Add(Path.GetFileNameWithoutExtension(f));
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names.ToArray();
        }

        public static bool SavePreset(string appDir, string name, AppConfig cfg, Bitmap livePreview)
        {
            string clean = SanitizeName(name);
            if (string.IsNullOrEmpty(clean)) return false;
            string dir = GetPresetsDir(appDir);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var copy = cfg.Clone();
            copy.ActivePreset = clean;
            copy.Save(Path.Combine(dir, clean + ".ini"));
            SaveThumbnail(dir, clean, copy, livePreview);
            return true;
        }

        public static string GetThumbPath(string appDir, string name)
        {
            return Path.Combine(GetPresetsDir(appDir), name + ".jpg");
        }

        public static void SaveThumbnail(string dir, string name, AppConfig cfg, Bitmap sourceBmp)
        {
            string thumbPath = Path.Combine(dir, name + ".jpg");
            try
            {
                if (sourceBmp != null)
                {
                    using (var thumb = ResizeSquare(sourceBmp, 160))
                        thumb.Save(thumbPath, ImageFormat.Jpeg);
                    return;
                }

                // Auto-render thumbnail from config (including MP4 frame if video!)
                using (var renderer = new FrameRenderer(cfg))
                {
                    if (renderer.IsVideo)
                    {
                        for (int i = 0; i < 12; i++)
                            using (var skip = renderer.RenderBitmap(DateTime.Now, 54, 46, false)) { }
                    }
                    using (var full = renderer.RenderBitmap(DateTime.Now, 54, 46, false))
                    using (var thumb = ResizeSquare(full, 160))
                        thumb.Save(thumbPath, ImageFormat.Jpeg);
                }
            }
            catch { }
        }

        public static Bitmap LoadOrCreateThumbnail(string appDir, string name)
        {
            string thumbPath = GetThumbPath(appDir, name);
            if (!File.Exists(thumbPath))
            {
                var cfg = LoadPreset(appDir, name);
                if (cfg != null) SaveThumbnail(GetPresetsDir(appDir), name, cfg, null);
            }
            if (!File.Exists(thumbPath)) return null;
            try
            {
                byte[] raw = File.ReadAllBytes(thumbPath);
                using (var ms = new MemoryStream(raw))
                using (var img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            catch { return null; }
        }

        private static Bitmap ResizeSquare(Bitmap src, int size)
        {
            var dst = new Bitmap(size, size, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, size, size);
            }
            return dst;
        }

        public static AppConfig LoadPreset(string appDir, string name)
        {
            string path = Path.Combine(GetPresetsDir(appDir), name + ".ini");
            if (!File.Exists(path)) return null;
            var cfg = new AppConfig();
            cfg.LoadFromFile(path);
            return cfg;
        }

        public static bool DeletePreset(string appDir, string name)
        {
            string path = Path.Combine(GetPresetsDir(appDir), name + ".ini");
            string thumb = GetThumbPath(appDir, name);
            if (!File.Exists(path)) return false;
            try
            {
                File.Delete(path);
                if (File.Exists(thumb)) File.Delete(thumb);
                return true;
            }
            catch { return false; }
        }

        public static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string s = name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                s = s.Replace(c, '_');
            return s.Trim();
        }
    }

    // ==================== NATIVE WINDOWS MEDIA FOUNDATION MP4 DECODER ====================

    sealed class VideoBackgroundPlayer : IDisposable
    {
        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid MF_MT_MINIMUM_DISPLAY_APERTURE = new Guid("d7388766-18fe-48c6-a177-ee894867c8c4");
        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_NV12 = new Guid("3231564E-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid IID_IMF2DBuffer = new Guid("7DC9D5F9-9ED9-44EC-9BBF-0600BB589FBB");

        private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
        private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
        private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
        private const uint MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000010;

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint dwFlags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFAttributes ppMFType);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
            [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ConvertToContiguousBufferDel(IntPtr pSample, out IMFMediaBuffer ppBuffer);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
        private interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(uint dwStreamIndex, out bool pfSelected);
            [PreserveSig] int SetStreamSelection(uint dwStreamIndex, bool fSelected);
            [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFAttributes ppMediaType);
            [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFAttributes ppMediaType);
            [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFAttributes pMediaType);
            [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, ref PROPVARIANT varPosition);
            [PreserveSig] int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IntPtr ppSample);
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public long hVal;
        }

        private bool _mfStarted;
        private IMFSourceReader _reader;
        private int _width;
        private int _height;
        private int _cropW;
        private int _cropH;
        private int _stride;
        private bool _isNv12;
        private byte[] _rawBuf;
        private byte[] _rgbBuf;
        private Bitmap _frameBmp;
        private IntPtr _cachedVtbl;
        private ConvertToContiguousBufferDel _cachedConvertDel;

        public bool IsLoaded { get { return _reader != null && _cropW > 0 && _cropH > 0; } }

        public static bool IsVideoFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".mp4" || ext == ".avi" || ext == ".mov" || ext == ".wmv" || ext == ".m4v" || ext == ".mkv";
        }

        public bool Open(string filePath)
        {
            Close();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;

            try
            {
                if (!_mfStarted)
                {
                    if (MFStartup(0x00020070, 0) < 0) return false;
                    _mfStarted = true;
                }

                if (MFCreateSourceReaderFromURL(filePath, IntPtr.Zero, out _reader) < 0 || _reader == null)
                {
                    Close();
                    return false;
                }

                _reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, false);
                _reader.SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, true);

                // Prefer NV12 (natively supported by Windows H.264/HEVC decoders), fallback RGB32
                IMFAttributes mt;
                MFCreateMediaType(out mt);
                Guid gMaj = MF_MT_MAJOR_TYPE, gSub = MF_MT_SUBTYPE, gVid = MFMediaType_Video, gNv12 = MFVideoFormat_NV12;
                mt.SetGUID(ref gMaj, ref gVid);
                mt.SetGUID(ref gSub, ref gNv12);

                if (_reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt) >= 0)
                {
                    _isNv12 = true;
                }
                else
                {
                    Guid gRgb = MFVideoFormat_RGB32;
                    mt.SetGUID(ref gSub, ref gRgb);
                    if (_reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt) >= 0)
                        _isNv12 = false;
                    else
                    {
                        Marshal.ReleaseComObject(mt);
                        Close();
                        return false;
                    }
                }
                Marshal.ReleaseComObject(mt);

                RefreshMediaTypeInfo();
                return IsLoaded;
            }
            catch
            {
                Close();
                return false;
            }
        }

        private void RefreshMediaTypeInfo()
        {
            IMFAttributes cur;
            if (_reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, out cur) < 0 || cur == null)
                return;

            try
            {
                Guid gSize = MF_MT_FRAME_SIZE, gStride = MF_MT_DEFAULT_STRIDE, gAp = MF_MT_MINIMUM_DISPLAY_APERTURE;
                ulong sz = 0;
                cur.GetUINT64(ref gSize, out sz);
                _width = (int)(sz >> 32);
                _height = (int)(sz & 0xFFFFFFFF);
                _cropW = _width;
                _cropH = _height;

                // Read minimum display aperture if present (e.g. 540x540 inside 544x544 H.264 macroblock frame)
                byte[] ap = new byte[16];
                uint apLen = 0;
                if (cur.GetBlob(ref gAp, ap, 16, out apLen) >= 0 && apLen >= 16)
                {
                    int aw = BitConverter.ToInt32(ap, 8);
                    int ah = BitConverter.ToInt32(ap, 12);
                    if (aw > 0 && aw <= _width && ah > 0 && ah <= _height)
                    {
                        _cropW = aw;
                        _cropH = ah;
                    }
                }

                uint strideU = 0;
                cur.GetUINT32(ref gStride, out strideU);
                int s = unchecked((int)strideU);
                _stride = s != 0 ? Math.Abs(s) : (_isNv12 ? _width : _width * 4);
            }
            finally
            {
                Marshal.ReleaseComObject(cur);
            }
        }

        public Bitmap ReadNextFrame()
        {
            if (!IsLoaded) return null;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint act, flags;
                long ts;
                IntPtr pSample = IntPtr.Zero;
                int hr = _reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out act, out flags, out ts, out pSample);
                if (hr < 0) return _frameBmp;

                if ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                {
                    RefreshMediaTypeInfo();
                }

                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    if (pSample != IntPtr.Zero) Marshal.Release(pSample);
                    Guid empty = Guid.Empty;
                    var pv = new PROPVARIANT { vt = 20, hVal = 0 };
                    _reader.SetCurrentPosition(ref empty, ref pv);
                    continue;
                }

                if (pSample == IntPtr.Zero) continue;

                try
                {
                    DecodeSample(pSample);
                    return _frameBmp;
                }
                finally
                {
                    Marshal.Release(pSample);
                }
            }

            return _frameBmp;
        }

        private void DecodeSample(IntPtr pSample)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(pSample);
            if (_cachedConvertDel == null || _cachedVtbl != vtbl)
            {
                _cachedVtbl = vtbl;
                IntPtr fn = Marshal.ReadIntPtr(vtbl, 41 * IntPtr.Size); // IMFSample::ConvertToContiguousBuffer
                _cachedConvertDel = (ConvertToContiguousBufferDel)Marshal.GetDelegateForFunctionPointer(fn, typeof(ConvertToContiguousBufferDel));
            }

            IMFMediaBuffer buf;
            if (_cachedConvertDel(pSample, out buf) < 0 || buf == null) return;

            try
            {
                IntPtr pData;
                uint maxLen, curLen;
                if (buf.Lock(out pData, out maxLen, out curLen) < 0 || curLen == 0) return;

                try
                {
                    if (_rawBuf == null || _rawBuf.Length < curLen)
                        _rawBuf = new byte[curLen];
                    Marshal.Copy(pData, _rawBuf, 0, (int)curLen);
                }
                finally
                {
                    buf.Unlock();
                }

                EnsureFrameBitmap();

                if (_isNv12)
                    ConvertNv12ToBitmap((int)curLen);
                else
                    ConvertRgb32ToBitmap((int)curLen);
            }
            finally
            {
                Marshal.ReleaseComObject(buf);
            }
        }

        private void EnsureFrameBitmap()
        {
            if (_frameBmp != null && _frameBmp.Width == _cropW && _frameBmp.Height == _cropH) return;
            if (_frameBmp != null) _frameBmp.Dispose();
            _frameBmp = new Bitmap(_cropW, _cropH, PixelFormat.Format24bppRgb);
        }

        private void ConvertNv12ToBitmap(int dataLen)
        {
            int w = _cropW;
            int h = _cropH;
            int pitch = _stride;
            int planeH = _height;

            // Detect 16-pixel H.264 macroblock padding (e.g. 544x544 for 540x540 video)
            int alignedW = (_width + 15) & ~15;
            int alignedH = (_height + 15) & ~15;
            if (dataLen == alignedW * alignedH * 3 / 2)
            {
                pitch = alignedW;
                planeH = alignedH;
            }
            else if (pitch > 0 && dataLen >= pitch * h * 3 / 2)
            {
                int inferredH = (dataLen * 2) / (pitch * 3);
                if (inferredH >= h && inferredH <= h + 32)
                    planeH = inferredH;
            }

            int uvStart = pitch * planeH;
            if (uvStart + pitch * (h / 2) > dataLen) return;

            BitmapData bd = _frameBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int dstStride = bd.Stride;
                int dstBytes = dstStride * h;
                if (_rgbBuf == null || _rgbBuf.Length < dstBytes)
                    _rgbBuf = new byte[dstBytes];

                byte[] src = _rawBuf;
                byte[] dst = _rgbBuf;

                for (int y = 0; y < h; y++)
                {
                    int yRow = y * pitch;
                    int uvRow = uvStart + (y >> 1) * pitch;
                    int dstRow = y * dstStride;

                    for (int x = 0; x < w; x++)
                    {
                        int Y = src[yRow + x] - 16;
                        if (Y < 0) Y = 0;
                        int uvIdx = uvRow + (x & ~1);
                        int U = src[uvIdx] - 128;
                        int V = src[uvIdx + 1] - 128;

                        // Fast integer BT.601/709 YUV -> BGR
                        int c = 298 * Y;
                        int r = (c + 409 * V + 128) >> 8;
                        int g = (c - 100 * U - 208 * V + 128) >> 8;
                        int b = (c + 516 * U + 128) >> 8;

                        int d = dstRow + x * 3;
                        dst[d] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        dst[d + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        dst[d + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                    }
                }

                Marshal.Copy(dst, 0, bd.Scan0, dstBytes);
            }
            finally
            {
                _frameBmp.UnlockBits(bd);
            }
        }

        private void ConvertRgb32ToBitmap(int dataLen)
        {
            int w = _cropW, h = _cropH;
            int srcStride = _stride >= w * 4 ? _stride : w * 4;
            if (srcStride * h > dataLen) return;

            BitmapData bd = _frameBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int dstStride = bd.Stride;
                int dstBytes = dstStride * h;
                if (_rgbBuf == null || _rgbBuf.Length < dstBytes)
                    _rgbBuf = new byte[dstBytes];

                for (int y = 0; y < h; y++)
                {
                    int sRow = y * srcStride;
                    int dRow = y * dstStride;
                    for (int x = 0; x < w; x++)
                    {
                        int s = sRow + x * 4;
                        int d = dRow + x * 3;
                        _rgbBuf[d] = _rawBuf[s];
                        _rgbBuf[d + 1] = _rawBuf[s + 1];
                        _rgbBuf[d + 2] = _rawBuf[s + 2];
                    }
                }
                Marshal.Copy(_rgbBuf, 0, bd.Scan0, dstBytes);
            }
            finally
            {
                _frameBmp.UnlockBits(bd);
            }
        }

        public void Close()
        {
            if (_reader != null)
            {
                try { Marshal.ReleaseComObject(_reader); } catch { }
                _reader = null;
            }
            if (_frameBmp != null)
            {
                _frameBmp.Dispose();
                _frameBmp = null;
            }
            _width = _height = _cropW = _cropH = _stride = 0;
        }

        public void Dispose()
        {
            Close();
            if (_mfStarted)
            {
                try { MFShutdown(); } catch { }
                _mfStarted = false;
            }
        }
    }

    // ==================== SENSORS & WINUSB ====================

    struct SensorData
    {
        public double? CpuTemp;
        public double? GpuTemp;
    }

    sealed class SensorReader : IDisposable
    {
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlInitV2();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlDeviceGetHandleByIndexV2(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string lpFileName);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, IntPtr procName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwInitDelegate(uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwDeInitDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwGetNumSensorsDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwPollSensorDelegate(int sensorIndex);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwGetSensorNameDelegate(int sensorIndex, byte[] buffer, int bufferLen);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwGetReadingDelegate(int readingType, int sensorIndex, int readingIndex, byte[] outStruct);

        private const int ReadingStructSize = 464;
        private readonly string _cpuMatch;
        private IntPtr _nvmlDevice = IntPtr.Zero;
        private IntPtr _hwModule = IntPtr.Zero;
        private HwInitDelegate _hwInit;
        private HwDeInitDelegate _hwDeInit;
        private HwGetNumSensorsDelegate _hwGetNumSensors;
        private HwPollSensorDelegate _hwPollSensor;
        private HwGetSensorNameDelegate _hwGetSensorName;
        private HwGetReadingDelegate _hwGetReading;

        private int _cpuSensorIdx = -1, _cpuReadingIdx = -1;
        private int _gpuSensorIdx = -1, _gpuReadingIdx = -1;
        private readonly byte[] _readingBuf = new byte[ReadingStructSize];

        public bool NvmlReady { get; private set; }
        public bool HwInfoReady { get; private set; }
        public int HwInfoSensorCount { get; private set; }
        public string MatchedCpuSensor { get; private set; }
        public string MatchedGpuSensor { get; private set; }

        public SensorReader(string cpuMatch)
        {
            _cpuMatch = string.IsNullOrEmpty(cpuMatch) ? "CPU (Tctl/Tdie)" : cpuMatch;
        }

        public void Initialize()
        {
            if (!NvmlReady) InitNvml();
            if (!HwInfoReady) InitHwInfo();
        }

        private void InitNvml()
        {
            try
            {
                if (NvmlInitV2() == 0)
                {
                    IntPtr dev;
                    if (NvmlDeviceGetHandleByIndexV2(0, out dev) == 0 && dev != IntPtr.Zero)
                    {
                        _nvmlDevice = dev;
                        NvmlReady = true;
                        MatchedGpuSensor = "NVIDIA NVML GPU0";
                    }
                }
            }
            catch { }
        }

        private void InitHwInfo()
        {
            try
            {
                string localDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HWiNFO64.dll");
                string msiDll = @"C:\Program Files (x86)\MSI_EZ_Display_P22\HWiNFO64.dll";
                string dllPath = File.Exists(localDll) ? localDll : (File.Exists(msiDll) ? msiDll : null);
                if (dllPath == null) return;

                _hwModule = LoadLibraryW(dllPath);
                if (_hwModule == IntPtr.Zero) return;

                _hwInit = GetOrdinal<HwInitDelegate>(721);
                _hwDeInit = GetOrdinal<HwDeInitDelegate>(391);
                _hwGetNumSensors = GetOrdinal<HwGetNumSensorsDelegate>(606);
                _hwPollSensor = GetOrdinal<HwPollSensorDelegate>(855);
                _hwGetSensorName = GetOrdinal<HwGetSensorNameDelegate>(379);
                _hwGetReading = GetOrdinal<HwGetReadingDelegate>(428);

                if (_hwInit == null || _hwGetNumSensors == null || _hwPollSensor == null ||
                    _hwGetSensorName == null || _hwGetReading == null) return;

                if (_hwInit(0x40) != 0) return;

                HwInfoSensorCount = _hwGetNumSensors();
                if (HwInfoSensorCount <= 0) return;

                HwInfoReady = true;
                DiscoverSensors();
            }
            catch { }
        }

        private T GetOrdinal<T>(int ordinal) where T : class
        {
            IntPtr p = GetProcAddress(_hwModule, (IntPtr)ordinal);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        private void DiscoverSensors()
        {
            byte[] nameBuf = new byte[256];
            byte[] readingBuf = new byte[ReadingStructSize];
            int bestCpuScore = -1, bestGpuScore = 0;

            for (int s = 0; s < HwInfoSensorCount; s++)
            {
                Array.Clear(nameBuf, 0, nameBuf.Length);
                _hwPollSensor(s);
                _hwGetSensorName(s, nameBuf, nameBuf.Length);
                string sensorName = ReadCString(nameBuf, 0, nameBuf.Length);
                if (string.IsNullOrEmpty(sensorName)) continue;

                bool isCpuGroup = sensorName.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isGpuGroup = sensorName.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isCpuGroup && !isGpuGroup) continue;

                for (int r = 0; r < 512; r++)
                {
                    Array.Clear(readingBuf, 0, readingBuf.Length);
                    if (_hwGetReading(1, s, r, readingBuf) == 0) continue;
                    if (BitConverter.ToInt32(readingBuf, 0) == 0) continue;

                    double val = BitConverter.ToDouble(readingBuf, 8);
                    if (val < -20 || val > 150) continue;

                    string label = ReadCString(readingBuf, 0x148, 128);
                    if (string.IsNullOrEmpty(label)) continue;

                    if (isCpuGroup)
                    {
                        int score = ScoreCpuLabel(sensorName, label);
                        if (score > bestCpuScore)
                        {
                            bestCpuScore = score;
                            _cpuSensorIdx = s;
                            _cpuReadingIdx = r;
                            MatchedCpuSensor = label;
                        }
                    }

                    if (isGpuGroup)
                    {
                        int score = ScoreGpuLabel(sensorName, label);
                        if (score > bestGpuScore)
                        {
                            bestGpuScore = score;
                            _gpuSensorIdx = s;
                            _gpuReadingIdx = r;
                            MatchedGpuSensor = ShortenGpuName(sensorName) + " / " + label;
                        }
                    }
                }
            }
        }

        private static string ShortenGpuName(string sensorName)
        {
            int idx = sensorName.IndexOf("RTX", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string sub = sensorName.Substring(idx);
                int colon = sub.IndexOf(':');
                return colon > 0 ? sub.Substring(0, colon).Trim() : sub.Trim();
            }
            return sensorName.Length > 24 ? sensorName.Substring(0, 24) : sensorName;
        }

        private int ScoreCpuLabel(string sensorName, string label)
        {
            if (label.IndexOf(_cpuMatch, StringComparison.OrdinalIgnoreCase) >= 0) return 100;
            if (label.IndexOf("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) >= 0) return 95;
            if (label.IndexOf("CPU Package", StringComparison.OrdinalIgnoreCase) >= 0) return 90;
            if (label.IndexOf("CPU Die (average)", StringComparison.OrdinalIgnoreCase) >= 0) return 85;
            if (label.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0) return 80;
            if (label.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 && label.IndexOf("Temp", StringComparison.OrdinalIgnoreCase) >= 0) return 70;
            if (label.Equals("CPU", StringComparison.OrdinalIgnoreCase)) return 65;
            if (sensorName.IndexOf("Enhanced", StringComparison.OrdinalIgnoreCase) >= 0) return 40;
            return 10;
        }

        private int ScoreGpuLabel(string sensorName, string label)
        {
            int score = 0;
            if (sensorName.IndexOf("dGPU", StringComparison.OrdinalIgnoreCase) >= 0) score += 200;
            if (sensorName.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sensorName.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sensorName.IndexOf("RTX", StringComparison.OrdinalIgnoreCase) >= 0) score += 100;
            if (sensorName.IndexOf("iGPU", StringComparison.OrdinalIgnoreCase) >= 0) score -= 300;

            if (label.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase)) score += 100;
            else if (label.IndexOf("GPU Temp", StringComparison.OrdinalIgnoreCase) >= 0 &&
                label.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) < 0 &&
                label.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) < 0) score += 80;
            else score += 10;
            return score;
        }

        public SensorData Read()
        {
            var data = new SensorData();

            // Prefer ultra-fast NVML (~0.05ms) for NVIDIA discrete GPUs to avoid heavy HWiNFO GPU bus polling
            if (NvmlReady && _nvmlDevice != IntPtr.Zero)
            {
                try
                {
                    uint temp;
                    if (NvmlDeviceGetTemperature(_nvmlDevice, 0, out temp) == 0)
                        data.GpuTemp = temp;
                }
                catch { }
            }

            if (HwInfoReady)
            {
                if (_cpuSensorIdx >= 0 && _cpuReadingIdx >= 0)
                {
                    try
                    {
                        _hwPollSensor(_cpuSensorIdx);
                        Array.Clear(_readingBuf, 0, _readingBuf.Length);
                        if (_hwGetReading(1, _cpuSensorIdx, _cpuReadingIdx, _readingBuf) != 0 && BitConverter.ToInt32(_readingBuf, 0) != 0)
                            data.CpuTemp = BitConverter.ToDouble(_readingBuf, 8);
                    }
                    catch { }
                }
                if (!data.GpuTemp.HasValue && _gpuSensorIdx >= 0 && _gpuReadingIdx >= 0)
                {
                    try
                    {
                        _hwPollSensor(_gpuSensorIdx);
                        Array.Clear(_readingBuf, 0, _readingBuf.Length);
                        if (_hwGetReading(1, _gpuSensorIdx, _gpuReadingIdx, _readingBuf) != 0 && BitConverter.ToInt32(_readingBuf, 0) != 0)
                            data.GpuTemp = BitConverter.ToDouble(_readingBuf, 8);
                    }
                    catch { }
                }
            }

            return data;
        }

        private static string ReadCString(byte[] buf, int offset, int maxLen)
        {
            int end = offset, limit = Math.Min(buf.Length, offset + maxLen);
            while (end < limit && buf[end] != 0) end++;
            return end == offset ? "" : Encoding.ASCII.GetString(buf, offset, end - offset);
        }

        public void Dispose()
        {
            if (HwInfoReady && _hwDeInit != null) { try { _hwDeInit(); } catch { } HwInfoReady = false; }
            if (_hwModule != IntPtr.Zero) { try { FreeLibrary(_hwModule); } catch { } _hwModule = IntPtr.Zero; }
            if (NvmlReady) { try { NvmlShutdown(); } catch { } NvmlReady = false; }
        }
    }

    sealed class P22UsbClient : IDisposable
    {
        private static readonly Guid GuidP22WinUsb = new Guid("88bae032-5a81-49f0-bc3d-a4ff138216d6");
        private static readonly Guid GuidUsbDevice = new Guid("a5dcbf10-6530-11d2-901f-00c04fb951ed");

        private const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_FLAG_OVERLAPPED = 0x40000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct USB_INTERFACE_DESCRIPTOR { public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints, bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WINUSB_PIPE_INFORMATION { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Free(IntPtr interfaceHandle);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryInterfaceSettings(IntPtr interfaceHandle, byte alternateInterfaceNumber, out USB_INTERFACE_DESCRIPTOR usbAltInterfaceDescriptor);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryPipe(IntPtr interfaceHandle, byte alternateInterfaceNumber, byte pipeIndex, out WINUSB_PIPE_INFORMATION pipeInformation);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

        private SafeFileHandle _deviceHandle;
        private IntPtr _winUsbHandle = IntPtr.Zero;
        private byte[] _txBuf;
        private int _lastTotalLen;
        private readonly byte[] _lenBE = new byte[4];

        public byte BulkOutPipe { get; private set; }
        public byte BulkInPipe { get; private set; }
        public bool IsConnected { get { return _winUsbHandle != IntPtr.Zero && BulkOutPipe != 0; } }
        public bool CanResendLastFrame { get { return IsConnected && _lastTotalLen > 40 && _txBuf != null; } }
        public string LastError { get; private set; }

        public static string FindDevicePath() { return FindByGuid(GuidP22WinUsb) ?? FindByGuid(GuidUsbDevice); }

        private static string FindByGuid(Guid guid)
        {
            IntPtr hDevInfo = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) return null;
            try
            {
                var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (int idx = 0; SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, idx, ref ifaceData); idx++)
                {
                    int reqSize;
                    SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, IntPtr.Zero, 0, out reqSize, IntPtr.Zero);
                    if (reqSize <= 0) continue;
                    IntPtr detailBuf = Marshal.AllocHGlobal(reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, detailBuf, reqSize, out reqSize, IntPtr.Zero))
                        {
                            string devPath = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            if (devPath != null &&
                                devPath.IndexOf("vid_0db0", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                devPath.IndexOf("pid_037f", StringComparison.OrdinalIgnoreCase) >= 0)
                                return devPath;
                        }
                    }
                    finally { Marshal.FreeHGlobal(detailBuf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
            return null;
        }

        public bool Connect()
        {
            Disconnect();
            LastError = "";
            string path = FindDevicePath();
            if (path == null) { LastError = "未找到 P22 水冷屏"; return false; }

            _deviceHandle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (_deviceHandle == null || _deviceHandle.IsInvalid)
            {
                LastError = "USB 被占用或无权限 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            if (!WinUsb_Initialize(_deviceHandle, out _winUsbHandle))
            {
                LastError = "WinUSB 初始化失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            USB_INTERFACE_DESCRIPTOR desc;
            if (!WinUsb_QueryInterfaceSettings(_winUsbHandle, 0, out desc))
            {
                LastError = "读取 USB 接口失败";
                Disconnect();
                return false;
            }
            for (byte i = 0; i < desc.bNumEndpoints; i++)
            {
                WINUSB_PIPE_INFORMATION pipe;
                if (WinUsb_QueryPipe(_winUsbHandle, 0, i, out pipe) && pipe.PipeType == 2)
                {
                    if ((pipe.PipeId & 0x80) != 0) BulkInPipe = pipe.PipeId;
                    else BulkOutPipe = pipe.PipeId;
                }
            }
            if (BulkOutPipe == 0) { LastError = "未找到 Bulk OUT 端点"; Disconnect(); return false; }

            uint timeoutMs = 2000;
            WinUsb_SetPipePolicy(_winUsbHandle, BulkOutPipe, 0x03, 4, ref timeoutMs);
            if (BulkInPipe != 0) WinUsb_SetPipePolicy(_winUsbHandle, BulkInPipe, 0x03, 4, ref timeoutMs);

            LastError = "OK";
            return true;
        }

        public bool SendFrame(byte[] jpgBytes, int jpgLen, int brightness, int sleepMode)
        {
            if (!IsConnected) { LastError = "设备未连接"; return false; }

            _lenBE[0] = (byte)((jpgLen >> 24) & 0xFF);
            _lenBE[1] = (byte)((jpgLen >> 16) & 0xFF);
            _lenBE[2] = (byte)((jpgLen >> 8) & 0xFF);
            _lenBE[3] = (byte)(jpgLen & 0xFF);
            ushort crc = ComputeModbusCrc16(_lenBE);

            int totalLen = 40 + jpgLen;
            if (_txBuf == null || _txBuf.Length < totalLen)
                _txBuf = new byte[Math.Max(totalLen, 131072)];

            _txBuf[0] = 0x5A;
            _txBuf[1] = 0xA5;
            _txBuf[2] = _lenBE[0];
            _txBuf[3] = _lenBE[1];
            _txBuf[4] = _lenBE[2];
            _txBuf[5] = _lenBE[3];
            _txBuf[6] = (byte)((crc >> 8) & 0xFF);
            _txBuf[7] = (byte)(crc & 0xFF);
            _txBuf[8] = (byte)(brightness & 0x7F);
            _txBuf[9] = 0;
            _txBuf[10] = (byte)(sleepMode & 0x01);
            Array.Clear(_txBuf, 11, 29);
            Buffer.BlockCopy(jpgBytes, 0, _txBuf, 40, jpgLen);

            uint written;
            if (!WinUsb_WritePipe(_winUsbHandle, BulkOutPipe, _txBuf, (uint)totalLen, out written, IntPtr.Zero))
            {
                LastError = "USB 发送失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            _lastTotalLen = totalLen;
            LastError = "OK";
            return true;
        }

        // Ultra-fast keep-alive heartbeat: re-sends cached USB packet without re-rendering or re-encoding JPEG
        public bool ResendLastFrame()
        {
            if (!CanResendLastFrame) return false;
            uint written;
            if (!WinUsb_WritePipe(_winUsbHandle, BulkOutPipe, _txBuf, (uint)_lastTotalLen, out written, IntPtr.Zero))
            {
                LastError = "USB 心跳发送失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            LastError = "OK";
            return true;
        }

        private static ushort ComputeModbusCrc16(byte[] data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
            return crc;
        }

        public void Disconnect()
        {
            _lastTotalLen = 0;
            if (_winUsbHandle != IntPtr.Zero) { try { WinUsb_Free(_winUsbHandle); } catch { } _winUsbHandle = IntPtr.Zero; }
            if (_deviceHandle != null) { try { _deviceHandle.Dispose(); } catch { } _deviceHandle = null; }
            BulkOutPipe = 0; BulkInPipe = 0;
        }

        public void Dispose() { Disconnect(); }
    }

    // ==================== FRAME RENDERER (IMAGE + GIF + MP4 VIDEO) ====================

    sealed class FrameRenderer : IDisposable
    {
        public const int Size = 540;
        private AppConfig _cfg;
        private Image _bgImage;
        private MemoryStream _bgStream;
        private VideoBackgroundPlayer _videoPlayer;
        private bool _isAnimatedGif;
        private int _gifFrameCount;
        private int _gifFrameIndex;
        private string _loadedBgPath = "";
        private readonly ImageCodecInfo _jpegCodec;

        // Cached reusable GDI & encoding resources (zero per-frame handle/memory leaks!)
        private Bitmap _canvas;
        private Bitmap _staticBase;
        private string _staticBaseKey = "";
        private readonly MemoryStream _jpegStream = new MemoryStream(65536);
        private EncoderParameters _jpegParams;
        private EncoderParameter _jpegQualityParam;
        private int _cachedQuality = -1;

        private string _cachedFontFamily = "";
        private bool _cachedShowSeconds;
        private Font _dateFont, _timeFont, _lblFont, _valFont, _unitFont;

        public bool IsAnimatedMedia { get { return _isAnimatedGif || (_videoPlayer != null && _videoPlayer.IsLoaded); } }
        public bool IsVideo { get { return _videoPlayer != null && _videoPlayer.IsLoaded; } }

        public FrameRenderer(AppConfig cfg)
        {
            _cfg = cfg;
            _jpegCodec = GetJpegCodec();
            _canvas = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
            ReloadBackground();
            EnsureFonts();
        }

        public void UpdateConfig(AppConfig cfg)
        {
            _cfg = cfg;
            ReloadBackground();
            EnsureFonts();
            InvalidateStaticBase();
        }

        private void InvalidateStaticBase()
        {
            if (_staticBase != null) { _staticBase.Dispose(); _staticBase = null; }
            _staticBaseKey = "";
        }

        private void EnsureFonts()
        {
            if (_timeFont != null && _cachedFontFamily == _cfg.FontFamily && _cachedShowSeconds == _cfg.ShowSeconds)
                return;

            DisposeFonts();
            _cachedFontFamily = _cfg.FontFamily;
            _cachedShowSeconds = _cfg.ShowSeconds;
            _dateFont = CreateFont("Microsoft YaHei UI", 24f, FontStyle.Bold);
            _timeFont = CreateFont(_cfg.FontFamily, _cfg.ShowSeconds ? 84f : 114f, FontStyle.Bold);
            _lblFont = CreateFont(_cfg.FontFamily, 26f, FontStyle.Bold);
            _valFont = CreateFont(_cfg.FontFamily, 64f, FontStyle.Bold);
            _unitFont = CreateFont(_cfg.FontFamily, 24f, FontStyle.Bold);
        }

        private void DisposeFonts()
        {
            if (_dateFont != null) { _dateFont.Dispose(); _dateFont = null; }
            if (_timeFont != null) { _timeFont.Dispose(); _timeFont = null; }
            if (_lblFont != null) { _lblFont.Dispose(); _lblFont = null; }
            if (_valFont != null) { _valFont.Dispose(); _valFont = null; }
            if (_unitFont != null) { _unitFont.Dispose(); _unitFont = null; }
        }

        public void ReloadBackground()
        {
            string target = _cfg.BackgroundImage ?? "";
            if (target == _loadedBgPath) return;

            if (_bgImage != null) { _bgImage.Dispose(); _bgImage = null; }
            if (_bgStream != null) { _bgStream.Dispose(); _bgStream = null; }
            if (_videoPlayer != null) { _videoPlayer.Close(); }
            InvalidateStaticBase();

            _isAnimatedGif = false;
            _gifFrameCount = 0;
            _gifFrameIndex = 0;
            _loadedBgPath = target;

            if (string.IsNullOrEmpty(target) || !File.Exists(target)) return;

            if (VideoBackgroundPlayer.IsVideoFile(target))
            {
                if (_videoPlayer == null) _videoPlayer = new VideoBackgroundPlayer();
                _videoPlayer.Open(target);
                return;
            }

            try
            {
                byte[] raw = File.ReadAllBytes(target);
                _bgStream = new MemoryStream(raw);
                _bgImage = Image.FromStream(_bgStream);
                try
                {
                    var dim = new FrameDimension(_bgImage.FrameDimensionsList[0]);
                    _gifFrameCount = _bgImage.GetFrameCount(dim);
                    _isAnimatedGif = _gifFrameCount > 1;
                }
                catch { _isAnimatedGif = false; }
            }
            catch
            {
                if (_bgImage != null) { _bgImage.Dispose(); _bgImage = null; }
                if (_bgStream != null) { _bgStream.Dispose(); _bgStream = null; }
            }
        }

        // Renders into internal reusable canvas (zero 875KB Bitmap allocation per frame!)
        public Bitmap RenderIntoCanvas(DateTime now, double? cpuTemp, double? gpuTemp, bool applyRotation)
        {
            EnsureFonts();
            using (var g = Graphics.FromImage(_canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (!IsAnimatedMedia)
                {
                    EnsureStaticBase();
                    g.DrawImageUnscaled(_staticBase, 0, 0);
                }
                else
                {
                    DrawBackground(g);
                    if (_cfg.ShowRing) DrawOuterRing(g);
                    DrawDivider(g);
                }

                DrawDateAndTime(g, now);
                DrawTemperatures(g, cpuTemp, gpuTemp);
            }

            if (applyRotation) ApplyRotation(_canvas, _cfg.Rotation);
            return _canvas;
        }

        public Bitmap RenderBitmap(DateTime now, double? cpuTemp, double? gpuTemp, bool applyRotation)
        {
            return new Bitmap(RenderIntoCanvas(now, cpuTemp, gpuTemp, applyRotation));
        }

        private void EnsureStaticBase()
        {
            string key = (_loadedBgPath ?? "") + "|" + _cfg.BackgroundDim.ToString("0.00") + "|" +
                         _cfg.ShowRing + "|" + _cfg.CpuLabelColor + "|" + _cfg.GpuLabelColor;
            if (_staticBase != null && _staticBaseKey == key) return;

            if (_staticBase != null) _staticBase.Dispose();
            _staticBase = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(_staticBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                DrawBackground(g);
                if (_cfg.ShowRing) DrawOuterRing(g);
                DrawDivider(g);
            }
            _staticBaseKey = key;
        }

        public byte[] EncodeJpegToBuffer(Bitmap bmp, out int length)
        {
            _jpegStream.Position = 0;
            _jpegStream.SetLength(0);

            if (_jpegCodec != null)
            {
                if (_jpegParams == null || _cachedQuality != _cfg.JpegQuality)
                {
                    if (_jpegParams != null) _jpegParams.Dispose();
                    if (_jpegQualityParam != null) _jpegQualityParam.Dispose();
                    _jpegParams = new EncoderParameters(1);
                    _jpegQualityParam = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)_cfg.JpegQuality);
                    _jpegParams.Param[0] = _jpegQualityParam;
                    _cachedQuality = _cfg.JpegQuality;
                }
                bmp.Save(_jpegStream, _jpegCodec, _jpegParams);
            }
            else bmp.Save(_jpegStream, ImageFormat.Jpeg);

            length = (int)_jpegStream.Length;
            return _jpegStream.GetBuffer();
        }

        private void DrawBackground(Graphics g)
        {
            Image frameSrc = null;

            if (_videoPlayer != null && _videoPlayer.IsLoaded)
            {
                frameSrc = _videoPlayer.ReadNextFrame();
            }
            else if (_bgImage != null)
            {
                if (_isAnimatedGif && _gifFrameCount > 1)
                {
                    try
                    {
                        var dim = new FrameDimension(_bgImage.FrameDimensionsList[0]);
                        _bgImage.SelectActiveFrame(dim, _gifFrameIndex % _gifFrameCount);
                        _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrameCount;
                    }
                    catch { }
                }
                frameSrc = _bgImage;
            }

            if (frameSrc != null)
            {
                float iw = frameSrc.Width, ih = frameSrc.Height;
                float scale = Math.Max(Size / iw, Size / ih);
                float dw = iw * scale, dh = ih * scale;
                g.DrawImage(frameSrc, (Size - dw) * 0.5f, (Size - dh) * 0.5f, dw, dh);

                if (_cfg.BackgroundDim > 0.01f)
                {
                    int alpha = (int)(_cfg.BackgroundDim * 255);
                    using (var dimBrush = new SolidBrush(Color.FromArgb(alpha, 8, 8, 8)))
                        g.FillRectangle(dimBrush, 0, 0, Size, Size);
                }
                return;
            }

            // Minimalist matte-carbon monochrome radial gradient
            g.Clear(Color.FromArgb(8, 8, 8));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(-30, -30, Size + 60, Size + 60);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterPoint = new PointF(Size * 0.5f, Size * 0.36f);
                    pgb.CenterColor = Color.FromArgb(28, 28, 30);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(6, 6, 7) };
                    g.FillRectangle(pgb, 0, 0, Size, Size);
                }
            }
        }

        private void DrawOuterRing(Graphics g)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));

            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Size, Size), Color.FromArgb(45, cpuCol), Color.FromArgb(45, gpuCol), 45f))
            using (var glowPen = new Pen(brush, 8f))
                g.DrawEllipse(glowPen, 16, 16, Size - 32, Size - 32);

            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Size, Size), Color.FromArgb(180, cpuCol), Color.FromArgb(140, gpuCol), 45f))
            using (var pen = new Pen(brush, 2.5f))
                g.DrawEllipse(pen, 16, 16, Size - 32, Size - 32);
        }

        private void DrawDateAndTime(Graphics g, DateTime now)
        {
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color dateCol = AppConfig.ParseColor(_cfg.DateColor, Color.FromArgb(156, 163, 175));

            if (_cfg.ShowDate)
            {
                string[] weekdays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
                string dateText = string.Format("{0:MM/dd}  {1}", now, weekdays[(int)now.DayOfWeek]);
                using (var shadowBrush = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                using (var dateBrush = new SolidBrush(dateCol))
                {
                    g.DrawString(dateText, _dateFont, shadowBrush, new RectangleF(0, 74, Size, 38), UiUtil.SfCenter);
                    g.DrawString(dateText, _dateFont, dateBrush, new RectangleF(0, 72, Size, 38), UiUtil.SfCenter);
                }
            }

            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            float timeY = _cfg.ShowDate ? 122f : 98f;

            using (var shadowBrush = new SolidBrush(Color.FromArgb(185, 0, 0, 0)))
            using (var timeBrush = new SolidBrush(timeCol))
            {
                g.DrawString(timeText, _timeFont, shadowBrush, new RectangleF(3, timeY + 3, Size, 138f), UiUtil.SfCenter);
                g.DrawString(timeText, _timeFont, timeBrush, new RectangleF(0, timeY, Size, 138f), UiUtil.SfCenter);
            }
        }

        private void DrawDivider(Graphics g)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));

            int y = 272, x1 = 76, x2 = Size - 76;
            using (var brush = new LinearGradientBrush(new Point(x1, y), new Point(x2, y), Color.Transparent, Color.Transparent))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Positions = new float[] { 0f, 0.25f, 0.75f, 1f },
                    Colors = new Color[] { Color.FromArgb(0, cpuCol), Color.FromArgb(130, cpuCol), Color.FromArgb(130, gpuCol), Color.FromArgb(0, gpuCol) }
                };
                using (var pen = new Pen(brush, 2f)) g.DrawLine(pen, x1, y, x2, y);
            }

            using (var vBrush = new LinearGradientBrush(new Point(Size / 2, 292), new Point(Size / 2, 442),
                Color.FromArgb(80, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
            using (var vPen = new Pen(vBrush, 1.5f))
                g.DrawLine(vPen, Size / 2, 294, Size / 2, 436);
        }

        private void DrawTemperatures(Graphics g, double? cpuTemp, double? gpuTemp)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));
            DrawTempColumn(g, 166f, "CPU", cpuTemp, cpuCol);
            DrawTempColumn(g, 374f, "GPU", gpuTemp, gpuCol);
        }

        private void DrawTempColumn(Graphics g, float centerX, string label, double? temp, Color accent)
        {
            using (var shadowBrush = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            using (var lblBrush = new SolidBrush(accent))
            {
                g.DrawString(label, _lblFont, shadowBrush, new RectangleF(centerX - 88, 294, 180, 34), UiUtil.SfCenter);
                g.DrawString(label, _lblFont, lblBrush, new RectangleF(centerX - 90, 292, 180, 34), UiUtil.SfCenter);
            }

            string valStr = temp.HasValue ? Math.Round(temp.Value).ToString("0") : "--";
            Color valColor = ResolveTempColor(temp);

            using (var shadowBrush = new SolidBrush(Color.FromArgb(185, 0, 0, 0)))
            using (var valBrush = new SolidBrush(valColor))
            using (var unitBrush = new SolidBrush(Color.FromArgb(205, valColor)))
            {
                SizeF valSz = g.MeasureString(valStr, _valFont, 200, StringFormat.GenericTypographic);
                SizeF unitSz = g.MeasureString("°C", _unitFont, 80, StringFormat.GenericTypographic);
                float totalW = valSz.Width + unitSz.Width - 2f;
                float startX = centerX - totalW * 0.5f;
                float valY = 334f;

                g.DrawString(valStr, _valFont, shadowBrush, startX + 2, valY + 2, StringFormat.GenericTypographic);
                g.DrawString(valStr, _valFont, valBrush, startX, valY, StringFormat.GenericTypographic);

                float unitX = startX + valSz.Width - 1f, unitY = valY + 10f;
                g.DrawString("°C", _unitFont, shadowBrush, unitX + 2, unitY + 2, StringFormat.GenericTypographic);
                g.DrawString("°C", _unitFont, unitBrush, unitX, unitY, StringFormat.GenericTypographic);
            }

            if (_cfg.ShowTempBars)
            {
                float barW = 122f, barH = 7f, barX = centerX - barW * 0.5f, barY = 418f;
                using (var bgPath = UiUtil.RoundedRect(barX, barY, barW, barH, 3.5f))
                using (var bgBrush = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
                    g.FillPath(bgBrush, bgPath);

                if (temp.HasValue)
                {
                    float ratio = (float)((temp.Value - 25.0) / 65.0);
                    if (ratio < 0.08f) ratio = 0.08f;
                    if (ratio > 1.0f) ratio = 1.0f;
                    float fillW = Math.Max(8f, barW * ratio);

                    using (var fillPath = UiUtil.RoundedRect(barX, barY, fillW, barH, 3.5f))
                    using (var grad = new LinearGradientBrush(new PointF(barX, barY), new PointF(barX + barW, barY), Color.White, Color.Red))
                    {
                        grad.InterpolationColors = new ColorBlend
                        {
                            Positions = new float[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f },
                            Colors = new Color[]
                            {
                                Color.FromArgb(248, 248, 250), // <=35C Pure White
                                Color.FromArgb(186, 230, 253), // ~45C Soft Ice
                                Color.FromArgb(253, 224, 71),  // ~58C Warm Gold
                                Color.FromArgb(251, 146, 60),  // ~72C Vivid Orange
                                Color.FromArgb(239, 68, 68)    // >=85C Crimson Red
                            }
                        };
                        g.FillPath(grad, fillPath);
                    }
                }
            }
        }

        private Color ResolveTempColor(double? temp)
        {
            if (!_cfg.DynamicTempColor || !temp.HasValue) return Color.White;
            if (temp.Value >= 75.0) return Color.FromArgb(248, 113, 113);
            if (temp.Value >= 60.0) return Color.FromArgb(251, 191, 36);
            return Color.White;
        }

        private static Font CreateFont(string family, float emSize, FontStyle style)
        {
            try { return new Font(family, emSize, style, GraphicsUnit.Pixel); }
            catch { return new Font("Segoe UI", emSize, style, GraphicsUnit.Pixel); }
        }

        private static void ApplyRotation(Bitmap bmp, int rot)
        {
            switch (rot)
            {
                case 1: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 2: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 3: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.MimeType == "image/jpeg") return c;
            return null;
        }

        public void Dispose()
        {
            DisposeFonts();
            InvalidateStaticBase();
            if (_canvas != null) { _canvas.Dispose(); _canvas = null; }
            if (_bgImage != null) { _bgImage.Dispose(); _bgImage = null; }
            if (_bgStream != null) { _bgStream.Dispose(); _bgStream = null; }
            if (_videoPlayer != null) { _videoPlayer.Dispose(); _videoPlayer = null; }
            if (_jpegParams != null) { _jpegParams.Dispose(); _jpegParams = null; }
            if (_jpegQualityParam != null) { _jpegQualityParam.Dispose(); _jpegQualityParam = null; }
            _jpegStream.Dispose();
        }
    }

    // ==================== CUSTOM MONOCHROME UI CONTROLS ====================

    static class UiUtil
    {
        public static readonly StringFormat SfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        public static readonly StringFormat SfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        public static readonly StringFormat SfNearEllipsis = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        public static readonly StringFormat SfCenterEllipsis = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        public static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = Math.Min(r * 2f, Math.Min(w, h));
            if (d <= 0.5f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    sealed class RoundedCard : Panel
    {
        public Color FillColor = Color.FromArgb(22, 22, 24);
        public Color BorderColor = Color.FromArgb(40, 40, 44);
        public int Radius = 12;

        public RoundedCard()
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(12, 12, 13);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Color.FromArgb(12, 12, 13)))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    sealed class MonoButton : Control
    {
        public Color NormalBg = Color.FromArgb(36, 36, 40);
        public Color HoverBg = Color.FromArgb(50, 50, 56);
        public Color BorderColor = Color.FromArgb(56, 56, 62);
        public Color TextColor = Color.FromArgb(244, 244, 245);
        public int Radius = 8;
        private bool _hover, _down;

        public MonoButton() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Color bg = (_down || _hover) ? HoverBg : NormalBg;
            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(BorderColor, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            using (var brush = new SolidBrush(TextColor))
            {
                g.DrawString(Text, Font, brush, new RectangleF(0, 0, Width, Height), UiUtil.SfCenter);
            }
        }
    }

    sealed class MonoSlider : Control
    {
        private int _min = 0, _max = 100, _value = 50;
        private bool _dragging;
        public event EventHandler ValueChanged;

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int Value
        {
            get { return _value; }
            set { int v = value < _min ? _min : (value > _max ? _max : value); if (v != _value) { _value = v; Invalidate(); } }
        }

        public MonoSlider() { DoubleBuffered = true; Cursor = Cursors.Hand; Height = 24; }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) UpdateFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; base.OnMouseUp(e); }

        private void UpdateFromX(int x)
        {
            float pad = 8f, trackW = Math.Max(1f, Width - pad * 2);
            float ratio = Math.Max(0f, Math.Min(1f, (x - pad) / trackW));
            int v = _min + (int)Math.Round(ratio * (_max - _min));
            if (v != _value) { _value = v; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pad = 8f, trackH = 4f, trackY = (Height - trackH) * 0.5f, trackW = Width - pad * 2;
            float ratio = _max > _min ? (float)(_value - _min) / (_max - _min) : 0f;
            float fillW = trackW * ratio;

            using (var bgPath = UiUtil.RoundedRect(pad, trackY, trackW, trackH, 2f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(46, 46, 52))) g.FillPath(bgBrush, bgPath);
            if (fillW > 1f)
            {
                using (var fgPath = UiUtil.RoundedRect(pad, trackY, fillW, trackH, 2f))
                using (var fgBrush = new SolidBrush(Color.FromArgb(244, 244, 245))) g.FillPath(fgBrush, fgPath);
            }
            float thumbD = 14f, thumbX = pad + fillW - thumbD * 0.5f, thumbY = (Height - thumbD) * 0.5f;
            using (var shadow = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillEllipse(shadow, thumbX, thumbY + 1f, thumbD, thumbD);
            using (var thumbBrush = new SolidBrush(Color.FromArgb(250, 250, 250))) g.FillEllipse(thumbBrush, thumbX, thumbY, thumbD, thumbD);
        }
    }

    sealed class MonoSegmented : Control
    {
        private string[] _items = new string[0];
        private int _selectedIndex = 0, _hoverIndex = -1;
        public event EventHandler SelectedIndexChanged;

        public string[] Items { get { return _items; } set { _items = value ?? new string[0]; Invalidate(); } }
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set { if (value >= 0 && value < _items.Length && value != _selectedIndex) { _selectedIndex = value; Invalidate(); } }
        }

        public MonoSegmented() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.5f); Height = 30; }
        protected override void OnMouseMove(MouseEventArgs e) { int idx = HitTest(e.X); if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int idx = HitTest(e.X);
                if (idx >= 0 && idx < _items.Length && idx != _selectedIndex)
                {
                    _selectedIndex = idx;
                    Invalidate();
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
            base.OnMouseDown(e);
        }

        private int HitTest(int x)
        {
            if (_items.Length == 0) return -1;
            int idx = (int)((float)x / Width * _items.Length);
            return idx < 0 ? 0 : (idx >= _items.Length ? _items.Length - 1 : idx);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var outer = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 8f))
            using (var bg = new SolidBrush(Color.FromArgb(30, 30, 34)))
            using (var pen = new Pen(Color.FromArgb(48, 48, 54), 1f)) { g.FillPath(bg, outer); g.DrawPath(pen, outer); }

            if (_items.Length == 0) return;
            float segW = (Width - 6f) / _items.Length;

            for (int i = 0; i < _items.Length; i++)
            {
                var rect = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
                bool sel = (i == _selectedIndex);
                if (sel)
                {
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 6f))
                    using (var fill = new SolidBrush(Color.FromArgb(244, 244, 245))) g.FillPath(fill, sp);
                }
                else if (i == _hoverIndex)
                {
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 6f))
                    using (var fill = new SolidBrush(Color.FromArgb(42, 42, 46))) g.FillPath(fill, sp);
                }
                Color tc = sel ? Color.FromArgb(14, 14, 16) : Color.FromArgb(168, 168, 178);
                using (var f = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var b = new SolidBrush(tc)) g.DrawString(_items[i], f, b, rect, UiUtil.SfCenter);
            }
        }
    }

    sealed class MonoToggle : Control
    {
        private bool _checked;
        public event EventHandler CheckedChanged;
        public bool Checked { get { return _checked; } set { if (_checked != value) { _checked = value; Invalidate(); } } }

        public MonoToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); Height = 26; }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _checked = !_checked; Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float pw = 36f, ph = 20f, py = (Height - ph) * 0.5f;
            using (var pill = UiUtil.RoundedRect(0, py, pw, ph, ph * 0.5f))
            using (var fill = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(46, 46, 52))) g.FillPath(fill, pill);

            float knobD = 14f, knobX = _checked ? (pw - knobD - 3f) : 3f, knobY = py + 3f;
            using (var knob = new SolidBrush(_checked ? Color.FromArgb(16, 16, 18) : Color.FromArgb(150, 150, 158))) g.FillEllipse(knob, knobX, knobY, knobD, knobD);

            using (var brush = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(156, 156, 166)))
            {
                g.DrawString(Text, Font, brush, new RectangleF(pw + 10f, 0, Width - pw - 10f, Height), UiUtil.SfNear);
            }
        }
    }

    sealed class ColorChip : Control
    {
        public Color SwatchColor = Color.White;
        private bool _hover;
        public ColorChip() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.5f); Size = new Size(110, 30); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 7f))
            using (var fill = new SolidBrush(_hover ? Color.FromArgb(44, 44, 50) : Color.FromArgb(30, 30, 34)))
            using (var pen = new Pen(Color.FromArgb(54, 54, 60), 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }

            using (var sw = new SolidBrush(SwatchColor))
            using (var rim = new Pen(Color.FromArgb(90, 255, 255, 255), 1f)) { g.FillEllipse(sw, 9, 7, 16, 16); g.DrawEllipse(rim, 9, 7, 16, 16); }

            using (var tb = new SolidBrush(Color.FromArgb(228, 228, 231)))
            {
                g.DrawString(Text, Font, tb, new RectangleF(32, 0, Width - 36, Height), UiUtil.SfNear);
            }
        }
    }

    sealed class MonoMenuRenderer : ToolStripProfessionalRenderer
    {
        public MonoMenuRenderer() : base(new MonoColorTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color.FromArgb(244, 244, 245);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var rect = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            using (var p = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 5f))
            using (var b = new SolidBrush(e.Item.Selected ? Color.FromArgb(52, 52, 58) : Color.FromArgb(24, 24, 27)))
                e.Graphics.FillPath(b, p);
        }
    }

    sealed class MonoColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(24, 24, 27); } }
        public override Color MenuBorder { get { return Color.FromArgb(56, 56, 62); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(24, 24, 27); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(24, 24, 27); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(24, 24, 27); } }
    }

    sealed class MonoDropdown : Control
    {
        private string[] _items = new string[0];
        private string _selected = "";
        private bool _hover;
        private readonly ContextMenuStrip _menu;
        public event EventHandler SelectedChanged;

        public string SelectedItem { get { return _selected; } set { _selected = value ?? ""; Invalidate(); } }

        public MonoDropdown()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.8f);
            Height = 28;
            _menu = new ContextMenuStrip
            {
                Renderer = new MonoMenuRenderer(),
                ShowImageMargin = false,
                BackColor = Color.FromArgb(24, 24, 27),
                ForeColor = Color.FromArgb(244, 244, 245),
                Font = new Font("Microsoft YaHei UI", 9f)
            };
        }

        public void SetItems(string[] items)
        {
            _items = items ?? new string[0];
            _menu.Items.Clear();
            foreach (var it in _items)
            {
                string val = it;
                var mi = new ToolStripMenuItem(val);
                mi.Click += (s, e) =>
                {
                    _selected = val;
                    Invalidate();
                    if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
                };
                _menu.Items.Add(mi);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _menu.Items.Count > 0)
            {
                _menu.MinimumSize = new Size(Width, 0);
                _menu.Show(this, new Point(0, Height + 2));
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, 7f))
            using (var fill = new SolidBrush(_hover ? Color.FromArgb(42, 42, 48) : Color.FromArgb(30, 30, 34)))
            using (var pen = new Pen(Color.FromArgb(54, 54, 60), 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }

            using (var b = new SolidBrush(Color.FromArgb(244, 244, 245)))
            {
                g.DrawString(_selected, Font, b, new RectangleF(10, 0, Width - 30, Height), UiUtil.SfNearEllipsis);
            }

            int cx = Width - 15, cy = Height / 2 - 2;
            using (var pen = new Pen(Color.FromArgb(161, 161, 170), 1.6f))
            {
                g.DrawLine(pen, cx - 4, cy, cx, cy + 4);
                g.DrawLine(pen, cx, cy + 4, cx + 4, cy);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _menu.Dispose(); base.Dispose(disposing); }
    }

    sealed class PresetNameDialog : Form
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        private readonly TextBox _txt;
        public string PresetName { get { return _txt.Text.Trim(); } }

        public PresetNameDialog(string initialName)
        {
            Text = "保存显示与背景方案";
            ClientSize = new Size(360, 148);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(18, 18, 20);
            ForeColor = Color.FromArgb(244, 244, 245);
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label
            {
                Text = "输入方案名称（将保存当前全部显示样式、亮度与背景）：",
                ForeColor = Color.FromArgb(161, 161, 170),
                Location = new Point(20, 18),
                Size = new Size(320, 22)
            });

            _txt = new TextBox
            {
                Text = initialName ?? "",
                Location = new Point(20, 48),
                Size = new Size(320, 28),
                BackColor = Color.FromArgb(30, 30, 34),
                ForeColor = Color.FromArgb(244, 244, 245),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 10f)
            };
            Controls.Add(_txt);

            var btnOk = new MonoButton
            {
                Text = "保存",
                Location = new Point(176, 96),
                Size = new Size(78, 32),
                NormalBg = Color.FromArgb(244, 244, 245),
                HoverBg = Color.FromArgb(218, 218, 224),
                BorderColor = Color.FromArgb(244, 244, 245),
                TextColor = Color.FromArgb(14, 14, 16),
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                BackColor = BackColor
            };
            btnOk.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(btnOk);

            var btnCancel = new MonoButton
            {
                Text = "取消",
                Location = new Point(262, 96),
                Size = new Size(78, 32),
                BackColor = BackColor
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnCancel);

            _txt.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); }
                else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }
    }

    sealed class PresetTileItem : IDisposable
    {
        public string Name;
        public Bitmap Thumb;
        public void Dispose() { if (Thumb != null) { Thumb.Dispose(); Thumb = null; } }
    }

    sealed class PresetGalleryControl : Control
    {
        private readonly List<PresetTileItem> _items = new List<PresetTileItem>();
        private string _selectedName = "";
        private int _scrollIndex = 0;
        private int _hoverIndex = -1; // >= 0 item index; -2 = add tile; -3 = left arrow; -4 = right arrow
        private bool _hoverDelete;

        public event Action<string> PresetSelected;
        public event Action<string> PresetDeleteRequested;
        public event Action AddPresetRequested;

        private const int ArrowW = 28;
        private const int TileW = 84;
        private const int ThumbSize = 72;
        private const int Gap = 14;

        public PresetGalleryControl()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8f);
            BackColor = Color.FromArgb(22, 22, 24);
        }

        public string SelectedName
        {
            get { return _selectedName; }
            set { _selectedName = value ?? ""; Invalidate(); }
        }

        public void SetItems(List<PresetTileItem> items, string selectedName)
        {
            foreach (var old in _items) old.Dispose();
            _items.Clear();
            if (items != null) _items.AddRange(items);
            _selectedName = selectedName ?? "";
            ClampScroll();
            Invalidate();
        }

        private int VisibleSlots()
        {
            int avail = Math.Max(TileW, Width - ArrowW * 2 - 12);
            return Math.Max(1, (avail + Gap) / (TileW + Gap));
        }

        private int TotalTiles() { return _items.Count + 1; } // +1 for '+' add tile

        private void ClampScroll()
        {
            int maxScroll = Math.Max(0, TotalTiles() - VisibleSlots());
            if (_scrollIndex > maxScroll) _scrollIndex = maxScroll;
            if (_scrollIndex < 0) _scrollIndex = 0;
        }

        private Rectangle GetLeftArrowRect() { return new Rectangle(0, 6, ArrowW, ThumbSize); }
        private Rectangle GetRightArrowRect() { return new Rectangle(Width - ArrowW, 6, ArrowW, ThumbSize); }

        private Rectangle GetTileRect(int slotIdx)
        {
            int x = ArrowW + 6 + slotIdx * (TileW + Gap);
            return new Rectangle(x, 2, TileW, Height - 4);
        }

        private Rectangle GetThumbRect(Rectangle tileRect)
        {
            int tx = tileRect.X + (tileRect.Width - ThumbSize) / 2;
            return new Rectangle(tx, tileRect.Y + 4, ThumbSize, ThumbSize);
        }

        private Rectangle GetDeleteRect(Rectangle thumbRect)
        {
            return new Rectangle(thumbRect.Right - 17, thumbRect.Top + 3, 14, 14);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int delta = e.Delta > 0 ? -1 : 1;
            _scrollIndex += delta;
            ClampScroll();
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int newHover = -1;
            bool newDel = false;

            if (GetLeftArrowRect().Contains(e.Location)) newHover = -3;
            else if (GetRightArrowRect().Contains(e.Location)) newHover = -4;
            else
            {
                int vis = VisibleSlots();
                for (int s = 0; s < vis; s++)
                {
                    int idx = _scrollIndex + s;
                    if (idx >= TotalTiles()) break;
                    var tr = GetTileRect(s);
                    if (tr.Contains(e.Location))
                    {
                        if (idx == _items.Count) newHover = -2;
                        else
                        {
                            newHover = idx;
                            newDel = GetDeleteRect(GetThumbRect(tr)).Contains(e.Location);
                        }
                        break;
                    }
                }
            }

            if (newHover != _hoverIndex || newDel != _hoverDelete)
            {
                _hoverIndex = newHover;
                _hoverDelete = newDel;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIndex = -1;
            _hoverDelete = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }

            if (GetLeftArrowRect().Contains(e.Location))
            {
                _scrollIndex--;
                ClampScroll();
                Invalidate();
                return;
            }
            if (GetRightArrowRect().Contains(e.Location))
            {
                _scrollIndex++;
                ClampScroll();
                Invalidate();
                return;
            }

            int vis = VisibleSlots();
            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                if (!tr.Contains(e.Location)) continue;

                if (idx == _items.Count)
                {
                    if (AddPresetRequested != null) AddPresetRequested();
                    return;
                }

                var delRect = GetDeleteRect(GetThumbRect(tr));
                if (delRect.Contains(e.Location))
                {
                    if (PresetDeleteRequested != null) PresetDeleteRequested(_items[idx].Name);
                    return;
                }

                _selectedName = _items[idx].Name;
                Invalidate();
                if (PresetSelected != null) PresetSelected(_selectedName);
                return;
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool canLeft = _scrollIndex > 0;
            bool canRight = _scrollIndex + VisibleSlots() < TotalTiles();
            DrawArrow(g, GetLeftArrowRect(), true, canLeft, _hoverIndex == -3);
            DrawArrow(g, GetRightArrowRect(), false, canRight, _hoverIndex == -4);

            int vis = VisibleSlots();

            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                var thumbR = GetThumbRect(tr);
                var labelR = new RectangleF(tr.X - 4, thumbR.Bottom + 3, tr.Width + 8, 17);

                if (idx == _items.Count)
                {
                    // '+' Add new preset tile
                    bool hov = (_hoverIndex == -2);
                    using (var p = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, 9f))
                    using (var fill = new SolidBrush(hov ? Color.FromArgb(40, 40, 46) : Color.FromArgb(28, 28, 32)))
                    using (var pen = new Pen(hov ? Color.FromArgb(161, 161, 170) : Color.FromArgb(64, 64, 72), 1.2f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.FillPath(fill, p);
                        g.DrawPath(pen, p);
                    }
                    int cx = thumbR.X + thumbR.Width / 2, cy = thumbR.Y + thumbR.Height / 2;
                    using (var plusPen = new Pen(hov ? Color.FromArgb(244, 244, 245) : Color.FromArgb(150, 150, 160), 2f))
                    {
                        g.DrawLine(plusPen, cx - 9, cy, cx + 9, cy);
                        g.DrawLine(plusPen, cx, cy - 9, cx, cy + 9);
                    }
                    using (var tb = new SolidBrush(hov ? Color.FromArgb(228, 228, 231) : Color.FromArgb(130, 130, 140)))
                        g.DrawString("保存方案", Font, tb, labelR, UiUtil.SfCenterEllipsis);
                    continue;
                }

                var item = _items[idx];
                bool sel = item.Name.Equals(_selectedName, StringComparison.OrdinalIgnoreCase);
                bool hovered = (_hoverIndex == idx);

                // Thumbnail clipped to rounded square
                GraphicsState st = g.Save();
                using (var clip = UiUtil.RoundedRect(thumbR.X, thumbR.Y, thumbR.Width, thumbR.Height, 9f))
                {
                    g.SetClip(clip);
                    if (item.Thumb != null)
                        g.DrawImage(item.Thumb, thumbR);
                    else
                        g.FillRectangle(Brushes.Black, thumbR);
                }
                g.Restore(st);

                // Selection / hover border
                Color borderCol = sel ? Color.FromArgb(244, 244, 245) : (hovered ? Color.FromArgb(130, 130, 140) : Color.FromArgb(52, 52, 58));
                float borderW = sel ? 2.2f : 1.1f;
                using (var bp = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, 9f))
                using (var bpen = new Pen(borderCol, borderW))
                    g.DrawPath(bpen, bp);

                // Hover delete badge ('x') in top-right corner
                if (hovered)
                {
                    var dr = GetDeleteRect(thumbR);
                    using (var db = new SolidBrush(_hoverDelete ? Color.FromArgb(220, 239, 68, 68) : Color.FromArgb(190, 24, 24, 28)))
                        g.FillEllipse(db, dr);
                    using (var xp = new Pen(Color.FromArgb(244, 244, 245), 1.4f))
                    {
                        g.DrawLine(xp, dr.X + 4, dr.Y + 4, dr.Right - 4, dr.Bottom - 4);
                        g.DrawLine(xp, dr.Right - 4, dr.Y + 4, dr.X + 4, dr.Bottom - 4);
                    }
                }

                // Caption under thumbnail
                using (var lf = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var lb = new SolidBrush(sel ? Color.FromArgb(244, 244, 245) : Color.FromArgb(156, 156, 166)))
                    g.DrawString(item.Name, lf, lb, labelR, UiUtil.SfCenterEllipsis);
            }
        }

        private static void DrawArrow(Graphics g, Rectangle r, bool left, bool enabled, bool hover)
        {
            Color c = !enabled ? Color.FromArgb(55, 55, 62) : (hover ? Color.FromArgb(244, 244, 245) : Color.FromArgb(161, 161, 170));
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(c, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (left)
                {
                    g.DrawLine(pen, cx + 4, cy - 8, cx - 4, cy);
                    g.DrawLine(pen, cx - 4, cy, cx + 4, cy + 8);
                }
                else
                {
                    g.DrawLine(pen, cx - 4, cy - 8, cx + 4, cy);
                    g.DrawLine(pen, cx + 4, cy, cx - 4, cy + 8);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var it in _items) it.Dispose();
                _items.Clear();
            }
            base.Dispose(disposing);
        }
    }

    sealed class CircularPreviewControl : Control
    {
        private Bitmap _frame;
        private bool _screenOn = true;
        private int _brightness = 100;

        public CircularPreviewControl()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(22, 22, 24);
        }

        public void SetFrame(Bitmap bmp, bool screenOn, int brightness)
        {
            var old = _frame;
            _frame = bmp;
            _screenOn = screenOn;
            _brightness = brightness;
            if (old != null) old.Dispose();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            int pad = 16;
            int d = Math.Min(Width, Height) - pad * 2;
            int x = (Width - d) / 2, y = (Height - d) / 2;

            using (var housing = new LinearGradientBrush(new Rectangle(x - 13, y - 13, d + 26, d + 26),
                Color.FromArgb(56, 56, 62), Color.FromArgb(16, 16, 18), 135f))
                g.FillEllipse(housing, x - 13, y - 13, d + 26, d + 26);

            using (var rimPen = new Pen(Color.FromArgb(72, 72, 78), 1.5f))
                g.DrawEllipse(rimPen, x - 13, y - 13, d + 26, d + 26);

            using (var innerRim = new SolidBrush(Color.FromArgb(8, 8, 9)))
                g.FillEllipse(innerRim, x - 4, y - 4, d + 8, d + 8);

            GraphicsState state = g.Save();
            using (var clipPath = new GraphicsPath())
            {
                clipPath.AddEllipse(x, y, d, d);
                g.SetClip(clipPath);

                if (_screenOn && _frame != null && _brightness > 0)
                {
                    g.DrawImage(_frame, x, y, d, d);
                    if (_brightness < 100)
                    {
                        int dim = Math.Min(220, (int)((100 - _brightness) * 2.1f));
                        using (var dimBrush = new SolidBrush(Color.FromArgb(dim, 0, 0, 0)))
                            g.FillRectangle(dimBrush, x, y, d, d);
                    }
                }
                else
                {
                    g.FillRectangle(Brushes.Black, x, y, d, d);
                    using (var f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                    using (var b = new SolidBrush(Color.FromArgb(120, 161, 161, 170)))
                    {
                        g.DrawString("屏幕已关闭", f, b, new RectangleF(x, y, d, d), UiUtil.SfCenter);
                    }
                }
            }
            g.Restore(state);

            using (var glassPen = new Pen(Color.FromArgb(30, 255, 255, 255), 1.2f))
                g.DrawEllipse(glassPen, x, y, d, d);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _frame != null) { _frame.Dispose(); _frame = null; }
            base.Dispose(disposing);
        }
    }

    // ==================== MAIN CONTROL PANEL FORM ====================

    sealed class MainForm : Form
    {
        private const string TaskName = "MSI_P22_CustomDisplay";
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Color BgWindow = Color.FromArgb(12, 12, 13);
        private static readonly Color BgCard = Color.FromArgb(22, 22, 24);
        private static readonly Color BgSubtle = Color.FromArgb(30, 30, 34);
        private static readonly Color BgHover = Color.FromArgb(46, 46, 52);
        private static readonly Color BorderHair = Color.FromArgb(42, 42, 46);
        private static readonly Color TextPrimary = Color.FromArgb(244, 244, 245);
        private static readonly Color TextSecondary = Color.FromArgb(161, 161, 170);
        private static readonly Color TextDim = Color.FromArgb(113, 113, 122);
        private static readonly Color StatusOk = Color.FromArgb(74, 222, 128);
        private static readonly Color StatusErr = Color.FromArgb(248, 113, 113);

        private readonly string _appDir;
        private readonly string _configPath;
        private AppConfig _config;
        private readonly SensorReader _sensors;
        private readonly P22UsbClient _usb;
        private readonly FrameRenderer _renderer;
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _trayStatusItem;
        private readonly ToolStripMenuItem _trayScreenItem;
        private readonly ToolStripMenuItem _trayPresetMenu;
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private readonly Thread _workerThread;
        private readonly object _lock = new object();

        private volatile bool _disposing;
        private volatile bool _uiVisible;
        private bool _updatingUi, _forceExit;
        private readonly bool _startMinimized, _previewOnly;
        private bool _allowVisible;
        private int _sensorRetryCount;
        private DateTime _lastSensorRetry = DateTime.MinValue;
        private SensorData _lastData;
        private DateTime _lastSensorRead = DateTime.MinValue;
        private int _configRev;
        private string _lastFrameKey = "";
        private DateTime _lastUsbPush = DateTime.MinValue;
        private DateTime _lastUsbErrLog = DateTime.MinValue;
        private bool _previewHasFrame;

        private CircularPreviewControl _preview;
        private Label _lblConnStatus, _lblLiveTemps, _lblSensorSource;
        private MonoButton _btnScreenToggle;
        private PresetGalleryControl _presetGallery;
        private MonoSlider _sldBrightness, _sldBgDim;
        private Label _lblBrightnessVal, _lblBgDimVal, _lblBgFile;
        private MonoSegmented _segRotation, _segRefresh;
        private MonoToggle _togShowDate, _togShowSeconds, _togShowRing, _togShowBars, _togDynamicTemp, _togSleepMode, _togAutoStart, _togMinToTray;
        private MonoDropdown _ddFont;
        private ColorChip _chipTime, _chipDate, _chipCpu, _chipGpu;

        public MainForm(string dataDir, string configPath, AppConfig config, bool startMinimized, bool previewOnly)
        {
            _appDir = dataDir;
            _configPath = configPath;
            _config = config;
            _startMinimized = startMinimized;
            _previewOnly = previewOnly;
            _allowVisible = !startMinimized;

            if (!previewOnly) EnsureDefaultAutoStart();

            _sensors = new SensorReader(_config.CpuSensorMatch);
            if (!previewOnly) _sensors.Initialize();
            _usb = new P22UsbClient();
            _renderer = new FrameRenderer(_config);

            if (!previewOnly)
            {
                WriteDiagLog("Startup(GUI) | NVML=" + _sensors.NvmlReady +
                    " | HWiNFO=" + _sensors.HwInfoReady + " (count=" + _sensors.HwInfoSensorCount + ")" +
                    " | CPU=" + (_sensors.MatchedCpuSensor ?? "none") +
                    " | GPU=" + (_sensors.MatchedGpuSensor ?? "none"));
            }

            InitializeWindow();
            BuildLayout();
            RefreshPresetList();
            SyncUiFromConfig();

            if (!previewOnly)
            {
                var trayMenu = new ContextMenuStrip();
                _trayStatusItem = new ToolStripMenuItem("正在连接 P22...") { Enabled = false };
                trayMenu.Items.Add(_trayStatusItem);
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add(new ToolStripMenuItem("打开控制面板", null, (s, e) => RestoreFromTray()));
                _trayScreenItem = new ToolStripMenuItem("开启屏幕", null, (s, e) => ToggleScreen()) { Checked = _config.ScreenOn };
                trayMenu.Items.Add(_trayScreenItem);
                _trayPresetMenu = new ToolStripMenuItem("切换方案");
                trayMenu.Items.Add(_trayPresetMenu);
                RebuildTrayPresets();
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add(new ToolStripMenuItem("完全退出", null, (s, e) => ExitApplication()));

                _trayIcon = new NotifyIcon
                {
                    Icon = CreateAppIcon(),
                    Text = "MSI P22 同屏控制面板",
                    ContextMenuStrip = trayMenu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
                Icon = _trayIcon.Icon;

                _uiVisible = !startMinimized;
                _workerThread = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "P22UsbWorker"
                };
                _workerThread.Start();
            }
        }

        public void RenderSamplePreviewForScreenshot()
        {
            // Advance a few frames if video so we capture an active glowing frame
            if (_renderer.IsVideo)
            {
                for (int i = 0; i < 15; i++)
                    using (var _ = _renderer.RenderBitmap(DateTime.Now, 72, 46, true)) { }
            }
            var bmp = _renderer.RenderBitmap(DateTime.Now, 72, 46, true);
            _preview.SetFrame(bmp, true, _config.Brightness);
            _lblConnStatus.Text = "●  已连接 MPG CORELIQUID P22";
            _lblConnStatus.ForeColor = StatusOk;
            _lblLiveTemps.Text = "CPU 72°C   ·   GPU 46°C";
            _lblSensorSource.Text = "CPU (Tctl/Tdie)  ·  RTX 4090 / GPU Temp";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); DwmSetWindowAttribute(Handle, 19, ref dark, 4); } catch { }
        }

        private void InitializeWindow()
        {
            Text = "P22 Display — 同屏控制面板";
            ClientSize = new Size(920, 742);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);
        }

        private void BuildLayout()
        {
            // ========== TOP LEFT: Live Preview Card (352 x 548) ==========
            var leftCard = new RoundedCard { Location = new Point(18, 18), Size = new Size(352, 548) };
            Controls.Add(leftCard);

            leftCard.Controls.Add(new Label
            {
                Text = "MPG CORELIQUID P22",
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Location = new Point(20, 18),
                Size = new Size(312, 22),
                TextAlign = ContentAlignment.MiddleCenter
            });

            leftCard.Controls.Add(new Label
            {
                Text = "540 × 540  实时同屏预览",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(20, 42),
                Size = new Size(312, 18),
                TextAlign = ContentAlignment.MiddleCenter
            });

            _preview = new CircularPreviewControl
            {
                Location = new Point(38, 68),
                Size = new Size(276, 276),
                BackColor = BgCard
            };
            leftCard.Controls.Add(_preview);

            var statCard = new RoundedCard
            {
                Location = new Point(24, 356),
                Size = new Size(304, 102),
                FillColor = BgSubtle,
                BorderColor = BorderHair,
                Radius = 10
            };
            leftCard.Controls.Add(statCard);

            _lblConnStatus = new Label
            {
                Text = "●  正在连接 P22 设备...",
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold),
                ForeColor = TextSecondary,
                BackColor = BgSubtle,
                Location = new Point(12, 12),
                Size = new Size(280, 20),
                TextAlign = ContentAlignment.MiddleCenter
            };
            statCard.Controls.Add(_lblConnStatus);

            _lblLiveTemps = new Label
            {
                Text = "CPU --°C   ·   GPU --°C",
                Font = new Font("Bahnschrift", 15f, FontStyle.Bold),
                ForeColor = TextPrimary,
                BackColor = BgSubtle,
                Location = new Point(12, 37),
                Size = new Size(280, 28),
                TextAlign = ContentAlignment.MiddleCenter
            };
            statCard.Controls.Add(_lblLiveTemps);

            _lblSensorSource = new Label
            {
                Text = "正在初始化传感器...",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = TextDim,
                BackColor = BgSubtle,
                Location = new Point(12, 70),
                Size = new Size(280, 20),
                TextAlign = ContentAlignment.MiddleCenter,
                AutoEllipsis = true
            };
            statCard.Controls.Add(_lblSensorSource);

            _btnScreenToggle = new MonoButton
            {
                Text = "屏幕：开启中",
                Location = new Point(24, 476),
                Size = new Size(146, 44),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                BackColor = BgCard
            };
            _btnScreenToggle.Click += (s, e) => ToggleScreen();
            leftCard.Controls.Add(_btnScreenToggle);

            var btnQuickRot = new MonoButton
            {
                Text = "旋转 90°",
                Location = new Point(182, 476),
                Size = new Size(146, 44),
                Font = new Font("Microsoft YaHei UI", 9.5f),
                BackColor = BgCard
            };
            btnQuickRot.Click += (s, e) =>
            {
                int next = (_config.Rotation + 1) % 4;
                _segRotation.SelectedIndex = next;
                ApplyChange(c => c.Rotation = next);
            };
            leftCard.Controls.Add(btnQuickRot);

            // ========== TOP RIGHT: 3 Settings Cards (516 x 548 total) ==========
            int rx = 386, rw = 516;

            // --- Card 1: Display Controls (y=18, h=148) ---
            var cardDisp = new RoundedCard { Location = new Point(rx, 18), Size = new Size(rw, 148) };
            Controls.Add(cardDisp);
            AddCardTitle(cardDisp, "显示控制");

            AddFieldLabel(cardDisp, "亮度", 20, 42);
            _sldBrightness = new MonoSlider { Location = new Point(92, 41), Size = new Size(354, 24), Minimum = 0, Maximum = 100, BackColor = BgCard };
            _sldBrightness.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBrightnessVal.Text = _sldBrightness.Value + "%";
                ApplyChange(c => { c.Brightness = _sldBrightness.Value; if (c.Brightness > 0) c.ScreenOn = true; });
            };
            cardDisp.Controls.Add(_sldBrightness);

            _lblBrightnessVal = new Label
            {
                Text = "99%",
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Font = new Font("Bahnschrift", 10.5f, FontStyle.Bold),
                Location = new Point(450, 42),
                Size = new Size(46, 22),
                TextAlign = ContentAlignment.MiddleRight
            };
            cardDisp.Controls.Add(_lblBrightnessVal);

            AddFieldLabel(cardDisp, "旋转", 20, 77);
            _segRotation = new MonoSegmented { Location = new Point(92, 73), Size = new Size(404, 30), Items = new[] { "0° 默认", "90°", "180°", "270°" }, BackColor = BgCard };
            _segRotation.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.Rotation = _segRotation.SelectedIndex); };
            cardDisp.Controls.Add(_segRotation);

            AddFieldLabel(cardDisp, "刷新", 20, 113);
            _segRefresh = new MonoSegmented { Location = new Point(92, 109), Size = new Size(404, 30), Items = new[] { "0.3s 极速", "0.5s 推荐", "1.0s 标准", "2.0s 节能" }, BackColor = BgCard };
            _segRefresh.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] ms = { 300, 500, 1000, 2000 };
                ApplyChange(c => c.RefreshMs = ms[_segRefresh.SelectedIndex]);
            };
            cardDisp.Controls.Add(_segRefresh);

            // --- Card 2: Appearance & Style (y=178, h=218) ---
            var cardStyle = new RoundedCard { Location = new Point(rx, 178), Size = new Size(rw, 218) };
            Controls.Add(cardStyle);
            AddCardTitle(cardStyle, "画面与配色");

            _togShowDate = CreateToggle(cardStyle, "显示日期与星期", 20, 40, 225, v => ApplyChange(c => c.ShowDate = v));
            _togShowSeconds = CreateToggle(cardStyle, "显示秒数 (HH:mm:ss)", 268, 40, 228, v => ApplyChange(c => c.ShowSeconds = v));
            _togShowRing = CreateToggle(cardStyle, "外圈装饰光环", 20, 70, 225, v => ApplyChange(c => c.ShowRing = v));
            _togShowBars = CreateToggle(cardStyle, "温度进度条", 268, 70, 228, v => ApplyChange(c => c.ShowTempBars = v));
            _togDynamicTemp = CreateToggle(cardStyle, "高温变色 (≥60°C)", 20, 100, 225, v => ApplyChange(c => c.DynamicTempColor = v));
            _togSleepMode = CreateToggle(cardStyle, "待机保持开机动画", 268, 100, 228, v => ApplyChange(c => c.SleepMode = v ? 1 : 0));

            AddHairline(cardStyle, 20, 134, rw - 40);

            AddFieldLabel(cardStyle, "字体", 20, 146);
            _ddFont = new MonoDropdown { Location = new Point(70, 143), Size = new Size(210, 28), BackColor = BgCard };
            _ddFont.SetItems(GetPreferredFonts());
            _ddFont.SelectedChanged += (s, e) => { if (!_updatingUi && !string.IsNullOrEmpty(_ddFont.SelectedItem)) ApplyChange(c => c.FontFamily = _ddFont.SelectedItem); };
            cardStyle.Controls.Add(_ddFont);

            var btnMonoPreset = new MonoButton { Text = "黑白灰预设", Location = new Point(292, 143), Size = new Size(98, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnMonoPreset.Click += (s, e) => ApplyMonoPreset();
            cardStyle.Controls.Add(btnMonoPreset);

            var btnColorPreset = new MonoButton { Text = "青紫预设", Location = new Point(398, 143), Size = new Size(98, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnColorPreset.Click += (s, e) => ApplyAccentPreset();
            cardStyle.Controls.Add(btnColorPreset);

            _chipTime = CreateChip(cardStyle, "时间颜色", 20, 179, () => PickColor(c => c.TimeColor, (c, h) => c.TimeColor = h));
            _chipDate = CreateChip(cardStyle, "日期颜色", 142, 179, () => PickColor(c => c.DateColor, (c, h) => c.DateColor = h));
            _chipCpu = CreateChip(cardStyle, "CPU 颜色", 264, 179, () => PickColor(c => c.CpuLabelColor, (c, h) => c.CpuLabelColor = h));
            _chipGpu = CreateChip(cardStyle, "GPU 颜色", 386, 179, () => PickColor(c => c.GpuLabelColor, (c, h) => c.GpuLabelColor = h));

            // --- Card 3: Background & System (y=408, h=158) ---
            var cardSys = new RoundedCard { Location = new Point(rx, 408), Size = new Size(rw, 158) };
            Controls.Add(cardSys);
            AddCardTitle(cardSys, "背景与系统（支持 JPG / PNG / GIF / MP4）");

            var btnPickBg = new MonoButton
            {
                Text = "选择图片 / GIF / MP4",
                Location = new Point(20, 38),
                Size = new Size(156, 29),
                NormalBg = Color.FromArgb(244, 244, 245),
                HoverBg = Color.FromArgb(218, 218, 224),
                BorderColor = Color.FromArgb(244, 244, 245),
                TextColor = Color.FromArgb(14, 14, 16),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                BackColor = BgCard
            };
            btnPickBg.Click += (s, e) => ChooseBackground();
            cardSys.Controls.Add(btnPickBg);

            var btnClearBg = new MonoButton { Text = "默认背景", Location = new Point(184, 38), Size = new Size(76, 29), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnClearBg.Click += (s, e) =>
            {
                ApplyChange(c => c.BackgroundImage = "");
                SyncUiFromConfig();
            };
            cardSys.Controls.Add(btnClearBg);

            _lblBgFile = new Label
            {
                Text = "当前: 默认碳黑背景",
                ForeColor = TextDim,
                BackColor = BgCard,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(270, 42),
                Size = new Size(226, 22),
                AutoEllipsis = true
            };
            cardSys.Controls.Add(_lblBgFile);

            AddFieldLabel(cardSys, "压暗", 20, 75);
            _sldBgDim = new MonoSlider { Location = new Point(92, 74), Size = new Size(354, 24), Minimum = 0, Maximum = 90, BackColor = BgCard };
            _sldBgDim.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBgDimVal.Text = _sldBgDim.Value + "%";
                ApplyChange(c => c.BackgroundDim = _sldBgDim.Value / 100f);
            };
            cardSys.Controls.Add(_sldBgDim);

            _lblBgDimVal = new Label
            {
                Text = "40%",
                ForeColor = TextSecondary,
                BackColor = BgCard,
                Font = new Font("Bahnschrift", 10f, FontStyle.Bold),
                Location = new Point(450, 75),
                Size = new Size(46, 22),
                TextAlign = ContentAlignment.MiddleRight
            };
            cardSys.Controls.Add(_lblBgDimVal);

            AddHairline(cardSys, 20, 106, rw - 40);

            _togAutoStart = CreateToggle(cardSys, "开机静默自启", 20, 118, 140, v => SetAutoStart(v));
            _togMinToTray = CreateToggle(cardSys, "关闭最小化", 168, 118, 128, v => ApplyChange(c => c.MinimizeToTray = v));

            var btnCfg = new MonoButton { Text = "配置", Location = new Point(304, 117), Size = new Size(58, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnCfg.Click += (s, e) => { try { Process.Start("notepad.exe", _configPath); } catch { } };
            cardSys.Controls.Add(btnCfg);

            var btnHide = new MonoButton { Text = "隐藏", Location = new Point(368, 117), Size = new Size(58, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnHide.Click += (s, e) => Hide();
            cardSys.Controls.Add(btnHide);

            var btnExit = new MonoButton
            {
                Text = "退出",
                Location = new Point(432, 117),
                Size = new Size(64, 28),
                NormalBg = Color.FromArgb(46, 30, 30),
                HoverBg = Color.FromArgb(72, 36, 36),
                BorderColor = Color.FromArgb(80, 44, 44),
                TextColor = Color.FromArgb(248, 180, 180),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                BackColor = BgCard
            };
            btnExit.Click += (s, e) => ExitApplication();
            cardSys.Controls.Add(btnExit);

            // ========== BOTTOM FULL-WIDTH STRIP: Preset Thumbnail Gallery (884 x 146) ==========
            var cardGallery = new RoundedCard { Location = new Point(18, 578), Size = new Size(884, 146) };
            Controls.Add(cardGallery);

            cardGallery.Controls.Add(new Label
            {
                Text = "方案库",
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Location = new Point(20, 11),
                Size = new Size(64, 22),
                TextAlign = ContentAlignment.MiddleLeft
            });

            cardGallery.Controls.Add(new Label
            {
                Text = "点击缩略图一键切换整个显示与背景方案 · 鼠标悬停右上角可删除",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(84, 12),
                Size = new Size(520, 20),
                TextAlign = ContentAlignment.MiddleLeft
            });

            var btnSavePreset = new MonoButton
            {
                Text = "+ 保存当前方案",
                Location = new Point(752, 9),
                Size = new Size(112, 26),
                NormalBg = Color.FromArgb(244, 244, 245),
                HoverBg = Color.FromArgb(218, 218, 224),
                BorderColor = Color.FromArgb(244, 244, 245),
                TextColor = Color.FromArgb(14, 14, 16),
                Font = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Bold),
                Radius = 6,
                BackColor = BgCard
            };
            btnSavePreset.Click += (s, e) => PromptSavePreset();
            cardGallery.Controls.Add(btnSavePreset);

            _presetGallery = new PresetGalleryControl
            {
                Location = new Point(12, 38),
                Size = new Size(860, 100),
                BackColor = BgCard
            };
            _presetGallery.PresetSelected += name => LoadSelectedPreset(name);
            _presetGallery.PresetDeleteRequested += name => DeleteNamedPreset(name);
            _presetGallery.AddPresetRequested += () => PromptSavePreset();
            cardGallery.Controls.Add(_presetGallery);
        }

        private void RefreshPresetList()
        {
            string[] names = PresetManager.ListPresets(_appDir);
            var tiles = new List<PresetTileItem>();
            foreach (string n in names)
            {
                tiles.Add(new PresetTileItem
                {
                    Name = n,
                    Thumb = PresetManager.LoadOrCreateThumbnail(_appDir, n)
                });
            }
            _presetGallery.SetItems(tiles, _config.ActivePreset);
            RebuildTrayPresets();
        }

        private void RebuildTrayPresets()
        {
            if (_trayPresetMenu == null) return;
            _trayPresetMenu.DropDownItems.Clear();
            foreach (string name in PresetManager.ListPresets(_appDir))
            {
                string n = name;
                var item = new ToolStripMenuItem(n, null, (s, e) => LoadSelectedPreset(n))
                {
                    Checked = n.Equals(_config.ActivePreset, StringComparison.OrdinalIgnoreCase)
                };
                _trayPresetMenu.DropDownItems.Add(item);
            }
        }

        private void LoadSelectedPreset(string name)
        {
            var loaded = PresetManager.LoadPreset(_appDir, name);
            if (loaded == null) return;
            ApplyChange(c => c.ApplyDisplayPresetFrom(loaded, name));
            _presetGallery.SelectedName = name;
            SyncUiFromConfig();
            RebuildTrayPresets();
        }

        private void PromptSavePreset()
        {
            using (var dlg = new PresetNameDialog(_config.ActivePreset))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string clean = PresetManager.SanitizeName(dlg.PresetName);
                    if (string.IsNullOrEmpty(clean))
                    {
                        MessageBox.Show(this, "方案名称不能为空。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    lock (_lock)
                    {
                        _config.ActivePreset = clean;
                        using (var snap = _renderer.RenderBitmap(DateTime.Now, _lastData.CpuTemp ?? 54, _lastData.GpuTemp ?? 46, false))
                        {
                            PresetManager.SavePreset(_appDir, clean, _config, snap);
                        }
                        _config.Save(_configPath);
                    }
                    RefreshPresetList();
                    SyncUiFromConfig();
                }
            }
        }

        private void DeleteNamedPreset(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            var res = MessageBox.Show(this, "确定要删除方案「" + target + "」吗？", "删除方案", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (res != DialogResult.Yes) return;

            if (PresetManager.DeletePreset(_appDir, target))
            {
                if (target.Equals(_config.ActivePreset, StringComparison.OrdinalIgnoreCase))
                {
                    string[] rem = PresetManager.ListPresets(_appDir);
                    _config.ActivePreset = rem.Length > 0 ? rem[0] : "";
                    _config.Save(_configPath);
                }
                RefreshPresetList();
            }
        }

        private void AddCardTitle(Control parent, string title)
        {
            parent.Controls.Add(new Label
            {
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Location = new Point(20, 12),
                Size = new Size(460, 22)
            });
        }

        private void AddFieldLabel(Control parent, string text, int x, int y)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                Font = new Font("Microsoft YaHei UI", 8.8f),
                ForeColor = TextSecondary,
                BackColor = BgCard,
                Location = new Point(x, y),
                Size = new Size(62, 22),
                TextAlign = ContentAlignment.MiddleLeft
            });
        }

        private void AddHairline(Control parent, int x, int y, int w)
        {
            parent.Controls.Add(new Panel { Location = new Point(x, y), Size = new Size(w, 1), BackColor = BorderHair });
        }

        private MonoToggle CreateToggle(Control parent, string text, int x, int y, int w, Action<bool> onChanged)
        {
            var t = new MonoToggle { Text = text, Location = new Point(x, y), Size = new Size(w, 26), BackColor = BgCard };
            t.CheckedChanged += (s, e) => { if (!_updatingUi) onChanged(t.Checked); };
            parent.Controls.Add(t);
            return t;
        }

        private ColorChip CreateChip(Control parent, string text, int x, int y, Action onClick)
        {
            var chip = new ColorChip { Text = text, Location = new Point(x, y), Size = new Size(110, 30), BackColor = BgCard };
            chip.Click += (s, e) => onClick();
            parent.Controls.Add(chip);
            return chip;
        }

        private static string[] GetPreferredFonts()
        {
            var preferred = new List<string> { "Bahnschrift", "Segoe UI", "Segoe UI Variable Display", "Cascadia Code", "Consolas", "Microsoft YaHei UI", "Impact", "Arial" };
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { using (var fc = new InstalledFontCollection()) foreach (var fam in fc.Families) installed.Add(fam.Name); } catch { }
            var result = new List<string>();
            foreach (var f in preferred) if (installed.Count == 0 || installed.Contains(f)) result.Add(f);
            if (result.Count == 0) result.Add("Segoe UI");
            return result.ToArray();
        }

        private void SyncUiFromConfig()
        {
            _updatingUi = true;
            try
            {
                _presetGallery.SelectedName = _config.ActivePreset;
                _sldBrightness.Value = _config.Brightness;
                _lblBrightnessVal.Text = _config.Brightness + "%";
                _segRotation.SelectedIndex = _config.Rotation;

                if (_config.RefreshMs <= 350) _segRefresh.SelectedIndex = 0;
                else if (_config.RefreshMs <= 700) _segRefresh.SelectedIndex = 1;
                else if (_config.RefreshMs <= 1500) _segRefresh.SelectedIndex = 2;
                else _segRefresh.SelectedIndex = 3;

                _togShowDate.Checked = _config.ShowDate;
                _togShowSeconds.Checked = _config.ShowSeconds;
                _togShowRing.Checked = _config.ShowRing;
                _togShowBars.Checked = _config.ShowTempBars;
                _togDynamicTemp.Checked = _config.DynamicTempColor;
                _togSleepMode.Checked = _config.SleepMode != 0;
                _togMinToTray.Checked = _config.MinimizeToTray;
                _togAutoStart.Checked = !_previewOnly && IsAutoStartEnabled();
                _ddFont.SelectedItem = _config.FontFamily;

                _chipTime.SwatchColor = AppConfig.ParseColor(_config.TimeColor, Color.White);
                _chipDate.SwatchColor = AppConfig.ParseColor(_config.DateColor, Color.FromArgb(156, 163, 175));
                _chipCpu.SwatchColor = AppConfig.ParseColor(_config.CpuLabelColor, Color.FromArgb(229, 231, 235));
                _chipGpu.SwatchColor = AppConfig.ParseColor(_config.GpuLabelColor, Color.FromArgb(212, 212, 216));
                _chipTime.Invalidate(); _chipDate.Invalidate(); _chipCpu.Invalidate(); _chipGpu.Invalidate();

                if (string.IsNullOrEmpty(_config.BackgroundImage))
                    _lblBgFile.Text = "当前: 默认碳黑背景";
                else
                    _lblBgFile.Text = (VideoBackgroundPlayer.IsVideoFile(_config.BackgroundImage) ? "视频: " : "图片: ") + Path.GetFileName(_config.BackgroundImage);

                int dimPct = Math.Max(0, Math.Min(90, (int)Math.Round(_config.BackgroundDim * 100)));
                _sldBgDim.Value = dimPct;
                _lblBgDimVal.Text = dimPct + "%";

                UpdateScreenButtonVisual();

                if (!_previewOnly)
                {
                    string cpuSrc = string.IsNullOrEmpty(_sensors.MatchedCpuSensor) ? "CPU未检测" : _sensors.MatchedCpuSensor;
                    string gpuSrc = string.IsNullOrEmpty(_sensors.MatchedGpuSensor) ? "GPU未检测" : _sensors.MatchedGpuSensor;
                    _lblSensorSource.Text = cpuSrc + "  ·  " + gpuSrc;
                }
            }
            finally { _updatingUi = false; }
        }

        private void UpdateScreenButtonVisual()
        {
            if (_config.ScreenOn)
            {
                _btnScreenToggle.Text = "屏幕：开启中";
                _btnScreenToggle.NormalBg = Color.FromArgb(244, 244, 245);
                _btnScreenToggle.HoverBg = Color.FromArgb(220, 220, 226);
                _btnScreenToggle.BorderColor = Color.FromArgb(244, 244, 245);
                _btnScreenToggle.TextColor = Color.FromArgb(14, 14, 16);
            }
            else
            {
                _btnScreenToggle.Text = "屏幕：已关闭";
                _btnScreenToggle.NormalBg = BgSubtle;
                _btnScreenToggle.HoverBg = BgHover;
                _btnScreenToggle.BorderColor = BorderHair;
                _btnScreenToggle.TextColor = TextSecondary;
            }
            _btnScreenToggle.Invalidate();
            if (_trayScreenItem != null) _trayScreenItem.Checked = _config.ScreenOn;
        }

        private void ApplyChange(Action<AppConfig> mutator)
        {
            lock (_lock)
            {
                mutator(_config);
                _configRev++;
                _lastFrameKey = "";
                _config.Save(_configPath);
                _renderer.UpdateConfig(_config);
            }
            UpdateScreenButtonVisual();
            if (!_previewOnly) TriggerFramePush();
        }

        private void ToggleScreen() { ApplyChange(c => c.ScreenOn = !c.ScreenOn); }

        private void PickColor(Func<AppConfig, string> getter, Action<AppConfig, string> setter)
        {
            using (var dlg = new ColorDialog { FullOpen = true, Color = AppConfig.ParseColor(getter(_config), Color.White) })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ApplyChange(c => setter(c, AppConfig.ColorToHex(dlg.Color)));
                    SyncUiFromConfig();
                }
            }
        }

        private void ApplyMonoPreset()
        {
            ApplyChange(c =>
            {
                c.FontFamily = "Bahnschrift";
                c.TimeColor = "#FFFFFF";
                c.DateColor = "#9CA3AF";
                c.CpuLabelColor = "#E5E7EB";
                c.GpuLabelColor = "#D4D4D8";
                c.DynamicTempColor = true;
                c.ShowDate = true;
                c.ShowRing = true;
                c.ShowTempBars = true;
            });
            SyncUiFromConfig();
        }

        private void ApplyAccentPreset()
        {
            ApplyChange(c =>
            {
                c.FontFamily = "Bahnschrift";
                c.TimeColor = "#FFFFFF";
                c.DateColor = "#94A3B8";
                c.CpuLabelColor = "#1CFFED";
                c.GpuLabelColor = "#C084FC";
                c.DynamicTempColor = true;
                c.ShowDate = true;
                c.ShowRing = true;
                c.ShowTempBars = true;
            });
            SyncUiFromConfig();
        }

        private void ChooseBackground()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择 P22 屏幕背景（图片 / GIF / MP4 视频）";
                dlg.Filter = "所有支持媒体|*.mp4;*.avi;*.mov;*.wmv;*.m4v;*.mkv;*.gif;*.jpg;*.jpeg;*.png;*.bmp|视频文件 (MP4/AVI/MOV)|*.mp4;*.avi;*.mov;*.wmv;*.m4v;*.mkv|图片/动图|*.gif;*.jpg;*.jpeg;*.png;*.bmp|所有文件|*.*";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ApplyChange(c => c.BackgroundImage = dlg.FileName);
                    SyncUiFromConfig();
                }
            }
        }

        private int EffectiveIntervalMs()
        {
            if (_renderer.IsVideo) return 55; // ~18 FPS smooth video playback
            if (_renderer.IsAnimatedMedia) return 85; // ~12 FPS smooth GIF playback
            return _config.RefreshMs;
        }

        private void TriggerFramePush()
        {
            if (_previewOnly || _disposing) return;
            try { _wakeEvent.Set(); } catch { }
        }

        private void WorkerLoop()
        {
            while (!_disposing)
            {
                int waitMs = 500;
                try
                {
                    PushOneFrame();
                    lock (_lock) { waitMs = EffectiveIntervalMs(); }
                }
                catch (Exception ex)
                {
                    if (!_disposing) WriteDiagLog("Worker Error: " + ex.Message);
                }

                if (_disposing) break;
                if (waitMs < 35) waitMs = 35;
                if (waitMs > 1000) waitMs = 1000; // Keep <=1s USB heartbeat even in 2.0s eco mode
                try { _wakeEvent.WaitOne(waitMs); } catch { break; }
            }
        }

        private void PushOneFrame()
        {
            if (_previewOnly || _disposing) return;
            bool wantPreview = _uiVisible;

            Bitmap uiPreviewBmp = null;
            bool connected = false, sendOk = false, didSkip = false;
            string usbErr = "";
            SensorData data = default(SensorData);
            bool screenOn = true;
            int brightness = 99;

            try
            {
                lock (_lock)
                {
                    if (_disposing) return;

                    DateTime now = DateTime.Now;
                    if ((!_sensors.HwInfoReady || !_sensors.NvmlReady) &&
                        _sensorRetryCount < 6 &&
                        (now - _lastSensorRetry).TotalSeconds >= 10)
                    {
                        _lastSensorRetry = now;
                        _sensorRetryCount++;
                        _sensors.Initialize();
                    }

                    int sensorMinInterval = _renderer.IsAnimatedMedia
                        ? Math.Max(300, _config.RefreshMs)
                        : Math.Max(150, _config.RefreshMs - 80);

                    if ((now - _lastSensorRead).TotalMilliseconds >= sensorMinInterval)
                    {
                        _lastData = _sensors.Read();
                        _lastSensorRead = now;
                    }
                    data = _lastData;
                    screenOn = _config.ScreenOn;
                    brightness = _config.Brightness;

                    if (!_usb.IsConnected)
                    {
                        if (_usb.Connect())
                        {
                            _lastFrameKey = "";
                            WriteDiagLog("USB Connected | BulkOut=0x" + _usb.BulkOutPipe.ToString("X2") + " | BulkIn=0x" + _usb.BulkInPipe.ToString("X2"));
                        }
                    }

                    connected = _usb.IsConnected;

                    // Dirty-frame check: avoid redundant GDI render + JPEG encode when content is unchanged,
                    // while sending a zero-cost cached USB keep-alive every 1.0s so P22 hardware watchdog never blanks!
                    int cInt = data.CpuTemp.HasValue ? (int)Math.Round(data.CpuTemp.Value) : -999;
                    int gInt = data.GpuTemp.HasValue ? (int)Math.Round(data.GpuTemp.Value) : -999;
                    string timeKey = _config.ShowSeconds ? now.ToString("HHmmss") : now.ToString("HHmm");
                    string frameKey = _configRev + "|" + timeKey + "|" + now.Day + "|" + cInt + "|" + gInt + "|" + (screenOn ? brightness : 0) + "|" + _config.SleepMode;

                    bool needHeartbeat = (now - _lastUsbPush).TotalSeconds >= 1.0;
                    bool previewNeedsInit = wantPreview && !_previewHasFrame;
                    bool isStaticUnchanged = !_renderer.IsAnimatedMedia && connected && !previewNeedsInit && frameKey == _lastFrameKey;

                    if (isStaticUnchanged)
                    {
                        if (!needHeartbeat)
                        {
                            didSkip = true;
                            sendOk = true;
                        }
                        else if (_usb.CanResendLastFrame && _usb.ResendLastFrame())
                        {
                            _lastUsbPush = now;
                            didSkip = true;
                            sendOk = true;
                        }
                    }

                    if (!didSkip)
                    {
                        Bitmap canvas = _renderer.RenderIntoCanvas(now, data.CpuTemp, data.GpuTemp, true);
                        if (wantPreview)
                            uiPreviewBmp = new Bitmap(canvas);

                        if (connected)
                        {
                            canvas.RotateFlip(RotateFlipType.Rotate180FlipNone);
                            int jpgLen;
                            byte[] jpgBuf = _renderer.EncodeJpegToBuffer(canvas, out jpgLen);
                            sendOk = _usb.SendFrame(jpgBuf, jpgLen, screenOn ? brightness : 0, _config.SleepMode);
                            if (sendOk)
                            {
                                _lastFrameKey = frameKey;
                                _lastUsbPush = now;
                            }
                            else if ((now - _lastUsbErrLog).TotalSeconds >= 10)
                            {
                                _lastUsbErrLog = now;
                                WriteDiagLog("USB Send Failed: " + _usb.LastError);
                            }
                        }
                        usbErr = _usb.LastError;
                    }
                }

                if (didSkip || _disposing) return;
                if (!IsHandleCreated || IsDisposed)
                {
                    if (uiPreviewBmp != null) uiPreviewBmp.Dispose();
                    return;
                }

                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || _disposing) { if (uiPreviewBmp != null) uiPreviewBmp.Dispose(); return; }

                    if (uiPreviewBmp != null)
                    {
                        _preview.SetFrame(uiPreviewBmp, screenOn, brightness);
                        _previewHasFrame = true;
                    }

                    string cpuStr = data.CpuTemp.HasValue ? Math.Round(data.CpuTemp.Value).ToString("0") + "°C" : "--°C";
                    string gpuStr = data.GpuTemp.HasValue ? Math.Round(data.GpuTemp.Value).ToString("0") + "°C" : "--°C";
                    _lblLiveTemps.Text = string.Format("CPU {0}   ·   GPU {1}", cpuStr, gpuStr);

                    if (connected && sendOk)
                    {
                        _lblConnStatus.Text = "●  已连接 MPG CORELIQUID P22";
                        _lblConnStatus.ForeColor = StatusOk;
                        string trayTxt = string.Format("已连接 P22 | CPU {0} | GPU {1}", cpuStr, gpuStr);
                        _trayStatusItem.Text = trayTxt;
                        _trayIcon.Text = trayTxt.Length > 60 ? trayTxt.Substring(0, 60) : trayTxt;
                    }
                    else
                    {
                        _lblConnStatus.Text = "●  " + (string.IsNullOrEmpty(usbErr) ? "未连接 P22 设备" : usbErr);
                        _lblConnStatus.ForeColor = StatusErr;
                        _trayStatusItem.Text = usbErr;
                        _trayIcon.Text = "P22 未连接";
                    }
                }));
            }
            catch (Exception ex)
            {
                if (uiPreviewBmp != null) uiPreviewBmp.Dispose();
                if (!_disposing) WriteDiagLog("Tick Error: " + ex.Message);
            }
        }

        private void UpdateUiVisibilityFlag()
        {
            _uiVisible = Visible && WindowState != FormWindowState.Minimized;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateUiVisibilityFlag();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateUiVisibilityFlag();
            if (_uiVisible && !_previewHasFrame && !_previewOnly) TriggerFramePush();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowVisible && value && !IsHandleCreated)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_startMinimized && !_allowVisible) Hide();
            else if (!_previewOnly) TriggerFramePush();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && _config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg == Program.WM_SHOWME) { RestoreFromTray(); return; }
            if ((uint)m.Msg == Program.WM_TASKBARCREATED && _trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Visible = true;
            }
            base.WndProc(ref m);
        }

        private void RestoreFromTray()
        {
            _allowVisible = true;
            _previewHasFrame = false;
            Show();
            WindowState = FormWindowState.Normal;
            UpdateUiVisibilityFlag();
            Activate();
            BringToFront();
            TriggerFramePush();
        }

        private void ExitApplication()
        {
            _forceExit = true;
            _disposing = true;
            try { _wakeEvent.Set(); } catch { }
            Close();
            Application.Exit();
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"") { CreateNoWindow = true, UseShellExecute = false };
                using (var p = Process.Start(psi)) { p.WaitForExit(3000); return p.ExitCode == 0; }
            }
            catch { return false; }
        }

        private void EnsureDefaultAutoStart()
        {
            if (!_config.AutoStartInitialized)
            {
                if (!IsAutoStartEnabled())
                {
                    CreateAutoStartTaskXml();
                    WriteDiagLog("AutoStart enabled by default on first run");
                }
                else
                {
                    UpgradeAutoStartTaskIfNeeded();
                }
                _config.AutoStartInitialized = true;
                _config.Save(_configPath);
            }
            else
            {
                UpgradeAutoStartTaskIfNeeded();
            }
        }

        private void UpgradeAutoStartTaskIfNeeded()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\" /XML")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    string xml = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(3000);
                    if (p.ExitCode == 0 && !string.IsNullOrEmpty(xml))
                    {
                        string curExe = Application.ExecutablePath;
                        bool needsUpgrade = xml.IndexOf("--minimized", StringComparison.OrdinalIgnoreCase) < 0 ||
                                            xml.IndexOf("PT0S", StringComparison.OrdinalIgnoreCase) < 0 ||
                                            xml.IndexOf("<Delay>", StringComparison.OrdinalIgnoreCase) < 0 ||
                                            xml.IndexOf(curExe, StringComparison.OrdinalIgnoreCase) < 0;
                        if (needsUpgrade)
                        {
                            CreateAutoStartTaskXml();
                            WriteDiagLog("AutoStart task upgraded (PT0S + --minimized + 3s delay + WorkingDirectory)");
                        }
                    }
                }
            }
            catch { }
        }

        private void CreateAutoStartTaskXml()
        {
            string exePath = Application.ExecutablePath;
            string workDir = Path.GetDirectoryName(exePath) ?? _appDir;
            string userSid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            string escExe = System.Security.SecurityElement.Escape(exePath);
            string escDir = System.Security.SecurityElement.Escape(workDir);

            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>MSI MPG CORELIQUID P22 自定义同屏显示（时间/CPU/GPU）</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "      <UserId>" + userSid + "</UserId>\r\n" +
                "      <Delay>PT3S</Delay>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + userSid + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + escExe + "</Command>\r\n" +
                "      <Arguments>--minimized</Arguments>\r\n" +
                "      <WorkingDirectory>" + escDir + "</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";

            string tmpXml = Path.Combine(Path.GetTempPath(), "p22_autostart_task.xml");
            try
            {
                File.WriteAllText(tmpXml, xml, Encoding.Unicode);
                var psi = new ProcessStartInfo("schtasks.exe", "/Create /TN \"" + TaskName + "\" /XML \"" + tmpXml + "\" /F")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
            }
            finally
            {
                try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
            }
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                if (enable)
                {
                    CreateAutoStartTaskXml();
                }
                else
                {
                    var psi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
                }
            }
            catch { }

            _updatingUi = true;
            _togAutoStart.Checked = IsAutoStartEnabled();
            _updatingUi = false;
        }

        private void WriteDiagLog(string line)
        {
            try
            {
                string logPath = Path.Combine(_appDir, "p22_status.log");
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 262144)
                    File.WriteAllText(logPath, "", Encoding.UTF8);
                File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private static Icon CreateAppIcon()
        {
            try
            {
                Icon assoc = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (assoc != null) return assoc;
            }
            catch { }

            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var bg = new SolidBrush(Color.FromArgb(16, 16, 18))) g.FillEllipse(bg, 2, 2, 28, 28);
                using (var pen = new Pen(Color.FromArgb(244, 244, 245), 2.2f)) g.DrawEllipse(pen, 3, 3, 26, 26);
                using (var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(Color.White))
                    g.DrawString("P22", font, brush, new RectangleF(0, 1, 32, 30), UiUtil.SfCenter);

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                        return (Icon)tmp.Clone();
                }
                finally { DestroyIcon(hIcon); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposing = true;
                try { _wakeEvent.Set(); } catch { }
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    try { _workerThread.Join(1500); } catch { }
                }
                try { _wakeEvent.Dispose(); } catch { }
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
                lock (_lock)
                {
                    if (_renderer != null) _renderer.Dispose();
                    if (_usb != null) _usb.Dispose();
                    if (_sensors != null) _sensors.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}

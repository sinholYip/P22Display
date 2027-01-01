using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

[assembly: AssemblyTitle("P22 Display 安装程序")]
[assembly: AssemblyDescription("MSI MPG CORELIQUID P22 同屏显示工具安装向导")]
[assembly: AssemblyProduct("P22 Display Setup")]
[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]

namespace P22Setup
{
    static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string previewOut = null;
            string previewLiveOut = null;
            bool? forceLight = null;
            bool silent = false;
            string silentDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P22Display");

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--preview" && i + 1 < args.Length) previewOut = args[++i];
                else if (a == "--preview-live" && i + 1 < args.Length) previewLiveOut = args[++i];
                else if (a == "--theme" && i + 1 < args.Length)
                {
                    string tv = args[++i].ToLowerInvariant();
                    if (tv == "light") forceLight = true;
                    else if (tv == "dark") forceLight = false;
                }
                else if (a == "--theme=light") forceLight = true;
                else if (a == "--theme=dark") forceLight = false;
                else if (a == "/s" || a == "--silent") silent = true;
                else if (a.StartsWith("/d=") && args[i].Length > 3) silentDir = args[i].Substring(3).Trim('"');
            }

            SetupTheme.Initialize(forceLight);

            if (previewOut != null)
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(previewOut));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                using (var form = new SetupForm(true))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-2400, -2400);
                    form.Show();
                    Application.DoEvents();
                    form.Refresh();
                    using (var bmp = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        bmp.Save(previewOut, ImageFormat.Png);
                    }
                    form.Close();
                }
                return;
            }

            if (previewLiveOut != null)
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(previewLiveOut));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                using (var form = new SetupForm(false))
                {
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.TopMost = true;
                    form.Show();
                    form.Activate();
                    form.Refresh();
                    for (int k = 0; k < 20; k++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(25);
                    }
                    form.Refresh();
                    Application.DoEvents();
                    Thread.Sleep(50);

                    Rectangle bounds = form.Bounds;
                    using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                        bmp.Save(previewLiveOut, ImageFormat.Png);
                    }
                    form.Close();
                }
                return;
            }

            if (silent)
            {
                InstallerEngine.Install(silentDir, true, true, true, null);
                return;
            }

            using (var form = new SetupForm(false))
            {
                Application.Run(form);
            }
        }
    }

    static class InstallerEngine
    {
        public const string AppName = "P22 Display";
        public const string AppVersion = "2.2.0.0";
        private const string TaskName = "MSI_P22_CustomDisplay";
        private const string RegKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P22Display";
        [DllImport("shell32.dll")] private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static void Install(string targetDir, bool autoStart, bool desktopShortcut, bool startMenuShortcut, Action<int, string> progress)
        {
            Report(progress, 8, "正在检查并停止旧版运行进程...");
            StopExistingProcesses();

            Report(progress, 22, "正在创建安装目录...");
            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            Report(progress, 40, "正在释放 P22 Display 程序与传感库...");
            ExtractPayload(targetDir);

            string exePath = Path.Combine(targetDir, "P22Display.exe");
            string iconPath = Path.Combine(targetDir, "app.ico");
            string uninstallPath = Path.Combine(targetDir, "Uninstall.exe");

            Report(progress, 65, "正在创建快捷方式...");
            if (desktopShortcut)
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                CreateShortcut(Path.Combine(desk, AppName + ".lnk"), exePath, targetDir, iconPath, "P22 同屏显示控制面板");
            }
            if (startMenuShortcut)
            {
                string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName);
                if (!Directory.Exists(smDir)) Directory.CreateDirectory(smDir);
                CreateShortcut(Path.Combine(smDir, AppName + ".lnk"), exePath, targetDir, iconPath, "P22 同屏显示控制面板");
                CreateShortcut(Path.Combine(smDir, "卸载 " + AppName + ".lnk"), uninstallPath, targetDir, iconPath, "卸载 P22 Display");
            }

            Report(progress, 80, "正在注册 Windows 应用与卸载项...");
            RegisterUninstallEntry(targetDir, exePath, iconPath, uninstallPath);

            if (autoStart)
            {
                Report(progress, 92, "正在配置开机静默自启动...");
                CreateAutoStartTask(exePath, targetDir);
            }

            // Flush Windows Shell icon cache so Desktop / Start Menu / Taskbar shortcuts immediately display the new icon
            try { SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); } catch { }

            Report(progress, 100, "安装完成！");
        }

        private static void Report(Action<int, string> cb, int pct, string msg)
        {
            if (cb != null) cb(pct, msg);
        }

        private static void StopExistingProcesses()
        {
            foreach (string name in new[] { "P22Display", "P22Display.old" })
            {
                Process[] procs = Process.GetProcessesByName(name);
                foreach (var p in procs)
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                    finally { p.Dispose(); }
                }
            }
            Thread.Sleep(300);
        }

        private static void ExtractPayload(string targetDir)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream("payload.zip"))
            {
                if (stream == null)
                    throw new InvalidOperationException("安装包内部缺少 payload.zip 资源。");

                string fullTarget = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string dest = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                        if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("安装包资源路径异常: " + entry.FullName);

                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                            Directory.CreateDirectory(parent);

                        using (var src = entry.Open())
                        using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            src.CopyTo(dst);
                        }
                    }
                }
            }
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workDir, string iconPath, string desc)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                try
                {
                    object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                    try
                    {
                        Type scType = shortcut.GetType();
                        scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
                        scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workDir });
                        scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { desc });
                        if (File.Exists(iconPath))
                            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconPath + ",0" });
                        scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                    }
                    finally { Marshal.FinalReleaseComObject(shortcut); }
                }
                finally { Marshal.FinalReleaseComObject(shell); }
            }
            catch { }
        }

        private static void RegisterUninstallEntry(string installDir, string exePath, string iconPath, string uninstallPath)
        {
            long totalBytes = 0;
            try
            {
                foreach (string f in Directory.GetFiles(installDir))
                    totalBytes += new FileInfo(f).Length;
            }
            catch { }

            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = baseKey.CreateSubKey(RegKeyPath))
            {
                if (key == null) return;
                key.SetValue("DisplayName", AppName);
                key.SetValue("DisplayVersion", AppVersion);
                key.SetValue("Publisher", "P22 Display Custom");
                key.SetValue("InstallLocation", installDir);
                key.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : exePath);
                key.SetValue("UninstallString", "\"" + uninstallPath + "\"");
                key.SetValue("QuietUninstallString", "\"" + uninstallPath + "\" /S");
                key.SetValue("EstimatedSize", (int)Math.Max(1, totalBytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        private static void CreateAutoStartTask(string exePath, string workDir)
        {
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

            string tmpXml = Path.Combine(Path.GetTempPath(), "p22_setup_task.xml");
            try
            {
                File.WriteAllText(tmpXml, xml, Encoding.Unicode);
                var psi = new ProcessStartInfo("schtasks.exe", "/Create /TN \"" + TaskName + "\" /XML \"" + tmpXml + "\" /F")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var p = Process.Start(psi)) { if (p != null) p.WaitForExit(5000); }
            }
            finally
            {
                try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
            }
        }
    }

    // ==================== WINDOWS 11 NATIVE FLUENT (WINUI 3) SETUP UI ====================

    static class DrawUtil
    {
        public static readonly StringFormat SfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        public static readonly StringFormat SfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };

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

        public static void DrawHorizontalEdge(Graphics g, float x, float y, float w, float r, Color col)
        {
            if (w <= r * 2f + 2f) return;
            using (var pen = new Pen(col, 1f))
                g.DrawLine(pen, x + r, y, x + w - r, y);
        }

        public static void DrawLogoBadge(Graphics g, float ox, float oy)
        {
            // Minimalist Win11 squircle + clean luminous ring synced with titlebar & app.ico
            GraphicsState st = g.Save();
            g.TranslateTransform(ox, oy);
            using (var sq = RoundedRect(1.5f, 1.5f, 45f, 45f, 11.5f))
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 48, 48), Color.FromArgb(56, 62, 74), Color.FromArgb(24, 27, 34), 135f))
            using (var rim = new Pen(SetupTheme.IsLight ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(80, 255, 255, 255), 1.15f))
            {
                g.FillPath(bg, sq);
                g.DrawPath(rim, sq);
            }
            using (var inner = new SolidBrush(Color.FromArgb(20, 22, 28)))
                g.FillEllipse(inner, 9.5f, 9.5f, 29f, 29f);
            using (var ringGrad = new LinearGradientBrush(new Rectangle(7, 7, 34, 34), SetupTheme.BadgeRingStart, SetupTheme.BadgeRingEnd, 135f))
            using (var ringPen = new Pen(ringGrad, 4.2f))
                g.DrawEllipse(ringPen, 9.5f, 9.5f, 29f, 29f);
            g.Restore(st);
        }
    }

    static class SetupTheme
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public const int RadiusCard = 8;
        public const int RadiusControl = 4;

        public static bool IsLight { get; private set; }
        public static bool? ForcedLight { get; private set; }
        public static bool BackdropAvailable { get; private set; }
        public static string FluentIconFont { get; private set; }

        public static Color BgSurface { get; private set; }
        public static Color BgHeaderFallback { get; private set; }
        public static Color HeaderDivider { get; private set; }
        public static Color BgCard { get; private set; }
        public static Color BorderCard { get; private set; }
        public static Color DividerCard { get; private set; }

        public static Color BgInput { get; private set; }
        public static Color BgInputFocused { get; private set; }
        public static Color BorderInput { get; private set; }
        public static Color InputBottomIdle { get; private set; }

        public static Color BgControl { get; private set; }
        public static Color BgControlHover { get; private set; }
        public static Color BgControlPressed { get; private set; }
        public static Color BgControlDisabled { get; private set; }
        public static Color BorderControl { get; private set; }
        public static Color BorderControlHover { get; private set; }
        public static Color EdgeTop { get; private set; }
        public static Color EdgeBottom { get; private set; }
        public static Color AccentEdgeTop { get; private set; }
        public static Color AccentEdgeBottom { get; private set; }
        public static Color SpecularCard { get; private set; }

        public static Color Accent { get; private set; }
        public static Color AccentHover { get; private set; }
        public static Color AccentPressed { get; private set; }
        public static Color AccentText { get; private set; }
        public static Color BadgeRingStart { get; private set; }
        public static Color BadgeRingEnd { get; private set; }

        public static Color TextPrimary { get; private set; }
        public static Color TextSecondary { get; private set; }
        public static Color TextDim { get; private set; }

        public static Color ToggleOffBg { get; private set; }
        public static Color ToggleOffBorder { get; private set; }
        public static Color ToggleOffBorderHover { get; private set; }
        public static Color ToggleOffKnob { get; private set; }
        public static Color ProgressTrack { get; private set; }

        public static Color StatusSuccess { get; private set; }
        public static Color StatusError { get; private set; }

        public static Color CaptionHover { get; private set; }
        public static Color CaptionPressed { get; private set; }
        public static readonly Color CaptionCloseHover = Color.FromArgb(255, 196, 43, 28);
        public static readonly Color CaptionClosePressed = Color.FromArgb(255, 178, 39, 26);

        static SetupTheme()
        {
            FluentIconFont = ResolveFluentIconFont();
            Initialize(null);
        }

        public static void Initialize(bool? forceLight)
        {
            ForcedLight = forceLight;
            IsLight = forceLight.HasValue ? forceLight.Value : DetectSystemLightTheme();

            if (IsLight)
            {
                BgSurface = Color.FromArgb(249, 249, 249);         // #F9F9F9
                BgHeaderFallback = Color.FromArgb(243, 243, 243);  // #F3F3F3
                HeaderDivider = Color.FromArgb(228, 228, 228);     // #E4E4E4
                BgCard = Color.FromArgb(253, 253, 253);            // #FDFDFD
                BorderCard = Color.FromArgb(228, 228, 228);
                DividerCard = Color.FromArgb(234, 234, 234);

                BgInput = Color.FromArgb(255, 255, 255);
                BgInputFocused = Color.FromArgb(255, 255, 255);
                BorderInput = Color.FromArgb(216, 216, 216);
                InputBottomIdle = Color.FromArgb(134, 134, 134);

                BgControl = Color.FromArgb(254, 254, 254);
                BgControlHover = Color.FromArgb(246, 246, 246);
                BgControlPressed = Color.FromArgb(238, 238, 238);
                BgControlDisabled = Color.FromArgb(243, 243, 243);
                BorderControl = Color.FromArgb(216, 216, 216);
                BorderControlHover = Color.FromArgb(196, 196, 196);
                EdgeTop = Color.FromArgb(180, 255, 255, 255);
                EdgeBottom = Color.FromArgb(36, 0, 0, 0);
                AccentEdgeTop = Color.FromArgb(45, 255, 255, 255);
                AccentEdgeBottom = Color.FromArgb(52, 0, 0, 0);
                SpecularCard = Color.FromArgb(0, 255, 255, 255);

                TextPrimary = Color.FromArgb(24, 24, 24);
                TextSecondary = Color.FromArgb(88, 88, 88);
                TextDim = Color.FromArgb(110, 110, 110); // #6E6E6E -> >5.0:1 WCAG AA

                ToggleOffBg = Color.FromArgb(246, 246, 246);
                ToggleOffBorder = Color.FromArgb(132, 132, 132);
                ToggleOffBorderHover = Color.FromArgb(92, 92, 92);
                ToggleOffKnob = Color.FromArgb(92, 92, 92);
                ProgressTrack = Color.FromArgb(216, 216, 216);

                StatusSuccess = Color.FromArgb(15, 123, 15);
                StatusError = Color.FromArgb(196, 43, 28);

                CaptionHover = Color.FromArgb(16, 0, 0, 0);
                CaptionPressed = Color.FromArgb(28, 0, 0, 0);
            }
            else
            {
                BgSurface = Color.FromArgb(32, 32, 32);            // #202020 pure neutral
                BgHeaderFallback = Color.FromArgb(32, 32, 32);
                HeaderDivider = Color.FromArgb(48, 48, 48);
                BgCard = Color.FromArgb(43, 43, 43);               // #2B2B2B
                BorderCard = Color.FromArgb(56, 56, 56);
                DividerCard = Color.FromArgb(56, 56, 56);

                BgInput = Color.FromArgb(36, 36, 36);
                BgInputFocused = Color.FromArgb(30, 30, 30);
                BorderInput = Color.FromArgb(64, 64, 64);
                InputBottomIdle = Color.FromArgb(152, 152, 152);

                BgControl = Color.FromArgb(52, 52, 52);
                BgControlHover = Color.FromArgb(62, 62, 62);
                BgControlPressed = Color.FromArgb(42, 42, 42);
                BgControlDisabled = Color.FromArgb(40, 40, 40);
                BorderControl = Color.FromArgb(68, 68, 68);
                BorderControlHover = Color.FromArgb(84, 84, 84);
                EdgeTop = Color.FromArgb(24, 255, 255, 255);
                EdgeBottom = Color.FromArgb(42, 0, 0, 0);
                AccentEdgeTop = Color.FromArgb(52, 255, 255, 255);
                AccentEdgeBottom = Color.FromArgb(48, 0, 0, 0);
                SpecularCard = Color.FromArgb(12, 255, 255, 255);

                TextPrimary = Color.FromArgb(255, 255, 255);
                TextSecondary = Color.FromArgb(200, 200, 200);
                TextDim = Color.FromArgb(154, 154, 154);

                ToggleOffBg = Color.FromArgb(34, 34, 34);
                ToggleOffBorder = Color.FromArgb(152, 152, 152);
                ToggleOffBorderHover = Color.FromArgb(190, 190, 190);
                ToggleOffKnob = Color.FromArgb(208, 208, 208);
                ProgressTrack = Color.FromArgb(76, 76, 76);

                StatusSuccess = Color.FromArgb(108, 203, 95);
                StatusError = Color.FromArgb(255, 153, 164);

                CaptionHover = Color.FromArgb(24, 255, 255, 255);
                CaptionPressed = Color.FromArgb(14, 255, 255, 255);
            }

            Color light2, baseAcc, dark1;
            ReadSystemAccentColors(out light2, out baseAcc, out dark1);

            Accent = IsLight ? dark1 : light2;
            AccentHover = Composite(Accent, BgSurface, 0.90);
            AccentPressed = Composite(Accent, BgSurface, 0.80);
            AccentText = BestTextColor(Accent);
            BadgeRingStart = light2;
            BadgeRingEnd = baseAcc;
        }

        private static bool IsTransparencyEnabled()
        {
            if (SystemInformation.HighContrast) return false;
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (rk != null)
                    {
                        object v = rk.GetValue("EnableTransparency");
                        if (v != null) return Convert.ToInt32(v) != 0;
                    }
                }
            }
            catch { }
            return true;
        }

        private static void ReadSystemAccentColors(out Color light2, out Color baseAcc, out Color dark1)
        {
            try
            {
                var ui = new UISettings();
                var cL2 = ui.GetColorValue(UIColorType.AccentLight2);
                var cB = ui.GetColorValue(UIColorType.Accent);
                var cD1 = ui.GetColorValue(UIColorType.AccentDark1);
                light2 = Color.FromArgb(255, cL2.R, cL2.G, cL2.B);
                baseAcc = Color.FromArgb(255, cB.R, cB.G, cB.B);
                dark1 = Color.FromArgb(255, cD1.R, cD1.G, cD1.B);
                return;
            }
            catch { }

            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    byte[] data = rk != null ? rk.GetValue("AccentPalette") as byte[] : null;
                    if (data != null && data.Length >= 28)
                    {
                        light2 = Color.FromArgb(255, data[4], data[5], data[6]);
                        baseAcc = Color.FromArgb(255, data[12], data[13], data[14]);
                        dark1 = Color.FromArgb(255, data[16], data[17], data[18]);
                        return;
                    }
                }
            }
            catch { }

            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    object raw = rk != null ? rk.GetValue("AccentColor") : null;
                    if (raw != null)
                    {
                        uint abgr = unchecked((uint)Convert.ToInt32(raw));
                        baseAcc = Color.FromArgb(255, (int)(abgr & 0xFF), (int)((abgr >> 8) & 0xFF), (int)((abgr >> 16) & 0xFF));
                        light2 = Composite(Color.White, baseAcc, 0.28);
                        dark1 = Composite(Color.Black, baseAcc, 0.12);
                        return;
                    }
                }
            }
            catch { }

            light2 = Color.FromArgb(96, 205, 255);
            baseAcc = Color.FromArgb(0, 120, 212);
            dark1 = Color.FromArgb(0, 103, 192);
        }

        public static Color Composite(Color fg, Color bg, double opacity)
        {
            double a = Math.Max(0.0, Math.Min(1.0, opacity));
            return Color.FromArgb(
                255,
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.R * a + bg.R * (1.0 - a)))),
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.G * a + bg.G * (1.0 - a)))),
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.B * a + bg.B * (1.0 - a)))));
        }

        private static double LinearChannel(byte v)
        {
            double c = v / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        public static double ContrastRatio(Color a, Color b)
        {
            double la = 0.2126 * LinearChannel(a.R) + 0.7152 * LinearChannel(a.G) + 0.0722 * LinearChannel(a.B);
            double lb = 0.2126 * LinearChannel(b.R) + 0.7152 * LinearChannel(b.G) + 0.0722 * LinearChannel(b.B);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        public static Color BestTextColor(Color background)
        {
            return ContrastRatio(Color.Black, background) >= ContrastRatio(Color.White, background)
                ? Color.FromArgb(20, 20, 20)
                : Color.White;
        }

        private static string ResolveFluentIconFont()
        {
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    bool hasFluent = false, hasMdl2 = false;
                    foreach (var fam in fc.Families)
                    {
                        if (string.Equals(fam.Name, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase)) hasFluent = true;
                        else if (string.Equals(fam.Name, "Segoe MDL2 Assets", StringComparison.OrdinalIgnoreCase)) hasMdl2 = true;
                    }
                    if (hasFluent) return "Segoe Fluent Icons";
                    if (hasMdl2) return "Segoe MDL2 Assets";
                }
            }
            catch { }
            return null;
        }

        private static bool DetectSystemLightTheme()
        {
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (rk == null) return false;
                    object raw = rk.GetValue("AppsUseLightTheme");
                    if (raw == null) return false;
                    return Convert.ToInt32(raw) != 0;
                }
            }
            catch { return false; }
        }

        public static void ApplyWin11Glass(IntPtr hwnd, int glassTopHeight)
        {
            if (hwnd == IntPtr.Zero) { BackdropAvailable = false; return; }
            try
            {
                int dark = IsLight ? 0 : 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            }
            catch { }

            if (!IsTransparencyEnabled())
            {
                ResetGlass(hwnd);
                return;
            }

            try
            {
                int acrylic = 3; // DWMSBT_TRANSIENTWINDOW
                int hr = DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int));
                if (hr < 0)
                {
                    int mica = 2; // DWMSBT_MAINWINDOW
                    hr = DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));
                }
                if (hr < 0)
                {
                    ResetGlass(hwnd);
                    return;
                }

                var margins = new MARGINS { Left = 0, Right = 0, Top = glassTopHeight, Bottom = 0 };
                if (DwmExtendFrameIntoClientArea(hwnd, ref margins) < 0)
                {
                    ResetGlass(hwnd);
                    return;
                }

                BackdropAvailable = true;
            }
            catch
            {
                ResetGlass(hwnd);
            }

            try
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0004 | 0x0010 | 0x0020);
            }
            catch { }
        }

        private static void ResetGlass(IntPtr hwnd)
        {
            BackdropAvailable = false;
            try
            {
                var zero = new MARGINS();
                DwmExtendFrameIntoClientArea(hwnd, ref zero);
                int none = 1;
                DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));
            }
            catch { }
        }
    }

    sealed class SurfacePanel : Panel
    {
        public SurfacePanel()
        {
            DoubleBuffered = true;
            BackColor = SetupTheme.BgSurface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(SetupTheme.HeaderDivider, 1f))
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }

    sealed class MonoCard : Panel
    {
        public Color FillColor = SetupTheme.BgCard;
        public Color BorderColor = SetupTheme.BorderCard;
        public int Radius = SetupTheme.RadiusCard;
        public bool BottomFocusBar;
        public bool InputFocused;

        public MonoCard() { DoubleBuffered = true; BackColor = SetupTheme.BgSurface; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : SetupTheme.BgSurface))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            Color fillCol = (BottomFocusBar && InputFocused) ? SetupTheme.BgInputFocused : FillColor;
            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(fillCol))
            using (var pen = new Pen(BorderColor, 1f)) { e.Graphics.FillPath(fill, p); e.Graphics.DrawPath(pen, p); }

            if (BottomFocusBar)
            {
                float pad = Radius * 0.65f;
                float lh = InputFocused ? 2f : 1f;
                using (var b = new SolidBrush(InputFocused ? SetupTheme.Accent : SetupTheme.InputBottomIdle))
                    e.Graphics.FillRectangle(b, pad, Height - lh - 0.5f, Width - pad * 2f, lh);
            }
            else if (SetupTheme.SpecularCard.A > 0)
            {
                DrawUtil.DrawHorizontalEdge(e.Graphics, 0.5f, 1.1f, Width - 1.5f, Radius, SetupTheme.SpecularCard);
            }
        }
    }

    sealed class MonoBtn : Control
    {
        public bool IsAccent;
        public int Radius = SetupTheme.RadiusControl;
        public int IconType; // 0=none, 1=folder (\uE8B7), 2=download (\uE896)
        private bool _hover, _down;

        public MonoBtn()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9f);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg, bd, tc;
            if (!Enabled)
            {
                bg = SetupTheme.BgControlDisabled;
                bd = SetupTheme.BorderCard;
                tc = SetupTheme.TextDim;
            }
            else if (IsAccent)
            {
                Color parentBg = Parent != null ? Parent.BackColor : SetupTheme.BgSurface;
                double op = _down ? 0.80 : (_hover ? 0.90 : 1.0);
                bg = SetupTheme.Composite(SetupTheme.Accent, parentBg, op);
                bd = bg;
                tc = SetupTheme.BestTextColor(bg);
            }
            else
            {
                bg = _down ? SetupTheme.BgControlPressed : (_hover ? SetupTheme.BgControlHover : SetupTheme.BgControl);
                bd = _hover ? SetupTheme.BorderControlHover : SetupTheme.BorderControl;
                tc = _down ? SetupTheme.TextSecondary : SetupTheme.TextPrimary;
            }

            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var f = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f))
            {
                g.FillPath(f, p);
                g.DrawPath(pen, p);
            }

            if (Enabled && !_down)
            {
                DrawUtil.DrawHorizontalEdge(g, 0.5f, 1.0f, Width - 1.5f, Radius, IsAccent ? SetupTheme.AccentEdgeTop : SetupTheme.EdgeTop);
                DrawUtil.DrawHorizontalEdge(g, 0.5f, Height - 1.1f, Width - 1.5f, Radius, IsAccent ? SetupTheme.AccentEdgeBottom : SetupTheme.EdgeBottom);
            }

            using (var tb = new SolidBrush(tc))
            {
                if (IconType == 0)
                {
                    g.DrawString(Text, Font, tb, new RectangleF(0, 0, Width, Height), DrawUtil.SfCenter);
                }
                else
                {
                    float isz = 13.5f, gap = 6f;
                    SizeF tsz = g.MeasureString(Text, Font, Width, StringFormat.GenericTypographic);
                    float sx = Math.Max(8f, (Width - (isz + gap + tsz.Width)) * 0.5f);
                    float sy = (Height - isz) * 0.5f;
                    DrawButtonIcon(g, IconType, sx, sy, isz, tc);
                    g.DrawString(Text, Font, tb, new RectangleF(sx + isz + gap - 1f, 0, Width - (sx + isz + gap) + 2f, Height), DrawUtil.SfNear);
                }
            }
        }

        private static void DrawButtonIcon(Graphics g, int type, float x, float y, float sz, Color col)
        {
            if (SetupTheme.FluentIconFont != null)
            {
                string glyph = type == 1 ? "\uE8B7" : "\uE896";
                TextRenderingHint prev = g.TextRenderingHint;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var f = new Font(SetupTheme.FluentIconFont, sz, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(col))
                    g.DrawString(glyph, f, b, new RectangleF(x - 1f, y - 0.5f, sz + 2f, sz + 2f), DrawUtil.SfCenter);
                g.TextRenderingHint = prev;
                return;
            }

            GraphicsState st = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(sz / 16f, sz / 16f);
            using (var pen = new Pen(col, 1.5f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                if (type == 1)
                {
                    g.DrawLines(pen, new[] { new PointF(1.8f, 4.2f), new PointF(1.8f, 12.6f), new PointF(14.2f, 12.6f), new PointF(14.2f, 5.2f), new PointF(7.6f, 5.2f), new PointF(6.1f, 3.4f), new PointF(2.6f, 3.4f), new PointF(1.8f, 4.2f) });
                }
                else if (type == 2)
                {
                    g.DrawLine(pen, 8f, 2.2f, 8f, 10.6f);
                    g.DrawLines(pen, new[] { new PointF(4.8f, 7.8f), new PointF(8f, 11f), new PointF(11.2f, 7.8f) });
                    g.DrawLine(pen, 2.6f, 13.6f, 13.4f, 13.6f);
                }
            }
            g.Restore(st);
        }
    }

    sealed class MonoToggle : Control
    {
        private bool _checked = true, _hover;
        public bool Checked { get { return _checked; } set { _checked = value; Invalidate(); } }
        public MonoToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); Height = 26; }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left) { _checked = !_checked; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float pw = 40f, ph = 20f, py = (Height - ph) * 0.5f;
            if (_checked)
            {
                using (var pill = DrawUtil.RoundedRect(0.5f, py, pw - 1f, ph, ph * 0.5f))
                using (var fill = new SolidBrush(!Enabled ? SetupTheme.ProgressTrack : (_hover ? SetupTheme.AccentHover : SetupTheme.Accent)))
                    g.FillPath(fill, pill);
                float kd = (_hover && Enabled) ? 13f : 12f;
                using (var kb = new SolidBrush(!Enabled ? SetupTheme.TextDim : SetupTheme.AccentText))
                    g.FillEllipse(kb, pw - kd - 4f, py + (ph - kd) * 0.5f, kd, kd);
            }
            else
            {
                using (var pill = DrawUtil.RoundedRect(0.5f, py + 0.5f, pw - 1.5f, ph - 1f, (ph - 1f) * 0.5f))
                using (var fill = new SolidBrush(SetupTheme.ToggleOffBg))
                using (var pen = new Pen(_hover && Enabled ? SetupTheme.ToggleOffBorderHover : SetupTheme.ToggleOffBorder, 1.2f))
                { g.FillPath(fill, pill); g.DrawPath(pen, pill); }
                float kd = (_hover && Enabled) ? 13f : 12f;
                using (var kb = new SolidBrush(!Enabled ? SetupTheme.TextDim : SetupTheme.ToggleOffKnob))
                    g.FillEllipse(kb, 4f, py + (ph - kd) * 0.5f, kd, kd);
            }
            Color tc = !Enabled ? SetupTheme.TextDim : (_checked ? SetupTheme.TextPrimary : SetupTheme.TextSecondary);
            using (var tb = new SolidBrush(tc))
                g.DrawString(Text, Font, tb, new RectangleF(pw + 10f, 0, Width - pw - 10f, Height), DrawUtil.SfNear);
        }
    }

    sealed class MonoProgress : Control
    {
        private int _val;
        public int Value { get { return _val; } set { _val = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
        public MonoProgress() { DoubleBuffered = true; Height = 6; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float th = 3f, ty = (Height - th) * 0.5f;
            using (var bg = DrawUtil.RoundedRect(0, ty, Width - 1f, th, th * 0.5f))
            using (var b = new SolidBrush(SetupTheme.ProgressTrack)) e.Graphics.FillPath(b, bg);
            if (_val > 0)
            {
                float fw = Math.Max(6f, (Width - 1f) * _val / 100f);
                using (var fg = DrawUtil.RoundedRect(0, 0.5f, fw, Height - 1f, (Height - 1f) * 0.5f))
                using (var b = new SolidBrush(SetupTheme.Accent)) e.Graphics.FillPath(b, fg);
            }
        }
    }

    sealed class SetupForm : Form
    {
        private const int WinWidth = 540;
        private const int WinHeight = 430;
        private const int HeaderHeight = 84;
        private const int CaptionDragHeight = 42;
        private const int CaptionBtnWidth = 46;
        private const int CaptionBtnHeight = 32;

        private const int WM_SYSCOLORCHANGE = 0x0015;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_SETICON = 0x0080;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCPAINT = 0x0085;
        private const int WM_NCACTIVATE = 0x0086;
        private const int WM_NCLBUTTONDBLCLK = 0x00A3;
        private const int WM_THEMECHANGED = 0x031A;
        private const int WM_DWMCOMPOSITIONCHANGED = 0x031E;
        private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        private const int SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        private readonly bool _offscreenPreview;
        private readonly SurfacePanel _surface;
        private readonly MonoCard _card;
        private readonly MonoCard _dirWrap;
        private readonly Panel _cardDivider;
        private readonly Label _lblInstallTitle;
        private readonly Label _lblNote;
        private readonly TextBox _txtDir;
        private readonly MonoBtn _btnBrowse;
        private readonly MonoToggle _togAutoStart;
        private readonly MonoToggle _togDesktop;
        private readonly MonoToggle _togStartMenu;
        private readonly MonoToggle _togLaunch;
        private readonly MonoProgress _progress;
        private readonly Label _lblStatus;
        private readonly MonoBtn _btnInstall;
        private readonly MonoBtn _btnClose;

        // Cached 32-bit PArgb DIB for zero-allocation glass header rendering
        private IntPtr _hdrMemDc, _hdrDib, _hdrOldObj, _hdrBits;
        private int _hdrW, _hdrH;
        private UISettings _uiSettings;
        private System.Windows.Forms.Timer _themeSyncTimer;
        private Icon _iconBig;
        private Icon _iconSmall;

        private Rectangle _rcMin;
        private Rectangle _rcClose;
        private int _hoverCap; // 0=none, 1=min, 2=close
        private int _downCap;
        private bool _windowActive = true;
        private bool _installing;
        private bool _installed;
        private string _installedExe;

        public SetupForm(bool previewMode)
        {
            _offscreenPreview = previewMode;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            DoubleBuffered = false;

            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = false;
            MaximizeBox = false;
            MinimizeBox = true;
            Text = "";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(WinWidth, WinHeight);
            MinimumSize = new Size(WinWidth, WinHeight);
            MaximumSize = new Size(WinWidth, WinHeight);
            BackColor = SetupTheme.BgSurface;
            ForeColor = SetupTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);
            RefreshSetupIcons();

            UpdateCaptionRects();

            // Opaque WinUI 3 Layer-1 surface below y = 84
            _surface = new SurfacePanel
            {
                Location = new Point(0, HeaderHeight),
                Size = new Size(WinWidth, WinHeight - HeaderHeight),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(_surface);

            // Main Options Card
            _card = new MonoCard
            {
                Location = new Point(22, 16),
                Size = new Size(496, 226),
                FillColor = SetupTheme.BgCard,
                BorderColor = SetupTheme.BorderCard
            };
            _surface.Controls.Add(_card);

            _lblInstallTitle = new Label
            {
                Text = "安装位置",
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                ForeColor = SetupTheme.TextPrimary,
                BackColor = SetupTheme.BgCard,
                Location = new Point(20, 14),
                Size = new Size(100, 20)
            };
            _card.Controls.Add(_lblInstallTitle);

            _dirWrap = new MonoCard
            {
                Location = new Point(20, 38),
                Size = new Size(364, 30),
                FillColor = SetupTheme.BgInput,
                BorderColor = SetupTheme.BorderInput,
                Radius = SetupTheme.RadiusControl,
                BottomFocusBar = true,
                BackColor = SetupTheme.BgCard
            };
            _card.Controls.Add(_dirWrap);

            _txtDir = new TextBox
            {
                Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P22Display"),
                Location = new Point(10, 6),
                Size = new Size(344, 20),
                BackColor = SetupTheme.BgInput,
                ForeColor = SetupTheme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 9.5f)
            };
            _txtDir.GotFocus += (s, e) => { _dirWrap.InputFocused = true; _txtDir.BackColor = SetupTheme.BgInputFocused; _dirWrap.Invalidate(); };
            _txtDir.LostFocus += (s, e) => { _dirWrap.InputFocused = false; _txtDir.BackColor = SetupTheme.BgInput; _dirWrap.Invalidate(); };
            _dirWrap.Click += (s, e) => _txtDir.Focus();
            _dirWrap.Controls.Add(_txtDir);

            _btnBrowse = new MonoBtn
            {
                Text = "浏览",
                IconType = 1,
                Location = new Point(392, 38),
                Size = new Size(84, 30),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                BackColor = SetupTheme.BgCard
            };
            _btnBrowse.Click += (s, e) => BrowseFolder();
            _card.Controls.Add(_btnBrowse);

            _cardDivider = new Panel
            {
                Location = new Point(20, 80),
                Size = new Size(456, 1),
                BackColor = SetupTheme.DividerCard
            };
            _card.Controls.Add(_cardDivider);

            _togAutoStart = new MonoToggle { Text = "开机静默自启动（计划任务无弹窗，推荐）", Checked = true, Location = new Point(20, 92), Size = new Size(456, 26), BackColor = SetupTheme.BgCard };
            _togDesktop = new MonoToggle { Text = "创建桌面快捷方式", Checked = true, Location = new Point(20, 123), Size = new Size(220, 26), BackColor = SetupTheme.BgCard };
            _togStartMenu = new MonoToggle { Text = "创建开始菜单快捷方式", Checked = true, Location = new Point(252, 123), Size = new Size(224, 26), BackColor = SetupTheme.BgCard };
            _togLaunch = new MonoToggle { Text = "安装完成后立即启动 P22 Display", Checked = true, Location = new Point(20, 154), Size = new Size(456, 26), BackColor = SetupTheme.BgCard };
            _card.Controls.Add(_togAutoStart);
            _card.Controls.Add(_togDesktop);
            _card.Controls.Add(_togStartMenu);
            _card.Controls.Add(_togLaunch);

            _lblNote = new Label
            {
                Text = "用户配置与方案将独立保存在 LocalAppData，升级不丢失、卸载可清理",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = SetupTheme.TextDim,
                BackColor = SetupTheme.BgCard,
                Location = new Point(20, 192),
                Size = new Size(456, 18)
            };
            _card.Controls.Add(_lblNote);

            if (!previewMode)
            {
                try
                {
                    _uiSettings = new UISettings();
                    _uiSettings.ColorValuesChanged += OnWinRtColorsChanged;
                }
                catch { }
                _themeSyncTimer = new System.Windows.Forms.Timer { Interval = 100 };
                _themeSyncTimer.Tick += (s, e) => { _themeSyncTimer.Stop(); RefreshLiveTheme(); };
            }

            // Progress & status (aligned 22..518 with card above)
            _lblStatus = new Label
            {
                Text = "准备就绪，点击「立即安装」开始。",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = SetupTheme.TextSecondary,
                BackColor = SetupTheme.BgSurface,
                Location = new Point(22, 254),
                Size = new Size(496, 20)
            };
            _surface.Controls.Add(_lblStatus);

            _progress = new MonoProgress
            {
                Location = new Point(22, 278),
                Size = new Size(496, 6),
                Value = 0,
                BackColor = SetupTheme.BgSurface
            };
            _surface.Controls.Add(_progress);

            _btnInstall = new MonoBtn
            {
                Text = "立即安装",
                IconType = 2,
                IsAccent = true,
                Location = new Point(298, 296),
                Size = new Size(126, 34),
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                BackColor = SetupTheme.BgSurface
            };
            _btnInstall.Click += (s, e) => OnInstallOrFinish();
            _surface.Controls.Add(_btnInstall);

            _btnClose = new MonoBtn
            {
                Text = "取消",
                Location = new Point(432, 296),
                Size = new Size(86, 34),
                BackColor = SetupTheme.BgSurface
            };
            _btnClose.Click += (s, e) => Close();
            _surface.Controls.Add(_btnClose);
        }

        private void UpdateCaptionRects()
        {
            int w = ClientSize.Width > 0 ? ClientSize.Width : WinWidth;
            _rcClose = new Rectangle(w - CaptionBtnWidth, 0, CaptionBtnWidth, CaptionBtnHeight);
            _rcMin = new Rectangle(w - CaptionBtnWidth * 2, 0, CaptionBtnWidth, CaptionBtnHeight);
        }

        private void InvalidateHeader()
        {
            Invalidate(new Rectangle(0, 0, Width, HeaderHeight), false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetupTheme.ApplyWin11Glass(Handle, HeaderHeight);
            ApplySetupWindowIcons();
            Size = new Size(WinWidth, WinHeight);
            UpdateCaptionRects();
            if (_surface != null)
                _surface.Bounds = new Rectangle(0, HeaderHeight, WinWidth, WinHeight - HeaderHeight);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateCaptionRects();
            if (_surface != null && ClientSize.Height > HeaderHeight)
                _surface.Bounds = new Rectangle(0, HeaderHeight, ClientSize.Width, ClientSize.Height - HeaderHeight);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = _btnInstall;
            _txtDir.SelectionStart = _txtDir.Text.Length;
            _txtDir.SelectionLength = 0;
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _windowActive = true;
            InvalidateHeader();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            _windowActive = false;
            _hoverCap = 0;
            _downCap = 0;
            InvalidateHeader();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next = _rcClose.Contains(e.Location) ? 2 : (_rcMin.Contains(e.Location) ? 1 : 0);
            if (next != _hoverCap)
            {
                _hoverCap = next;
                InvalidateHeader();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverCap != 0 || _downCap != 0)
            {
                _hoverCap = 0;
                _downCap = 0;
                InvalidateHeader();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int hit = _rcClose.Contains(e.Location) ? 2 : (_rcMin.Contains(e.Location) ? 1 : 0);
                if (hit != 0)
                {
                    _downCap = hit;
                    _hoverCap = hit;
                    InvalidateHeader();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_installing && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _downCap != 0)
            {
                int pressed = _downCap;
                _downCap = 0;
                InvalidateHeader();
                if (pressed == 2 && _rcClose.Contains(e.Location) && !_installing) Close();
                else if (pressed == 1 && _rcMin.Contains(e.Location)) WindowState = FormWindowState.Minimized;
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Top 84px is DWM Acrylic glass painted via 32-bit premultiplied ARGB DIB in OnPaint;
            // below y=84 is covered by opaque SurfacePanel.
            if (e.ClipRectangle.Bottom > HeaderHeight)
            {
                using (var b = new SolidBrush(SetupTheme.BgSurface))
                    e.Graphics.FillRectangle(b, 0, HeaderHeight, Width, Math.Max(0, Height - HeaderHeight));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (e.ClipRectangle.Top < HeaderHeight)
                PaintGlassHeader(e.Graphics, ClientSize.Width, HeaderHeight);
        }

        private bool EnsureHeaderDib(IntPtr destHdc, int w, int h)
        {
            if (w <= 0 || h <= 0) return false;
            if (_hdrMemDc != IntPtr.Zero && _hdrDib != IntPtr.Zero && _hdrW == w && _hdrH == h) return true;
            ReleaseHeaderDib();

            _hdrMemDc = CreateCompatibleDC(destHdc);
            if (_hdrMemDc == IntPtr.Zero) return false;

            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            _hdrDib = CreateDIBSection(_hdrMemDc, ref bmi, 0, out _hdrBits, IntPtr.Zero, 0);
            if (_hdrDib == IntPtr.Zero || _hdrBits == IntPtr.Zero) { ReleaseHeaderDib(); return false; }

            _hdrOldObj = SelectObject(_hdrMemDc, _hdrDib);
            if (_hdrOldObj == IntPtr.Zero) { ReleaseHeaderDib(); return false; }
            _hdrW = w;
            _hdrH = h;
            return true;
        }

        private void ReleaseHeaderDib()
        {
            if (_hdrMemDc != IntPtr.Zero)
            {
                if (_hdrOldObj != IntPtr.Zero) { SelectObject(_hdrMemDc, _hdrOldObj); _hdrOldObj = IntPtr.Zero; }
                if (_hdrDib != IntPtr.Zero) { DeleteObject(_hdrDib); _hdrDib = IntPtr.Zero; }
                DeleteDC(_hdrMemDc);
                _hdrMemDc = IntPtr.Zero;
            }
            _hdrBits = IntPtr.Zero;
            _hdrW = 0;
            _hdrH = 0;
        }

        private void PaintGlassHeader(Graphics targetGraphics, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            IntPtr destHdc = targetGraphics.GetHdc();
            try
            {
                if (!EnsureHeaderDib(destHdc, w, h)) return;

                using (var bmp = new Bitmap(_hdrW, _hdrH, _hdrW * 4, PixelFormat.Format32bppPArgb, _hdrBits))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    bool liveGlass = !_offscreenPreview && SetupTheme.BackdropAvailable;
                    g.Clear(liveGlass ? Color.Transparent : SetupTheme.BgHeaderFallback);

                    if (liveGlass)
                    {
                        // Material luminosity wash: keeps Light header airy & WCAG-compliant even over dark wallpapers
                        Color wash = SetupTheme.IsLight
                            ? Color.FromArgb(165, 255, 255, 255)
                            : Color.FromArgb(24, 0, 0, 0);
                        using (var wb = new SolidBrush(wash))
                            g.FillRectangle(wb, 0, 0, w, h);
                    }

                    DrawHeaderContent(g, w, h);
                }

                BitBlt(destHdc, 0, 0, w, h, _hdrMemDc, 0, 0, SRCCOPY);
            }
            finally
            {
                targetGraphics.ReleaseHdc(destHdc);
            }
        }

        private void DrawHeaderContent(Graphics g, int w, int h)
        {
            // Logo badge (48x48, vertically centered in 84px glass header)
            DrawUtil.DrawLogoBadge(g, 22f, 18f);

            // Title & subtitle
            using (var fTitle = new Font("Segoe UI", 16f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(SetupTheme.TextPrimary))
                g.DrawString("P22 Display", fTitle, bTitle, new PointF(80f, 17f));

            using (var fSub = new Font("Microsoft YaHei UI", 8.4f))
            using (var bSub = new SolidBrush(SetupTheme.IsLight ? Color.FromArgb(50, 50, 50) : Color.FromArgb(208, 208, 208)))
                g.DrawString("v2.2.0  ·  Windows 11 Fluent 风格 / 音频频谱 / 黑胶取色 / 零接触联动", fSub, bSub, new PointF(82f, 49f));

            // Caption Minimize button
            if (_hoverCap == 1)
            {
                using (var b = new SolidBrush(_downCap == 1 ? SetupTheme.CaptionPressed : SetupTheme.CaptionHover))
                    g.FillRectangle(b, _rcMin);
            }
            Color minCol = _windowActive ? SetupTheme.TextPrimary : SetupTheme.TextDim;
            DrawCaptionGlyph(g, _rcMin, true, minCol);

            // Caption Close button
            if (_hoverCap == 2)
            {
                using (var b = new SolidBrush(_downCap == 2 ? SetupTheme.CaptionClosePressed : SetupTheme.CaptionCloseHover))
                    g.FillRectangle(b, _rcClose);
            }
            Color closeCol = _hoverCap == 2 ? Color.White : (_windowActive ? SetupTheme.TextPrimary : SetupTheme.TextDim);
            DrawCaptionGlyph(g, _rcClose, false, closeCol);
        }

        private static void DrawCaptionGlyph(Graphics g, Rectangle rc, bool isMinimize, Color col)
        {
            if (SetupTheme.FluentIconFont != null)
            {
                string glyph = isMinimize ? "\uE921" : "\uE8BB";
                using (var f = new Font(SetupTheme.FluentIconFont, 10f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(col))
                    g.DrawString(glyph, f, b, rc, DrawUtil.SfCenter);
                return;
            }

            float cx = rc.X + rc.Width * 0.5f;
            float cy = rc.Y + rc.Height * 0.5f;
            using (var pen = new Pen(col, 1.15f))
            {
                if (isMinimize)
                {
                    g.DrawLine(pen, cx - 5f, cy, cx + 5f, cy);
                }
                else
                {
                    g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
                    g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
                }
            }
        }

        private void OnWinRtColorsChanged(UISettings sender, object args) { ScheduleThemeRefresh(); }

        private void ScheduleThemeRefresh()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    if (_themeSyncTimer != null) { _themeSyncTimer.Stop(); _themeSyncTimer.Start(); }
                    else RefreshLiveTheme();
                }));
            }
            catch { }
        }

        private void RefreshLiveTheme()
        {
            if (IsDisposed) return;
            SetupTheme.Initialize(SetupTheme.ForcedLight);
            if (IsHandleCreated) SetupTheme.ApplyWin11Glass(Handle, HeaderHeight);
            RefreshSetupIcons();

            BackColor = SetupTheme.BgSurface;
            ForeColor = SetupTheme.TextPrimary;
            _surface.BackColor = SetupTheme.BgSurface;
            _card.BackColor = SetupTheme.BgSurface;
            _card.FillColor = SetupTheme.BgCard;
            _card.BorderColor = SetupTheme.BorderCard;
            _lblInstallTitle.ForeColor = SetupTheme.TextPrimary;
            _lblInstallTitle.BackColor = SetupTheme.BgCard;
            _dirWrap.BackColor = SetupTheme.BgCard;
            _dirWrap.FillColor = SetupTheme.BgInput;
            _dirWrap.BorderColor = SetupTheme.BorderInput;
            _txtDir.BackColor = _dirWrap.InputFocused ? SetupTheme.BgInputFocused : SetupTheme.BgInput;
            _txtDir.ForeColor = SetupTheme.TextPrimary;
            _btnBrowse.BackColor = SetupTheme.BgCard;
            _cardDivider.BackColor = SetupTheme.DividerCard;
            _togAutoStart.BackColor = SetupTheme.BgCard;
            _togDesktop.BackColor = SetupTheme.BgCard;
            _togStartMenu.BackColor = SetupTheme.BgCard;
            _togLaunch.BackColor = SetupTheme.BgCard;
            _lblNote.BackColor = SetupTheme.BgCard;
            _lblNote.ForeColor = SetupTheme.TextDim;
            _lblStatus.BackColor = SetupTheme.BgSurface;
            if (!_installed) _lblStatus.ForeColor = SetupTheme.TextSecondary;
            _progress.BackColor = SetupTheme.BgSurface;
            _btnInstall.BackColor = SetupTheme.BgSurface;
            _btnClose.BackColor = SetupTheme.BgSurface;
            Invalidate(true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SETTINGCHANGE || m.Msg == WM_THEMECHANGED || m.Msg == WM_SYSCOLORCHANGE ||
                m.Msg == WM_DWMCOMPOSITIONCHANGED || m.Msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                ScheduleThemeRefresh();
            }
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCLBUTTONDBLCLK)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCACTIVATE)
            {
                m.LParam = new IntPtr(-1);
                base.WndProc(ref m);
                InvalidateHeader();
                return;
            }
            if (m.Msg == WM_NCPAINT)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCHITTEST)
            {
                int lp = unchecked((int)(long)m.LParam);
                int sx = (short)(lp & 0xFFFF);
                int sy = (short)((lp >> 16) & 0xFFFF);
                Point pt = PointToClient(new Point(sx, sy));
                if (_rcClose.Contains(pt) || _rcMin.Contains(pt))
                {
                    m.Result = (IntPtr)1; // HTCLIENT
                    return;
                }
                if (pt.Y >= 0 && pt.Y < CaptionDragHeight)
                {
                    m.Result = (IntPtr)2; // HTCAPTION
                    return;
                }
                m.Result = (IntPtr)1; // HTCLIENT (fixed-size non-resizable window)
                return;
            }
            base.WndProc(ref m);
        }

        private void BrowseFolder()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择 P22 Display 安装目录";
                dlg.SelectedPath = _txtDir.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string p = dlg.SelectedPath;
                    if (!p.EndsWith("P22Display", StringComparison.OrdinalIgnoreCase))
                        p = Path.Combine(p, "P22Display");
                    _txtDir.Text = p;
                }
            }
        }

        private void OnInstallOrFinish()
        {
            if (_installed)
            {
                if (_togLaunch.Checked && File.Exists(_installedExe))
                {
                    try { Process.Start(new ProcessStartInfo(_installedExe) { WorkingDirectory = Path.GetDirectoryName(_installedExe) }); }
                    catch { }
                }
                Close();
                return;
            }

            string targetDir = _txtDir.Text.Trim();
            if (string.IsNullOrEmpty(targetDir))
            {
                MessageBox.Show(this, "请指定有效的安装目录。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _installing = true;
            _btnInstall.Enabled = false;
            _btnBrowse.Enabled = false;
            _btnClose.Enabled = false;
            _txtDir.ReadOnly = true;
            _togAutoStart.Enabled = false;
            _togDesktop.Enabled = false;
            _togStartMenu.Enabled = false;

            bool autoStart = _togAutoStart.Checked;
            bool desk = _togDesktop.Checked;
            bool sm = _togStartMenu.Checked;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    InstallerEngine.Install(targetDir, autoStart, desk, sm, (pct, msg) =>
                    {
                        SafeUiInvoke(() =>
                        {
                            _progress.Value = pct;
                            _lblStatus.Text = msg;
                        });
                    });

                    SafeUiInvoke(() =>
                    {
                        _installing = false;
                        _installed = true;
                        _installedExe = Path.Combine(targetDir, "P22Display.exe");
                        _lblStatus.ForeColor = SetupTheme.StatusSuccess;
                        _lblStatus.Text = "安装成功！可在「应用和功能」中随时卸载。";
                        _btnInstall.Text = "完成";
                        _btnInstall.IconType = 0;
                        _btnInstall.Enabled = true;
                        _btnClose.Text = "关闭";
                        _btnClose.Enabled = true;
                    });
                }
                catch (Exception ex)
                {
                    SafeUiInvoke(() =>
                    {
                        _installing = false;
                        _lblStatus.ForeColor = SetupTheme.StatusError;
                        _lblStatus.Text = "安装失败：" + ex.Message;
                        _btnInstall.Enabled = true;
                        _btnBrowse.Enabled = true;
                        _btnClose.Enabled = true;
                        _txtDir.ReadOnly = false;
                        _togAutoStart.Enabled = true;
                        _togDesktop.Enabled = true;
                        _togStartMenu.Enabled = true;
                        MessageBox.Show(this, "安装失败：\n" + ex.Message, "安装错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                }
            });
        }

        private void SafeUiInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) action(); })); }
            catch { }
        }
        private void RefreshSetupIcons()
        {
            int smallSz = Math.Max(16, Math.Min(32, SystemInformation.SmallIconSize.Width));
            Icon newBig = CreateSetupIcon(48);
            Icon newSmall = CreateSetupIcon(smallSz);
            Icon oldBig = _iconBig, oldSmall = _iconSmall;
            _iconBig = newBig;
            _iconSmall = newSmall;
            Icon = _iconBig;
            ApplySetupWindowIcons();
            if (oldBig != null) oldBig.Dispose();
            if (oldSmall != null) oldSmall.Dispose();
        }

        private void ApplySetupWindowIcons()
        {
            if (!IsHandleCreated) return;
            if (_iconBig != null) SendMessage(Handle, WM_SETICON, (IntPtr)1, _iconBig.Handle);
            if (_iconSmall != null) SendMessage(Handle, WM_SETICON, IntPtr.Zero, _iconSmall.Handle);
        }

        private static Icon CreateSetupIcon(int sz)
        {
            using (var bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float pad = Math.Max(1f, sz * 0.055f), w = sz - pad * 2f, r = sz * 0.25f;
                using (var sq = DrawUtil.RoundedRect(pad, pad, w, w, r))
                using (var bg = new LinearGradientBrush(new RectangleF(0, 0, sz, sz), Color.FromArgb(255, 56, 62, 74), Color.FromArgb(255, 24, 27, 34), 135f))
                using (var rim = new Pen(Color.FromArgb(105, 255, 255, 255), Math.Max(1f, sz * 0.032f)))
                {
                    g.FillPath(bg, sq);
                    g.DrawPath(rim, sq);
                }
                float inset = sz * 0.22f, ringD = sz - inset * 2f;
                using (var inner = new SolidBrush(Color.FromArgb(255, 20, 22, 28)))
                    g.FillEllipse(inner, inset, inset, ringD, ringD);
                using (var ringGrad = new LinearGradientBrush(new RectangleF(inset, inset, ringD, ringD), SetupTheme.BadgeRingStart, SetupTheme.BadgeRingEnd, 135f))
                using (var ringPen = new Pen(ringGrad, Math.Max(1.6f, sz * 0.095f)))
                    g.DrawEllipse(ringPen, inset, inset, ringD, ringD);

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
                if (_uiSettings != null)
                {
                    try { _uiSettings.ColorValuesChanged -= OnWinRtColorsChanged; } catch { }
                    _uiSettings = null;
                }
                if (_themeSyncTimer != null)
                {
                    _themeSyncTimer.Stop();
                    _themeSyncTimer.Dispose();
                    _themeSyncTimer = null;
                }
                ReleaseHeaderDib();
                Icon = null;
                if (_iconBig != null) { _iconBig.Dispose(); _iconBig = null; }
                if (_iconSmall != null) { _iconSmall.Dispose(); _iconSmall = null; }
            }
            base.Dispose(disposing);
        }
    }
}

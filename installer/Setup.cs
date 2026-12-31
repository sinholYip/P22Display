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
            bool silent = false;
            string silentDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P22Display");

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--preview" && i + 1 < args.Length) previewOut = args[++i];
                else if (a == "/s" || a == "--silent") silent = true;
                else if (a.StartsWith("/d=") && args[i].Length > 3) silentDir = args[i].Substring(3).Trim('"');
            }

            if (previewOut != null)
            {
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

                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string dest = Path.Combine(targetDir, entry.FullName);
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
                using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
            }
            finally
            {
                try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
            }
        }
    }

    // ==================== WINDOWS 11 FLUENT SETUP WIZARD UI ====================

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

        public static void DrawTopSpecular(Graphics g, float x, float y, float w, float r, Color col)
        {
            if (w <= r * 2f + 2f) return;
            using (var pen = new Pen(col, 1f))
                g.DrawLine(pen, x + r, y + 0.6f, x + w - r, y + 0.6f);
        }
    }

    static class SetupTheme
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public const int RadiusCard = 8;
        public const int RadiusControl = 6;

        public static readonly Color BgWindow = Color.FromArgb(32, 32, 32);
        public static readonly Color BgCard = Color.FromArgb(43, 43, 43);
        public static readonly Color BgSubtle = Color.FromArgb(36, 36, 36);
        public static readonly Color BgControl = Color.FromArgb(50, 50, 50);
        public static readonly Color BgControlHover = Color.FromArgb(60, 60, 60);
        public static readonly Color BgControlPressed = Color.FromArgb(42, 42, 42);
        public static readonly Color BorderCard = Color.FromArgb(56, 56, 56);
        public static readonly Color BorderControl = Color.FromArgb(66, 66, 66);
        public static readonly Color BorderControlHover = Color.FromArgb(82, 82, 82);
        public static readonly Color SpecularTop = Color.FromArgb(26, 255, 255, 255);
        public static readonly Color SpecularCard = Color.FromArgb(14, 255, 255, 255);

        public static readonly Color Accent;
        public static readonly Color AccentHover;
        public static readonly Color AccentPressed;
        public static readonly Color AccentText = Color.FromArgb(6, 19, 26);

        public static readonly Color TextPrimary = Color.FromArgb(255, 255, 255);
        public static readonly Color TextSecondary = Color.FromArgb(196, 196, 200);
        public static readonly Color TextDim = Color.FromArgb(146, 146, 152);

        static SetupTheme()
        {
            Accent = ResolveWin11Accent();
            AccentHover = ShiftL(Accent, 0.06);
            AccentPressed = ShiftL(Accent, -0.07);
        }

        private static Color ResolveWin11Accent()
        {
            Color fallback = Color.FromArgb(96, 205, 255);
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (rk == null) return fallback;
                    object raw = rk.GetValue("AccentColor");
                    if (raw == null) return fallback;
                    uint abgr = unchecked((uint)Convert.ToInt32(raw));
                    double h, s, l;
                    RgbToHsl((abgr & 0xFF) / 255.0, ((abgr >> 8) & 0xFF) / 255.0, ((abgr >> 16) & 0xFF) / 255.0, out h, out s, out l);
                    if (s < 0.14) return fallback;
                    s = Math.Max(0.62, Math.Min(0.95, s * 1.05));
                    l = Math.Max(0.64, Math.Min(0.74, l < 0.56 ? 0.68 : l));
                    return HslToRgb(h, s, l);
                }
            }
            catch { return fallback; }
        }

        private static Color ShiftL(Color c, double d)
        {
            double h, s, l;
            RgbToHsl(c.R / 255.0, c.G / 255.0, c.B / 255.0, out h, out s, out l);
            return HslToRgb(h, s, Math.Max(0.15, Math.Min(0.92, l + d)));
        }

        private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
            l = (mx + mn) * 0.5;
            if (d < 0.0001) { h = 0; s = 0; return; }
            s = d / (1.0 - Math.Abs(2.0 * l - 1.0));
            if (mx == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
            else if (mx == g) h = ((b - r) / d + 2.0) * 60.0;
            else h = ((r - g) / d + 4.0) * 60.0;
        }

        private static Color HslToRgb(double h, double s, double l)
        {
            double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = l - c * 0.5;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(
                Math.Max(0, Math.Min(255, (int)Math.Round((r + m) * 255.0))),
                Math.Max(0, Math.Min(255, (int)Math.Round((g + m) * 255.0))),
                Math.Max(0, Math.Min(255, (int)Math.Round((b + m) * 255.0))));
        }

        public static void ApplyWin11Chrome(IntPtr hwnd)
        {
            try { int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, 4); DwmSetWindowAttribute(hwnd, 19, ref dark, 4); } catch { }
            try { int round = 2; DwmSetWindowAttribute(hwnd, 33, ref round, 4); } catch { }
            try { int cap = 0x00202020; DwmSetWindowAttribute(hwnd, 35, ref cap, 4); int bd = 0x003D3D3D; DwmSetWindowAttribute(hwnd, 34, ref bd, 4); } catch { }
            try { int mica = 2; DwmSetWindowAttribute(hwnd, 38, ref mica, 4); } catch { }
        }
    }

    sealed class MonoCard : Panel
    {
        public Color FillColor = SetupTheme.BgCard;
        public Color BorderColor = SetupTheme.BorderCard;
        public int Radius = SetupTheme.RadiusCard;
        public bool BottomFocusBar;
        public bool InputFocused;

        public MonoCard() { DoubleBuffered = true; BackColor = SetupTheme.BgWindow; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : SetupTheme.BgWindow))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f)) { e.Graphics.FillPath(fill, p); e.Graphics.DrawPath(pen, p); }

            if (BottomFocusBar)
            {
                float pad = Radius * 0.65f;
                float lh = InputFocused ? 2f : 1f;
                using (var b = new SolidBrush(InputFocused ? SetupTheme.Accent : Color.FromArgb(148, 148, 154)))
                    e.Graphics.FillRectangle(b, pad, Height - lh - 0.5f, Width - pad * 2f, lh);
            }
            else
            {
                DrawUtil.DrawTopSpecular(e.Graphics, 0.5f, 0.5f, Width - 1.5f, Radius, SetupTheme.SpecularCard);
            }
        }
    }

    sealed class MonoBtn : Control
    {
        public Color NormalBg = SetupTheme.BgControl;
        public Color HoverBg = SetupTheme.BgControlHover;
        public Color BorderCol = SetupTheme.BorderControl;
        public Color HoverBorderCol = SetupTheme.BorderControlHover;
        public Color TextCol = SetupTheme.TextPrimary;
        public int Radius = SetupTheme.RadiusControl;
        public int IconType; // 0=none, 1=folder, 2=download
        private bool _hover, _down;
        public MonoBtn() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool isAccent = (NormalBg == SetupTheme.Accent);
            Color bg = !Enabled ? SetupTheme.BgSubtle : (isAccent ? (_down ? SetupTheme.AccentPressed : (_hover ? SetupTheme.AccentHover : SetupTheme.Accent)) : (_down ? SetupTheme.BgControlPressed : (_hover ? HoverBg : NormalBg)));
            Color bd = !Enabled ? SetupTheme.BorderCard : (isAccent ? bg : (_hover && BorderCol == SetupTheme.BorderControl ? HoverBorderCol : BorderCol));
            Color tc = !Enabled ? SetupTheme.TextDim : (isAccent ? SetupTheme.AccentText : (_down ? SetupTheme.TextSecondary : TextCol));
            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var f = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f)) { g.FillPath(f, p); g.DrawPath(pen, p); }
            if (Enabled && !_down)
                DrawUtil.DrawTopSpecular(g, 0.5f, 0.5f, Width - 1.5f, Radius, isAccent ? Color.FromArgb(65, 255, 255, 255) : SetupTheme.SpecularTop);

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
                    DrawMiniIcon(g, IconType, sx, sy, isz, tc);
                    g.DrawString(Text, Font, tb, new RectangleF(sx + isz + gap - 1f, 0, Width - (sx + isz + gap) + 2f, Height), DrawUtil.SfNear);
                }
            }
        }

        private static void DrawMiniIcon(Graphics g, int type, float x, float y, float sz, Color col)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(sz / 16f, sz / 16f);
            using (var pen = new Pen(col, 1.5f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                if (type == 1) // Folder
                {
                    g.DrawLines(pen, new[] { new PointF(1.8f, 4.2f), new PointF(1.8f, 12.6f), new PointF(14.2f, 12.6f), new PointF(14.2f, 5.2f), new PointF(7.6f, 5.2f), new PointF(6.1f, 3.4f), new PointF(2.6f, 3.4f), new PointF(1.8f, 4.2f) });
                }
                else if (type == 2) // Download / Install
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
                using (var fill = new SolidBrush(_hover ? SetupTheme.AccentHover : SetupTheme.Accent)) g.FillPath(fill, pill);
                float kd = _hover ? 13f : 12f;
                using (var kb = new SolidBrush(SetupTheme.AccentText)) g.FillEllipse(kb, pw - kd - 4f, py + (ph - kd) * 0.5f, kd, kd);
            }
            else
            {
                using (var pill = DrawUtil.RoundedRect(0.5f, py + 0.5f, pw - 1.5f, ph - 1f, (ph - 1f) * 0.5f))
                using (var fill = new SolidBrush(Color.FromArgb(36, 36, 38)))
                using (var pen = new Pen(_hover ? Color.FromArgb(182, 182, 186) : Color.FromArgb(146, 146, 152), 1.2f))
                { g.FillPath(fill, pill); g.DrawPath(pen, pill); }
                float kd = _hover ? 13f : 12f;
                using (var kb = new SolidBrush(Color.FromArgb(204, 204, 210))) g.FillEllipse(kb, 4f, py + (ph - kd) * 0.5f, kd, kd);
            }
            using (var tb = new SolidBrush(_checked ? SetupTheme.TextPrimary : SetupTheme.TextSecondary))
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
            using (var b = new SolidBrush(Color.FromArgb(74, 74, 78))) e.Graphics.FillPath(b, bg);
            if (_val > 0)
            {
                float fw = Math.Max(6f, (Width - 1f) * _val / 100f);
                using (var fg = DrawUtil.RoundedRect(0, 0.5f, fw, Height - 1f, (Height - 1f) * 0.5f))
                using (var b = new SolidBrush(SetupTheme.Accent)) e.Graphics.FillPath(b, fg);
            }
        }
    }

    sealed class LogoBadge : Control
    {
        public LogoBadge() { DoubleBuffered = true; Size = new Size(48, 48); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var sq = DrawUtil.RoundedRect(1.5f, 1.5f, 45f, 45f, 11f))
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 48, 48), Color.FromArgb(54, 60, 72), Color.FromArgb(26, 29, 36), 135f))
            using (var rim = new Pen(Color.FromArgb(78, 255, 255, 255), 1.1f))
            {
                g.FillPath(bg, sq);
                g.DrawPath(rim, sq);
            }
            using (var inner = new SolidBrush(Color.FromArgb(16, 18, 22)))
                g.FillEllipse(inner, 8, 8, 32, 32);
            using (var ringGrad = new LinearGradientBrush(new Rectangle(6, 6, 36, 36), SetupTheme.Accent, Color.FromArgb(59, 130, 246), 135f))
            using (var ringPen = new Pen(ringGrad, 2.5f))
                g.DrawEllipse(ringPen, 7.5f, 7.5f, 33f, 33f);
            using (var f = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tb = new SolidBrush(Color.White))
                g.DrawString("P22", f, tb, new RectangleF(0, 1, 48, 47), DrawUtil.SfCenter);
        }
    }

    sealed class SetupForm : Form
    {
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
        private bool _installed;
        private string _installedExe;

        public SetupForm(bool previewMode)
        {
            Text = "P22 Display 安装向导";
            ClientSize = new Size(540, 422);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = SetupTheme.BgWindow;
            ForeColor = SetupTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Header
            var badge = new LogoBadge { Location = new Point(22, 20), BackColor = BackColor };
            Controls.Add(badge);

            Controls.Add(new Label
            {
                Text = "P22 Display",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = SetupTheme.TextPrimary,
                Location = new Point(82, 19),
                Size = new Size(300, 28)
            });

            Controls.Add(new Label
            {
                Text = "v2.2.0  ·  Windows 11 Fluent 风格 / 音频频谱 / 黑胶取色 / 零接触联动",
                Font = new Font("Microsoft YaHei UI", 8.4f),
                ForeColor = SetupTheme.TextDim,
                Location = new Point(83, 49),
                Size = new Size(436, 20)
            });

            // Main Options Card
            var card = new MonoCard { Location = new Point(22, 86), Size = new Size(496, 232) };
            Controls.Add(card);

            card.Controls.Add(new Label
            {
                Text = "安装位置",
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                ForeColor = SetupTheme.TextPrimary,
                BackColor = SetupTheme.BgCard,
                Location = new Point(20, 16),
                Size = new Size(100, 20)
            });

            var dirWrap = new MonoCard
            {
                Location = new Point(20, 40),
                Size = new Size(364, 30),
                FillColor = SetupTheme.BgSubtle,
                BorderColor = SetupTheme.BorderControl,
                Radius = SetupTheme.RadiusControl,
                BottomFocusBar = true,
                BackColor = SetupTheme.BgCard
            };
            card.Controls.Add(dirWrap);

            _txtDir = new TextBox
            {
                Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P22Display"),
                Location = new Point(10, 6),
                Size = new Size(344, 20),
                BackColor = SetupTheme.BgSubtle,
                ForeColor = SetupTheme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 9.5f)
            };
            _txtDir.GotFocus += (s, e) => { dirWrap.InputFocused = true; dirWrap.Invalidate(); };
            _txtDir.LostFocus += (s, e) => { dirWrap.InputFocused = false; dirWrap.Invalidate(); };
            dirWrap.Controls.Add(_txtDir);

            _btnBrowse = new MonoBtn
            {
                Text = "浏览",
                IconType = 1,
                Location = new Point(392, 40),
                Size = new Size(84, 30),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                BackColor = SetupTheme.BgCard
            };
            _btnBrowse.Click += (s, e) => BrowseFolder();
            card.Controls.Add(_btnBrowse);

            card.Controls.Add(new Panel
            {
                Location = new Point(20, 82),
                Size = new Size(456, 1),
                BackColor = SetupTheme.BorderCard
            });

            _togAutoStart = new MonoToggle { Text = "开机静默自启动（计划任务无弹窗，推荐）", Checked = true, Location = new Point(20, 96), Size = new Size(456, 26), BackColor = SetupTheme.BgCard };
            _togDesktop = new MonoToggle { Text = "创建桌面快捷方式", Checked = true, Location = new Point(20, 128), Size = new Size(220, 26), BackColor = SetupTheme.BgCard };
            _togStartMenu = new MonoToggle { Text = "创建开始菜单快捷方式", Checked = true, Location = new Point(252, 128), Size = new Size(224, 26), BackColor = SetupTheme.BgCard };
            _togLaunch = new MonoToggle { Text = "安装完成后立即启动 P22 Display", Checked = true, Location = new Point(20, 160), Size = new Size(456, 26), BackColor = SetupTheme.BgCard };
            card.Controls.Add(_togAutoStart);
            card.Controls.Add(_togDesktop);
            card.Controls.Add(_togStartMenu);
            card.Controls.Add(_togLaunch);

            card.Controls.Add(new Label
            {
                Text = "用户配置与方案将独立保存在 LocalAppData，升级不丢失、卸载可清理",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = SetupTheme.TextDim,
                BackColor = SetupTheme.BgCard,
                Location = new Point(20, 198),
                Size = new Size(456, 18)
            });

            // Progress & status (aligned 22..518 with card above)
            _lblStatus = new Label
            {
                Text = "准备就绪，点击「立即安装」开始。",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = SetupTheme.TextSecondary,
                Location = new Point(22, 330),
                Size = new Size(496, 20)
            };
            Controls.Add(_lblStatus);

            _progress = new MonoProgress { Location = new Point(22, 355), Size = new Size(496, 6), Value = previewMode ? 0 : 0, BackColor = BackColor };
            Controls.Add(_progress);

            _btnInstall = new MonoBtn
            {
                Text = "立即安装",
                IconType = 2,
                Location = new Point(298, 374),
                Size = new Size(126, 34),
                NormalBg = SetupTheme.Accent,
                HoverBg = SetupTheme.AccentHover,
                BorderCol = SetupTheme.Accent,
                TextCol = SetupTheme.AccentText,
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                BackColor = BackColor
            };
            _btnInstall.Click += (s, e) => OnInstallOrFinish();
            Controls.Add(_btnInstall);

            _btnClose = new MonoBtn
            {
                Text = "取消",
                Location = new Point(432, 374),
                Size = new Size(86, 34),
                BackColor = BackColor
            };
            _btnClose.Click += (s, e) => Close();
            Controls.Add(_btnClose);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetupTheme.ApplyWin11Chrome(Handle);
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

            _btnInstall.Enabled = false;
            _btnBrowse.Enabled = false;
            _btnClose.Enabled = false;
            _txtDir.Enabled = false;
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
                        BeginInvoke((Action)(() =>
                        {
                            _progress.Value = pct;
                            _lblStatus.Text = msg;
                        }));
                    });

                    BeginInvoke((Action)(() =>
                    {
                        _installed = true;
                        _installedExe = Path.Combine(targetDir, "P22Display.exe");
                        _lblStatus.ForeColor = Color.FromArgb(74, 222, 128);
                        _lblStatus.Text = "安装成功！可在「应用和功能」中随时卸载。";
                        _btnInstall.Text = "完成";
                        _btnInstall.IconType = 0;
                        _btnInstall.Enabled = true;
                        _btnClose.Text = "关闭";
                        _btnClose.Enabled = true;
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((Action)(() =>
                    {
                        _lblStatus.ForeColor = Color.FromArgb(248, 113, 113);
                        _lblStatus.Text = "安装失败：" + ex.Message;
                        _btnInstall.Enabled = true;
                        _btnBrowse.Enabled = true;
                        _btnClose.Enabled = true;
                        _txtDir.Enabled = true;
                        _togAutoStart.Enabled = true;
                        _togDesktop.Enabled = true;
                        _togStartMenu.Enabled = true;
                        MessageBox.Show(this, "安装失败：\n" + ex.Message, "安装错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            });
        }
    }
}

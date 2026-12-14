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
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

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
        public const string AppVersion = "2.1.0.0";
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

    // ==================== MONOCHROME SETUP WIZARD UI ====================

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
    }

    static class SetupTheme
    {
        public const int RadiusCard = 12;
        public const int RadiusControl = 8;

        public static readonly Color BgWindow = Color.FromArgb(12, 12, 13);
        public static readonly Color BgCard = Color.FromArgb(22, 22, 24);
        public static readonly Color BgSubtle = Color.FromArgb(28, 28, 32);
        public static readonly Color BgControl = Color.FromArgb(34, 34, 39);
        public static readonly Color BgControlHover = Color.FromArgb(46, 46, 53);
        public static readonly Color BgControlPressed = Color.FromArgb(54, 54, 62);
        public static readonly Color BorderCard = Color.FromArgb(40, 40, 45);
        public static readonly Color BorderControl = Color.FromArgb(56, 56, 64);
        public static readonly Color BorderControlHover = Color.FromArgb(82, 82, 94);
        public static readonly Color Accent = Color.FromArgb(244, 244, 245);
        public static readonly Color AccentHover = Color.FromArgb(222, 222, 228);
        public static readonly Color AccentText = Color.FromArgb(14, 14, 16);
        public static readonly Color TextPrimary = Color.FromArgb(244, 244, 245);
        public static readonly Color TextSecondary = Color.FromArgb(164, 164, 174);
        public static readonly Color TextDim = Color.FromArgb(115, 115, 126);
    }

    sealed class MonoCard : Panel
    {
        public Color FillColor = SetupTheme.BgCard;
        public Color BorderColor = SetupTheme.BorderCard;
        public int Radius = SetupTheme.RadiusCard;

        public MonoCard() { DoubleBuffered = true; BackColor = SetupTheme.BgWindow; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : SetupTheme.BgWindow))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f)) { e.Graphics.FillPath(fill, p); e.Graphics.DrawPath(pen, p); }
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
        private bool _hover, _down;
        public MonoBtn() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Color bg = !Enabled ? SetupTheme.BgSubtle : (_down ? (NormalBg == SetupTheme.Accent ? SetupTheme.AccentHover : SetupTheme.BgControlPressed) : (_hover ? HoverBg : NormalBg));
            Color bd = !Enabled ? SetupTheme.BorderCard : (_hover && BorderCol == SetupTheme.BorderControl ? HoverBorderCol : BorderCol);
            Color tc = !Enabled ? SetupTheme.TextDim : TextCol;
            using (var p = DrawUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var f = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f)) { e.Graphics.FillPath(f, p); e.Graphics.DrawPath(pen, p); }
            using (var tb = new SolidBrush(tc)) e.Graphics.DrawString(Text, Font, tb, new RectangleF(0, 0, Width, Height), DrawUtil.SfCenter);
        }
    }

    sealed class MonoToggle : Control
    {
        private bool _checked = true;
        public bool Checked { get { return _checked; } set { _checked = value; Invalidate(); } }
        public MonoToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); Height = 26; }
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
            float pw = 36f, ph = 20f, py = (Height - ph) * 0.5f;
            using (var pill = DrawUtil.RoundedRect(0, py, pw, ph, ph * 0.5f))
            using (var fill = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(46, 46, 52))) g.FillPath(fill, pill);
            float kd = 14f, kx = _checked ? (pw - kd - 3f) : 3f, ky = py + 3f;
            using (var kb = new SolidBrush(_checked ? Color.FromArgb(16, 16, 18) : Color.FromArgb(150, 150, 158))) g.FillEllipse(kb, kx, ky, kd, kd);
            using (var tb = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(156, 156, 166)))
                g.DrawString(Text, Font, tb, new RectangleF(pw + 10f, 0, Width - pw - 10f, Height), DrawUtil.SfNear);
        }
    }

    sealed class MonoProgress : Control
    {
        private int _val;
        public int Value { get { return _val; } set { _val = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
        public MonoProgress() { DoubleBuffered = true; Height = 8; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = DrawUtil.RoundedRect(0, 0, Width - 1f, Height - 1f, Height * 0.5f))
            using (var b = new SolidBrush(Color.FromArgb(42, 42, 48))) e.Graphics.FillPath(b, bg);
            if (_val > 0)
            {
                float fw = Math.Max(Height, (Width - 1f) * _val / 100f);
                using (var fg = DrawUtil.RoundedRect(0, 0, fw, Height - 1f, Height * 0.5f))
                using (var b = new SolidBrush(Color.FromArgb(244, 244, 245))) e.Graphics.FillPath(b, fg);
            }
        }
    }

    sealed class LogoBadge : Control
    {
        public LogoBadge() { DoubleBuffered = true; Size = new Size(46, 46); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var bg = new SolidBrush(Color.FromArgb(16, 16, 18))) g.FillEllipse(bg, 2, 2, 42, 42);
            using (var pen = new Pen(Color.FromArgb(244, 244, 245), 2.4f)) g.DrawEllipse(pen, 3, 3, 40, 40);
            using (var f = new Font("Bahnschrift", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tb = new SolidBrush(Color.White))
                g.DrawString("P22", f, tb, new RectangleF(0, 1, 46, 45), DrawUtil.SfCenter);
        }
    }

    sealed class SetupForm : Form
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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
            BackColor = Color.FromArgb(12, 12, 13);
            ForeColor = Color.FromArgb(244, 244, 245);
            Font = new Font("Microsoft YaHei UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Header
            var badge = new LogoBadge { Location = new Point(22, 22), BackColor = BackColor };
            Controls.Add(badge);

            Controls.Add(new Label
            {
                Text = "P22 Display",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = SetupTheme.TextPrimary,
                Location = new Point(80, 20),
                Size = new Size(300, 28)
            });

            Controls.Add(new Label
            {
                Text = "v2.1.0  ·  MPG CORELIQUID P22 多表盘 / 音频频谱 / 黑胶取色 / 零接触联动",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = SetupTheme.TextDim,
                Location = new Point(82, 50),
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
                Size = new Size(370, 30),
                FillColor = SetupTheme.BgSubtle,
                BorderColor = SetupTheme.BorderControl,
                Radius = SetupTheme.RadiusControl,
                BackColor = SetupTheme.BgCard
            };
            card.Controls.Add(dirWrap);

            _txtDir = new TextBox
            {
                Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "P22Display"),
                Location = new Point(10, 6),
                Size = new Size(350, 20),
                BackColor = SetupTheme.BgSubtle,
                ForeColor = SetupTheme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 9.5f)
            };
            dirWrap.Controls.Add(_txtDir);

            _btnBrowse = new MonoBtn
            {
                Text = "浏览...",
                Location = new Point(398, 40),
                Size = new Size(78, 30),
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

            _progress = new MonoProgress { Location = new Point(22, 354), Size = new Size(496, 8), Value = previewMode ? 0 : 0, BackColor = BackColor };
            Controls.Add(_progress);

            _btnInstall = new MonoBtn
            {
                Text = "立即安装",
                Location = new Point(302, 374),
                Size = new Size(122, 34),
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
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); DwmSetWindowAttribute(Handle, 19, ref dark, 4); } catch { }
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

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace P22Display
{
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
                var state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = 0x1 | 0x4,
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
            string showcaseOut = null;
            string testVideoPath = null;
            int previewTab = 0;
            int? previewLayout = null;
            int? previewMusicStyle = null;
            int? previewTheme = null;
            int? previewBackdrop = null;
            bool previewMusic = false;
            bool previewSpectrum = false;
            bool previewGameBlur = false;
            bool previewLiveScreen = false;
            int previewWidth = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--minimized" || a == "-m") startMinimized = true;
                else if (a == "--uninstall-cleanup") uninstallCleanup = true;
                else if (a == "--gui-preview" && i + 1 < args.Length) guiPreviewOut = args[++i];
                else if (a == "--dial-showcase" && i + 1 < args.Length) showcaseOut = args[++i];
                else if (a == "--test-video" && i + 1 < args.Length) testVideoPath = args[++i];
                else if (a == "--preview-tab" && i + 1 < args.Length) int.TryParse(args[++i], out previewTab);
                else if (a == "--preview-layout" && i + 1 < args.Length) { int l; if (int.TryParse(args[++i], out l)) previewLayout = l; }
                else if (a == "--preview-music-style" && i + 1 < args.Length) { int ms; if (int.TryParse(args[++i], out ms)) previewMusicStyle = ms; }
                else if (a == "--preview-theme" && i + 1 < args.Length)
                {
                    string tv = args[++i].ToLowerInvariant();
                    if (tv == "dark" || tv == "1") previewTheme = 1;
                    else if (tv == "light" || tv == "2") previewTheme = 2;
                    else previewTheme = 0;
                }
                else if (a == "--preview-backdrop" && i + 1 < args.Length)
                {
                    string bv = args[++i].ToLowerInvariant();
                    if (bv == "mica" || bv == "2") previewBackdrop = 2;
                    else if (bv == "micaalt" || bv == "4") previewBackdrop = 4;
                    else previewBackdrop = 3;
                }
                else if (a == "--preview-music") previewMusic = true;
                else if (a == "--preview-spectrum") previewSpectrum = true;
                else if (a == "--preview-game-blur") previewGameBlur = true;
                else if (a == "--preview-live") previewLiveScreen = true;
                else if (a == "--preview-width" && i + 1 < args.Length) int.TryParse(args[++i], out previewWidth);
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

            if (showcaseOut != null)
            {
                using (var form = new MainForm(dataDir, configPath, config, false, true))
                {
                    RenderDialShowcase(form, showcaseOut);
                }
                return;
            }

            if (guiPreviewOut != null)
            {
                if (!string.IsNullOrEmpty(testVideoPath)) config.BackgroundImage = testVideoPath;
                if (previewTheme.HasValue) config.UiThemeMode = previewTheme.Value;
                if (previewBackdrop.HasValue) config.UiBackdropType = previewBackdrop.Value;

                using (var form = new MainForm(dataDir, configPath, config, false, true))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    if (previewWidth > 0) form.Width = Math.Max(form.MinimumSize.Width, Math.Min(form.MaximumSize.Width, previewWidth));
                    form.Location = previewLiveScreen ? new Point(120, 80) : new Point(-2400, -2400);
                    if (previewLiveScreen) form.TopMost = true;
                    form.Show();
                    if (previewLiveScreen) { form.Activate(); form.BringToFront(); }
                    form.SelectTabForPreview(previewTab);
                    form.RenderSamplePreviewForScreenshot(previewLayout, previewMusicStyle, previewMusic, previewSpectrum, previewGameBlur);
                    Application.DoEvents();
                    form.Refresh();
                    if (previewLiveScreen)
                    {
                        Thread.Sleep(320);
                        Application.DoEvents();
                        var b = form.Bounds;
                        using (var bmp = new Bitmap(b.Width + 24, b.Height + 24, PixelFormat.Format32bppArgb))
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(b.X - 12, b.Y - 12, 0, 0, bmp.Size);
                            bmp.Save(guiPreviewOut, ImageFormat.Png);
                        }
                    }
                    else
                    {
                        using (var bmp = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                            bmp.Save(guiPreviewOut, ImageFormat.Png);
                        }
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

        private static void RenderDialShowcase(MainForm form, string outPath)
        {
            // Render a 2x3 gallery sheet showing key dials + all 3 music styles!
            int w = 1080, h = 760;
            using (var sheet = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(sheet))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(12, 12, 13));

                using (var titleF = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold))
                using (var subF = new Font("Microsoft YaHei UI", 9.5f))
                using (var tb = new SolidBrush(Color.FromArgb(244, 244, 245)))
                using (var sb = new SolidBrush(Color.FromArgb(148, 148, 160)))
                {
                    g.DrawString("P22 Display v2.0 — 多表盘、音频频谱与 3 种音乐模式效果预览", titleF, tb, 32, 22);
                    g.DrawString("540×540 圆形屏幕实时渲染（含经典旋转黑胶 / 模糊封面卡片 / 专辑图铺满）", subF, sb, 34, 52);
                }

                var items = new[]
                {
                    new { Layout = 1, Style = 0, Spec = true,  Label = "1. 精简时钟 + 外圈音频频谱" },
                    new { Layout = 2, Style = 0, Spec = false, Label = "2. 四宫格监控（温/负载/内存）" },
                    new { Layout = 3, Style = 0, Spec = false, Label = "3. 双仪表盘（240° 发光弧形表）" },
                    new { Layout = 5, Style = 0, Spec = true,  Label = "4. 音乐模式 · 经典旋转黑胶" },
                    new { Layout = 5, Style = 1, Spec = true,  Label = "5. 音乐模式 · 模糊封面卡片" },
                    new { Layout = 5, Style = 2, Spec = true,  Label = "6. 音乐模式 · 专辑图铺满（新增）" }
                };

                int cellW = 340, cellH = 326, startX = 30, startY = 86;
                using (var lblF = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
                using (var lblB = new SolidBrush(Color.FromArgb(228, 228, 232)))
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        int col = i % 3;
                        int row = i / 3;
                        int cx = startX + col * cellW + cellW / 2;
                        int cy = startY + row * cellH + 142;
                        int d = 252;

                        using (var tile = form.RenderDialTileForPreview(items[i].Layout, items[i].Style, items[i].Spec))
                        {
                            using (var bezel = new LinearGradientBrush(new Rectangle(cx - d / 2 - 10, cy - d / 2 - 10, d + 20, d + 20),
                                Color.FromArgb(60, 60, 66), Color.FromArgb(18, 18, 20), 135f))
                                g.FillEllipse(bezel, cx - d / 2 - 10, cy - d / 2 - 10, d + 20, d + 20);
                            using (var rim = new Pen(Color.FromArgb(78, 78, 86), 1.4f))
                                g.DrawEllipse(rim, cx - d / 2 - 10, cy - d / 2 - 10, d + 20, d + 20);

                            GraphicsState st = g.Save();
                            using (var clip = new GraphicsPath())
                            {
                                clip.AddEllipse(cx - d / 2, cy - d / 2, d, d);
                                g.SetClip(clip);
                                g.DrawImage(tile, cx - d / 2, cy - d / 2, d, d);
                            }
                            g.Restore(st);
                        }

                        g.DrawString(items[i].Label, lblF, lblB, new RectangleF(startX + col * cellW, cy + d / 2 + 16, cellW, 24), UiUtil.SfCenter);
                    }
                }

                sheet.Save(outPath, ImageFormat.Png);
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
                using (var p = Process.Start(psi)) { if (p != null) p.WaitForExit(5000); }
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
}

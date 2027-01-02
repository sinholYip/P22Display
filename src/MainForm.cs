using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace P22Display
{
    sealed class MainForm : Form, IGlassHost
    {
        private const string TaskName = "MSI_P22_CustomDisplay";
        private const int WM_SETREDRAW = 0x000B;
        private const int WM_SYSCOLORCHANGE = 0x0015;
        private const int WM_ENDSESSION = 0x0016;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_ERASEBKGND = 0x0014;
        private const int WM_SETICON = 0x0080;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCPAINT = 0x0085;
        private const int WM_NCACTIVATE = 0x0086;
        private const int WM_NCLBUTTONDBLCLK = 0x00A3;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int WM_THEMECHANGED = 0x031A;
        private const int WM_DWMCOMPOSITIONCHANGED = 0x031E;
        private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        private const int HTCLIENT = 1;
        private const int HTCAPTION = 2;
        private const int SRCCOPY = 0x00CC0020;
        private const uint RDW_INVALIDATE = 0x0001;
        private const uint RDW_ALLCHILDREN = 0x0080;
        private const uint RDW_UPDATENOW = 0x0100;
        private const int TransitionDurationMs = 320;

        // Frameless Win11 Glass Shell Geometry — baseline canvas 948 x 720, fluid width 948..1128
        private const int WinW = 948;
        private const int WinH = 720;
        private const int WinWMin = 948;
        private const int WinWMax = 1128;
        private const int BaseCardW = 624;
        private const int BaseGalleryY = 544;
        private const int TitleBarH = 42;
        private const int CaptionBtnH = 32;   // WinUI 3 caption buttons: 46 x 32, top-aligned
        private const int SidebarW = 276;
        private const int ContentRadius = 8;
        private const int ResizeGripSize = 6;

        private static readonly Rectangle PreviewRect = new Rectangle(38, 52, 200, 200);
        private static readonly Rectangle TelemetryRect = new Rectangle(16, 276, 244, 58);
        private Rectangle BtnMinRect = new Rectangle(WinW - 92, 0, 46, CaptionBtnH);
        private Rectangle BtnCloseRect = new Rectangle(WinW - 46, 0, 46, CaptionBtnH);
        private static readonly Rectangle BtnScreenRect = new Rectangle(16, 344, 118, 32);
        private static readonly Rectangle BtnRotRect = new Rectangle(142, 344, 118, 32);
        private static readonly Rectangle[] NavItemRects =
        {
            new Rectangle(12, 396, 252, 36),
            new Rectangle(12, 436, 252, 36),
            new Rectangle(12, 476, 252, 36),
            new Rectangle(12, 516, 252, 36)
        };
        private static readonly Rectangle[] UtilBtnRects =
        {
            new Rectangle(16, 634, 118, 30),
            new Rectangle(142, 634, 118, 30),
            new Rectangle(16, 670, 244, 30)
        };

        private static readonly string[] NavTitles = { "基础显示", "表盘排版", "背景与音频", "音乐与联动" };
        private static readonly FluentIcon[] NavIcons = { FluentIcon.Display, FluentIcon.Dial, FluentIcon.Media, FluentIcon.Music };
        private static readonly string[] UtilTitles = { "打开配置", "方案目录", "完全退出" };
        private static readonly FluentIcon[] UtilIcons = { FluentIcon.Document, FluentIcon.Folder, FluentIcon.Exit };

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public int bmiColors; }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        private readonly string _appDir;
        private readonly string _configPath;
        private AppConfig _config;
        private SensorReader _sensors;
        private readonly P22UsbClient _usb;
        private readonly FrameRenderer _renderer;
        private readonly AudioSpectrumAnalyzer _audioSpectrum;
        private readonly MediaMonitor _mediaMonitor;
        private readonly AutomationEngine _automation;
        private readonly GameBackdropProvider _gameBackdrop = new GameBackdropProvider();
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;
        private Icon _appIconBig;
        private Icon _appIconSmall;
        private readonly ToolStripMenuItem _trayStatusItem;
        private readonly ToolStripMenuItem _trayScreenItem;
        private readonly ToolStripMenuItem _trayPresetMenu;
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private readonly Thread _workerThread;
        private sealed class PendingUiSnapshot
        {
            public Bitmap PreviewBmp;
            public bool EffScreenOn;
            public int EffBrightness;
            public SensorData Data;
            public MediaSnapshot Media;
            public bool Connected;
            public bool SendOk;
            public string UsbErr;
            public string AutoNote;
        }

        private readonly object _lock = new object();
        private readonly object _previewLock = new object();
        private PendingUiSnapshot _pendingUi;
        private int _uiUpdateQueued;
        private System.Windows.Forms.Timer _saveTimer;
        private System.Windows.Forms.Timer _themeSyncTimer;
        private UISettings _uiSettings;
        private volatile bool _configDirty;

        private volatile bool _disposing;
        private volatile bool _uiVisible;
        private bool _updatingUi, _forceExit;
        private readonly bool _startMinimized, _previewOnly;
        private bool _allowVisible;
        private readonly Stopwatch _monoClock = Stopwatch.StartNew();
        private int _sensorRetryCount;
        private long _lastSensorRetryMs = -100000;
        private SensorData _lastData;
        private long _lastSensorReadMs = -100000;
        private long _lastFsPollMs = -100000;
        private int _configRev;
        private string _lastFrameKey = "";
        private string _lastSceneKey = "";
        private long _transitionStartMs = -10000;
        private int _shutdownHandled;
        private long _lastUsbPushMs = -100000;
        private long _lastUsbErrLogMs = -100000;
        private long _lastUsbConnectAttemptMs = -100000;
        private bool _previewHasFrame;

        // Reusable 32-bit Premultiplied ARGB DIB for zero-leak GPU frosted glass rendering
        private IntPtr _glassMemDc, _glassDib, _glassOldBmp, _glassBits;
        private int _glassW, _glassH;

        // Glass Shell Interactive State (painted directly onto frosted glass DIB)
        private int _activeTab;
        private int _hoverZone = -1;     // 0=Min, 1=Close, 2=Screen, 3=Rotate, 10..13=Nav0..3, 20..23=Util0..3
        private int _pressedZone = -1;
        private Bitmap _previewFrame;
        private bool _previewScreenOn = true;
        private int _previewBrightness = 99;
        private bool _previewDragging;
        private Point _previewDragLast;
        private string _connStatusText = "正在连接 P22 设备...";
        private bool _connStatusOk;
        private string _liveTempsText = "CPU --°C  ·  GPU --°C";
        private volatile string _sensorSourceText = "正在初始化传感器...";

        // Vinyl animation & spectrum buffer
        private readonly float[] _spectrumBuf = new float[AudioSpectrumAnalyzer.BandCount];
        private float _vinylAngleDeg;
        private long _lastVinylTickMs;

        // Dynamic runtime override preset cache
        private string _overridePresetName = "";
        private AppConfig _overridePresetCfg;

        // Right Content Surface (_contentHost) & Controls
        private GlassPanel _contentHost;
        private RoundedCard _cardGallery;
        private MonoButton _btnSavePreset;
        private FluentLabel _lblGalleryHint, _lblBgOffY, _lblNightTo;
        private FluentLabel _lblPageTitle, _lblActivePresetBadge;
        private GlassPanel[] _tabPages;
        private PresetGalleryControl _presetGallery;

        // Tab 0: 基础显示
        private MonoSegmented _segUiTheme, _segUiBackdrop;
        private MonoSlider _sldBrightness;
        private FluentLabel _lblBrightnessVal;
        private MonoSegmented _segRotation, _segRefresh;
        private MonoToggle _togShowDate, _togShowSeconds, _togShowRing, _togShowBars, _togDynamicTemp, _togSleepMode;
        private MonoToggle _togAutoStart, _togMinToTray, _togAntiBurnIn;
        private MonoDropdown _ddFont;
        private ColorChip _chipTime, _chipDate, _chipCpu, _chipGpu;

        // Tab 1: 表盘排版
        private MonoButton[] _dialBtns;
        private MonoSlider _sldTimeScale, _sldTimeY, _sldTempScale, _sldTempY;
        private FluentLabel _lblTimeScaleVal, _lblTimeYVal, _lblTempScaleVal, _lblTempYVal, _lblDialDesc;

        // Tab 2: 背景与音频
        private FluentLabel _lblBgFile, _lblBgDimVal, _lblBgZoomVal, _lblBgOffXVal, _lblBgOffYVal, _lblSpecSensVal, _lblAudioStatus;
        private MonoSlider _sldBgDim, _sldBgZoom, _sldBgOffX, _sldBgOffY, _sldSpecSens;
        private MonoSegmented _segMediaSpeed, _segVideoFps, _segSpecStyle;
        private MonoToggle _togSpectrum;
        private ColorChip _chipSpectrum;

        // Tab 3: 音乐与联动
        private MonoToggle _togMusicAuto, _togMusicSpin, _togMusicProgress, _togMusicAmbient, _togMusicOnlyAudio;
        private MonoSegmented _segMusicStyle, _segMusicGrace;
        private FluentLabel _lblMusicLive, _lblAutoStatus;
        private MonoSegmented _segLockAction;
        private MonoPriorityBar _priorityBar;
        private MonoDropdown _ddLockPreset, _ddFsPreset, _ddNightStart, _ddNightEnd;
        private MonoToggle _togFsAuto, _togGameBlur, _togNightDim;
        private MonoSlider _sldGameBgBright, _sldNightBright;
        private FluentLabel _lblGameBgBrightVal, _lblNightBrightVal;

        private static readonly string[] DialTitles =
        {
            "经典监控", "精简时钟", "四宫格监控",
            "双仪表盘", "极简纯背景", "黑胶音乐"
        };

        private static readonly string[] DialDescriptions =
        {
            "经典布局：上方日期/大号时间，下方 CPU / GPU 温度与随温度平滑变色的温控进度条。",
            "精简时钟：超大居中时间与日期视觉焦点，底部半透明悬浮胶囊轻量展示 CPU/GPU 温度。",
            "四宫格监控：顶部紧凑时间，中间 2×2 卡片同屏展示 CPU/GPU 温度、CPU/GPU 负载与内存占用。",
            "双仪表盘：左右对称 240° 发光弧形仪表盘实时呈现 CPU/GPU 温度与负载，上方居中时钟。",
            "极简纯背景：纯净展示你的壁纸、GIF 或 MP4 动态视频；开启「显示日期」时底部保留迷你时间胶囊。",
            "黑胶音乐：经典旋转黑胶唱片 / 模糊专辑封面 + 歌名歌手 + 外圈播放进度环，搭配音频频谱最佳。"
        };

        public MainForm(string dataDir, string configPath, AppConfig config, bool startMinimized, bool previewOnly)
        {
            _appDir = dataDir;
            _configPath = configPath;
            _config = config;
            _startMinimized = startMinimized;
            _previewOnly = previewOnly;
            _allowVisible = !startMinimized;

            UiTheme.ApplyPalette(_config.UiThemeMode, _config.UiBackdropType);

            if (!previewOnly)
            {
                var sensors = new SensorReader(_config.CpuSensorMatch);
                if (startMinimized) ThreadPool.QueueUserWorkItem(_ => InitializeSensors(sensors));
                else InitializeSensors(sensors);
            }
            _usb = new P22UsbClient();
            _renderer = new FrameRenderer(_config);
            _automation = new AutomationEngine();

            if (!previewOnly)
            {
                _audioSpectrum = new AudioSpectrumAnalyzer();
                _audioSpectrum.Configure(_config.AudioSpectrumEnabled, _config.SpectrumSensitivity);
                _mediaMonitor = new MediaMonitor();
                _mediaMonitor.SetOnlyAudioApps(_config.MusicOnlyAudioApps);
            }

            InitializeWindow();
            BuildLayout();
            RefreshPresetList();
            SyncUiFromConfig();

            RefreshAppIcons();

            if (!previewOnly)
            {
                SystemEvents.SessionEnding += OnSystemSessionEnding;
                SystemEvents.UserPreferenceChanged += OnSystemThemeChanged;
                try
                {
                    _uiSettings = new UISettings();
                    _uiSettings.ColorValuesChanged += OnWinRtColorValuesChanged;
                }
                catch { }
                _themeSyncTimer = new System.Windows.Forms.Timer { Interval = 100 };
                _themeSyncTimer.Tick += (s, e) => { _themeSyncTimer.Stop(); ApplyUiThemeAndBackdrop(); };
                _saveTimer = new System.Windows.Forms.Timer { Interval = 350 };
                _saveTimer.Tick += (s, e) => FlushConfigSave();

                _trayMenu = new ContextMenuStrip
                {
                    Renderer = new MonoMenuRenderer(),
                    ShowImageMargin = false,
                    BackColor = UiTheme.BgFlyout,
                    ForeColor = UiTheme.TextPrimary,
                    Font = new Font("Microsoft YaHei UI", 9f)
                };
                _trayStatusItem = new ToolStripMenuItem("正在连接 P22...") { Enabled = false };
                _trayMenu.Items.Add(_trayStatusItem);
                _trayMenu.Items.Add(new ToolStripSeparator());
                _trayMenu.Items.Add(new ToolStripMenuItem("打开控制面板", null, (s, e) => RestoreFromTray()));
                _trayScreenItem = new ToolStripMenuItem("开启屏幕", null, (s, e) => ToggleScreen()) { Checked = _config.ScreenOn };
                _trayMenu.Items.Add(_trayScreenItem);
                _trayPresetMenu = new ToolStripMenuItem("切换方案");
                _trayMenu.Items.Add(_trayPresetMenu);
                RebuildTrayPresets();
                _trayMenu.Items.Add(new ToolStripSeparator());
                _trayMenu.Items.Add(new ToolStripMenuItem("完全退出", null, (s, e) => ExitApplication()));

                _trayIcon = new NotifyIcon
                {
                    Icon = _appIconSmall ?? _appIconBig,
                    Text = "MSI P22 同屏控制面板",
                    ContextMenuStrip = _trayMenu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => RestoreFromTray();

                _uiVisible = !startMinimized;
                _workerThread = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "P22UsbWorker"
                };
                _workerThread.Start();
                EnsureDefaultAutoStart();
            }
        }

        private void InitializeSensors(SensorReader sensors)
        {
            // Keep the reader private until native initialization has finished. USB can already send the dial.
            try { sensors.Initialize(); }
            catch (Exception ex) { WriteDiagLog("Sensor initialization failed: " + ex.Message); }
            lock (_lock)
            {
                if (_disposing) { sensors.Dispose(); return; }
                _sensors = sensors;
                _lastSensorRetryMs = _monoClock.ElapsedMilliseconds;
                UpdateSensorSource();
                WriteDiagLog("Sensors +" + _lastSensorRetryMs + " ms | NVML=" + sensors.NvmlReady +
                    " | HWiNFO=" + sensors.HwInfoReady + " (count=" + sensors.HwInfoSensorCount + ")" +
                    " | CPU=" + (sensors.MatchedCpuSensor ?? "none") +
                    " | GPU=" + (sensors.MatchedGpuSensor ?? "none"));
            }
            if (_startMinimized) TriggerFramePush();
        }

        private void UpdateSensorSource()
        {
            string cpu = string.IsNullOrEmpty(_sensors.MatchedCpuSensor) ? "CPU未检测" : _sensors.MatchedCpuSensor;
            string gpu = string.IsNullOrEmpty(_sensors.MatchedGpuSensor) ? "GPU未检测" : _sensors.MatchedGpuSensor;
            _sensorSourceText = cpu + " · " + gpu;
        }

        public void SelectTabForPreview(int tabIndex)
        {
            if (tabIndex < 0 || tabIndex >= _tabPages.Length) return;
            SwitchTabPage(tabIndex);
        }

        public void RenderSamplePreviewForScreenshot(int? overrideLayout, int? overrideMusicStyle, bool demoMusic, bool demoSpectrum, bool demoGameBlur = false)
        {
            if (overrideLayout.HasValue) _config.DialLayout = overrideLayout.Value;
            if (overrideMusicStyle.HasValue) _config.MusicStyle = overrideMusicStyle.Value;
            if (demoSpectrum) _config.AudioSpectrumEnabled = true;

            ApplyUiThemeAndBackdrop();
            _renderer.UpdateConfig(_config);
            SyncUiFromConfig();

            var sampleData = new SensorData { CpuTemp = 64, GpuTemp = 48, CpuUsage = 38, GpuUsage = 72, RamUsage = 58 };
            float[] spec = null;
            float bass = 0f;
            if (demoSpectrum || _config.AudioSpectrumEnabled)
            {
                spec = new float[AudioSpectrumAnalyzer.BandCount];
                for (int i = 0; i < spec.Length; i++)
                {
                    double wave = 0.45 + 0.42 * Math.Sin(i * 0.48 + 0.6) + 0.13 * Math.Cos(i * 1.1);
                    spec[i] = (float)Math.Max(0.12, Math.Min(0.95, wave * (1.0 - i * 0.012)));
                }
                bass = 0.72f;
            }

            MediaSnapshot sampleMedia = null;
            Bitmap sampleCover = null, sampleFull540 = null, sampleBlur = null, demoGameBg = null;
            bool forceMusic = demoMusic || _config.DialLayout == 5;
            if (forceMusic)
            {
                Color demoAccent;
                CreateDemoCoverBitmaps(out sampleCover, out sampleFull540, out sampleBlur, out demoAccent);
                sampleMedia = new MediaSnapshot
                {
                    HasSession = true,
                    IsPlaying = true,
                    SourceApp = "CloudMusic",
                    Title = "夜曲 (Nocturne)",
                    Artist = "周杰伦 · 十一月的萧邦",
                    DurationSec = 226,
                    PositionSec = 104,
                    PositionTimestampUtc = DateTime.UtcNow,
                    CoverAccentColor = demoAccent
                };
            }
            else if (demoGameBlur)
            {
                Bitmap tmpSq, tmpFull, tmpBlur;
                Color unusedAccent;
                CreateDemoCoverBitmaps(out tmpSq, out tmpFull, out tmpBlur, out unusedAccent);
                if (tmpFull != null)
                {
                    demoGameBg = GameBackdropProvider.BuildBlurredBitmap(tmpFull, _config.GameBgBrightness, false);
                    tmpFull.Dispose();
                }
                if (tmpSq != null) tmpSq.Dispose();
                if (tmpBlur != null) tmpBlur.Dispose();
            }

            if (_renderer.IsVideo)
            {
                for (int i = 0; i < 12; i++)
                    _renderer.RenderIntoCanvas(DateTime.Now, sampleData, sampleMedia, sampleCover, sampleFull540, sampleBlur, spec, bass, 28f, forceMusic, true);
            }

            var bmp = new Bitmap(_renderer.RenderIntoCanvas(DateTime.Now, sampleData, sampleMedia, sampleCover, sampleFull540, sampleBlur, spec, bass, 28f, forceMusic, true, demoGameBg));
            if (sampleCover != null) sampleCover.Dispose();
            if (sampleFull540 != null) sampleFull540.Dispose();
            if (sampleBlur != null) sampleBlur.Dispose();
            if (demoGameBg != null) demoGameBg.Dispose();

            SetPreviewFrame(bmp, true, _config.Brightness);
            _connStatusText = "已连接 MPG CORELIQUID P22";
            _connStatusOk = true;
            _liveTempsText = "CPU 64°C  ·  GPU 48°C";
            _sensorSourceText = "CPU 38% · GPU 72% · RAM 58%";
            if (_lblMusicLive != null && sampleMedia != null)
                _lblMusicLive.Text = "播放中: " + sampleMedia.Title + " — " + sampleMedia.Artist;
            Invalidate();
        }

        public Bitmap RenderDialTileForPreview(int layout, int musicStyle, bool withSpectrum)
        {
            var cfg = _config.Clone();
            cfg.DialLayout = layout;
            cfg.MusicStyle = musicStyle;
            cfg.AudioSpectrumEnabled = withSpectrum;
            cfg.SpectrumStyle = 0;
            cfg.SpectrumColor = "#FFFFFF";
            if (layout == 2) { cfg.CpuLabelColor = "#38BDF8"; cfg.GpuLabelColor = "#C084FC"; }
            else if (layout == 3) { cfg.CpuLabelColor = "#1CFFED"; cfg.GpuLabelColor = "#F59E0B"; }

            var sampleData = new SensorData { CpuTemp = 64, GpuTemp = 48, CpuUsage = 38, GpuUsage = 72, RamUsage = 58 };
            float[] spec = null;
            float bass = 0f;
            if (withSpectrum)
            {
                spec = new float[AudioSpectrumAnalyzer.BandCount];
                for (int i = 0; i < spec.Length; i++)
                {
                    double wave = 0.42 + 0.40 * Math.Sin(i * 0.45 + 0.5) + 0.14 * Math.Cos(i * 1.15);
                    spec[i] = (float)Math.Max(0.10, Math.Min(0.95, wave * (1.0 - i * 0.01)));
                }
                bass = 0.72f;
            }

            MediaSnapshot sampleMedia = null;
            Bitmap cover = null, full540 = null, blur = null;
            if (layout == 5)
            {
                Color demoAccent;
                CreateDemoCoverBitmaps(out cover, out full540, out blur, out demoAccent);
                sampleMedia = new MediaSnapshot
                {
                    HasSession = true,
                    IsPlaying = true,
                    SourceApp = "CloudMusic",
                    Title = "夜曲 (Nocturne)",
                    Artist = "周杰伦 · 十一月的萧邦",
                    DurationSec = 226,
                    PositionSec = 104,
                    PositionTimestampUtc = DateTime.UtcNow,
                    CoverAccentColor = demoAccent
                };
            }

            using (var r = new FrameRenderer(cfg))
            {
                var canvas = r.RenderIntoCanvas(DateTime.Now, sampleData, sampleMedia, cover, full540, blur, spec, bass, 28f, layout == 5, false);
                var result = new Bitmap(canvas);
                if (cover != null) cover.Dispose();
                if (full540 != null) full540.Dispose();
                if (blur != null) blur.Dispose();
                return result;
            }
        }

        private static void CreateDemoCoverBitmaps(out Bitmap cover, out Bitmap full540, out Bitmap blur, out Color accent)
        {
            using (var hi = new Bitmap(540, 540))
            {
                using (var g = Graphics.FromImage(hi))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 540, 540),
                        Color.FromArgb(24, 52, 128), Color.FromArgb(148, 52, 22), 135f))
                        g.FillRectangle(bg, 0, 0, 540, 540);
                    using (var p = new GraphicsPath())
                    {
                        p.AddEllipse(250, 26, 220, 220);
                        using (var pg = new PathGradientBrush(p))
                        {
                            pg.CenterColor = Color.FromArgb(115, 253, 224, 171);
                            pg.SurroundColors = new[] { Color.FromArgb(0, 253, 224, 171) };
                            g.FillPath(pg, p);
                        }
                    }
                    using (var moon = new SolidBrush(Color.FromArgb(238, 254, 232, 184)))
                        g.FillEllipse(moon, 314, 86, 108, 108);
                    using (var hill1 = new SolidBrush(Color.FromArgb(165, 18, 28, 52)))
                        g.FillEllipse(hill1, -90, 280, 680, 340);
                    using (var hill2 = new SolidBrush(Color.FromArgb(195, 11, 16, 30)))
                        g.FillEllipse(hill2, 110, 330, 520, 300);
                    using (var f = new Font("Segoe UI", 46f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var b = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
                        g.DrawString("NOCTURNE", f, b, new RectangleF(0, 240, 540, 80), UiUtil.SfCenter);
                }

                using (var ms = new MemoryStream())
                {
                    hi.Save(ms, ImageFormat.Png);
                    MediaMonitor.BuildCoverBitmaps(ms.ToArray(), out cover, out full540, out blur, out accent);
                }
            }
        }

        private void SetPreviewFrame(Bitmap bmp, bool screenOn, int brightness)
        {
            if (_previewFrame != null) _previewFrame.Dispose();
            _previewFrame = bmp;
            _previewScreenOn = screenOn;
            _previewBrightness = brightness;
            Invalidate(new Rectangle(PreviewRect.X - 6, PreviewRect.Y - 6, PreviewRect.Width + 12, PreviewRect.Height + 12));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Full-window DWM sheet of glass (MARGINS = -1): enables live Acrylic / Mica / Mica Alt across ENTIRE window including right content & cards!
            UiTheme.ApplyWin11Backdrop(Handle, -1, -1, -1, -1);
            ApplyNativeWindowIcons();
            if (!_previewOnly)
                _automation.AttachWindow(Handle);
        }

        private void InitializeWindow()
        {
            // Frameless Win11 rounded window with genuine DWM drop shadow & native frosted glass
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = false;
            Text = "";
            MinimizeBox = true;
            MaximizeBox = false;
            int initW = WinW + 48;
            Size = new Size(initW, WinH);
            MinimumSize = new Size(WinWMin, WinH);
            MaximumSize = new Size(WinWMax, WinH);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.Black;
            ForeColor = UiTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        // ==================== 32-BIT PREMULTIPLIED ARGB FROSTED GLASS SHELL ====================
        private bool EnsureGlassDib(IntPtr targetHdc, int w, int h)
        {
            if (w <= 0 || h <= 0) return false;
            if (_glassMemDc != IntPtr.Zero && _glassDib != IntPtr.Zero && _glassW == w && _glassH == h)
                return true;

            ReleaseGlassDib();

            _glassMemDc = CreateCompatibleDC(targetHdc);
            if (_glassMemDc == IntPtr.Zero) return false;

            var bi = new BITMAPINFO();
            bi.bmiHeader.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.bmiHeader.biWidth = w;
            bi.bmiHeader.biHeight = -h; // top-down
            bi.bmiHeader.biPlanes = 1;
            bi.bmiHeader.biBitCount = 32;
            bi.bmiHeader.biCompression = 0; // BI_RGB

            _glassDib = CreateDIBSection(_glassMemDc, ref bi, 0, out _glassBits, IntPtr.Zero, 0);
            if (_glassDib == IntPtr.Zero || _glassBits == IntPtr.Zero)
            {
                ReleaseGlassDib();
                return false;
            }
            _glassOldBmp = SelectObject(_glassMemDc, _glassDib);
            if (_glassOldBmp == IntPtr.Zero) { ReleaseGlassDib(); return false; }
            _glassW = w;
            _glassH = h;
            return true;
        }

        private void ReleaseGlassDib()
        {
            if (_glassMemDc != IntPtr.Zero)
            {
                if (_glassOldBmp != IntPtr.Zero) { SelectObject(_glassMemDc, _glassOldBmp); _glassOldBmp = IntPtr.Zero; }
                if (_glassDib != IntPtr.Zero) { DeleteObject(_glassDib); _glassDib = IntPtr.Zero; }
                DeleteDC(_glassMemDc);
                _glassMemDc = IntPtr.Zero;
            }
            _glassBits = IntPtr.Zero;
            _glassW = 0;
            _glassH = 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            Rectangle clip = e.ClipRectangle;
            if (clip.IsEmpty) clip = new Rectangle(0, 0, w, h);

            GlassRenderer.ClearPendingTexts();
            IntPtr targetHdc = e.Graphics.GetHdc();
            try
            {
                if (!EnsureGlassDib(targetHdc, w, h)) return;

                Color clearCol = UiTheme.BackdropAvailable ? UiTheme.GlassShellFill : UiTheme.BgWindow;
                Rectangle previewBounds = new Rectangle(PreviewRect.X - 6, PreviewRect.Y - 6, PreviewRect.Width + 12, PreviewRect.Height + 12);
                bool previewOnlyTick = previewBounds.Contains(clip);

                using (var dibBmp = new Bitmap(_glassW, _glassH, _glassW * 4, PixelFormat.Format32bppPArgb, _glassBits))
                using (var g = Graphics.FromImage(dibBmp))
                {
                    g.SetClip(clip);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    using (var cb = new SolidBrush(clearCol))
                        g.FillRectangle(cb, clip);

                    g.CompositingMode = CompositingMode.SourceOver;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    if (previewOnlyTick)
                        DrawGlassCircularPreview(g, PreviewRect, UiTheme.IsDark);
                    else
                        PaintGlassShell(g, w, h, clip);
                }

                // Flush all native Win32 ClearType texts onto _glassMemDc BEFORE atomic BitBlt!
                GlassRenderer.FlushQueuedTexts(Handle, _glassMemDc);

                // Blit ONLY the intersected dirty rectangle in top titlebar & left sidebar (never over _contentHost!)
                Rectangle topStrip = Rectangle.Intersect(clip, new Rectangle(0, 0, w, TitleBarH));
                if (!topStrip.IsEmpty)
                    BitBlt(targetHdc, topStrip.X, topStrip.Y, topStrip.Width, topStrip.Height, _glassMemDc, topStrip.X, topStrip.Y, SRCCOPY);

                Rectangle leftStrip = Rectangle.Intersect(clip, new Rectangle(0, TitleBarH, SidebarW, h - TitleBarH));
                if (!leftStrip.IsEmpty)
                    BitBlt(targetHdc, leftStrip.X, leftStrip.Y, leftStrip.Width, leftStrip.Height, _glassMemDc, leftStrip.X, leftStrip.Y, SRCCOPY);
            }
            finally
            {
                GlassRenderer.ClearPendingTexts();
                e.Graphics.ReleaseHdc(targetHdc);
            }
        }

        private void PaintGlassShell(Graphics g, int w, int h, Rectangle clip)
        {
            bool dark = UiTheme.IsDark;
            Color glassPrimary = dark ? Color.FromArgb(255, 250, 250, 252) : Color.FromArgb(255, 22, 22, 26);
            Color glassSecondary = dark ? Color.FromArgb(255, 206, 206, 212) : Color.FromArgb(255, 76, 76, 86);
            Color glassDim = dark ? Color.FromArgb(255, 158, 158, 166) : Color.FromArgb(255, 98, 98, 108);
            Color dividerCol = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);

            // 1. Top Integrated Win11 Title Bar (y = 0..42)
            if (clip.IntersectsWith(new Rectangle(0, 0, w, TitleBarH)))
            {
                using (var sq = UiUtil.RoundedRect(16, 11, 20, 20, 5.5f))
                using (var sqBg = new LinearGradientBrush(new Rectangle(16, 11, 20, 20),
                    dark ? Color.FromArgb(235, 56, 62, 74) : Color.FromArgb(235, 42, 48, 60),
                    Color.FromArgb(235, 24, 27, 34), 135f))
                using (var sqRim = new Pen(Color.FromArgb(dark ? 80 : 40, 255, 255, 255), 1f))
                {
                    g.FillPath(sqBg, sq);
                    g.DrawPath(sqRim, sq);
                }
                using (var ringPen = new Pen(UiTheme.Accent, 1.8f))
                    g.DrawEllipse(ringPen, 19.5f, 14.5f, 13f, 13f);

                using (var tf = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold))
                    GlassRenderer.QueueText("P22 Display", tf, glassPrimary, new RectangleF(44, 0, 110, TitleBarH),
                        GlassRenderer.DT_LEFT | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);

                using (var vp = UiUtil.RoundedRect(130, 12, 42, 18, 4f))
                using (var vbg = new SolidBrush(dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)))
                    g.FillPath(vbg, vp);
                using (var vf = new Font("Segoe UI", 7.6f, FontStyle.Bold))
                    GlassRenderer.QueueText("v2.2", vf, glassSecondary, new RectangleF(130, 12, 42, 18),
                        GlassRenderer.DT_CENTER | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);

                DrawCaptionButton(g, BtnMinRect, "\uE921", false, _hoverZone == 0, _pressedZone == 0, glassPrimary, dark);
                DrawCaptionButton(g, BtnCloseRect, "\uE8BB", true, _hoverZone == 1, _pressedZone == 1, glassPrimary, dark);
            }

            // 2. Left Glass Sidebar — Live Circular P22 Preview (38, 52, 200, 200)
            if (clip.IntersectsWith(new Rectangle(PreviewRect.X - 6, PreviewRect.Y - 6, PreviewRect.Width + 12, PreviewRect.Height + 12)))
                DrawGlassCircularPreview(g, PreviewRect, dark);

            if (clip.IntersectsWith(new Rectangle(16, 254, 244, 18)))
            {
                using (var hf = new Font("Microsoft YaHei UI", 7.8f))
                    GlassRenderer.QueueText("540×540 · 滚轮缩放 / 拖拽偏移", hf, glassDim, new RectangleF(16, 254, 244, 18),
                        GlassRenderer.DT_CENTER | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);
            }

            // 3. Translucent Glass Telemetry Pill (16, 276, 244, 58)
            if (clip.IntersectsWith(TelemetryRect))
            {
                Color teleFill = dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(145, 255, 255, 255);
                Color teleRim = dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
                using (var tp = UiUtil.RoundedRect(TelemetryRect.X + 0.5f, TelemetryRect.Y + 0.5f, TelemetryRect.Width - 1f, TelemetryRect.Height - 1f, 6f))
                using (var tbg = new SolidBrush(teleFill))
                using (var tpen = new Pen(teleRim, 1f))
                {
                    g.FillPath(tbg, tp);
                    g.DrawPath(tpen, tp);
                }

                Color dotCol = _connStatusOk ? UiTheme.StatusOk : (dark ? UiTheme.TextSecondary : UiTheme.TextDim);
                using (var sf = new Font("Microsoft YaHei UI", 8.0f, FontStyle.Bold))
                {
                    SizeF stSz = g.MeasureString(_connStatusText, sf, TelemetryRect.Width - 24, StringFormat.GenericTypographic);
                    float totalW = 7f + 6f + stSz.Width;
                    float sx = TelemetryRect.X + Math.Max(10f, (TelemetryRect.Width - totalW) * 0.5f);
                    using (var db = new SolidBrush(dotCol))
                        g.FillEllipse(db, sx, TelemetryRect.Y + 9.5f, 6.5f, 6.5f);
                    GlassRenderer.QueueText(_connStatusText, sf, _connStatusOk ? dotCol : glassSecondary,
                        new RectangleF(sx + 11f, TelemetryRect.Y + 4f, TelemetryRect.Right - sx - 14f, 17f),
                        GlassRenderer.DT_LEFT | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE | GlassRenderer.DT_END_ELLIPSIS);
                }

                using (var tf = new Font("Bahnschrift", 12.2f, FontStyle.Bold))
                    GlassRenderer.QueueText(_liveTempsText, tf, glassPrimary,
                        new RectangleF(TelemetryRect.X + 8, TelemetryRect.Y + 21, TelemetryRect.Width - 16, 20),
                        GlassRenderer.DT_CENTER | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);

                using (var subF = new Font("Microsoft YaHei UI", 7.5f))
                    GlassRenderer.QueueText(_sensorSourceText, subF, glassDim,
                        new RectangleF(TelemetryRect.X + 8, TelemetryRect.Y + 40, TelemetryRect.Width - 16, 15),
                        GlassRenderer.DT_CENTER | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE | GlassRenderer.DT_END_ELLIPSIS);
            }

            // 4. Two Quick Glass Buttons (Screen Toggle & Rotate 90°)
            if (clip.IntersectsWith(BtnScreenRect))
                DrawGlassButton(g, BtnScreenRect, _config.ScreenOn ? "屏幕开启" : "屏幕关闭", FluentIcon.Power,
                    _hoverZone == 2, _pressedZone == 2, false, _config.ScreenOn ? UiTheme.StatusOk : Color.Empty, glassPrimary, glassSecondary, dark);
            if (clip.IntersectsWith(BtnRotRect))
                DrawGlassButton(g, BtnRotRect, "旋转 90°", FluentIcon.Rotate,
                    _hoverZone == 3, _pressedZone == 3, false, Color.Empty, glassPrimary, glassSecondary, dark);

            if (clip.IntersectsWith(new Rectangle(20, 385, SidebarW - 40, 3)))
            {
                using (var divP = new Pen(dividerCol, 1f))
                    g.DrawLine(divP, 20, 386, SidebarW - 20, 386);
            }

            // 5. Authentic Windows 11 Vertical NavigationView (4 items + 3x16px left Accent pill!)
            using (var nfReg = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular))
            using (var nfBold = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold))
            {
                Color navAccent = UiTheme.EnsureContrast(UiTheme.AccentIndicator, dark ? Color.FromArgb(46, 46, 46) : Color.FromArgb(245, 245, 245), 3.0);
                for (int i = 0; i < 4; i++)
                {
                    Rectangle r = NavItemRects[i];
                    if (!clip.IntersectsWith(r)) continue;
                    bool sel = (i == _activeTab);
                    bool hov = (_hoverZone == 10 + i);
                    bool down = (_pressedZone == 10 + i);

                    if (sel || hov || down)
                    {
                        Color fillCol;
                        if (dark)
                            fillCol = down ? Color.FromArgb(14, 255, 255, 255) : (sel ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(15, 255, 255, 255));
                        else
                            fillCol = down ? Color.FromArgb(110, 255, 255, 255) : (sel ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255));

                        using (var np = UiUtil.RoundedRect(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f, 5f))
                        using (var nb = new SolidBrush(fillCol))
                            g.FillPath(nb, np);

                        if (sel && !dark)
                        {
                            using (var np = UiUtil.RoundedRect(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f, 5f))
                            using (var npen = new Pen(Color.FromArgb(24, 0, 0, 0), 1f))
                                g.DrawPath(npen, np);
                        }
                    }

                    if (sel)
                    {
                        using (var pill = UiUtil.RoundedRect(r.X + 2f, r.Y + (r.Height - 16f) * 0.5f, 3f, 16f, 1.5f))
                        using (var pb = new SolidBrush(navAccent))
                            g.FillPath(pb, pill);
                    }

                    Color iconCol = sel ? navAccent : (hov ? glassPrimary : glassSecondary);
                    Color txtCol = sel ? glassPrimary : (hov ? glassPrimary : glassSecondary);
                    FluentIconDrawer.Draw(g, NavIcons[i], r.X + 16f, r.Y + (r.Height - 15f) * 0.5f, 15f, iconCol);
                    GlassRenderer.QueueText(NavTitles[i], sel ? nfBold : nfReg, txtCol, new RectangleF(r.X + 42f, r.Y, r.Width - 50f, r.Height),
                        GlassRenderer.DT_LEFT | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);
                }
            }

            // 6. Bottom Utility Strip (打开配置 / 方案目录 + 全宽完全退出；点击右上角 × 自动收回托盘)
            if (clip.IntersectsWith(new Rectangle(20, 621, SidebarW - 40, 3)))
            {
                using (var divP = new Pen(dividerCol, 1f))
                    g.DrawLine(divP, 20, 622, SidebarW - 20, 622);
            }

            for (int i = 0; i < UtilBtnRects.Length; i++)
            {
                if (clip.IntersectsWith(UtilBtnRects[i]))
                    DrawGlassButton(g, UtilBtnRects[i], UtilTitles[i], UtilIcons[i],
                        _hoverZone == 20 + i, _pressedZone == 20 + i, i == 2, Color.Empty, glassPrimary, glassSecondary, dark);
            }
        }

        private void DrawGlassCircularPreview(Graphics g, Rectangle r, bool dark)
        {
            int pad = 2;
            var outer = new Rectangle(r.X + pad, r.Y + pad, r.Width - pad * 2, r.Height - pad * 2);
            var inner = new Rectangle(r.X + 9, r.Y + 9, r.Width - 18, r.Height - 18);

            // Soft circular elevation shadow
            using (var sh = new SolidBrush(Color.FromArgb(dark ? 110 : 48, 0, 0, 0)))
                g.FillEllipse(sh, outer.X, outer.Y + 3, outer.Width, outer.Height);

            // Metallic circular bezel ring
            using (var bezel = new LinearGradientBrush(outer,
                dark ? Color.FromArgb(245, 62, 62, 68) : Color.FromArgb(245, 224, 226, 232),
                dark ? Color.FromArgb(245, 24, 24, 28) : Color.FromArgb(245, 184, 188, 196), 135f))
                g.FillEllipse(bezel, outer);
            using (var rim = new Pen(dark ? Color.FromArgb(95, 255, 255, 255) : Color.FromArgb(90, 0, 0, 0), 1f))
                g.DrawEllipse(rim, outer);

            GraphicsState st = g.Save();
            using (var clip = new GraphicsPath())
            {
                clip.AddEllipse(inner);
                g.SetClip(clip);
                if (_previewFrame != null && _previewScreenOn && _previewBrightness > 0)
                {
                    g.DrawImage(_previewFrame, inner);
                    if (_previewBrightness < 95)
                    {
                        int alpha = (int)((100 - _previewBrightness) * 2.0f);
                        using (var dim = new SolidBrush(Color.FromArgb(Math.Min(230, alpha), 0, 0, 0)))
                            g.FillRectangle(dim, inner);
                    }
                }
                else
                {
                    using (var blk = new SolidBrush(Color.FromArgb(255, 12, 12, 14)))
                        g.FillEllipse(blk, inner);
                    using (var f = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
                    using (var b = new SolidBrush(Color.FromArgb(180, 180, 186)))
                        g.DrawString(_previewScreenOn ? "等待画面..." : "屏幕已关闭", f, b, inner, UiUtil.SfCenter);
                }
            }
            g.Restore(st);

            using (var innerRim = new Pen(Color.FromArgb(110, 0, 0, 0), 1.4f))
                g.DrawEllipse(innerRim, inner);
        }

        private static void DrawCaptionButton(Graphics g, Rectangle r, string glyph, bool isClose, bool hover, bool down, Color normalFg, bool dark)
        {
            if (hover || down)
            {
                Color bg;
                if (isClose) bg = down ? Color.FromArgb(235, 178, 36, 24) : Color.FromArgb(242, 196, 43, 28);
                else bg = dark
                    ? (down ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(20, 255, 255, 255))
                    : (down ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(18, 0, 0, 0));
                using (var b = new SolidBrush(bg))
                    g.FillRectangle(b, r);
            }

            Color fg = (isClose && (hover || down)) ? Color.White : normalFg;
            if (UiTheme.HasSegoeFluentIcons)
            {
                using (var f = new Font("Segoe Fluent Icons", 10f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(fg))
                    g.DrawString(glyph, f, b, r, UiUtil.SfCenter);
            }
            else
            {
                using (var p = new Pen(fg, 1.2f))
                {
                    int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                    if (isClose) { g.DrawLine(p, cx - 4, cy - 4, cx + 4, cy + 4); g.DrawLine(p, cx + 4, cy - 4, cx - 4, cy + 4); }
                    else g.DrawLine(p, cx - 5, cy, cx + 5, cy);
                }
            }
        }

        private static void DrawGlassButton(Graphics g, Rectangle r, string text, FluentIcon icon, bool hover, bool down, bool isDanger, Color statusDot, Color primaryFg, Color secondaryFg, bool dark)
        {
            Color bg, bd, tc;
            if (isDanger && (hover || down))
            {
                bg = down ? Color.FromArgb(210, 178, 36, 24) : Color.FromArgb(215, 196, 43, 28);
                bd = Color.FromArgb(230, 196, 43, 28);
                tc = Color.White;
            }
            else if (dark)
            {
                bg = down ? Color.FromArgb(20, 255, 255, 255) : (hover ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255));
                bd = hover ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(32, 255, 255, 255);
                tc = isDanger ? Color.FromArgb(255, 158, 168) : (hover ? primaryFg : primaryFg);
            }
            else
            {
                bg = down ? Color.FromArgb(140, 235, 235, 240) : (hover ? Color.FromArgb(215, 255, 255, 255) : Color.FromArgb(165, 255, 255, 255));
                bd = hover ? Color.FromArgb(55, 0, 0, 0) : Color.FromArgb(34, 0, 0, 0);
                tc = isDanger ? Color.FromArgb(196, 43, 28) : primaryFg;
            }

            using (var p = UiUtil.RoundedRect(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f, 5f))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f))
            {
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }

            using (var f = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Regular))
            {
                float iconSz = 13f, gap = 5.5f;
                float dotExtra = statusDot.A > 0 ? 10f : 0f;
                SizeF tsz = g.MeasureString(text, f, r.Width, StringFormat.GenericTypographic);
                float totalW = iconSz + gap + tsz.Width + dotExtra;
                float sx = r.X + Math.Max(7f, (r.Width - totalW) * 0.5f);
                float iy = r.Y + (r.Height - iconSz) * 0.5f;

                FluentIconDrawer.Draw(g, icon, sx, iy, iconSz, isDanger && !hover ? tc : (hover ? tc : secondaryFg));
                GlassRenderer.QueueText(text, f, tc, new RectangleF(sx + iconSz + gap, r.Y, r.Right - (sx + iconSz + gap) - dotExtra + 2f, r.Height),
                    GlassRenderer.DT_LEFT | GlassRenderer.DT_VCENTER | GlassRenderer.DT_SINGLELINE);

                if (statusDot.A > 0)
                {
                    using (var db = new SolidBrush(statusDot))
                        g.FillEllipse(db, r.Right - 13f, r.Y + (r.Height - 6f) * 0.5f, 6f, 6f);
                }
            }
        }

        // Glass Shell Hit Testing & Pointer Interaction
        private int HitTestGlassZone(Point pt)
        {
            if (BtnMinRect.Contains(pt)) return 0;
            if (BtnCloseRect.Contains(pt)) return 1;
            if (BtnScreenRect.Contains(pt)) return 2;
            if (BtnRotRect.Contains(pt)) return 3;
            for (int i = 0; i < NavItemRects.Length; i++) if (NavItemRects[i].Contains(pt)) return 10 + i;
            for (int i = 0; i < UtilBtnRects.Length; i++) if (UtilBtnRects[i].Contains(pt)) return 20 + i;
            return -1;
        }

        private bool IsInsidePreviewCircle(Point pt)
        {
            float cx = PreviewRect.X + PreviewRect.Width * 0.5f;
            float cy = PreviewRect.Y + PreviewRect.Height * 0.5f;
            float rad = PreviewRect.Width * 0.5f - 6f;
            float dx = pt.X - cx, dy = pt.Y - cy;
            return dx * dx + dy * dy <= rad * rad;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_previewDragging)
            {
                int dx = e.X - _previewDragLast.X;
                int dy = e.Y - _previewDragLast.Y;
                _previewDragLast = e.Location;
                if ((dx != 0 || dy != 0) && !string.IsNullOrEmpty(_config.BackgroundImage))
                {
                    ApplyChange(c =>
                    {
                        c.BgOffsetX = ClampF(c.BgOffsetX + dx / 130f, -1f, 1f);
                        c.BgOffsetY = ClampF(c.BgOffsetY + dy / 130f, -1f, 1f);
                    });
                    SyncUiFromConfig();
                }
                return;
            }

            int z = HitTestGlassZone(e.Location);
            if (z != _hoverZone)
            {
                int prev = _hoverZone;
                _hoverZone = z;
                InvalidateGlassZone(prev);
                InvalidateGlassZone(z);
            }

            if (z >= 0) Cursor = Cursors.Hand;
            else if (IsInsidePreviewCircle(e.Location)) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Default;

            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverZone != -1 || _pressedZone != -1)
            {
                int prevH = _hoverZone, prevP = _pressedZone;
                _hoverZone = -1;
                _pressedZone = -1;
                InvalidateGlassZone(prevH);
                InvalidateGlassZone(prevP);
            }
            if (!_previewDragging) Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int z = HitTestGlassZone(e.Location);
                if (z >= 0)
                {
                    _pressedZone = z;
                    InvalidateGlassZone(z);
                    return;
                }
                if (IsInsidePreviewCircle(e.Location))
                {
                    _previewDragging = true;
                    _previewDragLast = e.Location;
                    Capture = true;
                    return;
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_previewDragging)
            {
                _previewDragging = false;
                Capture = false;
                return;
            }

            if (_pressedZone >= 0)
            {
                int prevP = _pressedZone;
                int fired = (_pressedZone == HitTestGlassZone(e.Location)) ? _pressedZone : -1;
                _pressedZone = -1;
                InvalidateGlassZone(prevP);
                if (fired >= 0) ExecuteGlassZoneAction(fired);
                return;
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (IsInsidePreviewCircle(e.Location) && !string.IsNullOrEmpty(_config.BackgroundImage))
            {
                ApplyChange(c => c.BgZoom = ClampF(c.BgZoom + (e.Delta > 0 ? 0.08f : -0.08f), 1f, 2.5f));
                SyncUiFromConfig();
                return;
            }
            base.OnMouseWheel(e);
        }

        private void ExecuteGlassZoneAction(int zone)
        {
            if (zone == 0) { WindowState = FormWindowState.Minimized; }
            else if (zone == 1) { Close(); }
            else if (zone == 2) { ToggleScreen(); }
            else if (zone == 3)
            {
                int next = (_config.Rotation + 1) % 4;
                _segRotation.SelectedIndex = next;
                ApplyChange(c => c.Rotation = next);
            }
            else if (zone >= 10 && zone <= 13)
            {
                SwitchTabPage(zone - 10);
            }
            else if (zone == 20) { try { Process.Start("notepad.exe", _configPath); } catch { } }
            else if (zone == 21) { try { Process.Start("explorer.exe", PresetManager.GetPresetsDir(_appDir)); } catch { } }
            else if (zone == 22) { ExitApplication(); }
        }

        private Rectangle GetGlassZoneRect(int zone)
        {
            if (zone == 0) return BtnMinRect;
            if (zone == 1) return BtnCloseRect;
            if (zone == 2) return BtnScreenRect;
            if (zone == 3) return BtnRotRect;
            if (zone >= 10 && zone <= 13) return NavItemRects[zone - 10];
            if (zone >= 20 && zone < 20 + UtilBtnRects.Length) return UtilBtnRects[zone - 20];
            return Rectangle.Empty;
        }

        private void InvalidateGlassZone(int zone)
        {
            Rectangle r = GetGlassZoneRect(zone);
            if (!r.IsEmpty) Invalidate(new Rectangle(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4));
        }

        private void InvalidateGlassRegion()
        {
            int w = Math.Max(WinW, ClientSize.Width);
            int h = Math.Max(WinH, ClientSize.Height);
            Invalidate(new Rectangle(0, 0, w, TitleBarH));
            Invalidate(new Rectangle(0, TitleBarH, SidebarW, h - TitleBarH));
        }

        // ==================== RIGHT WINUI 3 CONTENT HOST & PAGES ====================
        private void BuildLayout()
        {
            _contentHost = new GlassPanel
            {
                IsContentRoot = true,
                TopLeftRadius = ContentRadius,
                Location = new Point(SidebarW, TitleBarH),
                Size = new Size(WinW - SidebarW, WinH - TitleBarH),
                BackColor = UiTheme.BgContent
            };
            Controls.Add(_contentHost);
            int curW = Math.Max(WinWMin, ClientSize.Width);
            int rw = BaseCardW; // Author all cards and children at baseline 624 px before capturing reflow geometry

            // Page Header (x = 24, y = 10, w = 624, h = 30)
            _lblPageTitle = new FluentLabel
            {
                Text = NavTitles[0],
                Tag = "L:P",
                Font = new Font("Microsoft YaHei UI", 14.2f, FontStyle.Bold),
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.BgContent,
                Location = new Point(24, 10),
                Size = new Size(320, 30),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _contentHost.Controls.Add(_lblPageTitle);

            _lblActivePresetBadge = new FluentLabel
            {
                Text = "",
                Tag = "L:D",
                Font = new Font("Microsoft YaHei UI", 8.2f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgContent,
                Location = new Point(24 + rw - 288, 14),
                Size = new Size(288, 22),
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true
            };
            _contentHost.Controls.Add(_lblActivePresetBadge);

            _contentHost.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right;
            _tabPages = new GlassPanel[4];
            for (int i = 0; i < 4; i++)
            {
                _tabPages[i] = new GlassPanel
                {
                    Location = new Point(24, 46),
                    Size = new Size(rw, 490),
                    BackColor = UiTheme.BgContent,
                    Visible = (i == 0)
                };
                _contentHost.Controls.Add(_tabPages[i]);
            }

            BuildTab0Display(_tabPages[0], rw);
            BuildTab1Layout(_tabPages[1], rw);
            BuildTab2MediaAudio(_tabPages[2], rw);
            BuildTab3MusicAuto(_tabPages[3], rw);

            // Bottom Integrated Preset Gallery Card (x = 24, y = 544, w = 624, h = 124)
            var cardGallery = new RoundedCard { Location = new Point(24, BaseGalleryY), Size = new Size(rw, 124) };
            _contentHost.Controls.Add(cardGallery);
            _cardGallery = cardGallery;

            cardGallery.Controls.Add(new FluentSectionHeader
            {
                Text = "方案库",
                Icon = FluentIcon.Gallery,
                Location = new Point(18, 9),
                Size = new Size(76, 22),
                BackColor = UiTheme.BgCard
            });

            _lblGalleryHint = new FluentLabel
            {
                Text = "点击缩略图一键切换表盘、排版与频谱方案 · 悬停右上角删除",
                Tag = "L:D",
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Location = new Point(98, 10),
                Size = new Size(382, 20),
                TextAlign = ContentAlignment.MiddleLeft
            };
            cardGallery.Controls.Add(_lblGalleryHint);

            var btnSavePreset = new MonoButton
            {
                Text = "保存当前方案",
                Icon = FluentIcon.Save,
                ButtonStyle = FluentButtonStyle.Accent,
                Location = new Point(490, 7),
                Size = new Size(116, 26),
                Font = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Bold),
                BackColor = UiTheme.BgCard
            };
            btnSavePreset.Click += (s, e) => PromptSavePreset();
            cardGallery.Controls.Add(btnSavePreset);
            btnSavePreset.BringToFront();

            _presetGallery = new PresetGalleryControl
            {
                Location = new Point(10, 36),
                Size = new Size(604, 84),
                BackColor = UiTheme.BgCard
            };
            _presetGallery.PresetSelected += name => LoadSelectedPreset(name);
            _presetGallery.PresetDeleteRequested += name => DeleteNamedPreset(name);
            _presetGallery.AddPresetRequested += () => PromptSavePreset();
            cardGallery.Controls.Add(_presetGallery);
            _btnSavePreset = btnSavePreset;

            CaptureReflowGroups();
            RelayoutContent(curW);
        }

        // ==================== FLUID WINUI 3 LAYOUT REFLOW (948..1128 px) ====================
        // All cards and child controls are authored on the baseline 624 px card canvas, captured once,
        // and then reflowed idempotently for any client width in [948, 1128].
        private sealed class ReflowItem
        {
            public Control C;
            public Rectangle Base;
            // 0 fixed, 1 stretch, 2 anchor right, 3 distribute row, 4 two-col left slider,
            // 5 two-col left value / mid label, 6 two-col right slider, 7 nested status pill
            public byte Mode;
            public int RowIndex;
            public int RowCount;
            public int RowStartX;
            public int RowGap;
            public int RowRightMargin;
            public Control NestedChild;
            public int NestedChildBaseW;
        }
        private sealed class ReflowGroup
        {
            public RoundedCard Card;
            public int BaseCardW;
            public int BaseCardH;
            public readonly List<ReflowItem> Items = new List<ReflowItem>();
        }
        private List<ReflowGroup> _reflowGroups;

        private void CaptureReflowGroups()
        {
            _reflowGroups = new List<ReflowGroup>();
            if (_tabPages == null) return;
            foreach (var page in _tabPages)
            {
                if (page == null) continue;
                foreach (Control c in page.Controls)
                {
                    var card = c as RoundedCard;
                    if (card != null) _reflowGroups.Add(CaptureGroup(card));
                }
            }
            if (_cardGallery != null)
            {
                var g = CaptureGroup(_cardGallery);
                foreach (var it in g.Items)
                {
                    if (it.C == _btnSavePreset) it.Mode = 2;
                    else if (it.C == _lblGalleryHint) it.Mode = 1;
                }
                _reflowGroups.Add(g);
            }
        }

        private ReflowGroup CaptureGroup(RoundedCard card)
        {
            var g = new ReflowGroup { Card = card, BaseCardW = card.Width, BaseCardH = card.Height };
            foreach (Control c in card.Controls)
            {
                if (c == null) continue;
                var item = new ReflowItem { C = c, Base = c.Bounds };

                if (c == _sldBgOffX) { item.Mode = 4; }
                else if (c == _lblBgOffXVal || c == _lblBgOffY) { item.Mode = 5; }
                else if (c == _sldBgOffY) { item.Mode = 6; }
                else if (c == _lblBgOffYVal || c == _lblNightTo) { item.Mode = 2; }
                else if (c == _ddFont || c == _lblBgFile) { item.Mode = 1; }
                else if (c == _togSpectrum || c == _togFsAuto || c == _togNightDim) { item.Mode = 0; }
                else if (c is MonoSlider || c is MonoSegmented || c is MonoPriorityBar || c is PresetGalleryControl || c is FluentHairline) { item.Mode = 1; }
                else if (c is RoundedCard)
                {
                    item.Mode = 7;
                    if (c.Controls.Count > 0)
                    {
                        item.NestedChild = c.Controls[0];
                        item.NestedChildBaseW = item.NestedChild.Width;
                    }
                }
                else if (c is MonoDropdown) { item.Mode = 2; }
                else if (c is MonoButton)
                {
                    // Left-aligned action buttons stay fixed unless part of a multi-column grid (handled below)
                    item.Mode = (c.Left >= 340) ? (byte)2 : (byte)0;
                }
                else if (c is MonoToggle) { item.Mode = 3; }
                else if (c is ColorChip) { item.Mode = (c.Left >= 340) ? (byte)2 : (byte)0; }
                else if (c is FluentLabel)
                {
                    var lbl = (FluentLabel)c;
                    if (lbl.TextAlign == ContentAlignment.MiddleRight && c.Left >= 450) item.Mode = 2;
                    else if (c.Width >= 500) item.Mode = 1;
                    else item.Mode = 0;
                }
                else item.Mode = 0;

                g.Items.Add(item);
            }

            // Detect multi-column horizontal rows of uniform controls: toggles, color chips, and dial button grid
            AssignRowDistribution(g, it => it.C is MonoToggle && it.Mode == 3, true);
            AssignRowDistribution(g, it => it.C is ColorChip, false);
            AssignRowDistribution(g, it => it.C is MonoButton && _dialBtns != null && Array.IndexOf(_dialBtns, it.C) >= 0, false);

            return g;
        }

        private static void AssignRowDistribution(ReflowGroup g, Func<ReflowItem, bool> predicate, bool stretchSingle)
        {
            var matched = new List<ReflowItem>();
            foreach (var it in g.Items) if (predicate(it)) matched.Add(it);
            if (matched.Count == 0) return;

            matched.Sort((a, b) => a.Base.Y != b.Base.Y ? a.Base.Y.CompareTo(b.Base.Y) : a.Base.X.CompareTo(b.Base.X));
            var rows = new List<List<ReflowItem>>();
            foreach (var it in matched)
            {
                List<ReflowItem> row = rows.Count > 0 ? rows[rows.Count - 1] : null;
                if (row == null || Math.Abs(row[0].Base.Y - it.Base.Y) > 8) { row = new List<ReflowItem>(); rows.Add(row); }
                row.Add(it);
            }
            foreach (var list in rows)
            {
                if (list.Count < 2)
                {
                    if (stretchSingle)
                        foreach (var it in list) it.Mode = (it.Base.Width >= 450) ? (byte)1 : (byte)0;
                    continue;
                }
                list.Sort((a, b) => a.Base.X.CompareTo(b.Base.X));
                int minX = list[0].Base.X;
                int gap = Math.Max(6, list[1].Base.X - list[0].Base.Right);
                int rightMargin = Math.Max(16, g.BaseCardW - list[list.Count - 1].Base.Right);
                for (int i = 0; i < list.Count; i++)
                {
                    list[i].Mode = 3;
                    list[i].RowCount = list.Count;
                    list[i].RowIndex = i;
                    list[i].RowStartX = minX;
                    list[i].RowGap = gap;
                    list[i].RowRightMargin = rightMargin;
                }
            }
        }

        private void RelayoutContent(int clientW)
        {
            if (_contentHost == null) return;
            if (_reflowGroups == null) CaptureReflowGroups();
            if (_reflowGroups == null) return;

            int w = Math.Max(WinWMin, Math.Min(WinWMax, clientW));
            int d = w - WinW;
            BtnMinRect = new Rectangle(w - 92, 0, 46, CaptionBtnH);
            BtnCloseRect = new Rectangle(w - 46, 0, 46, CaptionBtnH);

            _contentHost.Location = new Point(SidebarW, TitleBarH);
            _contentHost.Size = new Size(w - SidebarW, WinH - TitleBarH);

            int rw = BaseCardW + d;
            if (_lblActivePresetBadge != null) _lblActivePresetBadge.Location = new Point(24 + rw - 288, 14);
            if (_tabPages != null)
                foreach (var p in _tabPages) if (p != null) p.Size = new Size(rw, 490);
            if (_cardGallery != null) _cardGallery.Size = new Size(rw, 124);

            foreach (var g in _reflowGroups)
            {
                int gd = rw - g.BaseCardW;
                int halfL = gd / 2;
                int halfR = gd - halfL;
                if (g.Card != null) g.Card.Size = new Size(rw, g.BaseCardH);
                foreach (var it in g.Items)
                {
                    if (it.C == null) continue;
                    switch (it.Mode)
                    {
                        case 1:
                            it.C.Bounds = new Rectangle(it.Base.X, it.Base.Y, Math.Max(40, it.Base.Width + gd), it.Base.Height);
                            break;
                        case 2:
                            it.C.Location = new Point(it.Base.X + gd, it.Base.Y);
                            break;
                        case 3:
                            {
                                int rowStart = it.RowStartX;
                                int gap = it.RowGap > 0 ? it.RowGap : 8;
                                int inner = rw - rowStart - it.RowRightMargin;
                                int colW = (inner - (it.RowCount - 1) * gap) / it.RowCount;
                                if (colW < it.Base.Width) colW = it.Base.Width;
                                int x = rowStart + it.RowIndex * (colW + gap);
                                int itemW = (it.RowIndex == it.RowCount - 1) ? Math.Max(colW, rw - it.RowRightMargin - x) : colW;
                                it.C.Bounds = new Rectangle(x, it.Base.Y, itemW, it.Base.Height);
                                break;
                            }
                        case 4:
                            it.C.Bounds = new Rectangle(it.Base.X, it.Base.Y, Math.Max(60, it.Base.Width + halfL), it.Base.Height);
                            break;
                        case 5:
                            it.C.Location = new Point(it.Base.X + halfL, it.Base.Y);
                            break;
                        case 6:
                            it.C.Bounds = new Rectangle(it.Base.X + halfL, it.Base.Y, Math.Max(60, it.Base.Width + halfR), it.Base.Height);
                            break;
                        case 7:
                            it.C.Bounds = new Rectangle(it.Base.X, it.Base.Y, Math.Max(80, it.Base.Width + gd), it.Base.Height);
                            if (it.NestedChild != null)
                                it.NestedChild.Width = Math.Max(40, it.NestedChildBaseW + gd);
                            break;
                        default:
                            it.C.Bounds = it.Base;
                            break;
                    }
                }
            }

            Invalidate(new Rectangle(0, 0, Math.Max(w, ClientSize.Width), TitleBarH));
        }

        private void SwitchTabPage(int idx)
        {
            if (idx < 0 || idx >= _tabPages.Length) return;
            int prev = _activeTab;
            if (idx == prev && _tabPages[idx].Visible) return;
            _activeTab = idx;

            bool lockRedraw = _contentHost != null && _contentHost.IsHandleCreated && Visible;
            if (lockRedraw) SendMessage(_contentHost.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                // Show new tab BEFORE hiding old tab so _contentHost never flashes empty between frames
                _tabPages[idx].Visible = true;
                _tabPages[idx].BringToFront();
                for (int i = 0; i < _tabPages.Length; i++)
                {
                    if (i != idx && _tabPages[i].Visible)
                        _tabPages[i].Visible = false;
                }
                if (_lblPageTitle != null) _lblPageTitle.Text = NavTitles[idx];
            }
            finally
            {
                if (lockRedraw)
                {
                    SendMessage(_contentHost.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    RedrawWindow(_contentHost.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                }
            }

            InvalidateGlassZone(10 + prev);
            InvalidateGlassZone(10 + idx);
        }

        // -------------------- TAB 0: 基础显示 (w=624, h=490) --------------------
        private void BuildTab0Display(Panel page, int rw)
        {
            // Card 1: WinUI 3 Theme & Material Switcher (y=0, h=110)
            var cardAppearance = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 110) };
            page.Controls.Add(cardAppearance);
            AddCardTitle(cardAppearance, "外观与材质（Windows 11 原生毛玻璃 · 实时切换）", 540, FluentIcon.Theme);

            AddFieldLabel(cardAppearance, "应用主题", 18, 38, 72);
            _segUiTheme = new MonoSegmented
            {
                Location = new Point(94, 35),
                Size = new Size(512, 28),
                Items = new[] { "跟随系统", "深色模式", "浅色模式" },
                BackColor = UiTheme.BgCard
            };
            _segUiTheme.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int mode = _segUiTheme.SelectedIndex;
                ApplyChange(c => c.UiThemeMode = mode);
                ApplyUiThemeAndBackdrop();
            };
            cardAppearance.Controls.Add(_segUiTheme);

            AddFieldLabel(cardAppearance, "窗口材质", 18, 74, 72);
            _segUiBackdrop = new MonoSegmented
            {
                Location = new Point(94, 71),
                Size = new Size(512, 28),
                Items = new[] { "Acrylic 毛玻璃", "Mica 云母", "Mica Alt 增强云母" },
                BackColor = UiTheme.BgCard
            };
            _segUiBackdrop.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] codes = { UiTheme.BackdropAcrylic, UiTheme.BackdropMica, UiTheme.BackdropMicaAlt };
                int bd = codes[_segUiBackdrop.SelectedIndex];
                ApplyChange(c => c.UiBackdropType = bd);
                ApplyUiThemeAndBackdrop();
            };
            cardAppearance.Controls.Add(_segUiBackdrop);

            // Card 2: Display Controls (y=120, h=140)
            var cardDisp = new RoundedCard { Location = new Point(0, 120), Size = new Size(rw, 140) };
            page.Controls.Add(cardDisp);
            AddCardTitle(cardDisp, "显示控制", 440, FluentIcon.Display);

            AddFieldLabel(cardDisp, "亮度", 18, 38, 72);
            _sldBrightness = new MonoSlider { Location = new Point(94, 37), Size = new Size(452, 24), Minimum = 0, Maximum = 100, BackColor = UiTheme.BgCard };
            _sldBrightness.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBrightnessVal.Text = _sldBrightness.Value + "%";
                ApplyChange(c => { c.Brightness = _sldBrightness.Value; if (c.Brightness > 0) c.ScreenOn = true; });
            };
            cardDisp.Controls.Add(_sldBrightness);
            _lblBrightnessVal = AddValueLabel(cardDisp, "99%", 552, 38, 54, true);

            AddFieldLabel(cardDisp, "旋转", 18, 70, 72);
            _segRotation = new MonoSegmented { Location = new Point(94, 67), Size = new Size(512, 28), Items = new[] { "0° 默认", "90°", "180°", "270°" }, BackColor = UiTheme.BgCard };
            _segRotation.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.Rotation = _segRotation.SelectedIndex); };
            cardDisp.Controls.Add(_segRotation);

            AddFieldLabel(cardDisp, "刷新", 18, 104, 72);
            _segRefresh = new MonoSegmented { Location = new Point(94, 101), Size = new Size(512, 28), Items = new[] { "0.3s 极速", "0.5s 推荐", "1.0s 标准", "2.0s 节能" }, BackColor = UiTheme.BgCard };
            _segRefresh.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] ms = { 300, 500, 1000, 2000 };
                ApplyChange(c => c.RefreshMs = ms[_segRefresh.SelectedIndex]);
            };
            cardDisp.Controls.Add(_segRefresh);

            // Card 3: Elements, Colors & System Run (y=270, h=220)
            var cardStyle = new RoundedCard { Location = new Point(0, 270), Size = new Size(rw, 220) };
            page.Controls.Add(cardStyle);
            AddCardTitle(cardStyle, "画面元素、配色与系统运行（关机优雅息屏）", 540, FluentIcon.Palette);

            _togShowDate = CreateToggle(cardStyle, "显示日期与星期", 18, 36, 190, v => ApplyChange(c => c.ShowDate = v));
            _togShowSeconds = CreateToggle(cardStyle, "显示秒数 (HH:mm:ss)", 218, 36, 190, v => ApplyChange(c => c.ShowSeconds = v));
            _togShowRing = CreateToggle(cardStyle, "外圈装饰光环", 418, 36, 190, v => ApplyChange(c => c.ShowRing = v));

            _togShowBars = CreateToggle(cardStyle, "温度 / 负载进度条", 18, 64, 190, v => ApplyChange(c => c.ShowTempBars = v));
            _togDynamicTemp = CreateToggle(cardStyle, "高温变色 (≥60°C)", 218, 64, 190, v => ApplyChange(c => c.DynamicTempColor = v));
            _togAntiBurnIn = CreateToggle(cardStyle, "防残影微偏移", 418, 64, 190, v => ApplyChange(c => c.AntiBurnIn = v));

            _togAutoStart = CreateToggle(cardStyle, "开机静默自启", 18, 92, 190, v => SetAutoStart(v));
            _togMinToTray = CreateToggle(cardStyle, "关闭最小化托盘", 218, 92, 190, v => ApplyChange(c => c.MinimizeToTray = v));
            _togSleepMode = CreateToggle(cardStyle, "待机保持动画", 418, 92, 190, v => ApplyChange(c => c.SleepMode = v ? 1 : 0));

            AddHairline(cardStyle, 18, 125, rw - 36);

            AddFieldLabel(cardStyle, "字体", 18, 136, 46);
            _ddFont = new MonoDropdown { Location = new Point(68, 133), Size = new Size(298, 28), BackColor = UiTheme.BgCard };
            _ddFont.SetItems(GetPreferredFonts());
            _ddFont.SelectedChanged += (s, e) => { if (!_updatingUi && !string.IsNullOrEmpty(_ddFont.SelectedItem)) ApplyChange(c => c.FontFamily = _ddFont.SelectedItem); };
            cardStyle.Controls.Add(_ddFont);

            var btnMonoPreset = new MonoButton { Text = "黑白灰预设", Location = new Point(376, 133), Size = new Size(110, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = UiTheme.BgCard };
            btnMonoPreset.Click += (s, e) => ApplyMonoPreset();
            cardStyle.Controls.Add(btnMonoPreset);

            var btnColorPreset = new MonoButton { Text = "青紫预设", Location = new Point(496, 133), Size = new Size(110, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = UiTheme.BgCard };
            btnColorPreset.Click += (s, e) => ApplyAccentPreset();
            cardStyle.Controls.Add(btnColorPreset);

            _chipTime = CreateChip(cardStyle, "时间颜色", 18, 174, () => PickColor(c => c.TimeColor, (c, h) => c.TimeColor = h), 141);
            _chipDate = CreateChip(cardStyle, "日期颜色", 167, 174, () => PickColor(c => c.DateColor, (c, h) => c.DateColor = h), 141);
            _chipCpu = CreateChip(cardStyle, "CPU 颜色", 316, 174, () => PickColor(c => c.CpuLabelColor, (c, h) => c.CpuLabelColor = h), 141);
            _chipGpu = CreateChip(cardStyle, "GPU 颜色", 465, 174, () => PickColor(c => c.GpuLabelColor, (c, h) => c.GpuLabelColor = h), 141);
        }

        // -------------------- TAB 1: 表盘排版 (w=624, h=490) --------------------
        private void BuildTab1Layout(Panel page, int rw)
        {
            var cardDials = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 146) };
            page.Controls.Add(cardDials);
            AddCardTitle(cardDials, "表盘布局模板（6 套风格即时切换）", 480, FluentIcon.Dial);

            _dialBtns = new MonoButton[6];
            int btnW = 190, btnH = 40, gapX = 9, gapY = 10;
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                int col = i % 3;
                int row = i / 3;
                var b = new MonoButton
                {
                    Text = DialTitles[i],
                    Location = new Point(18 + col * (btnW + gapX), 40 + row * (btnH + gapY)),
                    Size = new Size(btnW, btnH),
                    Font = new Font("Microsoft YaHei UI", 9f),
                    BackColor = UiTheme.BgCard
                };
                b.Click += (s, e) => { ApplyChange(c => c.DialLayout = idx); SyncUiFromConfig(); };
                cardDials.Controls.Add(b);
                _dialBtns[i] = b;
            }

            var cardPos = new RoundedCard { Location = new Point(0, 156), Size = new Size(rw, 212) };
            page.Controls.Add(cardPos);
            AddCardTitle(cardPos, "自定义字号与元素位置", 420, FluentIcon.Sliders);

            var btnResetPos = new MonoButton
            {
                Text = "重置默认",
                Icon = FluentIcon.Reset,
                Location = new Point(516, 8),
                Size = new Size(90, 26),
                Font = new Font("Microsoft YaHei UI", 8.2f),
                BackColor = UiTheme.BgCard
            };
            btnResetPos.Click += (s, e) =>
            {
                ApplyChange(c => { c.TimeFontScale = 1f; c.TimeOffsetY = 0; c.TempFontScale = 1f; c.TempOffsetY = 0; });
                SyncUiFromConfig();
            };
            cardPos.Controls.Add(btnResetPos);
            btnResetPos.BringToFront();

            AddFieldLabel(cardPos, "时间字号", 18, 46, 72);
            _sldTimeScale = new MonoSlider { Location = new Point(94, 45), Size = new Size(452, 24), Minimum = 60, Maximum = 150, BackColor = UiTheme.BgCard };
            _sldTimeScale.ValueChanged += (s, e) => { if (_updatingUi) return; _lblTimeScaleVal.Text = _sldTimeScale.Value + "%"; ApplyChange(c => c.TimeFontScale = _sldTimeScale.Value / 100f); };
            cardPos.Controls.Add(_sldTimeScale);
            _lblTimeScaleVal = AddValueLabel(cardPos, "100%", 552, 46, 54, true);

            AddFieldLabel(cardPos, "时间位置", 18, 86, 72);
            _sldTimeY = new MonoSlider { Location = new Point(94, 85), Size = new Size(452, 24), Minimum = -80, Maximum = 80, BackColor = UiTheme.BgCard };
            _sldTimeY.ValueChanged += (s, e) => { if (_updatingUi) return; _lblTimeYVal.Text = FormatSignedPx(_sldTimeY.Value); ApplyChange(c => c.TimeOffsetY = _sldTimeY.Value); };
            cardPos.Controls.Add(_sldTimeY);
            _lblTimeYVal = AddValueLabel(cardPos, "0px", 552, 86, 54, false);

            AddFieldLabel(cardPos, "数据字号", 18, 126, 72);
            _sldTempScale = new MonoSlider { Location = new Point(94, 125), Size = new Size(452, 24), Minimum = 60, Maximum = 150, BackColor = UiTheme.BgCard };
            _sldTempScale.ValueChanged += (s, e) => { if (_updatingUi) return; _lblTempScaleVal.Text = _sldTempScale.Value + "%"; ApplyChange(c => c.TempFontScale = _sldTempScale.Value / 100f); };
            cardPos.Controls.Add(_sldTempScale);
            _lblTempScaleVal = AddValueLabel(cardPos, "100%", 552, 126, 54, true);

            AddFieldLabel(cardPos, "数据位置", 18, 166, 72);
            _sldTempY = new MonoSlider { Location = new Point(94, 165), Size = new Size(452, 24), Minimum = -80, Maximum = 80, BackColor = UiTheme.BgCard };
            _sldTempY.ValueChanged += (s, e) => { if (_updatingUi) return; _lblTempYVal.Text = FormatSignedPx(_sldTempY.Value); ApplyChange(c => c.TempOffsetY = _sldTempY.Value); };
            cardPos.Controls.Add(_sldTempY);
            _lblTempYVal = AddValueLabel(cardPos, "0px", 552, 166, 54, false);

            var cardInfo = new RoundedCard { Location = new Point(0, 378), Size = new Size(rw, 112) };
            page.Controls.Add(cardInfo);
            AddCardTitle(cardInfo, "当前表盘说明", 480, FluentIcon.Info);

            _lblDialDesc = new FluentLabel
            {
                Text = DialDescriptions[0],
                Tag = "L:S",
                MultiLine = true,
                Font = new Font("Microsoft YaHei UI", 8.6f),
                ForeColor = UiTheme.TextSecondary,
                BackColor = UiTheme.BgCard,
                Location = new Point(18, 38),
                Size = new Size(588, 36)
            };
            cardInfo.Controls.Add(_lblDialDesc);

            AddHairline(cardInfo, 18, 78, rw - 36);

            cardInfo.Controls.Add(new FluentLabel
            {
                Text = "提示：表盘样式、字号缩放与位置偏移都会随方案一起保存，可在底部方案库一键切换。",
                Tag = "L:D",
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Location = new Point(18, 86),
                Size = new Size(588, 18)
            });
        }

        // -------------------- TAB 2: 背景与音频 (w=624, h=490) --------------------
        private void BuildTab2MediaAudio(Panel page, int rw)
        {
            var cardBg = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 278) };
            page.Controls.Add(cardBg);
            AddCardTitle(cardBg, "动态背景与裁剪控制（JPG / PNG / GIF / MP4）", 540, FluentIcon.Media);

            var btnPickBg = new MonoButton
            {
                Text = "选择图片 / GIF / MP4",
                Icon = FluentIcon.Image,
                ButtonStyle = FluentButtonStyle.Accent,
                Location = new Point(18, 38),
                Size = new Size(172, 28),
                Font = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold),
                BackColor = UiTheme.BgCard
            };
            btnPickBg.Click += (s, e) => ChooseBackground();
            cardBg.Controls.Add(btnPickBg);

            var btnClearBg = new MonoButton { Text = "默认背景", Icon = FluentIcon.Wallpaper, Location = new Point(198, 38), Size = new Size(92, 28), Font = new Font("Microsoft YaHei UI", 8.2f), BackColor = UiTheme.BgCard };
            btnClearBg.Click += (s, e) => { ApplyChange(c => c.BackgroundImage = ""); SyncUiFromConfig(); };
            cardBg.Controls.Add(btnClearBg);

            var btnResetCrop = new MonoButton { Text = "重置裁剪", Icon = FluentIcon.Reset, Location = new Point(298, 38), Size = new Size(92, 28), Font = new Font("Microsoft YaHei UI", 8.2f), BackColor = UiTheme.BgCard };
            btnResetCrop.Click += (s, e) => { ApplyChange(c => { c.BgZoom = 1f; c.BgOffsetX = 0f; c.BgOffsetY = 0f; }); SyncUiFromConfig(); };
            cardBg.Controls.Add(btnResetCrop);

            _lblBgFile = new FluentLabel
            {
                Text = "默认碳黑背景",
                Tag = "L:D",
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Font = new Font("Microsoft YaHei UI", 8.2f),
                Location = new Point(398, 41),
                Size = new Size(208, 22),
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true
            };
            cardBg.Controls.Add(_lblBgFile);

            AddFieldLabel(cardBg, "压暗", 18, 76, 72);
            _sldBgDim = new MonoSlider { Location = new Point(94, 75), Size = new Size(452, 24), Minimum = 0, Maximum = 90, BackColor = UiTheme.BgCard };
            _sldBgDim.ValueChanged += (s, e) => { if (_updatingUi) return; _lblBgDimVal.Text = _sldBgDim.Value + "%"; ApplyChange(c => c.BackgroundDim = _sldBgDim.Value / 100f); };
            cardBg.Controls.Add(_sldBgDim);
            _lblBgDimVal = AddValueLabel(cardBg, "40%", 552, 76, 54, false);

            AddFieldLabel(cardBg, "缩放", 18, 108, 72);
            _sldBgZoom = new MonoSlider { Location = new Point(94, 107), Size = new Size(452, 24), Minimum = 100, Maximum = 250, BackColor = UiTheme.BgCard };
            _sldBgZoom.ValueChanged += (s, e) => { if (_updatingUi) return; _lblBgZoomVal.Text = _sldBgZoom.Value + "%"; ApplyChange(c => c.BgZoom = _sldBgZoom.Value / 100f); };
            cardBg.Controls.Add(_sldBgZoom);
            _lblBgZoomVal = AddValueLabel(cardBg, "100%", 552, 108, 54, true);

            AddFieldLabel(cardBg, "偏移 X", 18, 140, 48);
            _sldBgOffX = new MonoSlider { Location = new Point(70, 139), Size = new Size(186, 24), Minimum = -100, Maximum = 100, BackColor = UiTheme.BgCard };
            _sldBgOffX.ValueChanged += (s, e) => { if (_updatingUi) return; _lblBgOffXVal.Text = _sldBgOffX.Value + "%"; ApplyChange(c => c.BgOffsetX = _sldBgOffX.Value / 100f); };
            cardBg.Controls.Add(_sldBgOffX);
            _lblBgOffXVal = AddValueLabel(cardBg, "0%", 260, 140, 44, false);

            _lblBgOffY = AddFieldLabel(cardBg, "偏移 Y", 320, 140, 48);
            _sldBgOffY = new MonoSlider { Location = new Point(372, 139), Size = new Size(186, 24), Minimum = -100, Maximum = 100, BackColor = UiTheme.BgCard };
            _sldBgOffY.ValueChanged += (s, e) => { if (_updatingUi) return; _lblBgOffYVal.Text = _sldBgOffY.Value + "%"; ApplyChange(c => c.BgOffsetY = _sldBgOffY.Value / 100f); };
            cardBg.Controls.Add(_sldBgOffY);
            _lblBgOffYVal = AddValueLabel(cardBg, "0%", 562, 140, 44, false);

            AddHairline(cardBg, 18, 172, rw - 36);

            AddFieldLabel(cardBg, "倍速", 18, 186, 72);
            _segMediaSpeed = new MonoSegmented { Location = new Point(94, 183), Size = new Size(512, 28), Items = new[] { "0.5x 慢放", "1.0x 原速", "1.5x 加速", "2.0x 极速" }, BackColor = UiTheme.BgCard };
            _segMediaSpeed.SelectedIndexChanged += (s, e) => { if (_updatingUi) return; float[] spds = { 0.5f, 1.0f, 1.5f, 2.0f }; ApplyChange(c => c.MediaSpeed = spds[_segMediaSpeed.SelectedIndex]); };
            cardBg.Controls.Add(_segMediaSpeed);

            AddFieldLabel(cardBg, "帧率", 18, 222, 72);
            _segVideoFps = new MonoSegmented { Location = new Point(94, 219), Size = new Size(512, 28), Items = new[] { "10 FPS 省电", "18 FPS 标准", "24 FPS 推荐", "30 FPS 丝滑" }, BackColor = UiTheme.BgCard };
            _segVideoFps.SelectedIndexChanged += (s, e) => { if (_updatingUi) return; int[] fps = { 10, 18, 24, 30 }; ApplyChange(c => c.VideoFps = fps[_segVideoFps.SelectedIndex]); };
            cardBg.Controls.Add(_segVideoFps);

            cardBg.Controls.Add(new FluentLabel
            {
                Text = "小技巧：直接在左侧圆形预览图上滚轮缩放、左键拖拽即可实时调整背景裁剪位置。",
                Tag = "L:D",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Location = new Point(18, 254),
                Size = new Size(588, 18)
            });

            var cardAudio = new RoundedCard { Location = new Point(0, 288), Size = new Size(rw, 202) };
            page.Controls.Add(cardAudio);
            AddCardTitle(cardAudio, "实时音频频谱与律动（WASAPI 系统音频捕获）", 540, FluentIcon.Audio);

            _togSpectrum = CreateToggle(cardAudio, "开启实时音频频谱 / 律动效果", 18, 40, 320, v => ApplyChange(c => c.AudioSpectrumEnabled = v));
            _chipSpectrum = CreateChip(cardAudio, "频谱颜色", 465, 39, () => PickColor(c => c.SpectrumColor, (c, h) => c.SpectrumColor = h), 141);

            AddFieldLabel(cardAudio, "样式", 18, 78, 72);
            _segSpecStyle = new MonoSegmented { Location = new Point(94, 75), Size = new Size(512, 28), Items = new[] { "外圈放射频谱", "底部跳动柱状", "低音光环律动" }, BackColor = UiTheme.BgCard };
            _segSpecStyle.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.SpectrumStyle = _segSpecStyle.SelectedIndex); };
            cardAudio.Controls.Add(_segSpecStyle);

            AddFieldLabel(cardAudio, "灵敏度", 18, 116, 72);
            _sldSpecSens = new MonoSlider { Location = new Point(94, 115), Size = new Size(452, 24), Minimum = 40, Maximum = 250, BackColor = UiTheme.BgCard };
            _sldSpecSens.ValueChanged += (s, e) => { if (_updatingUi) return; _lblSpecSensVal.Text = _sldSpecSens.Value + "%"; ApplyChange(c => c.SpectrumSensitivity = _sldSpecSens.Value / 100f); };
            cardAudio.Controls.Add(_sldSpecSens);
            _lblSpecSensVal = AddValueLabel(cardAudio, "120%", 552, 116, 54, true);

            AddHairline(cardAudio, 18, 150, rw - 36);

            _lblAudioStatus = new FluentLabel
            {
                Text = "频谱关闭时自动暂停 WASAPI 捕获，零后台占用；支持音箱/耳机切换自动重连。",
                Tag = "L:D",
                MultiLine = true,
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Location = new Point(18, 160),
                Size = new Size(588, 32)
            };
            cardAudio.Controls.Add(_lblAudioStatus);
        }

        // -------------------- TAB 3: 音乐与联动 (w=624, h=490) --------------------
        private void BuildTab3MusicAuto(Panel page, int rw)
        {
            var cardMusic = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 186) };
            page.Controls.Add(cardMusic);
            AddCardTitle(cardMusic, "音乐播放联动（黑胶唱片 / 专辑封面 · SMTC）", 540, FluentIcon.Music);

            _togMusicAuto = CreateToggle(cardMusic, "播放音乐自动切换黑胶模式", 18, 34, 280, v => ApplyChange(c => c.MusicAutoSwitch = v));
            _togMusicOnlyAudio = CreateToggle(cardMusic, "排除本地视频播放器", 316, 34, 280, v => ApplyChange(c => c.MusicOnlyAudioApps = v));
            _togMusicSpin = CreateToggle(cardMusic, "黑胶平滑旋转", 18, 60, 186, v => ApplyChange(c => c.MusicSpinVinyl = v));
            _togMusicProgress = CreateToggle(cardMusic, "外圈进度弧线", 216, 60, 186, v => ApplyChange(c => c.MusicShowProgress = v));
            _togMusicAmbient = CreateToggle(cardMusic, "封面自动取色", 414, 60, 192, v => ApplyChange(c => c.MusicAmbientColor = v));

            AddFieldLabel(cardMusic, "风格", 18, 90, 72);
            _segMusicStyle = new MonoSegmented { Location = new Point(94, 87), Size = new Size(512, 28), Items = new[] { "经典旋转黑胶", "模糊封面卡片", "专辑图铺满" }, BackColor = UiTheme.BgCard };
            _segMusicStyle.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.MusicStyle = _segMusicStyle.SelectedIndex); };
            cardMusic.Controls.Add(_segMusicStyle);

            AddFieldLabel(cardMusic, "暂停回切", 18, 123, 72);
            _segMusicGrace = new MonoSegmented { Location = new Point(94, 120), Size = new Size(512, 28), Items = new[] { "2 秒", "3 秒 推荐", "5 秒", "10 秒" }, BackColor = UiTheme.BgCard };
            _segMusicGrace.SelectedIndexChanged += (s, e) => { if (_updatingUi) return; int[] secs = { 2, 3, 5, 10 }; ApplyChange(c => c.MusicPauseGraceSec = secs[_segMusicGrace.SelectedIndex]); };
            cardMusic.Controls.Add(_segMusicGrace);

            var musicStatusPill = new RoundedCard
            {
                Location = new Point(18, 154),
                Size = new Size(588, 24),
                UseSubtleSurface = true,
                Radius = UiTheme.RadiusControl
            };
            cardMusic.Controls.Add(musicStatusPill);

            _lblMusicLive = new FluentLabel
            {
                Text = "等待音乐播放（网易云 / QQ音乐 / Spotify / 酷狗 / Apple Music）",
                Tag = "L:S",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = UiTheme.TextSecondary,
                BackColor = UiTheme.BgSubtle,
                Location = new Point(10, 2),
                Size = new Size(568, 20),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            musicStatusPill.Controls.Add(_lblMusicLive);

            var cardAuto = new RoundedCard { Location = new Point(0, 196), Size = new Size(rw, 294) };
            page.Controls.Add(cardAuto);
            AddCardTitle(cardAuto, "显示优先级、零接触游戏联动与夜间调光", 540, FluentIcon.Sparkle);

            AddFieldLabel(cardAuto, "优先级", 18, 37, 72);
            _priorityBar = new MonoPriorityBar { Location = new Point(94, 34), Size = new Size(512, 28), BackColor = UiTheme.BgCard };
            _priorityBar.OrderChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.DisplayPriority = _priorityBar.OrderCsv); };
            cardAuto.Controls.Add(_priorityBar);

            AddFieldLabel(cardAuto, "息屏锁屏", 18, 70, 72);
            _segLockAction = new MonoSegmented { Location = new Point(94, 67), Size = new Size(310, 28), Items = new[] { "无动作", "自动黑屏", "切方案" }, BackColor = UiTheme.BgCard };
            _segLockAction.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.LockDisplayAction = _segLockAction.SelectedIndex); };
            cardAuto.Controls.Add(_segLockAction);

            _ddLockPreset = new MonoDropdown { Location = new Point(414, 67), Size = new Size(192, 28), BackColor = UiTheme.BgCard };
            _ddLockPreset.SelectedChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.LockPresetName = _ddLockPreset.SelectedItem); };
            cardAuto.Controls.Add(_ddLockPreset);

            _togFsAuto = CreateToggle(cardAuto, "游戏 / 应用全屏自动切换方案", 18, 101, 320, v => ApplyChange(c => c.FullscreenAutoSwitch = v));
            _ddFsPreset = new MonoDropdown { Location = new Point(350, 100), Size = new Size(256, 28), BackColor = UiTheme.BgCard };
            _ddFsPreset.SelectedChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.FullscreenPresetName = _ddFsPreset.SelectedItem); };
            cardAuto.Controls.Add(_ddFsPreset);

            _togGameBlur = CreateToggle(cardAuto, "零接触监控游戏进程显示模糊封面背景（不注入 / 不跨进程）", 18, 132, 588, v => ApplyChange(c => c.GameBlurBackdrop = v));

            AddFieldLabel(cardAuto, "背景明暗", 18, 161, 72);
            _sldGameBgBright = new MonoSlider { Location = new Point(94, 160), Size = new Size(452, 24), Minimum = 20, Maximum = 100, BackColor = UiTheme.BgCard };
            _sldGameBgBright.ValueChanged += (s, e) => { if (_updatingUi) return; _lblGameBgBrightVal.Text = _sldGameBgBright.Value + "%"; ApplyChange(c => c.GameBgBrightness = _sldGameBgBright.Value); };
            cardAuto.Controls.Add(_sldGameBgBright);
            _lblGameBgBrightVal = AddValueLabel(cardAuto, "75%", 552, 161, 54, true);

            AddHairline(cardAuto, 18, 188, rw - 36);

            _togNightDim = CreateToggle(cardAuto, "定时 / 夜间自动降亮度", 18, 197, 240, v => ApplyChange(c => c.NightDimEnabled = v));

            string[] hours = new string[24];
            for (int h = 0; h < 24; h++) hours[h] = h.ToString("00") + ":00";

            _ddNightStart = new MonoDropdown { Location = new Point(350, 196), Size = new Size(110, 28), BackColor = UiTheme.BgCard };
            _ddNightStart.SetItems(hours);
            _ddNightStart.SelectedChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int h; string sel = _ddNightStart.SelectedItem ?? "";
                if (sel.Length >= 2 && int.TryParse(sel.Substring(0, 2), out h)) ApplyChange(c => c.NightStartHour = h);
            };
            cardAuto.Controls.Add(_ddNightStart);

            _lblNightTo = new FluentLabel
            {
                Text = "至",
                Tag = "L:D",
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgCard,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(464, 199),
                Size = new Size(28, 22),
                TextAlign = ContentAlignment.MiddleCenter
            };
            cardAuto.Controls.Add(_lblNightTo);

            _ddNightEnd = new MonoDropdown { Location = new Point(496, 196), Size = new Size(110, 28), BackColor = UiTheme.BgCard };
            _ddNightEnd.SetItems(hours);
            _ddNightEnd.SelectedChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int h; string sel = _ddNightEnd.SelectedItem ?? "";
                if (sel.Length >= 2 && int.TryParse(sel.Substring(0, 2), out h)) ApplyChange(c => c.NightEndHour = h);
            };
            cardAuto.Controls.Add(_ddNightEnd);

            AddFieldLabel(cardAuto, "夜间亮度", 18, 230, 72);
            _sldNightBright = new MonoSlider { Location = new Point(94, 229), Size = new Size(452, 24), Minimum = 0, Maximum = 100, BackColor = UiTheme.BgCard };
            _sldNightBright.ValueChanged += (s, e) => { if (_updatingUi) return; _lblNightBrightVal.Text = _sldNightBright.Value + "%"; ApplyChange(c => c.NightBrightness = _sldNightBright.Value); };
            cardAuto.Controls.Add(_sldNightBright);
            _lblNightBrightVal = AddValueLabel(cardAuto, "25%", 552, 230, 54, true);

            var autoStatusPill = new RoundedCard
            {
                Location = new Point(18, 260),
                Size = new Size(588, 24),
                UseSubtleSurface = true,
                Radius = UiTheme.RadiusControl
            };
            cardAuto.Controls.Add(autoStatusPill);

            _lblAutoStatus = new FluentLabel
            {
                Text = "左右拖动「音乐背景 / 游戏背景」调整优先级（默认背景固定最底层）",
                Tag = "L:D",
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = UiTheme.TextDim,
                BackColor = UiTheme.BgSubtle,
                Location = new Point(10, 2),
                Size = new Size(568, 20),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            autoStatusPill.Controls.Add(_lblAutoStatus);
        }

        // ==================== LIVE WINUI 3 THEME & DWM MATERIAL SWITCHING ====================
        private void OnSystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color)
                ScheduleThemeSync();
        }

        private void OnWinRtColorValuesChanged(UISettings sender, object args)
        {
            ScheduleThemeSync();
        }

        private void ScheduleThemeSync()
        {
            if (_disposing || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_disposing || IsDisposed) return;
                    if (_themeSyncTimer != null) { _themeSyncTimer.Stop(); _themeSyncTimer.Start(); }
                    else ApplyUiThemeAndBackdrop();
                }));
            }
            catch { }
        }

        public void ApplyUiThemeAndBackdrop()
        {
            bool lockRedraw = IsHandleCreated && Visible;
            if (lockRedraw) SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                GlassRenderer.InvalidateTheme();
                UiTheme.ApplyPalette(_config.UiThemeMode, _config.UiBackdropType);
                if (IsHandleCreated)
                    UiTheme.ApplyWin11Backdrop(Handle, -1, -1, -1, -1);
                RefreshAppIcons();

                ForeColor = UiTheme.TextPrimary;
                if (_contentHost != null)
                {
                    _contentHost.BackColor = UiTheme.BgContent;
                    ApplyThemeToTree(_contentHost);
                }
                if (_trayMenu != null)
                {
                    _trayMenu.BackColor = UiTheme.BgFlyout;
                    _trayMenu.ForeColor = UiTheme.TextPrimary;
                }
            }
            finally
            {
                if (lockRedraw)
                {
                    SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                }
                else
                {
                    Invalidate(true);
                }
            }
        }

        private static void ApplyThemeToTree(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                var card = c as RoundedCard;
                if (card != null)
                {
                    card.BackColor = card.CurrentFill;
                    ApplyThemeToTree(card);
                    card.Invalidate();
                    continue;
                }

                string tag = c.Tag as string;
                if (tag == "H")
                {
                    c.Invalidate();
                    continue;
                }

                if (c is Panel)
                {
                    c.BackColor = parent.BackColor;
                    ApplyThemeToTree(c);
                    c.Invalidate();
                    continue;
                }

                var lbl = c as FluentLabel;
                if (lbl != null)
                {
                    lbl.BackColor = parent.BackColor;
                    if (tag == "L:P") lbl.ForeColor = UiTheme.TextPrimary;
                    else if (tag == "L:S") lbl.ForeColor = UiTheme.TextSecondary;
                    else if (tag == "L:D") lbl.ForeColor = UiTheme.TextDim;
                    lbl.Invalidate();
                    continue;
                }

                var dd = c as MonoDropdown;
                if (dd != null)
                {
                    dd.BackColor = parent.BackColor;
                    dd.SyncMenuTheme();
                    dd.Invalidate();
                    continue;
                }

                c.BackColor = parent.BackColor;
                c.Invalidate();
            }
        }

        // ==================== PRESET MANAGEMENT ====================
        private void RefreshPresetList()
        {
            string[] names = PresetManager.ListPresets(_appDir);
            var tiles = new List<PresetTileItem>();
            foreach (string n in names)
                tiles.Add(new PresetTileItem { Name = n, Thumb = PresetManager.LoadOrCreateThumbnail(_appDir, n) });
            _presetGallery.SetItems(tiles, _config.ActivePreset);
            if (_ddLockPreset != null) _ddLockPreset.SetItems(names);
            if (_ddFsPreset != null) _ddFsPreset.SetItems(names);
            RebuildTrayPresets();
        }

        private void RebuildTrayPresets()
        {
            if (_trayPresetMenu == null) return;
            for (int i = _trayPresetMenu.DropDownItems.Count - 1; i >= 0; i--)
                _trayPresetMenu.DropDownItems[i].Dispose();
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
                        var sample = _lastData;
                        if (!sample.CpuTemp.HasValue) sample.CpuTemp = 54;
                        if (!sample.GpuTemp.HasValue) sample.GpuTemp = 46;
                        using (var snap = _renderer.RenderBitmap(DateTime.Now, sample, null, null, 0f, false))
                            PresetManager.SavePreset(_appDir, clean, _config, snap);
                        _config.Save(_configPath);
                        _overridePresetName = "";
                        _overridePresetCfg = null;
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
                lock (_lock)
                {
                    if (target.Equals(_config.ActivePreset, StringComparison.OrdinalIgnoreCase))
                    {
                        string[] rem = PresetManager.ListPresets(_appDir);
                        _config.ActivePreset = rem.Length > 0 ? rem[0] : "";
                    }
                    if (target.Equals(_config.LockPresetName, StringComparison.OrdinalIgnoreCase)) _config.LockPresetName = "";
                    if (target.Equals(_config.FullscreenPresetName, StringComparison.OrdinalIgnoreCase)) _config.FullscreenPresetName = "";
                    _overridePresetName = "";
                    _overridePresetCfg = null;
                    _config.Save(_configPath);
                    _configDirty = false;
                }
                RefreshPresetList();
                SyncUiFromConfig();
            }
        }

        // ==================== CONTROL HELPERS ====================
        private static void AddCardTitle(Control parent, string title, int width = 440, FluentIcon icon = FluentIcon.None)
        {
            parent.Controls.Add(new FluentSectionHeader
            {
                Text = title,
                Icon = icon,
                BackColor = parent.BackColor,
                Location = new Point(18, 10),
                Size = new Size(width, 22)
            });
        }

        private static FluentLabel AddFieldLabel(Control parent, string text, int x, int y, int width = 72)
        {
            var lbl = new FluentLabel
            {
                Text = text,
                Tag = "L:S",
                Font = new Font("Microsoft YaHei UI", 8.6f),
                ForeColor = UiTheme.TextSecondary,
                BackColor = parent.BackColor,
                Location = new Point(x, y),
                Size = new Size(width, 22),
                TextAlign = ContentAlignment.MiddleLeft
            };
            parent.Controls.Add(lbl);
            return lbl;
        }

        private static FluentLabel AddValueLabel(Control parent, string text, int x, int y, int w, bool primary)
        {
            var lbl = new FluentLabel
            {
                Text = text,
                Tag = primary ? "L:P" : "L:S",
                ForeColor = primary ? UiTheme.TextPrimary : UiTheme.TextSecondary,
                BackColor = parent.BackColor,
                Font = new Font("Bahnschrift", 10f, FontStyle.Bold),
                Location = new Point(x, y),
                Size = new Size(w, 22),
                TextAlign = ContentAlignment.MiddleRight
            };
            parent.Controls.Add(lbl);
            return lbl;
        }

        private static void AddHairline(Control parent, int x, int y, int w)
        {
            parent.Controls.Add(new FluentHairline { Tag = "H", Location = new Point(x, y), Size = new Size(w, 1), BackColor = UiTheme.BgCard });
        }

        private MonoToggle CreateToggle(Control parent, string text, int x, int y, int w, Action<bool> onChanged)
        {
            var t = new MonoToggle { Text = text, Location = new Point(x, y), Size = new Size(w, 26), BackColor = parent.BackColor };
            t.CheckedChanged += (s, e) => { if (!_updatingUi) onChanged(t.Checked); };
            parent.Controls.Add(t);
            return t;
        }

        private static ColorChip CreateChip(Control parent, string text, int x, int y, Action onClick, int width = 141)
        {
            var chip = new ColorChip { Text = text, Location = new Point(x, y), Size = new Size(width, 28), BackColor = parent.BackColor };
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
                if (_lblActivePresetBadge != null)
                    _lblActivePresetBadge.Text = string.IsNullOrEmpty(_config.ActivePreset) ? "" : ("当前方案: " + _config.ActivePreset);

                _segUiTheme.SelectedIndex = Math.Max(0, Math.Min(2, _config.UiThemeMode));
                _segUiBackdrop.SelectedIndex = _config.UiBackdropType == UiTheme.BackdropMica ? 1 : (_config.UiBackdropType == UiTheme.BackdropMicaAlt ? 2 : 0);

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
                _togAntiBurnIn.Checked = _config.AntiBurnIn;
                _ddFont.SelectedItem = _config.FontFamily;

                _chipTime.SwatchColor = AppConfig.ParseColor(_config.TimeColor, Color.White);
                _chipDate.SwatchColor = AppConfig.ParseColor(_config.DateColor, Color.FromArgb(156, 163, 175));
                _chipCpu.SwatchColor = AppConfig.ParseColor(_config.CpuLabelColor, Color.FromArgb(229, 231, 235));
                _chipGpu.SwatchColor = AppConfig.ParseColor(_config.GpuLabelColor, Color.FromArgb(212, 212, 216));
                _chipTime.Invalidate(); _chipDate.Invalidate(); _chipCpu.Invalidate(); _chipGpu.Invalidate();

                // Tab 1
                for (int i = 0; i < _dialBtns.Length; i++)
                {
                    _dialBtns[i].Selected = (_config.DialLayout == i);
                    _dialBtns[i].Invalidate();
                }
                _lblDialDesc.Text = DialDescriptions[Math.Max(0, Math.Min(DialDescriptions.Length - 1, _config.DialLayout))];

                int ts = (int)Math.Round(_config.TimeFontScale * 100);
                _sldTimeScale.Value = ts; _lblTimeScaleVal.Text = ts + "%";
                _sldTimeY.Value = _config.TimeOffsetY; _lblTimeYVal.Text = FormatSignedPx(_config.TimeOffsetY);
                int vs = (int)Math.Round(_config.TempFontScale * 100);
                _sldTempScale.Value = vs; _lblTempScaleVal.Text = vs + "%";
                _sldTempY.Value = _config.TempOffsetY; _lblTempYVal.Text = FormatSignedPx(_config.TempOffsetY);

                // Tab 2
                if (string.IsNullOrEmpty(_config.BackgroundImage))
                    _lblBgFile.Text = "默认碳黑背景";
                else
                    _lblBgFile.Text = (VideoBackgroundPlayer.IsVideoFile(_config.BackgroundImage) ? "视频: " : "图片: ") + Path.GetFileName(_config.BackgroundImage);

                int dimPct = Math.Max(0, Math.Min(90, (int)Math.Round(_config.BackgroundDim * 100)));
                _sldBgDim.Value = dimPct; _lblBgDimVal.Text = dimPct + "%";

                int zm = Math.Max(100, Math.Min(250, (int)Math.Round(_config.BgZoom * 100)));
                _sldBgZoom.Value = zm; _lblBgZoomVal.Text = zm + "%";

                int ox = Math.Max(-100, Math.Min(100, (int)Math.Round(_config.BgOffsetX * 100)));
                int oy = Math.Max(-100, Math.Min(100, (int)Math.Round(_config.BgOffsetY * 100)));
                _sldBgOffX.Value = ox; _lblBgOffXVal.Text = ox + "%";
                _sldBgOffY.Value = oy; _lblBgOffYVal.Text = oy + "%";

                if (_config.MediaSpeed <= 0.7f) _segMediaSpeed.SelectedIndex = 0;
                else if (_config.MediaSpeed <= 1.25f) _segMediaSpeed.SelectedIndex = 1;
                else if (_config.MediaSpeed <= 1.75f) _segMediaSpeed.SelectedIndex = 2;
                else _segMediaSpeed.SelectedIndex = 3;

                if (_config.VideoFps <= 14) _segVideoFps.SelectedIndex = 0;
                else if (_config.VideoFps <= 21) _segVideoFps.SelectedIndex = 1;
                else if (_config.VideoFps <= 27) _segVideoFps.SelectedIndex = 2;
                else _segVideoFps.SelectedIndex = 3;

                _togSpectrum.Checked = _config.AudioSpectrumEnabled;
                _segSpecStyle.SelectedIndex = _config.SpectrumStyle;
                int sens = Math.Max(40, Math.Min(250, (int)Math.Round(_config.SpectrumSensitivity * 100)));
                _sldSpecSens.Value = sens; _lblSpecSensVal.Text = sens + "%";
                _chipSpectrum.SwatchColor = AppConfig.ParseColor(_config.SpectrumColor, Color.White);
                _chipSpectrum.Invalidate();

                // Tab 3
                _togMusicAuto.Checked = _config.MusicAutoSwitch;
                _togMusicOnlyAudio.Checked = _config.MusicOnlyAudioApps;
                _togMusicSpin.Checked = _config.MusicSpinVinyl;
                _togMusicProgress.Checked = _config.MusicShowProgress;
                _togMusicAmbient.Checked = _config.MusicAmbientColor;
                _segMusicStyle.SelectedIndex = _config.MusicStyle;

                if (_config.MusicPauseGraceSec <= 2) _segMusicGrace.SelectedIndex = 0;
                else if (_config.MusicPauseGraceSec <= 4) _segMusicGrace.SelectedIndex = 1;
                else if (_config.MusicPauseGraceSec <= 7) _segMusicGrace.SelectedIndex = 2;
                else _segMusicGrace.SelectedIndex = 3;

                _priorityBar.OrderCsv = _config.DisplayPriority;
                _segLockAction.SelectedIndex = _config.LockDisplayAction;
                _ddLockPreset.SelectedItem = _config.LockPresetName;
                _togFsAuto.Checked = _config.FullscreenAutoSwitch;
                _ddFsPreset.SelectedItem = _config.FullscreenPresetName;
                _togGameBlur.Checked = _config.GameBlurBackdrop;
                _sldGameBgBright.Value = _config.GameBgBrightness;
                _lblGameBgBrightVal.Text = _config.GameBgBrightness + "%";
                _togNightDim.Checked = _config.NightDimEnabled;
                _ddNightStart.SelectedItem = _config.NightStartHour.ToString("00") + ":00";
                _ddNightEnd.SelectedItem = _config.NightEndHour.ToString("00") + ":00";
                _sldNightBright.Value = _config.NightBrightness;
                _lblNightBrightVal.Text = _config.NightBrightness + "%";

                UpdateScreenButtonVisual();
            }
            finally { _updatingUi = false; }
        }

        private void UpdateScreenButtonVisual()
        {
            Invalidate(BtnScreenRect);
            if (_trayScreenItem != null) _trayScreenItem.Checked = _config.ScreenOn;
        }

        private void ApplyChange(Action<AppConfig> mutator)
        {
            lock (_lock)
            {
                bool prevMonitor = _config.FullscreenAutoSwitch || _config.GameBlurBackdrop;
                mutator(_config);
                bool curMonitor = _config.FullscreenAutoSwitch || _config.GameBlurBackdrop;
                if (!curMonitor && prevMonitor)
                {
                    _automation.IsFullscreenActive = false;
                    _automation.ClearGameState();
                    _gameBackdrop.Clear();
                }
                else if (curMonitor && !prevMonitor)
                {
                    Interlocked.Exchange(ref _lastFsPollMs, -100000);
                }
                _configRev++;
                _lastFrameKey = "";
                _configDirty = true;
                _renderer.UpdateConfig(_config);
                if (_audioSpectrum != null)
                    _audioSpectrum.Configure(_config.AudioSpectrumEnabled && _config.ScreenOn, _config.SpectrumSensitivity);
                if (_mediaMonitor != null)
                    _mediaMonitor.SetOnlyAudioApps(_config.MusicOnlyAudioApps);
            }
            if (_saveTimer != null) { _saveTimer.Stop(); _saveTimer.Start(); }
            else FlushConfigSave();

            UpdateScreenButtonVisual();
            if (!_previewOnly) TriggerFramePush();
        }

        private void FlushConfigSave()
        {
            if (_saveTimer != null) _saveTimer.Stop();
            if (!_configDirty) return;
            lock (_lock)
            {
                if (_configDirty)
                {
                    try { _config.Save(_configPath); } catch { }
                    _configDirty = false;
                }
            }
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
                    ApplyChange(c => { c.BackgroundImage = dlg.FileName; c.BgZoom = 1.0f; c.BgOffsetX = 0f; c.BgOffsetY = 0f; });
                    SyncUiFromConfig();
                }
            }
        }

        // ==================== DISPLAY WORKER & USB ENGINE ====================
        private AppConfig ResolveEffectiveConfigLocked(DateTime now, DateTime utcNow, out bool effScreenOn, out int effBrightness, out bool forceMusic, out Bitmap activeGameBg, out string autoNote)
        {
            AppConfig eff = _config;
            effScreenOn = _config.ScreenOn;
            effBrightness = _config.Brightness;
            forceMusic = false;
            activeGameBg = null;
            autoNote = "";

            bool lockedOrOff = _automation.IsSessionLocked || _automation.IsDisplayOff;
            if (lockedOrOff)
            {
                if (_config.LockDisplayAction == 1)
                {
                    effScreenOn = false;
                    autoNote = _automation.IsSessionLocked ? "锁屏自动黑屏中" : "息屏自动黑屏中";
                }
                else if (_config.LockDisplayAction == 2 && !string.IsNullOrEmpty(_config.LockPresetName))
                {
                    var p = GetCachedOverridePreset(_config.LockPresetName);
                    if (p != null) { eff = p; effBrightness = p.Brightness; autoNote = "锁屏切换方案: " + _config.LockPresetName; }
                }
            }
            else if (_config.FullscreenAutoSwitch && (_automation.IsFullscreenActive || _automation.IsGameRunning) && !string.IsNullOrEmpty(_config.FullscreenPresetName))
            {
                var p = GetCachedOverridePreset(_config.FullscreenPresetName);
                if (p != null)
                {
                    eff = p; effBrightness = p.Brightness;
                    string srcApp = _automation.IsGameRunning ? _automation.ActiveGameName : _automation.FullscreenAppName;
                    autoNote = "游戏/全屏联动 (" + (string.IsNullOrEmpty(srcApp) ? "全屏" : srcApp) + ") -> " + _config.FullscreenPresetName;
                }
            }

            if (effScreenOn && _config.NightDimEnabled && AutomationEngine.IsNightPeriod(now, _config.NightStartHour, _config.NightEndHour))
            {
                if (effBrightness > _config.NightBrightness)
                {
                    effBrightness = _config.NightBrightness;
                    autoNote = string.IsNullOrEmpty(autoNote)
                        ? ("夜间自动降亮度 -> " + effBrightness + "%")
                        : (autoNote + " · 夜间 " + effBrightness + "%");
                }
            }

            bool musicAvailable = effScreenOn && _mediaMonitor != null &&
                                  _mediaMonitor.ShouldDisplayMusicMode(_config.MusicAutoSwitch, _config.MusicPauseGraceSec, utcNow);
            bool gameAvailable = effScreenOn && _config.GameBlurBackdrop && _automation.IsGameRunning;
            if (!gameAvailable) _gameBackdrop.Clear();

            if (effScreenOn && eff.DialLayout != 5)
            {
                string[] order = AppConfig.NormalizePriority(_config.DisplayPriority);
                for (int i = 0; i < order.Length; i++)
                {
                    string layer = order[i];
                    if (layer == "music")
                    {
                        if (musicAvailable)
                        {
                            forceMusic = true;
                            if (string.IsNullOrEmpty(autoNote)) autoNote = "音乐模式生效中（按优先级）";
                            break;
                        }
                    }
                    else if (layer == "game")
                    {
                        if (gameAvailable)
                        {
                            Bitmap bg = _gameBackdrop.GetOrBuildForGame(_automation.ActiveGameName, _config.GameBgBrightness);
                            if (bg != null)
                            {
                                activeGameBg = bg;
                                if (string.IsNullOrEmpty(autoNote))
                                    autoNote = "零接触游戏联动 (" + (_automation.ActiveGameName ?? "游戏") + " · 亮度 " + _config.GameBgBrightness + "%)";
                                break;
                            }
                        }
                    }
                    else break;
                }
            }

            return eff;
        }

        private AppConfig GetCachedOverridePreset(string presetName)
        {
            if (_overridePresetCfg != null && _overridePresetName.Equals(presetName, StringComparison.OrdinalIgnoreCase))
                return _overridePresetCfg;
            var loaded = PresetManager.LoadPreset(_appDir, presetName);
            _overridePresetName = presetName;
            _overridePresetCfg = loaded;
            return loaded;
        }

        private int EffectiveIntervalMs(AppConfig eff, bool forceMusic, bool musicPlaying, bool inTransition)
        {
            if (inTransition) return 33;
            if (eff.AudioSpectrumEnabled && _audioSpectrum != null && (_audioSpectrum.IsActive || _audioSpectrum.HasVisibleEnergy)) return 36;
            if ((forceMusic || eff.DialLayout == 5) && eff.MusicStyle == 0 && eff.MusicSpinVinyl && musicPlaying) return 36;
            if (_renderer.IsVideo) return Math.Max(32, 1000 / Math.Max(10, Math.Min(30, eff.VideoFps)));
            if (_renderer.IsAnimatedMedia) return Math.Max(34, (int)(75f / Math.Max(0.5f, eff.MediaSpeed)));
            if (forceMusic || eff.DialLayout == 5) return 250;
            return eff.RefreshMs;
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
                try { waitMs = PushOneFrame(); }
                catch (Exception ex) { if (!_disposing) WriteDiagLog("Worker Error: " + ex.Message); }

                if (_disposing) break;
                if (waitMs < 28) waitMs = 28;
                if (waitMs > 1000) waitMs = 1000;
                try { _wakeEvent.WaitOne(waitMs); } catch { break; }
            }
        }

        private int PushOneFrame()
        {
            if (_previewOnly || _disposing) return 500;
            bool wantPreview = _uiVisible;

            Bitmap uiPreviewBmp = null;
            bool connected = false, sendOk = false, didSkip = false;
            string usbErr = "";
            SensorData data = default(SensorData);
            MediaSnapshot mediaSnap = null;
            bool effScreenOn = true;
            int effBrightness = 99;
            string autoNote = "";
            int nextWaitMs = 500;

            try
            {
                DateTime now = DateTime.Now;
                DateTime utcNow = DateTime.UtcNow;
                long monoMs = _monoClock.ElapsedMilliseconds;

                if (monoMs - Interlocked.Read(ref _lastFsPollMs) >= 900)
                {
                    Interlocked.Exchange(ref _lastFsPollMs, monoMs);
                    bool monitorFsOrGame;
                    lock (_lock) { monitorFsOrGame = _config.FullscreenAutoSwitch || _config.GameBlurBackdrop; }
                    if (monitorFsOrGame)
                        _automation.PollFullscreen(true);
                    else { _automation.IsFullscreenActive = false; _automation.ClearGameState(); }
                }

                mediaSnap = _mediaMonitor != null ? _mediaMonitor.GetSnapshot() : null;
                bool musicPlaying = mediaSnap != null && mediaSnap.IsPlaying;

                lock (_lock)
                {
                    if (_disposing) return 500;

                    if (_automation.ResumeReconnectPending)
                    {
                        _automation.ResumeReconnectPending = false;
                        _usb.Disconnect();
                        Interlocked.Exchange(ref _lastUsbConnectAttemptMs, -100000);
                        _lastFrameKey = "";
                        WriteDiagLog("System resumed from sleep: refreshing USB connection");
                    }

                    if (_sensors != null && (!_sensors.HwInfoReady || !_sensors.NvmlReady) && _sensorRetryCount < 6 && (monoMs - _lastSensorRetryMs) >= 10000)
                    {
                        _lastSensorRetryMs = monoMs;
                        _sensorRetryCount++;
                        _sensors.Initialize();
                        UpdateSensorSource();
                    }

                    bool forceMusic;
                    Bitmap activeGameBg;
                    AppConfig eff = ResolveEffectiveConfigLocked(now, utcNow, out effScreenOn, out effBrightness, out forceMusic, out activeGameBg, out autoNote);
                    _renderer.UpdateConfig(eff);

                    if (_audioSpectrum != null)
                        _audioSpectrum.Configure(eff.AudioSpectrumEnabled && effScreenOn, eff.SpectrumSensitivity);

                    int sensorMinInterval = (_renderer.IsAnimatedMedia || forceMusic || eff.AudioSpectrumEnabled)
                        ? Math.Max(450, eff.RefreshMs)
                        : Math.Max(150, eff.RefreshMs - 80);

                    if (_sensors != null && (monoMs - _lastSensorReadMs) >= sensorMinInterval)
                    {
                        _lastData = _sensors.Read();
                        _lastSensorReadMs = monoMs;
                    }
                    data = _lastData;

                    bool spinningVinyl = effScreenOn && (forceMusic || eff.DialLayout == 5) && eff.MusicStyle == 0 && eff.MusicSpinVinyl && musicPlaying;
                    long dtVinylMs = monoMs - _lastVinylTickMs;
                    _lastVinylTickMs = monoMs;
                    if (spinningVinyl && dtVinylMs > 0 && dtVinylMs < 500)
                        _vinylAngleDeg = (_vinylAngleDeg + (float)(dtVinylMs * 0.034)) % 360f;

                    float bassLevel = 0f;
                    float[] specPtr = null;
                    bool spectrumMoving = false;
                    if (effScreenOn && eff.AudioSpectrumEnabled && _audioSpectrum != null)
                    {
                        _audioSpectrum.CopySpectrum(_spectrumBuf, out bassLevel);
                        specPtr = _spectrumBuf;
                        spectrumMoving = _audioSpectrum.IsActive || _audioSpectrum.HasVisibleEnergy;
                    }

                    if (!_usb.IsConnected && (monoMs - Interlocked.Read(ref _lastUsbConnectAttemptMs)) >= 1500)
                    {
                        Interlocked.Exchange(ref _lastUsbConnectAttemptMs, monoMs);
                        if (_usb.Connect())
                        {
                            _lastFrameKey = "";
                            WriteDiagLog("USB Connected | BulkOut=0x" + _usb.BulkOutPipe.ToString("X2") + " | BulkIn=0x" + _usb.BulkInPipe.ToString("X2"));
                        }
                    }

                    connected = _usb.IsConnected;
                    int gameBgRev = activeGameBg != null ? _gameBackdrop.Revision : 0;
                    int coverRev = (forceMusic || eff.DialLayout == 5) && mediaSnap != null ? mediaSnap.CoverRevision : 0;

                    string sceneKey = eff.DialLayout + "|" + forceMusic + "|" + eff.MusicStyle + "|" + eff.ActivePreset + "|" +
                                      gameBgRev + "|" + coverRev + "|" + (eff.BackgroundImage ?? "");
                    if (effScreenOn && !string.IsNullOrEmpty(_lastSceneKey) && sceneKey != _lastSceneKey && _renderer.HasLastFrame)
                    {
                        _renderer.BeginTransitionFromLastFrame();
                        _transitionStartMs = monoMs;
                    }
                    _lastSceneKey = sceneKey;

                    long transElapsed = monoMs - _transitionStartMs;
                    float transitionProgress = (transElapsed >= 0 && transElapsed < TransitionDurationMs)
                        ? ((float)transElapsed / TransitionDurationMs) : 1f;
                    bool inTransition = effScreenOn && transitionProgress < 0.995f;

                    nextWaitMs = effScreenOn ? EffectiveIntervalMs(eff, forceMusic, musicPlaying, inTransition) : 500;

                    int cInt = data.CpuTemp.HasValue ? (int)Math.Round(data.CpuTemp.Value) : -999;
                    int gInt = data.GpuTemp.HasValue ? (int)Math.Round(data.GpuTemp.Value) : -999;
                    int cuInt = data.CpuUsage.HasValue ? (int)Math.Round(data.CpuUsage.Value) : -1;
                    int guInt = data.GpuUsage.HasValue ? (int)Math.Round(data.GpuUsage.Value) : -1;
                    int rmInt = data.RamUsage.HasValue ? (int)Math.Round(data.RamUsage.Value) : -1;
                    int shiftStep = eff.AntiBurnIn ? FrameRenderer.GetPixelShiftStep(now) : 0;
                    string timeKey = eff.ShowSeconds ? now.ToString("HHmmss") : now.ToString("HHmm");
                    string mediaKey = (forceMusic || eff.DialLayout == 5) && mediaSnap != null
                        ? (mediaSnap.Title + "|" + mediaSnap.CoverRevision + "|" + (int)mediaSnap.GetInterpolatedPositionSec(utcNow) + "|" + mediaSnap.IsPlaying) : "";
                    string frameKey = _configRev + "|" + eff.ActivePreset + "|" + eff.DialLayout + "|" + forceMusic + "|" + gameBgRev + "|" +
                                      shiftStep + "|" + (inTransition ? "T" : "S") + "|" + timeKey + "|" + now.Day + "|" + cInt + "|" + gInt + "|" + cuInt + "|" + guInt + "|" + rmInt + "|" +
                                      (effScreenOn ? effBrightness : 0) + "|" + eff.SleepMode + "|" + mediaKey;

                    bool dynamicFrame = effScreenOn && (inTransition || _renderer.IsAnimatedMedia || spectrumMoving || spinningVinyl);
                    bool needHeartbeat = (monoMs - _lastUsbPushMs) >= 1000;
                    bool previewNeedsInit = wantPreview && !_previewHasFrame;
                    bool isStaticUnchanged = !dynamicFrame && connected && !previewNeedsInit && frameKey == _lastFrameKey;

                    if (isStaticUnchanged)
                    {
                        if (!needHeartbeat) { didSkip = true; sendOk = true; }
                        else if (_usb.CanResendLastFrame && _usb.ResendLastFrame()) { _lastUsbPushMs = monoMs; didSkip = true; sendOk = true; }
                    }

                    if (!didSkip)
                    {
                        Bitmap canvas = null;
                        if (_mediaMonitor != null && (forceMusic || eff.DialLayout == 5))
                        {
                            _mediaMonitor.WithCoverArt((cov, full540, blur) =>
                            {
                                canvas = _renderer.RenderIntoCanvas(now, data, mediaSnap, cov, full540, blur, specPtr, bassLevel, _vinylAngleDeg, forceMusic, true, null, false, transitionProgress);
                            });
                        }
                        else
                        {
                            canvas = _renderer.RenderIntoCanvas(now, data, mediaSnap, null, null, null, specPtr, bassLevel, _vinylAngleDeg, forceMusic, true, activeGameBg, true, transitionProgress);
                        }

                        if (wantPreview && canvas != null) uiPreviewBmp = new Bitmap(canvas);

                        if (connected && canvas != null)
                        {
                            canvas.RotateFlip(RotateFlipType.Rotate180FlipNone);
                            int jpgLen;
                            byte[] jpgBuf = _renderer.EncodeJpegToBuffer(canvas, out jpgLen, dynamicFrame);
                            sendOk = _usb.SendFrame(jpgBuf, jpgLen, effScreenOn ? effBrightness : 0, eff.SleepMode);
                            if (sendOk)
                            {
                                if (_lastUsbPushMs < 0) WriteDiagLog("First USB frame +" + _monoClock.ElapsedMilliseconds + " ms");
                                _lastFrameKey = frameKey;
                                _lastUsbPushMs = monoMs;
                            }
                            else if ((monoMs - _lastUsbErrLogMs) >= 10000)
                            {
                                _lastUsbErrLogMs = monoMs;
                                WriteDiagLog("USB Send Failed: " + _usb.LastError);
                            }
                        }
                        usbErr = _usb.LastError;
                    }
                }

                if (didSkip || _disposing || !IsHandleCreated || IsDisposed)
                {
                    if (uiPreviewBmp != null) uiPreviewBmp.Dispose();
                    return nextWaitMs;
                }

                lock (_previewLock)
                {
                    Bitmap oldBmp = _pendingUi != null ? _pendingUi.PreviewBmp : null;
                    if (uiPreviewBmp != null)
                    {
                        if (oldBmp != null) oldBmp.Dispose();
                    }
                    else
                    {
                        uiPreviewBmp = oldBmp;
                    }
                    _pendingUi = new PendingUiSnapshot
                    {
                        PreviewBmp = uiPreviewBmp,
                        EffScreenOn = effScreenOn,
                        EffBrightness = effBrightness,
                        Data = data,
                        Media = mediaSnap,
                        Connected = connected,
                        SendOk = sendOk,
                        UsbErr = usbErr,
                        AutoNote = autoNote
                    };
                    uiPreviewBmp = null;
                }

                if (Interlocked.CompareExchange(ref _uiUpdateQueued, 1, 0) == 0)
                {
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            Interlocked.Exchange(ref _uiUpdateQueued, 0);
                            PendingUiSnapshot snap;
                            lock (_previewLock) { snap = _pendingUi; _pendingUi = null; }
                            if (snap == null) return;

                            if (IsDisposed || _disposing) { if (snap.PreviewBmp != null) snap.PreviewBmp.Dispose(); return; }

                            if (snap.PreviewBmp != null) { SetPreviewFrame(snap.PreviewBmp, snap.EffScreenOn, snap.EffBrightness); _previewHasFrame = true; }

                            string cpuStr = snap.Data.CpuTemp.HasValue ? Math.Round(snap.Data.CpuTemp.Value).ToString("0") + "°C" : "--°C";
                            string gpuStr = snap.Data.GpuTemp.HasValue ? Math.Round(snap.Data.GpuTemp.Value).ToString("0") + "°C" : "--°C";
                            string nextTemps = string.Format("CPU {0}  ·  GPU {1}", cpuStr, gpuStr);

                            string nextAuto = !string.IsNullOrEmpty(snap.AutoNote)
                                ? ("●  当前触发: " + snap.AutoNote)
                                : "左右拖动「音乐背景 / 游戏背景」调整优先级（默认背景固定最底层）";
                            if (_lblAutoStatus.Text != nextAuto) _lblAutoStatus.Text = nextAuto;

                            string nextMusic;
                            if (snap.Media != null && snap.Media.HasSession && !string.IsNullOrEmpty(snap.Media.Title))
                            {
                                string st = snap.Media.IsPlaying ? "播放中: " : "已暂停: ";
                                string art = string.IsNullOrEmpty(snap.Media.Artist) ? "" : (" — " + snap.Media.Artist);
                                nextMusic = st + snap.Media.Title + art + (string.IsNullOrEmpty(snap.Media.SourceApp) ? "" : (" [" + snap.Media.SourceApp + "]"));
                            }
                            else nextMusic = "等待音乐播放（网易云 / QQ音乐 / Spotify / 酷狗 / Apple Music）";
                            if (_lblMusicLive.Text != nextMusic) _lblMusicLive.Text = nextMusic;

                            string nextConn;
                            bool nextConnOk;
                            if (snap.Connected && snap.SendOk)
                            {
                                nextConn = "已连接 MPG CORELIQUID P22";
                                nextConnOk = true;
                                string trayTxt = string.Format("已连接 P22 | CPU {0} | GPU {1}", cpuStr, gpuStr);
                                if (_trayStatusItem.Text != trayTxt) _trayStatusItem.Text = trayTxt;
                                string shortTray = trayTxt.Length > 60 ? trayTxt.Substring(0, 60) : trayTxt;
                                if (_trayIcon.Text != shortTray) _trayIcon.Text = shortTray;
                            }
                            else
                            {
                                nextConn = string.IsNullOrEmpty(snap.UsbErr) ? "未连接 P22 设备" : snap.UsbErr;
                                nextConnOk = false;
                                if (_trayStatusItem.Text != nextConn) _trayStatusItem.Text = nextConn;
                                if (_trayIcon.Text != "P22 未连接") _trayIcon.Text = "P22 未连接";
                            }

                            if (nextTemps != _liveTempsText || nextConn != _connStatusText || nextConnOk != _connStatusOk)
                            {
                                _liveTempsText = nextTemps;
                                _connStatusText = nextConn;
                                _connStatusOk = nextConnOk;
                                Invalidate(TelemetryRect);
                            }
                        }));
                    }
                    catch { Interlocked.Exchange(ref _uiUpdateQueued, 0); }
                }
            }
            catch (Exception ex)
            {
                if (uiPreviewBmp != null) uiPreviewBmp.Dispose();
                if (!_disposing) WriteDiagLog("Tick Error: " + ex.Message);
            }

            return nextWaitMs;
        }

        private static float ClampF(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }
        private static string FormatSignedPx(int v) { return (v > 0 ? "+" : "") + v + "px"; }
        private void UpdateUiVisibilityFlag() { _uiVisible = Visible && WindowState != FormWindowState.Minimized; }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateUiVisibilityFlag(); }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateUiVisibilityFlag();
            if (_contentHost != null) RelayoutContent(ClientSize.Width);
            if (_uiVisible && !_previewHasFrame && !_previewOnly) TriggerFramePush();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowVisible && value && !IsHandleCreated) { CreateHandle(); value = false; }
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
            FlushConfigSave();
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
                // Passing lParam = -1 lets DWM receive activation state (enabling live wallpaper-tinted Mica / Mica Alt)
                // while forbidding DefWindowProc from painting a classic 32px caption bar over our glass titlebar!
                m.LParam = new IntPtr(-1);
                base.WndProc(ref m);
                InvalidateGlassRegion();
                return;
            }
            if (m.Msg == WM_NCPAINT)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_ERASEBKGND)
            {
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == WM_NCHITTEST)
            {
                int lParam = unchecked((int)m.LParam.ToInt64());
                Point pt = PointToClient(new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)));
                if (pt.Y >= 0 && pt.Y < CaptionBtnH && (BtnMinRect.Contains(pt) || BtnCloseRect.Contains(pt)))
                {
                    m.Result = (IntPtr)HTCLIENT;
                    return;
                }
                if (pt.Y >= 0 && pt.Y < TitleBarH)
                {
                    m.Result = (IntPtr)HTCAPTION;
                    return;
                }
                if (pt.X >= ClientSize.Width - 12 && pt.Y >= ClientSize.Height - 12)
                {
                    m.Result = (IntPtr)17; // HTBOTTOMRIGHT — native Win11 resize grip
                    return;
                }
                if (pt.X >= ClientSize.Width - ResizeGripSize && pt.Y >= TitleBarH)
                {
                    m.Result = (IntPtr)11; // HTRIGHT — horizontal resize border
                    return;
                }
                m.Result = (IntPtr)HTCLIENT;
                return;
            }
            if (m.Msg == WM_THEMECHANGED)
            {
                GlassRenderer.InvalidateTheme();
                ScheduleThemeSync();
            }
            else if (m.Msg == WM_SETTINGCHANGE || m.Msg == WM_SYSCOLORCHANGE ||
                m.Msg == WM_DWMCOMPOSITIONCHANGED || m.Msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                ScheduleThemeSync();
            }
            if (m.Msg == WM_ENDSESSION && m.WParam != IntPtr.Zero)
            {
                PerformGracefulShutdownBlackout();
            }
            if (m.Msg == WM_DEVICECHANGE)
            {
                Interlocked.Exchange(ref _lastUsbConnectAttemptMs, -100000);
                TriggerFramePush();
            }
            if (_automation != null && _automation.HandleWndMessage(m.Msg, m.WParam, m.LParam))
                TriggerFramePush();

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

        private void OnSystemSessionEnding(object sender, SessionEndingEventArgs e) { PerformGracefulShutdownBlackout(); }

        private void PerformGracefulShutdownBlackout()
        {
            if (_previewOnly) return;
            if (Interlocked.CompareExchange(ref _shutdownHandled, 1, 0) != 0) return;

            try
            {
                _forceExit = true;
                _disposing = true;
                try { _wakeEvent.Set(); } catch { }
                if (_workerThread != null && _workerThread.IsAlive) { try { _workerThread.Join(400); } catch { } }
                FlushConfigSave();

                lock (_lock)
                {
                    if (_usb != null && _usb.IsConnected && _renderer != null)
                    {
                        int jpgLen;
                        byte[] blackBuf = _renderer.EncodeBlackJpegToBuffer(out jpgLen);
                        _usb.SendFrame(blackBuf, jpgLen, 0, 0);
                        Thread.Sleep(40);
                        _usb.Disconnect();
                    }
                }
                WriteDiagLog("System shutdown: sent graceful blackout frame and released WinUSB");
            }
            catch { }
        }

        private void ExitApplication()
        {
            _forceExit = true;
            _disposing = true;
            try { _wakeEvent.Set(); } catch { }
            Close();
            Application.Exit();
        }

        private static XmlElement ReadAutoStartTask()
        {
            var psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\" /XML")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.Default
            };
            using (var p = Process.Start(psi))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(3000)) throw new TimeoutException("AutoStart query timed out");
                if (p.ExitCode != 0) return null;
                var doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(output.Result);
                return doc.DocumentElement;
            }
        }

        private static bool IsAutoStartEnabled(XmlElement task)
        {
            if (task == null) return false;
            XmlElement trigger = task["Triggers"]["LogonTrigger"];
            return trigger != null && !IsDisabled(trigger) && !IsDisabled(task["Settings"]);
        }

        private static bool IsDisabled(XmlElement element)
        {
            return element != null && element["Enabled"] != null && element["Enabled"].InnerText == "false";
        }

        private static bool NeedsAutoStartUpgrade(XmlElement task, string exePath)
        {
            // Windows may omit a zero delay. ExecutionTimeLimit is independent of the logon trigger.
            XmlElement delay = task["Triggers"]["LogonTrigger"]["Delay"];
            XmlElement exec = task["Actions"]["Exec"];
            XmlElement limit = task["Settings"]["ExecutionTimeLimit"];
            return (delay != null && delay.InnerText == "PT3S") ||
                limit == null || limit.InnerText != "PT0S" ||
                exec == null || exec["Arguments"] == null || exec["Arguments"].InnerText != "--minimized" ||
                exec["Command"] == null || !string.Equals(exec["Command"].InnerText, exePath, StringComparison.OrdinalIgnoreCase) ||
                exec["WorkingDirectory"] == null || !string.Equals(exec["WorkingDirectory"].InnerText, Path.GetDirectoryName(exePath), StringComparison.OrdinalIgnoreCase);
        }

        private void EnsureDefaultAutoStart()
        {
            try
            {
                XmlElement task = ReadAutoStartTask();
                bool enabled = IsAutoStartEnabled(task);
                if ((task == null && !_config.AutoStartInitialized) ||
                    (enabled && NeedsAutoStartUpgrade(task, Application.ExecutablePath)))
                {
                    if (CreateAutoStartTaskXml())
                    {
                        enabled = true;
                        WriteDiagLog("AutoStart configured for immediate logon");
                    }
                    else WriteDiagLog("AutoStart registration failed");
                }
                UpdateAutoStartToggle(enabled);
                if (!_config.AutoStartInitialized)
                {
                    _config.AutoStartInitialized = true;
                    _config.Save(_configPath);
                }
            }
            catch (Exception ex) { WriteDiagLog("AutoStart check failed: " + ex.Message); }
        }

        private bool CreateAutoStartTaskXml()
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
                "    <Description>MSI MPG CORELIQUID P22 自定义同屏显示（时间/CPU/GPU/黑胶音乐）</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "      <UserId>" + userSid + "</UserId>\r\n" +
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
                var psi = new ProcessStartInfo("schtasks.exe", "/Create /TN \"" + TaskName + "\" /XML \"" + tmpXml + "\" /F") { CreateNoWindow = true, UseShellExecute = false };
                using (var p = Process.Start(psi)) { return p.WaitForExit(5000) && p.ExitCode == 0; }
            }
            finally { try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { } }
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                if (enable) CreateAutoStartTaskXml();
                else
                {
                    var psi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F") { CreateNoWindow = true, UseShellExecute = false };
                    using (var p = Process.Start(psi)) { p.WaitForExit(5000); }
                }
            }
            catch { }

            try { UpdateAutoStartToggle(IsAutoStartEnabled(ReadAutoStartTask())); }
            catch (Exception ex) { WriteDiagLog("AutoStart query failed: " + ex.Message); }
        }

        private void UpdateAutoStartToggle(bool enabled)
        {
            _updatingUi = true;
            try { _togAutoStart.Checked = enabled; }
            finally { _updatingUi = false; }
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

        private void RefreshAppIcons()
        {
            int smallSz = Math.Max(16, Math.Min(32, SystemInformation.SmallIconSize.Width));
            Icon newBig = CreateAppIcon(48);
            Icon newSmall = CreateAppIcon(smallSz);
            Icon oldBig = _appIconBig;
            Icon oldSmall = _appIconSmall;

            _appIconBig = newBig;
            _appIconSmall = newSmall;
            Icon = _appIconBig;
            ApplyNativeWindowIcons();
            if (_trayIcon != null) _trayIcon.Icon = _appIconSmall;

            if (oldBig != null) oldBig.Dispose();
            if (oldSmall != null) oldSmall.Dispose();
        }

        private void ApplyNativeWindowIcons()
        {
            if (!IsHandleCreated) return;
            if (_appIconBig != null) SendMessage(Handle, WM_SETICON, (IntPtr)1, _appIconBig.Handle);
            if (_appIconSmall != null) SendMessage(Handle, WM_SETICON, IntPtr.Zero, _appIconSmall.Handle);
        }

        private static Icon CreateAppIcon(int sz)
        {
            // Minimalist Win11 squircle + clean luminous ring matching titlebar icon & app.ico
            using (var bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float pad = Math.Max(1f, sz * 0.055f);
                float w = sz - pad * 2f;
                float r = sz * 0.25f;
                using (var sq = UiUtil.RoundedRect(pad, pad, w, w, r))
                using (var bg = new LinearGradientBrush(new RectangleF(0, 0, sz, sz), Color.FromArgb(255, 56, 62, 74), Color.FromArgb(255, 24, 27, 34), 135f))
                using (var rim = new Pen(Color.FromArgb(105, 255, 255, 255), Math.Max(1f, sz * 0.032f)))
                {
                    g.FillPath(bg, sq);
                    g.DrawPath(rim, sq);
                }

                float inset = sz * 0.22f;
                float ringD = sz - inset * 2f;
                using (var inner = new SolidBrush(Color.FromArgb(255, 20, 22, 28)))
                    g.FillEllipse(inner, inset, inset, ringD, ringD);
                using (var accentPen = new Pen(UiTheme.Accent, Math.Max(1.6f, sz * 0.095f)))
                    g.DrawEllipse(accentPen, inset, inset, ringD, ringD);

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
                if (!_previewOnly)
                {
                    try { SystemEvents.SessionEnding -= OnSystemSessionEnding; } catch { }
                    try { SystemEvents.UserPreferenceChanged -= OnSystemThemeChanged; } catch { }
                    if (_uiSettings != null)
                    {
                        try { _uiSettings.ColorValuesChanged -= OnWinRtColorValuesChanged; } catch { }
                        _uiSettings = null;
                    }
                }
                FlushConfigSave();
                _disposing = true;
                try { _wakeEvent.Set(); } catch { }
                if (_workerThread != null && _workerThread.IsAlive) { try { _workerThread.Join(1500); } catch { } }
                try { _wakeEvent.Dispose(); } catch { }
                if (_themeSyncTimer != null) { _themeSyncTimer.Stop(); _themeSyncTimer.Dispose(); _themeSyncTimer = null; }
                if (_saveTimer != null) { _saveTimer.Stop(); _saveTimer.Dispose(); _saveTimer = null; }
                lock (_previewLock)
                {
                    if (_pendingUi != null)
                    {
                        if (_pendingUi.PreviewBmp != null) _pendingUi.PreviewBmp.Dispose();
                        _pendingUi = null;
                    }
                }
                if (_previewFrame != null) { _previewFrame.Dispose(); _previewFrame = null; }
                ReleaseGlassDib();
                GlassRenderer.Release();
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Icon = null; _trayIcon.Dispose(); }
                if (_trayMenu != null) _trayMenu.Dispose();
                Icon = null;
                if (_appIconBig != null) { _appIconBig.Dispose(); _appIconBig = null; }
                if (_appIconSmall != null) { _appIconSmall.Dispose(); _appIconSmall = null; }
                if (_automation != null) _automation.Dispose();
                if (_audioSpectrum != null) _audioSpectrum.Dispose();
                if (_mediaMonitor != null) _mediaMonitor.Dispose();
                lock (_lock)
                {
                    if (_gameBackdrop != null) _gameBackdrop.Dispose();
                    if (_renderer != null) _renderer.Dispose();
                    if (_usb != null) _usb.Dispose();
                    if (_sensors != null) _sensors.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}

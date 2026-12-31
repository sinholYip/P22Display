using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace P22Display
{
    sealed class MainForm : Form
    {
        private const string TaskName = "MSI_P22_CustomDisplay";
        private const int WM_DEVICECHANGE = 0x0219;
        private const int WM_ENDSESSION = 0x0016;
        private const int TransitionDurationMs = 320;
        [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Color BgWindow = UiTheme.BgWindow;
        private static readonly Color BgCard = UiTheme.BgCard;
        private static readonly Color BgSubtle = UiTheme.BgSubtle;
        private static readonly Color BgHover = UiTheme.BgControlHover;
        private static readonly Color BorderHair = UiTheme.BorderCard;
        private static readonly Color TextPrimary = UiTheme.TextPrimary;
        private static readonly Color TextSecondary = UiTheme.TextSecondary;
        private static readonly Color TextDim = UiTheme.TextDim;
        private static readonly Color StatusOk = UiTheme.StatusOk;
        private static readonly Color StatusErr = UiTheme.StatusErr;

        private readonly string _appDir;
        private readonly string _configPath;
        private AppConfig _config;
        private readonly SensorReader _sensors;
        private readonly P22UsbClient _usb;
        private readonly FrameRenderer _renderer;
        private readonly AudioSpectrumAnalyzer _audioSpectrum;
        private readonly MediaMonitor _mediaMonitor;
        private readonly AutomationEngine _automation;
        private readonly GameBackdropProvider _gameBackdrop = new GameBackdropProvider();
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;
        private readonly Icon _appIcon;
        private readonly ToolStripMenuItem _trayStatusItem;
        private readonly ToolStripMenuItem _trayScreenItem;
        private readonly ToolStripMenuItem _trayPresetMenu;
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private readonly Thread _workerThread;
        private readonly object _lock = new object();
        private readonly object _previewLock = new object();
        private Bitmap _pendingPreviewBmp;
        private int _uiUpdateQueued;
        private System.Windows.Forms.Timer _saveTimer;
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

        // Vinyl animation & spectrum buffer
        private readonly float[] _spectrumBuf = new float[AudioSpectrumAnalyzer.BandCount];
        private float _vinylAngleDeg;
        private long _lastVinylTickMs;

        // Dynamic runtime override preset cache (for Lock / Fullscreen auto-switch)
        private string _overridePresetName = "";
        private AppConfig _overridePresetCfg;

        // Left & bottom controls
        private CircularPreviewControl _preview;
        private Label _lblConnStatus, _lblLiveTemps, _lblSensorSource;
        private MonoButton _btnScreenToggle;
        private PresetGalleryControl _presetGallery;

        // Tab navigation
        private MonoSegmented _tabBar;
        private Panel[] _tabPages;

        // Tab 0: 基础显示
        private MonoSlider _sldBrightness;
        private Label _lblBrightnessVal;
        private MonoSegmented _segRotation, _segRefresh;
        private MonoToggle _togShowDate, _togShowSeconds, _togShowRing, _togShowBars, _togDynamicTemp, _togSleepMode;
        private MonoDropdown _ddFont;
        private ColorChip _chipTime, _chipDate, _chipCpu, _chipGpu;
        private MonoToggle _togAutoStart, _togMinToTray, _togAntiBurnIn;

        // Tab 1: 表盘排版
        private MonoButton[] _dialBtns;
        private MonoSlider _sldTimeScale, _sldTimeY, _sldTempScale, _sldTempY;
        private Label _lblTimeScaleVal, _lblTimeYVal, _lblTempScaleVal, _lblTempYVal, _lblDialDesc;

        // Tab 2: 背景与音频
        private Label _lblBgFile, _lblBgDimVal, _lblBgZoomVal, _lblBgOffXVal, _lblBgOffYVal, _lblSpecSensVal, _lblAudioStatus;
        private MonoSlider _sldBgDim, _sldBgZoom, _sldBgOffX, _sldBgOffY, _sldSpecSens;
        private MonoSegmented _segMediaSpeed, _segVideoFps, _segSpecStyle;
        private MonoToggle _togSpectrum;
        private ColorChip _chipSpectrum;

        // Tab 3: 音乐与联动
        private MonoToggle _togMusicAuto, _togMusicSpin, _togMusicProgress, _togMusicAmbient, _togMusicOnlyAudio;
        private MonoSegmented _segMusicStyle, _segMusicGrace;
        private Label _lblMusicLive, _lblAutoStatus;
        private MonoSegmented _segLockAction;
        private MonoPriorityBar _priorityBar;
        private MonoDropdown _ddLockPreset, _ddFsPreset, _ddNightStart, _ddNightEnd;
        private MonoToggle _togFsAuto, _togGameBlur, _togNightDim;
        private MonoSlider _sldGameBgBright, _sldNightBright;
        private Label _lblGameBgBrightVal, _lblNightBrightVal;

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

            if (!previewOnly) EnsureDefaultAutoStart();

            _sensors = new SensorReader(_config.CpuSensorMatch);
            if (!previewOnly) _sensors.Initialize();
            _usb = new P22UsbClient();
            _renderer = new FrameRenderer(_config);
            _automation = new AutomationEngine();

            if (!previewOnly)
            {
                _audioSpectrum = new AudioSpectrumAnalyzer();
                _audioSpectrum.Configure(_config.AudioSpectrumEnabled, _config.SpectrumSensitivity);
                _mediaMonitor = new MediaMonitor();
                _mediaMonitor.SetOnlyAudioApps(_config.MusicOnlyAudioApps);

                WriteDiagLog("Startup(v2.0) | NVML=" + _sensors.NvmlReady +
                    " | HWiNFO=" + _sensors.HwInfoReady + " (count=" + _sensors.HwInfoSensorCount + ")" +
                    " | CPU=" + (_sensors.MatchedCpuSensor ?? "none") +
                    " | GPU=" + (_sensors.MatchedGpuSensor ?? "none"));
            }

            InitializeWindow();
            BuildLayout();
            RefreshPresetList();
            SyncUiFromConfig();

            _appIcon = CreateAppIcon();
            Icon = _appIcon;

            if (!previewOnly)
            {
                SystemEvents.SessionEnding += OnSystemSessionEnding;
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
                    Icon = _appIcon,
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
            }
        }

        public void SelectTabForPreview(int tabIndex)
        {
            if (tabIndex < 0 || tabIndex >= _tabPages.Length) return;
            _tabBar.SelectedIndex = tabIndex;
            SwitchTabPage(tabIndex);
        }

        public void RenderSamplePreviewForScreenshot(int? overrideLayout, int? overrideMusicStyle, bool demoMusic, bool demoSpectrum, bool demoGameBlur = false)
        {
            if (overrideLayout.HasValue)
                _config.DialLayout = overrideLayout.Value;
            if (overrideMusicStyle.HasValue)
                _config.MusicStyle = overrideMusicStyle.Value;
            if (demoSpectrum)
                _config.AudioSpectrumEnabled = true;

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
            Bitmap sampleCover = null;
            Bitmap sampleFull540 = null;
            Bitmap sampleBlur = null;
            Bitmap demoGameBg = null;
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

            _preview.SetFrame(bmp, true, _config.Brightness);
            _lblConnStatus.Text = "●  已连接 MPG CORELIQUID P22";
            _lblConnStatus.ForeColor = StatusOk;
            _lblLiveTemps.Text = "CPU 64°C   ·   GPU 48°C";
            _lblSensorSource.Text = "CPU 38% · GPU 72% · RAM 58%";
            if (_lblMusicLive != null && sampleMedia != null)
                _lblMusicLive.Text = "播放中: " + sampleMedia.Title + " — " + sampleMedia.Artist;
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
                    // Subtle warm glow around moon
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
                    hi.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    MediaMonitor.BuildCoverBitmaps(ms.ToArray(), out cover, out full540, out blur, out accent);
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiTheme.ApplyWin11WindowChrome(Handle);
            if (!_previewOnly)
                _automation.AttachWindow(Handle);
        }

        private void InitializeWindow()
        {
            Text = "P22 Display v2.2.0 — Windows 11 同屏控制面板";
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
                Location = new Point(20, 16),
                Size = new Size(312, 22),
                TextAlign = ContentAlignment.MiddleCenter
            });

            leftCard.Controls.Add(new Label
            {
                Text = "540 × 540 预览 · 滚轮缩放背景 / 拖拽偏移",
                Font = new Font("Microsoft YaHei UI", 8.2f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(16, 40),
                Size = new Size(320, 18),
                TextAlign = ContentAlignment.MiddleCenter
            });

            _preview = new CircularPreviewControl
            {
                Location = new Point(38, 66),
                Size = new Size(276, 276),
                BackColor = BgCard
            };
            _preview.PanDelta += (dx, dy) =>
            {
                if (string.IsNullOrEmpty(_config.BackgroundImage)) return;
                ApplyChange(c =>
                {
                    c.BgOffsetX = ClampF(c.BgOffsetX + dx, -1f, 1f);
                    c.BgOffsetY = ClampF(c.BgOffsetY + dy, -1f, 1f);
                });
                SyncUiFromConfig();
            };
            _preview.ZoomDelta += dz =>
            {
                if (string.IsNullOrEmpty(_config.BackgroundImage)) return;
                ApplyChange(c => c.BgZoom = ClampF(c.BgZoom + dz, 1f, 2.5f));
                SyncUiFromConfig();
            };
            leftCard.Controls.Add(_preview);

            var statCard = new RoundedCard
            {
                Location = new Point(24, 356),
                Size = new Size(304, 104),
                FillColor = BgSubtle,
                BorderColor = BorderHair,
                Radius = UiTheme.RadiusControl,
                DrawElevationSheen = false
            };
            leftCard.Controls.Add(statCard);

            _lblConnStatus = new Label
            {
                Text = "●  正在连接 P22 设备...",
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold),
                ForeColor = TextSecondary,
                BackColor = BgSubtle,
                Location = new Point(12, 13),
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
                Location = new Point(12, 38),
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
                Location = new Point(12, 71),
                Size = new Size(280, 20),
                TextAlign = ContentAlignment.MiddleCenter,
                AutoEllipsis = true
            };
            statCard.Controls.Add(_lblSensorSource);

            _btnScreenToggle = new MonoButton
            {
                Text = "屏幕：开启中",
                Icon = FluentIcon.Power,
                Location = new Point(24, 480),
                Size = new Size(146, 44),
                Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold),
                BackColor = BgCard
            };
            _btnScreenToggle.Click += (s, e) => ToggleScreen();
            leftCard.Controls.Add(_btnScreenToggle);

            var btnQuickRot = new MonoButton
            {
                Text = "旋转 90°",
                Icon = FluentIcon.Rotate,
                Location = new Point(182, 480),
                Size = new Size(146, 44),
                Font = new Font("Microsoft YaHei UI", 9.2f),
                BackColor = BgCard
            };
            btnQuickRot.Click += (s, e) =>
            {
                int next = (_config.Rotation + 1) % 4;
                _segRotation.SelectedIndex = next;
                ApplyChange(c => c.Rotation = next);
            };
            leftCard.Controls.Add(btnQuickRot);

            // ========== TOP RIGHT: Tab Bar + 4 Clean Settings Pages (516 x 548) ==========
            int rx = 386, rw = 516;

            _tabBar = new MonoSegmented
            {
                Location = new Point(rx, 18),
                Size = new Size(rw, 36),
                IsNavBar = true,
                Items = new[] { "基础显示", "表盘排版", "背景与音频", "音乐与联动" },
                Icons = new[] { FluentIcon.Display, FluentIcon.Dial, FluentIcon.Media, FluentIcon.Music },
                Font = new Font("Microsoft YaHei UI", 8.8f),
                BackColor = BgWindow
            };
            _tabBar.SelectedIndexChanged += (s, e) => SwitchTabPage(_tabBar.SelectedIndex);
            Controls.Add(_tabBar);

            _tabPages = new Panel[4];
            for (int i = 0; i < 4; i++)
            {
                _tabPages[i] = new Panel
                {
                    Location = new Point(rx, 64),
                    Size = new Size(rw, 502),
                    BackColor = BgWindow,
                    Visible = (i == 0)
                };
                Controls.Add(_tabPages[i]);
            }

            BuildTab0Display(_tabPages[0], rw);
            BuildTab1Layout(_tabPages[1], rw);
            BuildTab2MediaAudio(_tabPages[2], rw);
            BuildTab3MusicAuto(_tabPages[3], rw);

            // ========== BOTTOM FULL-WIDTH STRIP: Preset Thumbnail Gallery (884 x 146) ==========
            var cardGallery = new RoundedCard { Location = new Point(18, 578), Size = new Size(884, 146) };
            Controls.Add(cardGallery);

            cardGallery.Controls.Add(new FluentSectionHeader
            {
                Text = "方案库",
                Icon = FluentIcon.Gallery,
                Location = new Point(20, 11),
                Size = new Size(80, 22),
                BackColor = BgCard
            });

            cardGallery.Controls.Add(new Label
            {
                Text = "点击缩略图一键切换表盘、排版、背景与音频频谱方案 · 悬停右上角可删除",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(104, 12),
                Size = new Size(560, 20),
                TextAlign = ContentAlignment.MiddleLeft
            });

            var btnSavePreset = new MonoButton
            {
                Text = "保存当前方案",
                Icon = FluentIcon.Save,
                Location = new Point(748, 9),
                Size = new Size(116, 26),
                NormalBg = UiTheme.Accent,
                HoverBg = UiTheme.AccentHover,
                BorderColor = UiTheme.Accent,
                TextColor = UiTheme.AccentText,
                Font = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Bold),
                BackColor = BgCard
            };
            btnSavePreset.Click += (s, e) => PromptSavePreset();
            cardGallery.Controls.Add(btnSavePreset);
            btnSavePreset.BringToFront();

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

        private void SwitchTabPage(int idx)
        {
            for (int i = 0; i < _tabPages.Length; i++)
                _tabPages[i].Visible = (i == idx);
        }

        // -------------------- TAB 0: 基础显示 --------------------
        private void BuildTab0Display(Panel page, int rw)
        {
            // Card 1: Display Controls (y=0, h=146)
            var cardDisp = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 146) };
            page.Controls.Add(cardDisp);
            AddCardTitle(cardDisp, "显示控制", 440, FluentIcon.Display);

            AddFieldLabel(cardDisp, "亮度", 20, 41, 68);
            _sldBrightness = new MonoSlider { Location = new Point(92, 40), Size = new Size(348, 24), Minimum = 0, Maximum = 100, BackColor = BgCard };
            _sldBrightness.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBrightnessVal.Text = _sldBrightness.Value + "%";
                ApplyChange(c => { c.Brightness = _sldBrightness.Value; if (c.Brightness > 0) c.ScreenOn = true; });
            };
            cardDisp.Controls.Add(_sldBrightness);
            _lblBrightnessVal = AddValueLabel(cardDisp, "99%", 446, 41, 50, TextPrimary);

            AddFieldLabel(cardDisp, "旋转", 20, 75, 68);
            _segRotation = new MonoSegmented { Location = new Point(92, 72), Size = new Size(404, 28), Items = new[] { "0° 默认", "90°", "180°", "270°" }, BackColor = BgCard };
            _segRotation.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.Rotation = _segRotation.SelectedIndex); };
            cardDisp.Controls.Add(_segRotation);

            AddFieldLabel(cardDisp, "刷新", 20, 110, 68);
            _segRefresh = new MonoSegmented { Location = new Point(92, 107), Size = new Size(404, 28), Items = new[] { "0.3s 极速", "0.5s 推荐", "1.0s 标准", "2.0s 节能" }, BackColor = BgCard };
            _segRefresh.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] ms = { 300, 500, 1000, 2000 };
                ApplyChange(c => c.RefreshMs = ms[_segRefresh.SelectedIndex]);
            };
            cardDisp.Controls.Add(_segRefresh);

            // Card 2: Elements & Colors (y=158, h=218)
            var cardStyle = new RoundedCard { Location = new Point(0, 158), Size = new Size(rw, 218) };
            page.Controls.Add(cardStyle);
            AddCardTitle(cardStyle, "画面元素与配色", 440, FluentIcon.Palette);

            _togShowDate = CreateToggle(cardStyle, "显示日期与星期", 20, 40, 228, v => ApplyChange(c => c.ShowDate = v));
            _togShowSeconds = CreateToggle(cardStyle, "显示秒数 (HH:mm:ss)", 268, 40, 228, v => ApplyChange(c => c.ShowSeconds = v));
            _togShowRing = CreateToggle(cardStyle, "外圈装饰光环", 20, 69, 228, v => ApplyChange(c => c.ShowRing = v));
            _togShowBars = CreateToggle(cardStyle, "温度 / 负载进度条", 268, 69, 228, v => ApplyChange(c => c.ShowTempBars = v));
            _togDynamicTemp = CreateToggle(cardStyle, "高温变色 (≥60°C)", 20, 98, 228, v => ApplyChange(c => c.DynamicTempColor = v));
            _togSleepMode = CreateToggle(cardStyle, "待机保持开机动画", 268, 98, 228, v => ApplyChange(c => c.SleepMode = v ? 1 : 0));

            AddHairline(cardStyle, 20, 132, rw - 40);

            AddFieldLabel(cardStyle, "字体", 20, 145, 68);
            _ddFont = new MonoDropdown { Location = new Point(92, 142), Size = new Size(196, 28), BackColor = BgCard };
            _ddFont.SetItems(GetPreferredFonts());
            _ddFont.SelectedChanged += (s, e) => { if (!_updatingUi && !string.IsNullOrEmpty(_ddFont.SelectedItem)) ApplyChange(c => c.FontFamily = _ddFont.SelectedItem); };
            cardStyle.Controls.Add(_ddFont);

            var btnMonoPreset = new MonoButton { Text = "黑白灰预设", Location = new Point(296, 142), Size = new Size(96, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnMonoPreset.Click += (s, e) => ApplyMonoPreset();
            cardStyle.Controls.Add(btnMonoPreset);

            var btnColorPreset = new MonoButton { Text = "青紫预设", Location = new Point(400, 142), Size = new Size(96, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnColorPreset.Click += (s, e) => ApplyAccentPreset();
            cardStyle.Controls.Add(btnColorPreset);

            _chipTime = CreateChip(cardStyle, "时间颜色", 20, 179, () => PickColor(c => c.TimeColor, (c, h) => c.TimeColor = h), 113);
            _chipDate = CreateChip(cardStyle, "日期颜色", 141, 179, () => PickColor(c => c.DateColor, (c, h) => c.DateColor = h), 113);
            _chipCpu = CreateChip(cardStyle, "CPU 颜色", 262, 179, () => PickColor(c => c.CpuLabelColor, (c, h) => c.CpuLabelColor = h), 113);
            _chipGpu = CreateChip(cardStyle, "GPU 颜色", 383, 179, () => PickColor(c => c.GpuLabelColor, (c, h) => c.GpuLabelColor = h), 113);

            // Card 3: System (y=388, h=114)
            var cardSys = new RoundedCard { Location = new Point(0, 388), Size = new Size(rw, 114) };
            page.Controls.Add(cardSys);
            AddCardTitle(cardSys, "系统与运行（关机自动优雅息屏）", 440, FluentIcon.Settings);

            _togAutoStart = CreateToggle(cardSys, "开机静默自启", 20, 40, 146, v => SetAutoStart(v));
            _togMinToTray = CreateToggle(cardSys, "关闭最小化托盘", 176, 40, 156, v => ApplyChange(c => c.MinimizeToTray = v));
            _togAntiBurnIn = CreateToggle(cardSys, "防残影微偏移", 342, 40, 154, v => ApplyChange(c => c.AntiBurnIn = v));

            var btnCfg = new MonoButton { Text = "打开配置", Icon = FluentIcon.Document, Location = new Point(20, 74), Size = new Size(113, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnCfg.Click += (s, e) => { try { Process.Start("notepad.exe", _configPath); } catch { } };
            cardSys.Controls.Add(btnCfg);

            var btnOpenDir = new MonoButton { Text = "方案目录", Icon = FluentIcon.Folder, Location = new Point(141, 74), Size = new Size(113, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnOpenDir.Click += (s, e) => { try { Process.Start("explorer.exe", PresetManager.GetPresetsDir(_appDir)); } catch { } };
            cardSys.Controls.Add(btnOpenDir);

            var btnHide = new MonoButton { Text = "隐藏托盘", Icon = FluentIcon.Hide, Location = new Point(262, 74), Size = new Size(113, 28), Font = new Font("Microsoft YaHei UI", 8.5f), BackColor = BgCard };
            btnHide.Click += (s, e) => Hide();
            cardSys.Controls.Add(btnHide);

            var btnExit = new MonoButton
            {
                Text = "完全退出",
                Icon = FluentIcon.Exit,
                Location = new Point(383, 74),
                Size = new Size(113, 28),
                NormalBg = UiTheme.DangerBg,
                HoverBg = UiTheme.DangerHover,
                BorderColor = UiTheme.DangerBorder,
                TextColor = UiTheme.DangerText,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                BackColor = BgCard
            };
            btnExit.Click += (s, e) => ExitApplication();
            cardSys.Controls.Add(btnExit);
        }

        // -------------------- TAB 1: 表盘排版 --------------------
        private void BuildTab1Layout(Panel page, int rw)
        {
            // Card 1: Dial Layout Selector (y=0, h=146)
            var cardDials = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 146) };
            page.Controls.Add(cardDials);
            AddCardTitle(cardDials, "表盘布局模板（6 套风格即时切换）", 440, FluentIcon.Dial);

            _dialBtns = new MonoButton[6];
            int btnW = 152, btnH = 40, gapX = 10, gapY = 10;
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                int col = i % 3;
                int row = i / 3;
                var b = new MonoButton
                {
                    Text = DialTitles[i],
                    Location = new Point(20 + col * (btnW + gapX), 42 + row * (btnH + gapY)),
                    Size = new Size(btnW, btnH),
                    Font = new Font("Microsoft YaHei UI", 9f),
                    BackColor = BgCard
                };
                b.Click += (s, e) =>
                {
                    ApplyChange(c => c.DialLayout = idx);
                    SyncUiFromConfig();
                };
                cardDials.Controls.Add(b);
                _dialBtns[i] = b;
            }

            // Card 2: Custom Font Scale & Element Position (y=158, h=220)
            var cardPos = new RoundedCard { Location = new Point(0, 158), Size = new Size(rw, 220) };
            page.Controls.Add(cardPos);
            AddCardTitle(cardPos, "自定义字号与元素位置", 360, FluentIcon.Sliders);

            var btnResetPos = new MonoButton
            {
                Text = "重置默认",
                Icon = FluentIcon.Reset,
                Location = new Point(406, 10),
                Size = new Size(90, 26),
                Font = new Font("Microsoft YaHei UI", 8.2f),
                BackColor = BgCard
            };
            btnResetPos.Click += (s, e) =>
            {
                ApplyChange(c => { c.TimeFontScale = 1f; c.TimeOffsetY = 0; c.TempFontScale = 1f; c.TempOffsetY = 0; });
                SyncUiFromConfig();
            };
            cardPos.Controls.Add(btnResetPos);
            btnResetPos.BringToFront();

            AddFieldLabel(cardPos, "时间字号", 20, 48, 68);
            _sldTimeScale = new MonoSlider { Location = new Point(92, 47), Size = new Size(348, 24), Minimum = 60, Maximum = 150, BackColor = BgCard };
            _sldTimeScale.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblTimeScaleVal.Text = _sldTimeScale.Value + "%";
                ApplyChange(c => c.TimeFontScale = _sldTimeScale.Value / 100f);
            };
            cardPos.Controls.Add(_sldTimeScale);
            _lblTimeScaleVal = AddValueLabel(cardPos, "100%", 446, 48, 50, TextPrimary);

            AddFieldLabel(cardPos, "时间位置", 20, 88, 68);
            _sldTimeY = new MonoSlider { Location = new Point(92, 87), Size = new Size(348, 24), Minimum = -80, Maximum = 80, BackColor = BgCard };
            _sldTimeY.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblTimeYVal.Text = FormatSignedPx(_sldTimeY.Value);
                ApplyChange(c => c.TimeOffsetY = _sldTimeY.Value);
            };
            cardPos.Controls.Add(_sldTimeY);
            _lblTimeYVal = AddValueLabel(cardPos, "0px", 446, 88, 50, TextSecondary);

            AddFieldLabel(cardPos, "数据字号", 20, 128, 68);
            _sldTempScale = new MonoSlider { Location = new Point(92, 127), Size = new Size(348, 24), Minimum = 60, Maximum = 150, BackColor = BgCard };
            _sldTempScale.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblTempScaleVal.Text = _sldTempScale.Value + "%";
                ApplyChange(c => c.TempFontScale = _sldTempScale.Value / 100f);
            };
            cardPos.Controls.Add(_sldTempScale);
            _lblTempScaleVal = AddValueLabel(cardPos, "100%", 446, 128, 50, TextPrimary);

            AddFieldLabel(cardPos, "数据位置", 20, 168, 68);
            _sldTempY = new MonoSlider { Location = new Point(92, 167), Size = new Size(348, 24), Minimum = -80, Maximum = 80, BackColor = BgCard };
            _sldTempY.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblTempYVal.Text = FormatSignedPx(_sldTempY.Value);
                ApplyChange(c => c.TempOffsetY = _sldTempY.Value);
            };
            cardPos.Controls.Add(_sldTempY);
            _lblTempYVal = AddValueLabel(cardPos, "0px", 446, 168, 50, TextSecondary);

            // Card 3: Dial Info Card (y=390, h=112)
            var cardInfo = new RoundedCard { Location = new Point(0, 390), Size = new Size(rw, 112) };
            page.Controls.Add(cardInfo);
            AddCardTitle(cardInfo, "当前表盘说明", 440, FluentIcon.Info);

            _lblDialDesc = new Label
            {
                Text = DialDescriptions[0],
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = TextSecondary,
                BackColor = BgCard,
                Location = new Point(20, 38),
                Size = new Size(476, 36)
            };
            cardInfo.Controls.Add(_lblDialDesc);

            AddHairline(cardInfo, 20, 78, rw - 40);

            cardInfo.Controls.Add(new Label
            {
                Text = "提示：表盘样式、字号缩放与位置偏移都会随方案一起保存，可在底部方案库一键切换。",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(20, 86),
                Size = new Size(476, 18)
            });
        }

        // -------------------- TAB 2: 背景与音频 --------------------
        private void BuildTab2MediaAudio(Panel page, int rw)
        {
            // Card 1: Background & Playback Control (y=0, h=284)
            var cardBg = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 284) };
            page.Controls.Add(cardBg);
            AddCardTitle(cardBg, "动态背景与裁剪控制（JPG / PNG / GIF / MP4）", 460, FluentIcon.Media);

            var btnPickBg = new MonoButton
            {
                Text = "选择图片 / GIF / MP4",
                Icon = FluentIcon.Image,
                Location = new Point(20, 38),
                Size = new Size(166, 28),
                NormalBg = UiTheme.Accent,
                HoverBg = UiTheme.AccentHover,
                BorderColor = UiTheme.Accent,
                TextColor = UiTheme.AccentText,
                Font = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold),
                BackColor = BgCard
            };
            btnPickBg.Click += (s, e) => ChooseBackground();
            cardBg.Controls.Add(btnPickBg);

            var btnClearBg = new MonoButton { Text = "默认背景", Icon = FluentIcon.Wallpaper, Location = new Point(194, 38), Size = new Size(86, 28), Font = new Font("Microsoft YaHei UI", 8.2f), BackColor = BgCard };
            btnClearBg.Click += (s, e) => { ApplyChange(c => c.BackgroundImage = ""); SyncUiFromConfig(); };
            cardBg.Controls.Add(btnClearBg);

            var btnResetCrop = new MonoButton { Text = "重置裁剪", Icon = FluentIcon.Reset, Location = new Point(288, 38), Size = new Size(86, 28), Font = new Font("Microsoft YaHei UI", 8.2f), BackColor = BgCard };
            btnResetCrop.Click += (s, e) => { ApplyChange(c => { c.BgZoom = 1f; c.BgOffsetX = 0f; c.BgOffsetY = 0f; }); SyncUiFromConfig(); };
            cardBg.Controls.Add(btnResetCrop);

            _lblBgFile = new Label
            {
                Text = "默认碳黑背景",
                ForeColor = TextDim,
                BackColor = BgCard,
                Font = new Font("Microsoft YaHei UI", 8.2f),
                Location = new Point(380, 41),
                Size = new Size(116, 22),
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true
            };
            cardBg.Controls.Add(_lblBgFile);

            AddFieldLabel(cardBg, "压暗", 20, 76, 68);
            _sldBgDim = new MonoSlider { Location = new Point(92, 75), Size = new Size(348, 24), Minimum = 0, Maximum = 90, BackColor = BgCard };
            _sldBgDim.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBgDimVal.Text = _sldBgDim.Value + "%";
                ApplyChange(c => c.BackgroundDim = _sldBgDim.Value / 100f);
            };
            cardBg.Controls.Add(_sldBgDim);
            _lblBgDimVal = AddValueLabel(cardBg, "40%", 446, 76, 50, TextSecondary);

            AddFieldLabel(cardBg, "缩放", 20, 108, 68);
            _sldBgZoom = new MonoSlider { Location = new Point(92, 107), Size = new Size(348, 24), Minimum = 100, Maximum = 250, BackColor = BgCard };
            _sldBgZoom.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBgZoomVal.Text = _sldBgZoom.Value + "%";
                ApplyChange(c => c.BgZoom = _sldBgZoom.Value / 100f);
            };
            cardBg.Controls.Add(_sldBgZoom);
            _lblBgZoomVal = AddValueLabel(cardBg, "100%", 446, 108, 50, TextPrimary);

            // Perfectly symmetrical 2-column Pan X / Pan Y (232px + 12px gutter + 232px = 476px)
            AddFieldLabel(cardBg, "偏移 X", 20, 140, 48);
            _sldBgOffX = new MonoSlider { Location = new Point(70, 139), Size = new Size(138, 24), Minimum = -100, Maximum = 100, BackColor = BgCard };
            _sldBgOffX.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBgOffXVal.Text = _sldBgOffX.Value + "%";
                ApplyChange(c => c.BgOffsetX = _sldBgOffX.Value / 100f);
            };
            cardBg.Controls.Add(_sldBgOffX);
            _lblBgOffXVal = AddValueLabel(cardBg, "0%", 210, 140, 42, TextSecondary);

            AddFieldLabel(cardBg, "偏移 Y", 264, 140, 48);
            _sldBgOffY = new MonoSlider { Location = new Point(314, 139), Size = new Size(138, 24), Minimum = -100, Maximum = 100, BackColor = BgCard };
            _sldBgOffY.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblBgOffYVal.Text = _sldBgOffY.Value + "%";
                ApplyChange(c => c.BgOffsetY = _sldBgOffY.Value / 100f);
            };
            cardBg.Controls.Add(_sldBgOffY);
            _lblBgOffYVal = AddValueLabel(cardBg, "0%", 454, 140, 42, TextSecondary);

            AddHairline(cardBg, 20, 174, rw - 40);

            AddFieldLabel(cardBg, "倍速", 20, 189, 68);
            _segMediaSpeed = new MonoSegmented { Location = new Point(92, 186), Size = new Size(404, 28), Items = new[] { "0.5x 慢放", "1.0x 原速", "1.5x 加速", "2.0x 极速" }, BackColor = BgCard };
            _segMediaSpeed.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                float[] spds = { 0.5f, 1.0f, 1.5f, 2.0f };
                ApplyChange(c => c.MediaSpeed = spds[_segMediaSpeed.SelectedIndex]);
            };
            cardBg.Controls.Add(_segMediaSpeed);

            AddFieldLabel(cardBg, "帧率", 20, 227, 68);
            _segVideoFps = new MonoSegmented { Location = new Point(92, 224), Size = new Size(404, 28), Items = new[] { "10 FPS 省电", "18 FPS 标准", "24 FPS 推荐", "30 FPS 丝滑" }, BackColor = BgCard };
            _segVideoFps.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] fps = { 10, 18, 24, 30 };
                ApplyChange(c => c.VideoFps = fps[_segVideoFps.SelectedIndex]);
            };
            cardBg.Controls.Add(_segVideoFps);

            cardBg.Controls.Add(new Label
            {
                Text = "小技巧：直接在左侧圆形预览图上滚轮缩放、左键拖拽即可实时调整背景裁剪位置。",
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(20, 259),
                Size = new Size(476, 18)
            });

            // Card 2: Audio Spectrum / Visualizer (y=296, h=206)
            var cardAudio = new RoundedCard { Location = new Point(0, 296), Size = new Size(rw, 206) };
            page.Controls.Add(cardAudio);
            AddCardTitle(cardAudio, "实时音频频谱与律动（WASAPI 系统音频捕获）", 460, FluentIcon.Audio);

            _togSpectrum = CreateToggle(cardAudio, "开启实时音频频谱 / 律动效果", 20, 42, 280, v => ApplyChange(c => c.AudioSpectrumEnabled = v));
            _chipSpectrum = CreateChip(cardAudio, "频谱颜色", 383, 41, () => PickColor(c => c.SpectrumColor, (c, h) => c.SpectrumColor = h), 113);

            AddFieldLabel(cardAudio, "样式", 20, 82, 68);
            _segSpecStyle = new MonoSegmented { Location = new Point(92, 79), Size = new Size(404, 28), Items = new[] { "外圈放射频谱", "底部跳动柱状", "低音光环律动" }, BackColor = BgCard };
            _segSpecStyle.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.SpectrumStyle = _segSpecStyle.SelectedIndex); };
            cardAudio.Controls.Add(_segSpecStyle);

            AddFieldLabel(cardAudio, "灵敏度", 20, 122, 68);
            _sldSpecSens = new MonoSlider { Location = new Point(92, 121), Size = new Size(348, 24), Minimum = 40, Maximum = 250, BackColor = BgCard };
            _sldSpecSens.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblSpecSensVal.Text = _sldSpecSens.Value + "%";
                ApplyChange(c => c.SpectrumSensitivity = _sldSpecSens.Value / 100f);
            };
            cardAudio.Controls.Add(_sldSpecSens);
            _lblSpecSensVal = AddValueLabel(cardAudio, "120%", 446, 122, 50, TextPrimary);

            AddHairline(cardAudio, 20, 155, rw - 40);

            _lblAudioStatus = new Label
            {
                Text = "频谱关闭时自动暂停 WASAPI 捕获，零后台占用；支持音箱/耳机切换自动重连。",
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = TextDim,
                BackColor = BgCard,
                Location = new Point(20, 165),
                Size = new Size(476, 30)
            };
            cardAudio.Controls.Add(_lblAudioStatus);
        }

        // -------------------- TAB 3: 音乐与联动 --------------------
        private void BuildTab3MusicAuto(Panel page, int rw)
        {
            // Card 1: SMTC Music Mode (y=0, h=190)
            var cardMusic = new RoundedCard { Location = new Point(0, 0), Size = new Size(rw, 190) };
            page.Controls.Add(cardMusic);
            AddCardTitle(cardMusic, "音乐播放联动（黑胶唱片 / 专辑封面 · SMTC）", 460, FluentIcon.Music);

            _togMusicAuto = CreateToggle(cardMusic, "播放音乐自动切换黑胶模式", 20, 34, 228, v => ApplyChange(c => c.MusicAutoSwitch = v));
            _togMusicOnlyAudio = CreateToggle(cardMusic, "排除本地视频播放器", 268, 34, 228, v => ApplyChange(c => c.MusicOnlyAudioApps = v));
            _togMusicSpin = CreateToggle(cardMusic, "黑胶平滑旋转", 20, 60, 154, v => ApplyChange(c => c.MusicSpinVinyl = v));
            _togMusicProgress = CreateToggle(cardMusic, "外圈进度弧线", 180, 60, 154, v => ApplyChange(c => c.MusicShowProgress = v));
            _togMusicAmbient = CreateToggle(cardMusic, "封面自动取色", 340, 60, 156, v => ApplyChange(c => c.MusicAmbientColor = v));

            AddFieldLabel(cardMusic, "风格", 20, 91, 68);
            _segMusicStyle = new MonoSegmented { Location = new Point(92, 88), Size = new Size(404, 28), Items = new[] { "经典旋转黑胶", "模糊封面卡片", "专辑图铺满" }, BackColor = BgCard };
            _segMusicStyle.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.MusicStyle = _segMusicStyle.SelectedIndex); };
            cardMusic.Controls.Add(_segMusicStyle);

            AddFieldLabel(cardMusic, "暂停回切", 20, 124, 68);
            _segMusicGrace = new MonoSegmented { Location = new Point(92, 121), Size = new Size(404, 28), Items = new[] { "2 秒", "3 秒 推荐", "5 秒", "10 秒" }, BackColor = BgCard };
            _segMusicGrace.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int[] secs = { 2, 3, 5, 10 };
                ApplyChange(c => c.MusicPauseGraceSec = secs[_segMusicGrace.SelectedIndex]);
            };
            cardMusic.Controls.Add(_segMusicGrace);

            var musicStatusPill = new RoundedCard
            {
                Location = new Point(20, 155),
                Size = new Size(476, 25),
                FillColor = BgSubtle,
                BorderColor = BorderHair,
                Radius = UiTheme.RadiusControl,
                DrawElevationSheen = false
            };
            cardMusic.Controls.Add(musicStatusPill);

            _lblMusicLive = new Label
            {
                Text = "♫  等待音乐播放（网易云 / QQ音乐 / Spotify / 酷狗 / Apple Music）",
                Font = new Font("Microsoft YaHei UI", 8f),
                ForeColor = TextSecondary,
                BackColor = BgSubtle,
                Location = new Point(10, 2),
                Size = new Size(456, 20),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            musicStatusPill.Controls.Add(_lblMusicLive);

            // Card 2: Scene Automation, Priority & Night Auto-Dim (y=200, h=302)
            var cardAuto = new RoundedCard { Location = new Point(0, 200), Size = new Size(rw, 302) };
            page.Controls.Add(cardAuto);
            AddCardTitle(cardAuto, "显示优先级、游戏进程联动与夜间调光", 440, FluentIcon.Sparkle);

            AddFieldLabel(cardAuto, "优先级", 20, 38, 68);
            _priorityBar = new MonoPriorityBar
            {
                Location = new Point(92, 35),
                Size = new Size(404, 28),
                BackColor = BgCard
            };
            _priorityBar.OrderChanged += (s, e) =>
            {
                if (!_updatingUi) ApplyChange(c => c.DisplayPriority = _priorityBar.OrderCsv);
            };
            cardAuto.Controls.Add(_priorityBar);

            AddFieldLabel(cardAuto, "息屏锁屏", 20, 72, 68);
            _segLockAction = new MonoSegmented { Location = new Point(92, 69), Size = new Size(248, 28), Items = new[] { "无动作", "自动黑屏", "切方案" }, BackColor = BgCard };
            _segLockAction.SelectedIndexChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.LockDisplayAction = _segLockAction.SelectedIndex); };
            cardAuto.Controls.Add(_segLockAction);

            _ddLockPreset = new MonoDropdown { Location = new Point(348, 69), Size = new Size(148, 28), BackColor = BgCard };
            _ddLockPreset.SelectedChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.LockPresetName = _ddLockPreset.SelectedItem); };
            cardAuto.Controls.Add(_ddLockPreset);

            _togFsAuto = CreateToggle(cardAuto, "游戏 / 应用全屏自动切换方案", 20, 103, 250, v => ApplyChange(c => c.FullscreenAutoSwitch = v));
            _ddFsPreset = new MonoDropdown { Location = new Point(280, 102), Size = new Size(216, 28), BackColor = BgCard };
            _ddFsPreset.SelectedChanged += (s, e) => { if (!_updatingUi) ApplyChange(c => c.FullscreenPresetName = _ddFsPreset.SelectedItem); };
            cardAuto.Controls.Add(_ddFsPreset);

            _togGameBlur = CreateToggle(cardAuto, "零接触监控游戏进程显示模糊封面背景（数据不变）", 20, 134, 476, v => ApplyChange(c => c.GameBlurBackdrop = v));

            AddFieldLabel(cardAuto, "背景明暗", 20, 164, 68);
            _sldGameBgBright = new MonoSlider { Location = new Point(92, 163), Size = new Size(348, 24), Minimum = 20, Maximum = 100, BackColor = BgCard };
            _sldGameBgBright.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblGameBgBrightVal.Text = _sldGameBgBright.Value + "%";
                ApplyChange(c => c.GameBgBrightness = _sldGameBgBright.Value);
            };
            cardAuto.Controls.Add(_sldGameBgBright);
            _lblGameBgBrightVal = AddValueLabel(cardAuto, "75%", 446, 164, 50, TextPrimary);

            AddHairline(cardAuto, 20, 192, rw - 40);

            _togNightDim = CreateToggle(cardAuto, "定时 / 夜间自动降亮度", 20, 201, 224, v => ApplyChange(c => c.NightDimEnabled = v));

            string[] hours = new string[24];
            for (int h = 0; h < 24; h++) hours[h] = h.ToString("00") + ":00";

            _ddNightStart = new MonoDropdown { Location = new Point(264, 200), Size = new Size(100, 28), BackColor = BgCard };
            _ddNightStart.SetItems(hours);
            _ddNightStart.SelectedChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int h;
                string sel = _ddNightStart.SelectedItem ?? "";
                if (sel.Length >= 2 && int.TryParse(sel.Substring(0, 2), out h))
                    ApplyChange(c => c.NightStartHour = h);
            };
            cardAuto.Controls.Add(_ddNightStart);

            cardAuto.Controls.Add(new Label
            {
                Text = "至",
                ForeColor = TextDim,
                BackColor = BgCard,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(366, 203),
                Size = new Size(28, 22),
                TextAlign = ContentAlignment.MiddleCenter
            });

            _ddNightEnd = new MonoDropdown { Location = new Point(396, 200), Size = new Size(100, 28), BackColor = BgCard };
            _ddNightEnd.SetItems(hours);
            _ddNightEnd.SelectedChanged += (s, e) =>
            {
                if (_updatingUi) return;
                int h;
                string sel = _ddNightEnd.SelectedItem ?? "";
                if (sel.Length >= 2 && int.TryParse(sel.Substring(0, 2), out h))
                    ApplyChange(c => c.NightEndHour = h);
            };
            cardAuto.Controls.Add(_ddNightEnd);

            AddFieldLabel(cardAuto, "夜间亮度", 20, 234, 68);
            _sldNightBright = new MonoSlider { Location = new Point(92, 233), Size = new Size(348, 24), Minimum = 0, Maximum = 100, BackColor = BgCard };
            _sldNightBright.ValueChanged += (s, e) =>
            {
                if (_updatingUi) return;
                _lblNightBrightVal.Text = _sldNightBright.Value + "%";
                ApplyChange(c => c.NightBrightness = _sldNightBright.Value);
            };
            cardAuto.Controls.Add(_sldNightBright);
            _lblNightBrightVal = AddValueLabel(cardAuto, "25%", 446, 234, 50, TextPrimary);

            var autoStatusPill = new RoundedCard
            {
                Location = new Point(20, 265),
                Size = new Size(476, 26),
                FillColor = BgSubtle,
                BorderColor = BorderHair,
                Radius = UiTheme.RadiusControl,
                DrawElevationSheen = false
            };
            cardAuto.Controls.Add(autoStatusPill);

            _lblAutoStatus = new Label
            {
                Text = "左右拖动「音乐背景 / 游戏背景」调整优先级（默认背景固定最底层）",
                Font = new Font("Microsoft YaHei UI", 7.9f),
                ForeColor = TextDim,
                BackColor = BgSubtle,
                Location = new Point(10, 3),
                Size = new Size(456, 20),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            autoStatusPill.Controls.Add(_lblAutoStatus);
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
                    if (target.Equals(_config.LockPresetName, StringComparison.OrdinalIgnoreCase))
                        _config.LockPresetName = "";
                    if (target.Equals(_config.FullscreenPresetName, StringComparison.OrdinalIgnoreCase))
                        _config.FullscreenPresetName = "";
                    _overridePresetName = "";
                    _overridePresetCfg = null;
                    _config.Save(_configPath);
                    _configDirty = false;
                }
                RefreshPresetList();
                SyncUiFromConfig();
            }
        }

        private void AddCardTitle(Control parent, string title, int width = 440, FluentIcon icon = FluentIcon.None)
        {
            parent.Controls.Add(new FluentSectionHeader
            {
                Text = title,
                Icon = icon,
                ForeColor = TextPrimary,
                BackColor = BgCard,
                Location = new Point(20, 12),
                Size = new Size(width, 22)
            });
        }

        private void AddFieldLabel(Control parent, string text, int x, int y, int width = 62)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                Font = new Font("Microsoft YaHei UI", 8.6f),
                ForeColor = TextSecondary,
                BackColor = BgCard,
                Location = new Point(x, y),
                Size = new Size(width, 22),
                TextAlign = ContentAlignment.MiddleLeft
            });
        }

        private Label AddValueLabel(Control parent, string text, int x, int y, int w, Color col)
        {
            var lbl = new Label
            {
                Text = text,
                ForeColor = col,
                BackColor = BgCard,
                Font = new Font("Bahnschrift", 10f, FontStyle.Bold),
                Location = new Point(x, y),
                Size = new Size(w, 22),
                TextAlign = ContentAlignment.MiddleRight
            };
            parent.Controls.Add(lbl);
            return lbl;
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

        private ColorChip CreateChip(Control parent, string text, int x, int y, Action onClick, int width = 113)
        {
            var chip = new ColorChip { Text = text, Location = new Point(x, y), Size = new Size(width, 28), BackColor = BgCard };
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
                _togAntiBurnIn.Checked = _config.AntiBurnIn;
                _togAutoStart.Checked = !_previewOnly && IsAutoStartEnabled();
                _ddFont.SelectedItem = _config.FontFamily;

                _chipTime.SwatchColor = AppConfig.ParseColor(_config.TimeColor, Color.White);
                _chipDate.SwatchColor = AppConfig.ParseColor(_config.DateColor, Color.FromArgb(156, 163, 175));
                _chipCpu.SwatchColor = AppConfig.ParseColor(_config.CpuLabelColor, Color.FromArgb(229, 231, 235));
                _chipGpu.SwatchColor = AppConfig.ParseColor(_config.GpuLabelColor, Color.FromArgb(212, 212, 216));
                _chipTime.Invalidate(); _chipDate.Invalidate(); _chipCpu.Invalidate(); _chipGpu.Invalidate();

                // Tab 1: Dial Layout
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

                // Tab 2: Media & Audio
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

                // Tab 3: Music & Automation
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
                _btnScreenToggle.NormalBg = UiTheme.Accent;
                _btnScreenToggle.HoverBg = UiTheme.AccentHover;
                _btnScreenToggle.BorderColor = UiTheme.Accent;
                _btnScreenToggle.TextColor = UiTheme.AccentText;
            }
            else
            {
                _btnScreenToggle.Text = "屏幕：已关闭";
                _btnScreenToggle.NormalBg = UiTheme.BgControl;
                _btnScreenToggle.HoverBg = UiTheme.BgControlHover;
                _btnScreenToggle.BorderColor = UiTheme.BorderControl;
                _btnScreenToggle.TextColor = TextSecondary;
            }
            _btnScreenToggle.Invalidate();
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
            if (_saveTimer != null)
            {
                _saveTimer.Stop();
                _saveTimer.Start();
            }
            else
            {
                FlushConfigSave();
            }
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
                    ApplyChange(c =>
                    {
                        c.BackgroundImage = dlg.FileName;
                        c.BgZoom = 1.0f;
                        c.BgOffsetX = 0f;
                        c.BgOffsetY = 0f;
                    });
                    SyncUiFromConfig();
                }
            }
        }

        private AppConfig ResolveEffectiveConfigLocked(DateTime now, DateTime utcNow, out bool effScreenOn, out int effBrightness, out bool forceMusic, out Bitmap activeGameBg, out string autoNote)
        {
            AppConfig eff = _config;
            effScreenOn = _config.ScreenOn;
            effBrightness = _config.Brightness;
            forceMusic = false;
            activeGameBg = null;
            autoNote = "";

            // 1. Lock Screen / Display Off rule (highest system-level priority)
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
                    if (p != null)
                    {
                        eff = p;
                        effBrightness = p.Brightness;
                        autoNote = "锁屏切换方案: " + _config.LockPresetName;
                    }
                }
            }
            // 2. Fullscreen Game / App preset override rule (also stays locked while game process runs!)
            else if (_config.FullscreenAutoSwitch && (_automation.IsFullscreenActive || _automation.IsGameRunning) && !string.IsNullOrEmpty(_config.FullscreenPresetName))
            {
                var p = GetCachedOverridePreset(_config.FullscreenPresetName);
                if (p != null)
                {
                    eff = p;
                    effBrightness = p.Brightness;
                    string srcApp = _automation.IsGameRunning ? _automation.ActiveGameName : _automation.FullscreenAppName;
                    autoNote = "游戏/全屏联动 (" + (string.IsNullOrEmpty(srcApp) ? "全屏" : srcApp) + ") -> " + _config.FullscreenPresetName;
                }
            }

            // 3. Night auto-dimming rule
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

            // 4. User-configurable 3-layer display priority: music / game / default
            bool musicAvailable = effScreenOn && _mediaMonitor != null &&
                                  _mediaMonitor.ShouldDisplayMusicMode(_config.MusicAutoSwitch, _config.MusicPauseGraceSec, utcNow);
            bool gameAvailable = effScreenOn && _config.GameBlurBackdrop && _automation.IsGameRunning;

            if (!gameAvailable)
                _gameBackdrop.Clear();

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
                            if (string.IsNullOrEmpty(autoNote))
                                autoNote = "音乐模式生效中（按优先级）";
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
                    else // "default"
                    {
                        // Default/custom background wins over any lower-ranked layer
                        break;
                    }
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
            if (inTransition)
                return 33; // ~30 FPS silky cross-fade transition
            if (eff.AudioSpectrumEnabled && _audioSpectrum != null && (_audioSpectrum.IsActive || _audioSpectrum.HasVisibleEnergy))
                return 36; // ~28 FPS smooth audio spectrum
            if ((forceMusic || eff.DialLayout == 5) && eff.MusicStyle == 0 && eff.MusicSpinVinyl && musicPlaying)
                return 36; // ~28 FPS smooth vinyl rotation
            if (_renderer.IsVideo)
                return Math.Max(32, 1000 / Math.Max(10, Math.Min(30, eff.VideoFps)));
            if (_renderer.IsAnimatedMedia)
                return Math.Max(34, (int)(75f / Math.Max(0.5f, eff.MediaSpeed)));
            if (forceMusic || eff.DialLayout == 5)
                return 250;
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
                try
                {
                    waitMs = PushOneFrame();
                }
                catch (Exception ex)
                {
                    if (!_disposing) WriteDiagLog("Worker Error: " + ex.Message);
                }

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
                    if (_config.FullscreenAutoSwitch || _config.GameBlurBackdrop)
                        _automation.PollFullscreen(_config.GameBlurBackdrop || _config.FullscreenAutoSwitch);
                    else
                    {
                        _automation.IsFullscreenActive = false;
                        _automation.ClearGameState();
                    }
                }

                mediaSnap = _mediaMonitor != null ? _mediaMonitor.GetSnapshot() : null;
                bool musicPlaying = mediaSnap != null && mediaSnap.IsPlaying;

                lock (_lock)
                {
                    if (_disposing) return 500;

                    // Proactively reset stale WinUSB handle after Windows Sleep/Hibernate resume
                    if (_automation.ResumeReconnectPending)
                    {
                        _automation.ResumeReconnectPending = false;
                        _usb.Disconnect();
                        Interlocked.Exchange(ref _lastUsbConnectAttemptMs, -100000);
                        _lastFrameKey = "";
                        WriteDiagLog("System resumed from sleep: refreshing USB connection");
                    }

                    if ((!_sensors.HwInfoReady || !_sensors.NvmlReady) &&
                        _sensorRetryCount < 6 &&
                        (monoMs - _lastSensorRetryMs) >= 10000)
                    {
                        _lastSensorRetryMs = monoMs;
                        _sensorRetryCount++;
                        _sensors.Initialize();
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

                    if ((monoMs - _lastSensorReadMs) >= sensorMinInterval)
                    {
                        _lastData = _sensors.Read();
                        _lastSensorReadMs = monoMs;
                    }
                    data = _lastData;

                    // Advance vinyl rotation angle smoothly (only in Classic Vinyl style 0!)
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

                    // Throttled USB reconnect (1.5s backoff when unplugged, instant on WM_DEVICECHANGE hotplug)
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

                    // Detect major scene switches and trigger a silky 320ms cross-fade transition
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
                        ? ((float)transElapsed / TransitionDurationMs)
                        : 1f;
                    bool inTransition = effScreenOn && transitionProgress < 0.995f;

                    nextWaitMs = effScreenOn ? EffectiveIntervalMs(eff, forceMusic, musicPlaying, inTransition) : 500;

                    // Dirty-frame check for static screens (zero GDI/JPEG overhead + monotonic 1.0s USB keep-alive)
                    int cInt = data.CpuTemp.HasValue ? (int)Math.Round(data.CpuTemp.Value) : -999;
                    int gInt = data.GpuTemp.HasValue ? (int)Math.Round(data.GpuTemp.Value) : -999;
                    int cuInt = data.CpuUsage.HasValue ? (int)Math.Round(data.CpuUsage.Value) : -1;
                    int guInt = data.GpuUsage.HasValue ? (int)Math.Round(data.GpuUsage.Value) : -1;
                    int rmInt = data.RamUsage.HasValue ? (int)Math.Round(data.RamUsage.Value) : -1;
                    int shiftStep = eff.AntiBurnIn ? FrameRenderer.GetPixelShiftStep(now) : 0;
                    string timeKey = eff.ShowSeconds ? now.ToString("HHmmss") : now.ToString("HHmm");
                    string mediaKey = (forceMusic || eff.DialLayout == 5) && mediaSnap != null
                        ? (mediaSnap.Title + "|" + mediaSnap.CoverRevision + "|" + (int)mediaSnap.GetInterpolatedPositionSec(utcNow) + "|" + mediaSnap.IsPlaying)
                        : "";
                    string frameKey = _configRev + "|" + eff.ActivePreset + "|" + eff.DialLayout + "|" + forceMusic + "|" + gameBgRev + "|" +
                                      shiftStep + "|" + (inTransition ? "T" : "S") + "|" + timeKey + "|" + now.Day + "|" + cInt + "|" + gInt + "|" + cuInt + "|" + guInt + "|" + rmInt + "|" +
                                      (effScreenOn ? effBrightness : 0) + "|" + eff.SleepMode + "|" + mediaKey;

                    bool dynamicFrame = effScreenOn && (inTransition || _renderer.IsAnimatedMedia || spectrumMoving || spinningVinyl);
                    bool needHeartbeat = (monoMs - _lastUsbPushMs) >= 1000;
                    bool previewNeedsInit = wantPreview && !_previewHasFrame;
                    bool isStaticUnchanged = !dynamicFrame && connected && !previewNeedsInit && frameKey == _lastFrameKey;

                    if (isStaticUnchanged)
                    {
                        if (!needHeartbeat)
                        {
                            didSkip = true;
                            sendOk = true;
                        }
                        else if (_usb.CanResendLastFrame && _usb.ResendLastFrame())
                        {
                            _lastUsbPushMs = monoMs;
                            didSkip = true;
                            sendOk = true;
                        }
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

                        if (wantPreview && canvas != null)
                            uiPreviewBmp = new Bitmap(canvas);

                        if (connected && canvas != null)
                        {
                            canvas.RotateFlip(RotateFlipType.Rotate180FlipNone);
                            int jpgLen;
                            byte[] jpgBuf = _renderer.EncodeJpegToBuffer(canvas, out jpgLen, dynamicFrame);
                            sendOk = _usb.SendFrame(jpgBuf, jpgLen, effScreenOn ? effBrightness : 0, eff.SleepMode);
                            if (sendOk)
                            {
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

                // Atomic single-slot handoff: never queues multiple 875KB preview Bitmaps if UI is busy
                if (uiPreviewBmp != null)
                {
                    lock (_previewLock)
                    {
                        if (_pendingPreviewBmp != null) _pendingPreviewBmp.Dispose();
                        _pendingPreviewBmp = uiPreviewBmp;
                        uiPreviewBmp = null;
                    }
                }

                if (Interlocked.CompareExchange(ref _uiUpdateQueued, 1, 0) == 0)
                {
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            Interlocked.Exchange(ref _uiUpdateQueued, 0);
                            Bitmap latestBmp = null;
                            lock (_previewLock)
                            {
                                latestBmp = _pendingPreviewBmp;
                                _pendingPreviewBmp = null;
                            }

                            if (IsDisposed || _disposing)
                            {
                                if (latestBmp != null) latestBmp.Dispose();
                                return;
                            }

                            if (latestBmp != null)
                            {
                                _preview.SetFrame(latestBmp, effScreenOn, effBrightness);
                                _previewHasFrame = true;
                            }

                            string cpuStr = data.CpuTemp.HasValue ? Math.Round(data.CpuTemp.Value).ToString("0") + "°C" : "--°C";
                            string gpuStr = data.GpuTemp.HasValue ? Math.Round(data.GpuTemp.Value).ToString("0") + "°C" : "--°C";
                            _lblLiveTemps.Text = string.Format("CPU {0}   ·   GPU {1}", cpuStr, gpuStr);

                            if (!string.IsNullOrEmpty(autoNote))
                                _lblAutoStatus.Text = "●  当前触发: " + autoNote;
                            else
                                _lblAutoStatus.Text = "左右拖动「音乐背景 / 游戏背景」调整优先级（默认背景固定最底层）";

                            if (mediaSnap != null && mediaSnap.HasSession && !string.IsNullOrEmpty(mediaSnap.Title))
                            {
                                string st = mediaSnap.IsPlaying ? "♫  播放中: " : "❚❚  已暂停: ";
                                string art = string.IsNullOrEmpty(mediaSnap.Artist) ? "" : (" — " + mediaSnap.Artist);
                                _lblMusicLive.Text = st + mediaSnap.Title + art + (string.IsNullOrEmpty(mediaSnap.SourceApp) ? "" : (" [" + mediaSnap.SourceApp + "]"));
                            }
                            else
                            {
                                _lblMusicLive.Text = "♫  等待音乐播放（网易云 / QQ音乐 / Spotify / 酷狗 / Apple Music）";
                            }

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
                    catch
                    {
                        Interlocked.Exchange(ref _uiUpdateQueued, 0);
                    }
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

        private void OnSystemSessionEnding(object sender, SessionEndingEventArgs e)
        {
            PerformGracefulShutdownBlackout();
        }

        private void PerformGracefulShutdownBlackout()
        {
            if (_previewOnly) return;
            if (Interlocked.CompareExchange(ref _shutdownHandled, 1, 0) != 0) return;

            try
            {
                _forceExit = true;
                _disposing = true;
                try { _wakeEvent.Set(); } catch { }
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    try { _workerThread.Join(400); } catch { }
                }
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
                "    <Description>MSI MPG CORELIQUID P22 自定义同屏显示（时间/CPU/GPU/黑胶音乐）</Description>\r\n" +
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
                if (enable) CreateAutoStartTaskXml();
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
                using (var sq = UiUtil.RoundedRect(1, 1, 30, 30, 7.5f))
                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(52, 57, 68), Color.FromArgb(26, 29, 36), 135f))
                using (var rim = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
                {
                    g.FillPath(bg, sq);
                    g.DrawPath(rim, sq);
                }
                using (var accentPen = new Pen(UiTheme.Accent, 2.2f))
                    g.DrawEllipse(accentPen, 5, 5, 22, 22);
                using (var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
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
                if (!_previewOnly)
                {
                    try { SystemEvents.SessionEnding -= OnSystemSessionEnding; } catch { }
                }
                FlushConfigSave();
                _disposing = true;
                try { _wakeEvent.Set(); } catch { }
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    try { _workerThread.Join(1500); } catch { }
                }
                try { _wakeEvent.Dispose(); } catch { }
                if (_saveTimer != null) { _saveTimer.Stop(); _saveTimer.Dispose(); _saveTimer = null; }
                lock (_previewLock)
                {
                    if (_pendingPreviewBmp != null) { _pendingPreviewBmp.Dispose(); _pendingPreviewBmp = null; }
                }
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Icon = null; _trayIcon.Dispose(); }
                if (_trayMenu != null) _trayMenu.Dispose();
                Icon = null;
                if (_appIcon != null) _appIcon.Dispose();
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

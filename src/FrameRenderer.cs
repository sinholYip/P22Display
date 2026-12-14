using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace P22Display
{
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
        private int[] _gifDelaysMs;
        private double _gifAccumMs;
        private readonly Stopwatch _gifClock = new Stopwatch();
        private string _loadedBgPath = "";
        private readonly ImageCodecInfo _jpegCodec;

        private Bitmap _canvas;
        private Bitmap _lastUnrotated;
        private Bitmap _transitionFrom;
        private Bitmap _transitionBlend;
        private Bitmap _staticBase;
        private Bitmap _vinylDiscCache;
        private string _staticBaseKey = "";
        private readonly MemoryStream _jpegStream = new MemoryStream(65536);
        private EncoderParameters _jpegParams;
        private EncoderParameter _jpegQualityParam;
        private int _cachedQuality = -1;

        private static readonly Point[] BurnInOrbit =
        {
            new Point(0, 0), new Point(2, 0), new Point(2, 2), new Point(0, 2),
            new Point(-2, 2), new Point(-2, 0), new Point(-2, -2), new Point(0, -2)
        };

        private string _cachedFontKey = "";
        private Font _dateFont, _timeFont, _lblFont, _valFont, _unitFont;
        private Font _smallFont, _gridValFont, _gridLblFont, _titleFont, _artistFont, _microFont;

        public bool IsAnimatedMedia { get { return _isAnimatedGif || (_videoPlayer != null && _videoPlayer.IsLoaded); } }
        public bool IsVideo { get { return _videoPlayer != null && _videoPlayer.IsLoaded; } }

        public void AdvanceVideoFrames(int count)
        {
            if (_videoPlayer == null || !_videoPlayer.IsLoaded) return;
            for (int i = 0; i < count; i++)
                _videoPlayer.ReadNextFrame();
        }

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
        }

        private void InvalidateStaticBase()
        {
            if (_staticBase != null) { _staticBase.Dispose(); _staticBase = null; }
            _staticBaseKey = "";
        }

        private void EnsureFonts()
        {
            string key = _cfg.FontFamily + "|" + _cfg.ShowSeconds + "|" +
                         _cfg.TimeFontScale.ToString("0.00") + "|" + _cfg.TempFontScale.ToString("0.00") + "|" + _cfg.DialLayout;
            if (_timeFont != null && _cachedFontKey == key)
                return;

            DisposeFonts();
            _cachedFontKey = key;

            float tScale = _cfg.TimeFontScale;
            float vScale = _cfg.TempFontScale;

            float baseTime = _cfg.ShowSeconds ? 84f : 114f;
            if (_cfg.DialLayout == 1) baseTime = _cfg.ShowSeconds ? 92f : 132f; // Minimal Clock
            else if (_cfg.DialLayout == 2) baseTime = _cfg.ShowSeconds ? 52f : 68f; // Four-Grid
            else if (_cfg.DialLayout == 3) baseTime = _cfg.ShowSeconds ? 56f : 76f; // Dual Gauge

            _dateFont = CreateFont("Microsoft YaHei UI", Math.Max(14f, 24f * (0.7f + 0.3f * tScale)), FontStyle.Bold);
            _timeFont = CreateFont(_cfg.FontFamily, Math.Max(30f, baseTime * tScale), FontStyle.Bold);
            _lblFont = CreateFont(_cfg.FontFamily, Math.Max(16f, 26f * (0.7f + 0.3f * vScale)), FontStyle.Bold);
            _valFont = CreateFont(_cfg.FontFamily, Math.Max(28f, 64f * vScale), FontStyle.Bold);
            _unitFont = CreateFont(_cfg.FontFamily, Math.Max(14f, 24f * vScale), FontStyle.Bold);

            _smallFont = CreateFont(_cfg.FontFamily, Math.Max(16f, 22f * vScale), FontStyle.Bold);
            _gridValFont = CreateFont(_cfg.FontFamily, Math.Max(26f, 44f * vScale), FontStyle.Bold);
            _gridLblFont = CreateFont("Microsoft YaHei UI", Math.Max(13f, 17f * (0.75f + 0.25f * vScale)), FontStyle.Bold);
            _titleFont = CreateFont("Microsoft YaHei UI", 24f, FontStyle.Bold);
            _artistFont = CreateFont("Microsoft YaHei UI", 17f, FontStyle.Regular);
            _microFont = CreateFont(_cfg.FontFamily, 16f, FontStyle.Bold);
        }

        private void DisposeFonts()
        {
            DisposeFont(ref _dateFont);
            DisposeFont(ref _timeFont);
            DisposeFont(ref _lblFont);
            DisposeFont(ref _valFont);
            DisposeFont(ref _unitFont);
            DisposeFont(ref _smallFont);
            DisposeFont(ref _gridValFont);
            DisposeFont(ref _gridLblFont);
            DisposeFont(ref _titleFont);
            DisposeFont(ref _artistFont);
            DisposeFont(ref _microFont);
        }

        private static void DisposeFont(ref Font f)
        {
            if (f != null) { f.Dispose(); f = null; }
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
            _gifDelaysMs = null;
            _gifAccumMs = 0;
            _gifClock.Reset();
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
                    if (_isAnimatedGif)
                    {
                        _gifDelaysMs = ExtractGifDelays(_bgImage, _gifFrameCount);
                        _gifClock.Restart();
                    }
                }
                catch { _isAnimatedGif = false; }
            }
            catch
            {
                if (_bgImage != null) { _bgImage.Dispose(); _bgImage = null; }
                if (_bgStream != null) { _bgStream.Dispose(); _bgStream = null; }
            }
        }

        private static int[] ExtractGifDelays(Image img, int count)
        {
            int[] delays = new int[count];
            for (int i = 0; i < count; i++) delays[i] = 80;
            try
            {
                const int PropertyTagFrameDelay = 0x5100;
                var prop = img.GetPropertyItem(PropertyTagFrameDelay);
                if (prop != null && prop.Value != null)
                {
                    int n = Math.Min(count, prop.Value.Length / 4);
                    for (int i = 0; i < n; i++)
                    {
                        int cs = BitConverter.ToInt32(prop.Value, i * 4);
                        int ms = cs * 10;
                        delays[i] = ms < 25 ? 80 : ms;
                    }
                }
            }
            catch { }
            return delays;
        }

        public bool HasLastFrame { get { return _lastUnrotated != null; } }

        public void BeginTransitionFromLastFrame()
        {
            if (_lastUnrotated == null) return;
            if (_transitionFrom == null)
                _transitionFrom = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(_transitionFrom))
                g.DrawImageUnscaled(_lastUnrotated, 0, 0);
        }

        public static int GetPixelShiftStep(DateTime now)
        {
            return (int)((now.Ticks / (TimeSpan.TicksPerMinute * 3)) % BurnInOrbit.Length);
        }

        public Bitmap RenderIntoCanvas(
            DateTime now,
            SensorData data,
            MediaSnapshot media,
            Bitmap mediaCover,
            Bitmap mediaFull540,
            Bitmap mediaBlurredBg,
            float[] spectrum,
            float bassLevel,
            float vinylAngleDeg,
            bool forceMusicMode,
            bool applyRotation,
            Bitmap gameBackdrop = null,
            bool enablePixelShift = false,
            float transitionProgress = 1f)
        {
            EnsureFonts();
            bool renderMusic = forceMusicMode || (_cfg.DialLayout == 5);

            using (var g = Graphics.FromImage(_canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (renderMusic)
                {
                    DrawMusicMode(g, now, media, mediaCover, mediaFull540, mediaBlurredBg, spectrum, bassLevel, vinylAngleDeg);
                }
                else
                {
                    bool useGameBackdrop = gameBackdrop != null;
                    bool useStaticCache = !useGameBackdrop && !IsAnimatedMedia && !_cfg.AudioSpectrumEnabled;
                    if (useStaticCache)
                    {
                        EnsureStaticBase();
                        g.DrawImageUnscaled(_staticBase, 0, 0);
                    }
                    else
                    {
                        if (useGameBackdrop)
                            g.DrawImageUnscaled(gameBackdrop, 0, 0);
                        else
                            DrawBackground(g);
                        if (_cfg.ShowRing && _cfg.DialLayout != 4)
                            DrawOuterRing(g, bassLevel);
                        if (_cfg.DialLayout == 0)
                            DrawClassicDivider(g);
                    }

                    // Audio spectrum behind/around foreground telemetry
                    if (_cfg.AudioSpectrumEnabled && spectrum != null)
                        DrawAudioSpectrum(g, spectrum, bassLevel, false, null);

                    // Subtle ±2px orbital anti-burn-in pixel shift on static foreground telemetry
                    GraphicsState shiftState = null;
                    if (enablePixelShift && _cfg.AntiBurnIn)
                    {
                        Point pt = BurnInOrbit[GetPixelShiftStep(now)];
                        if (pt.X != 0 || pt.Y != 0)
                        {
                            shiftState = g.Save();
                            g.TranslateTransform(pt.X, pt.Y);
                        }
                    }

                    switch (_cfg.DialLayout)
                    {
                        case 1:
                            DrawMinimalClockLayout(g, now, data);
                            break;
                        case 2:
                            DrawFourGridLayout(g, now, data);
                            break;
                        case 3:
                            DrawDualGaugeLayout(g, now, data);
                            break;
                        case 4:
                            DrawPureBackgroundLayout(g, now);
                            break;
                        default:
                            DrawClassicDateAndTime(g, now);
                            DrawClassicTemperatures(g, data.CpuTemp, data.GpuTemp);
                            break;
                    }

                    if (shiftState != null)
                        g.Restore(shiftState);
                }
            }

            // Smooth 320ms cross-fade blend before rotation
            if (transitionProgress < 0.995f && _transitionFrom != null)
            {
                float t = transitionProgress < 0f ? 0f : transitionProgress;
                float inv = 1f - t;
                float eased = 1f - inv * inv * inv; // cubic ease-out

                if (_transitionBlend == null)
                    _transitionBlend = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);

                using (var gb = Graphics.FromImage(_transitionBlend))
                using (var ia = new ImageAttributes())
                {
                    gb.DrawImageUnscaled(_transitionFrom, 0, 0);
                    var cm = new ColorMatrix { Matrix33 = eased };
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    gb.DrawImage(_canvas, new Rectangle(0, 0, Size, Size), 0, 0, Size, Size, GraphicsUnit.Pixel, ia);
                }
                using (var gc = Graphics.FromImage(_canvas))
                    gc.DrawImageUnscaled(_transitionBlend, 0, 0);
            }

            // Snapshot upright unrotated frame for the next smooth scene transition
            if (_lastUnrotated == null)
                _lastUnrotated = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
            using (var gl = Graphics.FromImage(_lastUnrotated))
                gl.DrawImageUnscaled(_canvas, 0, 0);

            if (applyRotation) ApplyRotation(_canvas, _cfg.Rotation);
            return _canvas;
        }

        public Bitmap RenderBitmap(DateTime now, SensorData data, MediaSnapshot media, float[] spectrum, float bassLevel, bool applyRotation)
        {
            return new Bitmap(RenderIntoCanvas(now, data, media, null, null, null, spectrum, bassLevel, 24f, false, applyRotation));
        }

        private void EnsureStaticBase()
        {
            string key = (_loadedBgPath ?? "") + "|" + _cfg.BackgroundDim.ToString("0.00") + "|" +
                         _cfg.BgZoom.ToString("0.00") + "|" + _cfg.BgOffsetX.ToString("0.00") + "|" + _cfg.BgOffsetY.ToString("0.00") + "|" +
                         _cfg.ShowRing + "|" + _cfg.DialLayout + "|" + _cfg.TimeOffsetY + "|" + _cfg.TempOffsetY + "|" +
                         _cfg.CpuLabelColor + "|" + _cfg.GpuLabelColor;
            if (_staticBase != null && _staticBaseKey == key) return;

            if (_staticBase != null) _staticBase.Dispose();
            _staticBase = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(_staticBase))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                DrawBackground(g);
                if (_cfg.ShowRing && _cfg.DialLayout != 4) DrawOuterRing(g, 0f);
                if (_cfg.DialLayout == 0) DrawClassicDivider(g);
            }
            _staticBaseKey = key;
        }

        public byte[] EncodeJpegToBuffer(Bitmap bmp, out int length, bool isDynamicFrame = false)
        {
            _jpegStream.Position = 0;
            _jpegStream.SetLength(0);

            int targetQuality = isDynamicFrame ? Math.Min(_cfg.JpegQuality, 82) : _cfg.JpegQuality;
            if (targetQuality < 50) targetQuality = 50;
            if (targetQuality > 100) targetQuality = 100;

            if (_jpegCodec != null)
            {
                if (_jpegParams == null || _cachedQuality != targetQuality)
                {
                    if (_jpegParams != null) _jpegParams.Dispose();
                    if (_jpegQualityParam != null) _jpegQualityParam.Dispose();
                    _jpegParams = new EncoderParameters(1);
                    _jpegQualityParam = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)targetQuality);
                    _jpegParams.Param[0] = _jpegQualityParam;
                    _cachedQuality = targetQuality;
                }
                bmp.Save(_jpegStream, _jpegCodec, _jpegParams);
            }
            else bmp.Save(_jpegStream, ImageFormat.Jpeg);

            length = (int)_jpegStream.Length;
            return _jpegStream.GetBuffer();
        }

        public byte[] EncodeBlackJpegToBuffer(out int length)
        {
            using (var black = new Bitmap(Size, Size, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(black))
                    g.Clear(Color.Black);
                return EncodeJpegToBuffer(black, out length, true);
            }
        }

        // ==================== BACKGROUND WITH ZOOM / PAN / SPEED ====================

        private void DrawBackground(Graphics g)
        {
            Image frameSrc = null;

            if (_videoPlayer != null && _videoPlayer.IsLoaded)
            {
                frameSrc = _videoPlayer.ReadFramePaced(_cfg.MediaSpeed);
            }
            else if (_bgImage != null)
            {
                if (_isAnimatedGif && _gifFrameCount > 1)
                {
                    try
                    {
                        double dt = _gifClock.Elapsed.TotalMilliseconds;
                        _gifClock.Restart();
                        if (dt > 500) dt = 500;
                        float spd = _cfg.MediaSpeed < 0.25f ? 0.25f : _cfg.MediaSpeed;
                        _gifAccumMs += dt * spd;
                        int delay = (_gifDelaysMs != null && _gifFrameIndex < _gifDelaysMs.Length) ? _gifDelaysMs[_gifFrameIndex] : 80;
                        while (_gifAccumMs >= delay)
                        {
                            _gifAccumMs -= delay;
                            _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrameCount;
                            delay = (_gifDelaysMs != null && _gifFrameIndex < _gifDelaysMs.Length) ? _gifDelaysMs[_gifFrameIndex] : 80;
                        }
                        var dim = new FrameDimension(_bgImage.FrameDimensionsList[0]);
                        _bgImage.SelectActiveFrame(dim, _gifFrameIndex);
                    }
                    catch { }
                }
                frameSrc = _bgImage;
            }

            if (frameSrc != null)
            {
                float iw = frameSrc.Width, ih = frameSrc.Height;
                float zoom = _cfg.BgZoom < 1.0f ? 1.0f : _cfg.BgZoom;
                float scale = Math.Max(Size / iw, Size / ih) * zoom;
                float dw = iw * scale, dh = ih * scale;

                float excessX = Math.Max(0f, (dw - Size) * 0.5f);
                float excessY = Math.Max(0f, (dh - Size) * 0.5f);
                float ox = (Size - dw) * 0.5f + _cfg.BgOffsetX * excessX;
                float oy = (Size - dh) * 0.5f + _cfg.BgOffsetY * excessY;

                g.Clear(Color.Black);
                g.DrawImage(frameSrc, ox, oy, dw, dh);

                if (_cfg.BackgroundDim > 0.01f)
                {
                    int alpha = (int)(_cfg.BackgroundDim * 255);
                    using (var dimBrush = new SolidBrush(Color.FromArgb(alpha, 8, 8, 8)))
                        g.FillRectangle(dimBrush, 0, 0, Size, Size);
                }
                return;
            }

            DrawCarbonRadialBg(g);
        }

        private static void DrawCarbonRadialBg(Graphics g)
        {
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

        private void DrawOuterRing(Graphics g, float bassLevel)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));

            bool bassPulse = _cfg.AudioSpectrumEnabled && _cfg.SpectrumStyle == 2 && bassLevel > 0.01f;
            float glowW = bassPulse ? (8f + bassLevel * 20f) : 8f;
            int glowA = bassPulse ? Math.Min(195, (int)(45 + bassLevel * 145)) : 45;
            float coreW = bassPulse ? (2.5f + bassLevel * 3.5f) : 2.5f;

            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Size, Size), Color.FromArgb(glowA, cpuCol), Color.FromArgb(glowA, gpuCol), 45f))
            using (var glowPen = new Pen(brush, glowW))
                g.DrawEllipse(glowPen, 16, 16, Size - 32, Size - 32);

            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Size, Size), Color.FromArgb(185, cpuCol), Color.FromArgb(145, gpuCol), 45f))
            using (var pen = new Pen(brush, coreW))
                g.DrawEllipse(pen, 16, 16, Size - 32, Size - 32);
        }

        // ==================== AUDIO SPECTRUM VISUALIZER ====================

        private void DrawAudioSpectrum(Graphics g, float[] spectrum, float bassLevel, bool musicMode, Color? overrideColor)
        {
            if (spectrum == null || spectrum.Length == 0) return;
            Color baseCol = overrideColor.HasValue ? overrideColor.Value : AppConfig.ParseColor(_cfg.SpectrumColor, Color.White);

            if (_cfg.SpectrumStyle == 2)
            {
                // Bass pulse halo
                if (bassLevel > 0.01f)
                {
                    int alpha = Math.Min(185, (int)(35 + bassLevel * 140));
                    float width = 5f + bassLevel * 18f;
                    using (var pen = new Pen(Color.FromArgb(alpha, baseCol), width))
                        g.DrawEllipse(pen, 22, 22, Size - 44, Size - 44);
                }
                return;
            }

            if (_cfg.SpectrumStyle == 1)
            {
                // Bottom symmetric bars inside circle
                int barCount = 24;
                float barW = 7f, gap = 5f;
                float totalW = barCount * barW + (barCount - 1) * gap;
                float startX = (Size - totalW) * 0.5f;
                float baseY = musicMode ? 506f : 494f;
                float maxH = musicMode ? 52f : 62f;

                for (int i = 0; i < barCount; i++)
                {
                    // Mirror from center outward for balanced visual
                    int mirror = Math.Abs(i - (barCount / 2)) * 2;
                    int idx = Math.Min(spectrum.Length - 1, mirror);
                    float v = spectrum[idx];
                    float h = Math.Max(4f, v * maxH);
                    float x = startX + i * (barW + gap);
                    float y = baseY - h;
                    int alpha = Math.Min(235, (int)(70 + v * 165));

                    using (var path = UiUtil.RoundedRect(x, y, barW, h, 3.5f))
                    using (var brush = new SolidBrush(Color.FromArgb(alpha, baseCol)))
                        g.FillPath(brush, path);
                }
                return;
            }

            // Style 0: 360-degree symmetrical radial ring spectrum
            int halfBars = 28;
            float cx = Size * 0.5f, cy = Size * 0.5f;
            float innerR = musicMode ? 228f : 230f;
            float maxLen = musicMode ? 28f : 28f;

            using (var pen = new Pen(baseCol, 3.4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;

                for (int i = 0; i < halfBars; i++)
                {
                    int bandIdx = Math.Min(spectrum.Length - 1, (int)((float)i / halfBars * (spectrum.Length - 4)));
                    float v = spectrum[bandIdx];
                    float len = 3f + v * maxLen;
                    int alpha = Math.Min(230, (int)(45 + v * 185));
                    pen.Color = Color.FromArgb(alpha, baseCol);

                    double degOffset = (i + 0.5) * (180.0 / halfBars);
                    // Right semicircle (top -> bottom) and mirrored Left semicircle
                    for (int side = -1; side <= 1; side += 2)
                    {
                        double rad = (-90.0 + side * degOffset) * Math.PI / 180.0;
                        float cos = (float)Math.Cos(rad);
                        float sin = (float)Math.Sin(rad);
                        float r0 = innerR - len * 0.35f;
                        float r1 = innerR + len * 0.65f;
                        g.DrawLine(pen, cx + cos * r0, cy + sin * r0, cx + cos * r1, cy + sin * r1);
                    }
                }
            }
        }

        // ==================== LAYOUT 0: CLASSIC MONITOR ====================

        private void DrawClassicDivider(Graphics g)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));

            int y = 272 + (_cfg.TimeOffsetY + _cfg.TempOffsetY) / 2;
            int x1 = 76, x2 = Size - 76;
            using (var brush = new LinearGradientBrush(new Point(x1, y), new Point(x2, y), Color.Transparent, Color.Transparent))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Positions = new float[] { 0f, 0.25f, 0.75f, 1f },
                    Colors = new Color[] { Color.FromArgb(0, cpuCol), Color.FromArgb(130, cpuCol), Color.FromArgb(130, gpuCol), Color.FromArgb(0, gpuCol) }
                };
                using (var pen = new Pen(brush, 2f)) g.DrawLine(pen, x1, y, x2, y);
            }

            int vy1 = 294 + _cfg.TempOffsetY;
            int vy2 = 436 + _cfg.TempOffsetY;
            using (var vBrush = new LinearGradientBrush(new Point(Size / 2, vy1), new Point(Size / 2, vy2 + 6),
                Color.FromArgb(80, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
            using (var vPen = new Pen(vBrush, 1.5f))
                g.DrawLine(vPen, Size / 2, vy1, Size / 2, vy2);
        }

        private void DrawClassicDateAndTime(Graphics g, DateTime now)
        {
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color dateCol = AppConfig.ParseColor(_cfg.DateColor, Color.FromArgb(156, 163, 175));
            float yOff = _cfg.TimeOffsetY;

            if (_cfg.ShowDate)
            {
                string dateText = FormatChineseDate(now);
                using (var shadowBrush = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                using (var dateBrush = new SolidBrush(dateCol))
                {
                    g.DrawString(dateText, _dateFont, shadowBrush, new RectangleF(0, 74 + yOff, Size, 38), UiUtil.SfCenter);
                    g.DrawString(dateText, _dateFont, dateBrush, new RectangleF(0, 72 + yOff, Size, 38), UiUtil.SfCenter);
                }
            }

            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            float timeY = (_cfg.ShowDate ? 122f : 98f) + yOff;

            using (var shadowBrush = new SolidBrush(Color.FromArgb(185, 0, 0, 0)))
            using (var timeBrush = new SolidBrush(timeCol))
            {
                g.DrawString(timeText, _timeFont, shadowBrush, new RectangleF(3, timeY + 3, Size, 138f), UiUtil.SfCenter);
                g.DrawString(timeText, _timeFont, timeBrush, new RectangleF(0, timeY, Size, 138f), UiUtil.SfCenter);
            }
        }

        private void DrawClassicTemperatures(Graphics g, double? cpuTemp, double? gpuTemp)
        {
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));
            DrawTempColumn(g, 166f, "CPU", cpuTemp, cpuCol, _cfg.TempOffsetY);
            DrawTempColumn(g, 374f, "GPU", gpuTemp, gpuCol, _cfg.TempOffsetY);
        }

        private void DrawTempColumn(Graphics g, float centerX, string label, double? temp, Color accent, float yOff)
        {
            using (var shadowBrush = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            using (var lblBrush = new SolidBrush(accent))
            {
                g.DrawString(label, _lblFont, shadowBrush, new RectangleF(centerX - 88, 294 + yOff, 180, 34), UiUtil.SfCenter);
                g.DrawString(label, _lblFont, lblBrush, new RectangleF(centerX - 90, 292 + yOff, 180, 34), UiUtil.SfCenter);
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
                float valY = 334f + yOff;

                g.DrawString(valStr, _valFont, shadowBrush, startX + 2, valY + 2, StringFormat.GenericTypographic);
                g.DrawString(valStr, _valFont, valBrush, startX, valY, StringFormat.GenericTypographic);

                float unitX = startX + valSz.Width - 1f, unitY = valY + 10f;
                g.DrawString("°C", _unitFont, shadowBrush, unitX + 2, unitY + 2, StringFormat.GenericTypographic);
                g.DrawString("°C", _unitFont, unitBrush, unitX, unitY, StringFormat.GenericTypographic);
            }

            if (_cfg.ShowTempBars)
                DrawTempBar(g, centerX - 61f, 418f + yOff, 122f, 7f, temp);
        }

        // ==================== LAYOUT 1: MINIMAL CLOCK ====================

        private void DrawMinimalClockLayout(Graphics g, DateTime now, SensorData data)
        {
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color dateCol = AppConfig.ParseColor(_cfg.DateColor, Color.FromArgb(161, 161, 170));
            float ty = _cfg.TimeOffsetY;
            float vy = _cfg.TempOffsetY;

            if (_cfg.ShowDate)
            {
                string dateText = FormatChineseDate(now);
                using (var sh = new SolidBrush(Color.FromArgb(165, 0, 0, 0)))
                using (var db = new SolidBrush(dateCol))
                {
                    g.DrawString(dateText, _dateFont, sh, new RectangleF(0, 128 + ty, Size, 36), UiUtil.SfCenter);
                    g.DrawString(dateText, _dateFont, db, new RectangleF(0, 126 + ty, Size, 36), UiUtil.SfCenter);
                }
            }

            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            float timeY = (_cfg.ShowDate ? 174f : 162f) + ty;
            using (var sh = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
            using (var tb = new SolidBrush(timeCol))
            {
                g.DrawString(timeText, _timeFont, sh, new RectangleF(3, timeY + 3, Size, 165f), UiUtil.SfCenter);
                g.DrawString(timeText, _timeFont, tb, new RectangleF(0, timeY, Size, 165f), UiUtil.SfCenter);
            }

            // Subtle translucent temperature pill at bottom
            string cStr = data.CpuTemp.HasValue ? Math.Round(data.CpuTemp.Value).ToString("0") + "°" : "--°";
            string gStr = data.GpuTemp.HasValue ? Math.Round(data.GpuTemp.Value).ToString("0") + "°" : "--°";
            float pw = 256f, ph = 42f, px = (Size - pw) * 0.5f, py = 376f + vy;
            using (var pill = UiUtil.RoundedRect(px, py, pw, ph, 21f))
            using (var bg = new SolidBrush(Color.FromArgb(128, 12, 12, 14)))
            using (var rim = new Pen(Color.FromArgb(65, 255, 255, 255), 1.2f))
            {
                g.FillPath(bg, pill);
                g.DrawPath(rim, pill);
            }

            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));
            using (var cb = new SolidBrush(cpuCol))
            using (var gb = new SolidBrush(gpuCol))
            using (var db = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
            {
                g.DrawString("CPU " + cStr, _smallFont, cb, new RectangleF(px + 10, py, pw * 0.5f - 14, ph), UiUtil.SfCenter);
                g.DrawString("·", _smallFont, db, new RectangleF(px, py, pw, ph), UiUtil.SfCenter);
                g.DrawString("GPU " + gStr, _smallFont, gb, new RectangleF(px + pw * 0.5f + 4, py, pw * 0.5f - 14, ph), UiUtil.SfCenter);
            }
        }

        // ==================== LAYOUT 2: FOUR-GRID TELEMETRY ====================

        private void DrawFourGridLayout(Graphics g, DateTime now, SensorData data)
        {
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color dateCol = AppConfig.ParseColor(_cfg.DateColor, Color.FromArgb(156, 163, 175));
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));
            float ty = _cfg.TimeOffsetY;
            float vy = _cfg.TempOffsetY;

            // Compact top header
            if (_cfg.ShowDate)
            {
                using (var db = new SolidBrush(dateCol))
                    g.DrawString(FormatChineseDate(now), _gridLblFont, db, new RectangleF(0, 56 + ty, Size, 24), UiUtil.SfCenter);
            }

            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            using (var sh = new SolidBrush(Color.FromArgb(180, 0, 0, 0)))
            using (var tb = new SolidBrush(timeCol))
            {
                float yTime = (_cfg.ShowDate ? 80f : 68f) + ty;
                g.DrawString(timeText, _timeFont, sh, new RectangleF(2, yTime + 2, Size, 78), UiUtil.SfCenter);
                g.DrawString(timeText, _timeFont, tb, new RectangleF(0, yTime, Size, 78), UiUtil.SfCenter);
            }

            // 2x2 rounded glass cards safely inside circular bezel
            float cardW = 174f, cardH = 104f, gapX = 14f, gapY = 14f;
            float leftX = (Size - (cardW * 2 + gapX)) * 0.5f;
            float rightX = leftX + cardW + gapX;
            float row1Y = 178f + vy;
            float row2Y = row1Y + cardH + gapY;

            string cpuTempStr = data.CpuTemp.HasValue ? Math.Round(data.CpuTemp.Value).ToString("0") + "°C" : "--°C";
            string gpuTempStr = data.GpuTemp.HasValue ? Math.Round(data.GpuTemp.Value).ToString("0") + "°C" : "--°C";
            string cpuUseStr = data.CpuUsage.HasValue ? Math.Round(data.CpuUsage.Value).ToString("0") + "%" : "--%";
            string gpuUseStr = data.GpuUsage.HasValue ? Math.Round(data.GpuUsage.Value).ToString("0") + "%" : "--%";
            string ramUseStr = data.RamUsage.HasValue ? Math.Round(data.RamUsage.Value).ToString("0") + "%" : "--%";

            DrawGridCard(g, leftX, row1Y, cardW, cardH, "CPU 温度", cpuTempStr, cpuCol, ResolveTempColor(data.CpuTemp),
                data.CpuTemp.HasValue ? (float)((data.CpuTemp.Value - 25.0) / 65.0) : -1f, true);

            DrawGridCard(g, rightX, row1Y, cardW, cardH, "GPU 温度", gpuTempStr, gpuCol, ResolveTempColor(data.GpuTemp),
                data.GpuTemp.HasValue ? (float)((data.GpuTemp.Value - 25.0) / 65.0) : -1f, true);

            DrawGridCard(g, leftX, row2Y, cardW, cardH, "CPU / GPU 负载",
                (data.CpuUsage.HasValue ? Math.Round(data.CpuUsage.Value).ToString("0") : "--") + "/" +
                (data.GpuUsage.HasValue ? Math.Round(data.GpuUsage.Value).ToString("0") + "%" : "--%"),
                cpuCol, Color.White,
                data.CpuUsage.HasValue ? (float)(data.CpuUsage.Value / 100.0) : -1f, false);

            DrawGridCard(g, rightX, row2Y, cardW, cardH, "内存占用", ramUseStr, gpuCol, Color.White,
                data.RamUsage.HasValue ? (float)(data.RamUsage.Value / 100.0) : -1f, false);

            // Subtle caption below grid
            using (var mb = new SolidBrush(Color.FromArgb(145, 255, 255, 255)))
                g.DrawString("CPU " + cpuUseStr + "  ·  GPU " + gpuUseStr, _microFont, mb, new RectangleF(0, row2Y + cardH + 14, Size, 24), UiUtil.SfCenter);
        }

        private void DrawGridCard(Graphics g, float x, float y, float w, float h, string title, string value, Color accent, Color valColor, float ratio, bool useTempGrad)
        {
            using (var p = UiUtil.RoundedRect(x, y, w, h, 16f))
            using (var bg = new SolidBrush(Color.FromArgb(148, 16, 16, 20)))
            using (var rim = new Pen(Color.FromArgb(56, 255, 255, 255), 1.1f))
            {
                g.FillPath(bg, p);
                g.DrawPath(rim, p);
            }

            using (var lb = new SolidBrush(accent))
                g.DrawString(title, _gridLblFont, lb, new RectangleF(x + 12, y + 10, w - 24, 22), UiUtil.SfCenter);

            using (var sh = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
            using (var vb = new SolidBrush(valColor))
            {
                g.DrawString(value, _gridValFont, sh, new RectangleF(x + 8, y + 36, w - 12, 46), UiUtil.SfCenter);
                g.DrawString(value, _gridValFont, vb, new RectangleF(x + 6, y + 34, w - 12, 46), UiUtil.SfCenter);
            }

            if (_cfg.ShowTempBars)
            {
                float bx = x + 18f, by = y + h - 15f, bw = w - 36f, bh = 5.5f;
                using (var bgP = UiUtil.RoundedRect(bx, by, bw, bh, 2.75f))
                using (var bgB = new SolidBrush(Color.FromArgb(42, 255, 255, 255)))
                    g.FillPath(bgB, bgP);

                if (ratio >= 0f)
                {
                    float r = Math.Max(0.06f, Math.Min(1f, ratio));
                    float fw = Math.Max(6f, bw * r);
                    using (var fp = UiUtil.RoundedRect(bx, by, fw, bh, 2.75f))
                    {
                        if (useTempGrad)
                        {
                            using (var grad = CreateTempGradient(bx, by, bw))
                                g.FillPath(grad, fp);
                        }
                        else
                        {
                            using (var sb = new SolidBrush(Color.FromArgb(220, accent)))
                                g.FillPath(sb, fp);
                        }
                    }
                }
            }
        }

        // ==================== LAYOUT 3: DUAL ARC GAUGES ====================

        private void DrawDualGaugeLayout(Graphics g, DateTime now, SensorData data)
        {
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color dateCol = AppConfig.ParseColor(_cfg.DateColor, Color.FromArgb(156, 163, 175));
            Color cpuCol = AppConfig.ParseColor(_cfg.CpuLabelColor, Color.FromArgb(229, 231, 235));
            Color gpuCol = AppConfig.ParseColor(_cfg.GpuLabelColor, Color.FromArgb(212, 212, 216));
            float ty = _cfg.TimeOffsetY;
            float vy = _cfg.TempOffsetY;

            if (_cfg.ShowDate)
            {
                using (var db = new SolidBrush(dateCol))
                    g.DrawString(FormatChineseDate(now), _gridLblFont, db, new RectangleF(0, 62 + ty, Size, 26), UiUtil.SfCenter);
            }

            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            float timeY = (_cfg.ShowDate ? 90f : 76f) + ty;
            using (var sh = new SolidBrush(Color.FromArgb(185, 0, 0, 0)))
            using (var tb = new SolidBrush(timeCol))
            {
                g.DrawString(timeText, _timeFont, sh, new RectangleF(2, timeY + 2, Size, 92), UiUtil.SfCenter);
                g.DrawString(timeText, _timeFont, tb, new RectangleF(0, timeY, Size, 92), UiUtil.SfCenter);
            }

            float gaugeY = 306f + vy;
            DrawSingleArcGauge(g, 162f, gaugeY, 172f, "CPU", data.CpuTemp, data.CpuUsage, cpuCol);
            DrawSingleArcGauge(g, 378f, gaugeY, 172f, "GPU", data.GpuTemp, data.GpuUsage, gpuCol);

            if (data.RamUsage.HasValue)
            {
                using (var rb = new SolidBrush(Color.FromArgb(150, 228, 228, 231)))
                    g.DrawString("RAM " + Math.Round(data.RamUsage.Value).ToString("0") + "%", _microFont, rb, new RectangleF(0, gaugeY + 104, Size, 24), UiUtil.SfCenter);
            }
        }

        private void DrawSingleArcGauge(Graphics g, float cx, float cy, float d, string label, double? temp, double? usage, Color accent)
        {
            float r = d * 0.5f;
            var rect = new RectangleF(cx - r, cy - r, d, d);

            // Subtle translucent disc backing
            using (var disc = new SolidBrush(Color.FromArgb(110, 12, 12, 16)))
                g.FillEllipse(disc, cx - r + 6, cy - r + 6, d - 12, d - 12);

            float startAngle = 140f;
            float sweepMax = 260f;

            // Track arc
            using (var trackPen = new Pen(Color.FromArgb(54, 255, 255, 255), 11f))
            {
                trackPen.StartCap = LineCap.Round;
                trackPen.EndCap = LineCap.Round;
                g.DrawArc(trackPen, rect, startAngle, sweepMax);
            }

            // Active value arc
            if (temp.HasValue)
            {
                float ratio = (float)((temp.Value - 25.0) / 65.0);
                ratio = Math.Max(0.05f, Math.Min(1.0f, ratio));
                Color arcCol = ResolveGaugeColor(temp.Value, accent);

                using (var glowPen = new Pen(Color.FromArgb(55, arcCol), 18f))
                {
                    glowPen.StartCap = LineCap.Round;
                    glowPen.EndCap = LineCap.Round;
                    g.DrawArc(glowPen, rect, startAngle, sweepMax * ratio);
                }
                using (var valPen = new Pen(arcCol, 11f))
                {
                    valPen.StartCap = LineCap.Round;
                    valPen.EndCap = LineCap.Round;
                    g.DrawArc(valPen, rect, startAngle, sweepMax * ratio);
                }
            }

            // Center label + temp + usage
            using (var lb = new SolidBrush(accent))
                g.DrawString(label, _gridLblFont, lb, new RectangleF(cx - 60, cy - 52, 120, 24), UiUtil.SfCenter);

            string valStr = temp.HasValue ? Math.Round(temp.Value).ToString("0") + "°" : "--°";
            Color vCol = ResolveTempColor(temp);
            using (var sh = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            using (var vb = new SolidBrush(vCol))
            {
                g.DrawString(valStr, _gridValFont, sh, new RectangleF(cx - 66, cy - 22, 136, 52), UiUtil.SfCenter);
                g.DrawString(valStr, _gridValFont, vb, new RectangleF(cx - 68, cy - 24, 136, 52), UiUtil.SfCenter);
            }

            string sub = usage.HasValue ? ("LOAD " + Math.Round(usage.Value).ToString("0") + "%") : "TEMP";
            using (var sb = new SolidBrush(Color.FromArgb(165, 228, 228, 231)))
                g.DrawString(sub, _microFont, sb, new RectangleF(cx - 65, cy + 36, 130, 22), UiUtil.SfCenter);
        }

        // ==================== LAYOUT 4: PURE BACKGROUND ====================

        private void DrawPureBackgroundLayout(Graphics g, DateTime now)
        {
            if (!_cfg.ShowDate) return;
            Color timeCol = AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            string timeText = _cfg.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
            float pw = _cfg.ShowSeconds ? 156f : 116f, ph = 36f;
            float px = (Size - pw) * 0.5f, py = 434f + _cfg.TimeOffsetY;

            using (var pill = UiUtil.RoundedRect(px, py, pw, ph, 18f))
            using (var bg = new SolidBrush(Color.FromArgb(135, 10, 10, 12)))
            using (var rim = new Pen(Color.FromArgb(65, 255, 255, 255), 1f))
            {
                g.FillPath(bg, pill);
                g.DrawPath(rim, pill);
            }
            using (var tb = new SolidBrush(timeCol))
                g.DrawString(timeText, _smallFont, tb, new RectangleF(px, py, pw, ph), UiUtil.SfCenter);
        }

        // ==================== LAYOUT 5 & AUTO MUSIC MODE: VINYL / ALBUM COVER ====================

        private void DrawMusicMode(
            Graphics g,
            DateTime now,
            MediaSnapshot media,
            Bitmap mediaCover,
            Bitmap mediaFull540,
            Bitmap mediaBlurredBg,
            float[] spectrum,
            float bassLevel,
            float vinylAngleDeg)
        {
            bool hasTrack = media != null && media.HasSession && !string.IsNullOrEmpty(media.Title);
            bool isPlaying = hasTrack && media.IsPlaying;
            float progress = hasTrack ? media.GetProgress(DateTime.UtcNow) : 0f;

            // 1. Background layer
            if (_cfg.MusicStyle == 2)
            {
                // Full-bleed crisp 1:1 album artwork filling the entire 540x540 circular display (rock-solid, no wobble)
                Bitmap fullSrc = mediaFull540 ?? mediaCover;
                if (fullSrc != null)
                {
                    if (fullSrc.Width == Size && fullSrc.Height == Size)
                        g.DrawImageUnscaled(fullSrc, 0, 0);
                    else
                        g.DrawImage(fullSrc, 0, 0, Size, Size);
                }
                else if (!string.IsNullOrEmpty(_cfg.BackgroundImage))
                {
                    DrawBackground(g);
                }
                else
                {
                    DrawCarbonRadialBg(g);
                }

                // Silky bottom readability scrim so top artwork stays pure while bottom title/artist stay sharp
                using (var scrim = new LinearGradientBrush(new Point(0, 240), new Point(0, Size), Color.Transparent, Color.FromArgb(228, 6, 6, 8)))
                {
                    scrim.InterpolationColors = new ColorBlend
                    {
                        Positions = new float[] { 0.0f, 0.35f, 0.68f, 1.0f },
                        Colors = new Color[]
                        {
                            Color.FromArgb(0, 6, 6, 8),
                            Color.FromArgb(55, 6, 6, 8),
                            Color.FromArgb(175, 6, 6, 8),
                            Color.FromArgb(232, 6, 6, 8)
                        }
                    };
                    g.FillRectangle(scrim, 0, 240, Size, Size - 240);
                }
            }
            else if (mediaBlurredBg != null)
            {
                g.DrawImageUnscaled(mediaBlurredBg, 0, 0);
            }
            else if (!string.IsNullOrEmpty(_cfg.BackgroundImage))
            {
                DrawBackground(g);
            }
            else
            {
                DrawCarbonRadialBg(g);
            }

            // Resolve dynamic album ambient accent color (or fallback to monochrome/time color)
            Color musicAccent = (_cfg.MusicAmbientColor && hasTrack && media.CoverAccentColor.A > 0)
                ? media.CoverAccentColor
                : AppConfig.ParseColor(_cfg.TimeColor, Color.White);
            Color? specTint = (_cfg.MusicAmbientColor && hasTrack && media.CoverAccentColor.A > 0)
                ? (Color?)media.CoverAccentColor
                : null;

            // 2. Audio spectrum overlay
            if (_cfg.AudioSpectrumEnabled && spectrum != null)
                DrawAudioSpectrum(g, spectrum, bassLevel, true, specTint);

            // 3. Outer circular playback progress arc
            if (_cfg.MusicShowProgress)
            {
                float pad = 14f;
                var arcRect = new RectangleF(pad, pad, Size - pad * 2, Size - pad * 2);
                using (var bgPen = new Pen(Color.FromArgb(56, 255, 255, 255), 3.5f))
                    g.DrawEllipse(bgPen, arcRect);

                if (progress > 0.002f)
                {
                    using (var glowPen = new Pen(Color.FromArgb(95, musicAccent), 8.5f))
                    {
                        glowPen.StartCap = LineCap.Round;
                        glowPen.EndCap = LineCap.Round;
                        g.DrawArc(glowPen, arcRect, -90f, 360f * progress);
                    }
                    using (var fgPen = new Pen(musicAccent, 3.6f))
                    {
                        fgPen.StartCap = LineCap.Round;
                        fgPen.EndCap = LineCap.Round;
                        g.DrawArc(fgPen, arcRect, -90f, 360f * progress);
                    }
                }
            }

            // 4. Centerpiece: Classic Vinyl (0), Blurred Cover Card (1), or Full-Bleed Artwork (2: no center overlay)
            if (_cfg.MusicStyle == 0)
            {
                DrawVinylDisc(g, 270f, 224f, 268f, mediaCover, _cfg.MusicSpinVinyl ? vinylAngleDeg : 0f, isPlaying, bassLevel, musicAccent);
            }
            else if (_cfg.MusicStyle == 1)
            {
                DrawAmbientCoverCenter(g, 270f, 214f, 224f, mediaCover, bassLevel, musicAccent);
            }

            // 5. Track Title + Artist + Time / Playback info
            string title = hasTrack ? media.Title : "等待音乐播放";
            string artist = hasTrack
                ? (string.IsNullOrEmpty(media.Artist) ? (string.IsNullOrEmpty(media.SourceApp) ? "正在播放" : media.SourceApp) : media.Artist)
                : "网易云 / QQ音乐 / Spotify";

            float titleY = _cfg.MusicStyle == 2 ? 366f : 378f;
            float artistY = _cfg.MusicStyle == 2 ? 404f : 414f;
            float subY = _cfg.MusicStyle == 2 ? 438f : 446f;

            using (var sh = new SolidBrush(Color.FromArgb(205, 0, 0, 0)))
            using (var tb = new SolidBrush(Color.FromArgb(250, 250, 252)))
            using (var ab = new SolidBrush(Color.FromArgb(208, 212, 220)))
            {
                var titleRect = new RectangleF(68, titleY, Size - 136, 36);
                var titleShadow = new RectangleF(70, titleY + 2, Size - 136, 36);
                g.DrawString(title, _titleFont, sh, titleShadow, UiUtil.SfCenterEllipsis);
                g.DrawString(title, _titleFont, tb, titleRect, UiUtil.SfCenterEllipsis);

                var artistRect = new RectangleF(84, artistY, Size - 168, 26);
                g.DrawString(artist, _artistFont, ab, artistRect, UiUtil.SfCenterEllipsis);
            }

            // Bottom subtle timeline or clock
            string subInfo;
            if (hasTrack && media.DurationSec > 1)
            {
                double pos = media.GetInterpolatedPositionSec(DateTime.UtcNow);
                subInfo = FormatMmSs(pos) + "  /  " + FormatMmSs(media.DurationSec);
            }
            else
            {
                subInfo = now.ToString("HH:mm");
            }

            using (var sb = new SolidBrush(Color.FromArgb(172, 232, 232, 238)))
                g.DrawString(subInfo, _microFont, sb, new RectangleF(120, subY, Size - 240, 24), UiUtil.SfCenter);
        }

        private Bitmap EnsureVinylDiscCache(int discD)
        {
            int sz = discD + 4;
            if (_vinylDiscCache != null && _vinylDiscCache.Width == sz) return _vinylDiscCache;
            if (_vinylDiscCache != null) _vinylDiscCache.Dispose();

            _vinylDiscCache = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
            float cx = sz * 0.5f, cy = sz * 0.5f, r = discD * 0.5f;
            using (var g = Graphics.FromImage(_vinylDiscCache))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var vinylBg = new SolidBrush(Color.FromArgb(16, 16, 19)))
                    g.FillEllipse(vinylBg, cx - r, cy - r, discD, discD);

                using (var groovePen = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
                {
                    for (float gr = r - 8f; gr > 76f; gr -= 6.5f)
                        g.DrawEllipse(groovePen, cx - gr, cy - gr, gr * 2f, gr * 2f);
                }

                GraphicsState sheenState = g.Save();
                using (var discClip = new GraphicsPath())
                {
                    discClip.AddEllipse(cx - r, cy - r, discD, discD);
                    g.SetClip(discClip);
                    using (var sheen = new LinearGradientBrush(new RectangleF(cx - r, cy - r, discD, discD),
                        Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 35f))
                    {
                        sheen.InterpolationColors = new ColorBlend
                        {
                            Positions = new float[] { 0f, 0.42f, 0.50f, 0.58f, 1f },
                            Colors = new Color[]
                            {
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(34, 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(0, 255, 255, 255)
                            }
                        };
                        g.FillEllipse(sheen, cx - r, cy - r, discD, discD);
                    }
                }
                g.Restore(sheenState);

                using (var outerRim = new Pen(Color.FromArgb(95, 255, 255, 255), 1.6f))
                    g.DrawEllipse(outerRim, cx - r, cy - r, discD, discD);
            }
            return _vinylDiscCache;
        }

        private void DrawVinylDisc(Graphics g, float cx, float cy, float discD, Bitmap cover, float angleDeg, bool isPlaying, float bassLevel, Color accent)
        {
            float r = discD * 0.5f;

            // Subtle bass-reactive ambient glow behind vinyl
            float glowGrow = 6f + bassLevel * 12f;
            using (var sh = new SolidBrush(Color.FromArgb(145, 0, 0, 0)))
                g.FillEllipse(sh, cx - r - 4, cy - r + 6, discD + 8, discD + 8);
            if (bassLevel > 0.02f)
            {
                using (var gp = new Pen(Color.FromArgb(Math.Min(120, (int)(bassLevel * 120)), accent), glowGrow))
                    g.DrawEllipse(gp, cx - r, cy - r, discD, discD);
            }

            // Blit pre-rendered static vinyl grooves + specular sheen in a single fast call!
            Bitmap discBmp = EnsureVinylDiscCache((int)discD);
            g.DrawImageUnscaled(discBmp, (int)Math.Round(cx - discBmp.Width * 0.5f), (int)Math.Round(cy - discBmp.Height * 0.5f));

            // Rotating center album artwork
            float coverD = 152f, coverR = coverD * 0.5f;
            GraphicsState rotState = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angleDeg);
            using (var coverClip = new GraphicsPath())
            {
                coverClip.AddEllipse(-coverR, -coverR, coverD, coverD);
                g.SetClip(coverClip);
                if (cover != null)
                {
                    g.DrawImage(cover, -coverR, -coverR, coverD, coverD);
                }
                else
                {
                    using (var labelGrad = new LinearGradientBrush(new RectangleF(-coverR, -coverR, coverD, coverD),
                        Color.FromArgb(52, 52, 60), Color.FromArgb(24, 24, 28), 45f))
                        g.FillEllipse(labelGrad, -coverR, -coverR, coverD, coverD);
                    using (var f = new Font("Bahnschrift", 26f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var b = new SolidBrush(Color.FromArgb(190, 244, 244, 245)))
                        g.DrawString("P22", f, b, new RectangleF(-coverR, -coverR + 2, coverD, coverD), UiUtil.SfCenter);
                }
            }
            g.Restore(rotState);

            // Center label rim & spindle hole
            using (var labelRim = new Pen(Color.FromArgb(165, accent), 1.7f))
                g.DrawEllipse(labelRim, cx - coverR, cy - coverR, coverD, coverD);

            using (var holeRim = new SolidBrush(Color.FromArgb(46, 46, 52)))
                g.FillEllipse(holeRim, cx - 12f, cy - 12f, 24f, 24f);
            using (var hole = new SolidBrush(Color.FromArgb(10, 10, 12)))
                g.FillEllipse(hole, cx - 7f, cy - 7f, 14f, 14f);

            // Minimalist silver tonearm accent (top-right)
            float pivotX = cx + r - 6f, pivotY = cy - r + 24f;
            float armAngle = isPlaying ? 26f : 6f;
            GraphicsState armState = g.Save();
            g.TranslateTransform(pivotX, pivotY);
            g.RotateTransform(armAngle);
            using (var armShadow = new Pen(Color.FromArgb(130, 0, 0, 0), 5.5f))
            {
                armShadow.StartCap = LineCap.Round; armShadow.EndCap = LineCap.Round;
                g.DrawLine(armShadow, 2, 2, 2, 104);
                g.DrawLine(armShadow, 2, 104, -18, 124);
            }
            using (var armPen = new Pen(Color.FromArgb(228, 228, 234), 3.6f))
            {
                armPen.StartCap = LineCap.Round; armPen.EndCap = LineCap.Round;
                g.DrawLine(armPen, 0, 0, 0, 102);
                g.DrawLine(armPen, 0, 102, -20, 122);
            }
            using (var head = new SolidBrush(Color.FromArgb(244, 244, 245)))
                g.FillEllipse(head, -24, 118, 9, 9);
            g.Restore(armState);

            using (var pivotOuter = new SolidBrush(Color.FromArgb(52, 52, 58)))
            using (var pivotInner = new SolidBrush(Color.FromArgb(230, 230, 236)))
            {
                g.FillEllipse(pivotOuter, pivotX - 11, pivotY - 11, 22, 22);
                g.FillEllipse(pivotInner, pivotX - 5, pivotY - 5, 10, 10);
            }
        }

        private static void DrawAmbientCoverCenter(Graphics g, float cx, float cy, float size, Bitmap cover, float bassLevel, Color accent)
        {
            float half = size * 0.5f;
            float x = cx - half, y = cy - half;

            using (var shP = UiUtil.RoundedRect(x - 4, y + 8, size + 8, size + 8, 28f))
            using (var shB = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                g.FillPath(shB, shP);

            GraphicsState st = g.Save();
            using (var clip = UiUtil.RoundedRect(x, y, size, size, 24f))
            {
                g.SetClip(clip);
                if (cover != null)
                {
                    g.DrawImage(cover, x, y, size, size);
                }
                else
                {
                    using (var bg = new LinearGradientBrush(new RectangleF(x, y, size, size),
                        Color.FromArgb(46, 46, 54), Color.FromArgb(18, 18, 22), 135f))
                        g.FillRectangle(bg, x, y, size, size);
                    using (var f = new Font("Bahnschrift", 42f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var b = new SolidBrush(Color.FromArgb(180, 244, 244, 245)))
                        g.DrawString("♫", f, b, new RectangleF(x, y, size, size), UiUtil.SfCenter);
                }
            }
            g.Restore(st);

            int rimAlpha = Math.Min(220, (int)(110 + bassLevel * 110));
            using (var rimP = UiUtil.RoundedRect(x, y, size, size, 24f))
            using (var rimPen = new Pen(Color.FromArgb(rimAlpha, accent), 2.0f))
                g.DrawPath(rimPen, rimP);
        }

        // ==================== SHARED HELPERS ====================

        private static string FormatChineseDate(DateTime now)
        {
            string[] weekdays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            return string.Format("{0:MM/dd}  {1}", now, weekdays[(int)now.DayOfWeek]);
        }

        private static string FormatMmSs(double sec)
        {
            if (sec < 0) sec = 0;
            int total = (int)Math.Floor(sec);
            int m = total / 60;
            int s = total % 60;
            return string.Format("{0:00}:{1:00}", m, s);
        }

        private void DrawTempBar(Graphics g, float barX, float barY, float barW, float barH, double? temp)
        {
            using (var bgPath = UiUtil.RoundedRect(barX, barY, barW, barH, barH * 0.5f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
                g.FillPath(bgBrush, bgPath);

            if (temp.HasValue)
            {
                float ratio = (float)((temp.Value - 25.0) / 65.0);
                if (ratio < 0.08f) ratio = 0.08f;
                if (ratio > 1.0f) ratio = 1.0f;
                float fillW = Math.Max(8f, barW * ratio);

                using (var fillPath = UiUtil.RoundedRect(barX, barY, fillW, barH, barH * 0.5f))
                using (var grad = CreateTempGradient(barX, barY, barW))
                    g.FillPath(grad, fillPath);
            }
        }

        private static LinearGradientBrush CreateTempGradient(float x, float y, float w)
        {
            var grad = new LinearGradientBrush(new PointF(x, y), new PointF(x + w, y), Color.White, Color.Red);
            grad.InterpolationColors = new ColorBlend
            {
                Positions = new float[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f },
                Colors = new Color[]
                {
                    Color.FromArgb(248, 248, 250),
                    Color.FromArgb(186, 230, 253),
                    Color.FromArgb(253, 224, 71),
                    Color.FromArgb(251, 146, 60),
                    Color.FromArgb(239, 68, 68)
                }
            };
            return grad;
        }

        private Color ResolveTempColor(double? temp)
        {
            if (!_cfg.DynamicTempColor || !temp.HasValue) return Color.White;
            if (temp.Value >= 75.0) return Color.FromArgb(248, 113, 113);
            if (temp.Value >= 60.0) return Color.FromArgb(251, 191, 36);
            return Color.White;
        }

        private Color ResolveGaugeColor(double temp, Color accent)
        {
            if (!_cfg.DynamicTempColor) return accent;
            if (temp >= 80.0) return Color.FromArgb(239, 68, 68);
            if (temp >= 68.0) return Color.FromArgb(251, 146, 60);
            if (temp >= 56.0) return Color.FromArgb(250, 204, 21);
            return accent;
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
            if (_vinylDiscCache != null) { _vinylDiscCache.Dispose(); _vinylDiscCache = null; }
            if (_canvas != null) { _canvas.Dispose(); _canvas = null; }
            if (_lastUnrotated != null) { _lastUnrotated.Dispose(); _lastUnrotated = null; }
            if (_transitionFrom != null) { _transitionFrom.Dispose(); _transitionFrom = null; }
            if (_transitionBlend != null) { _transitionBlend.Dispose(); _transitionBlend = null; }
            if (_bgImage != null) { _bgImage.Dispose(); _bgImage = null; }
            if (_bgStream != null) { _bgStream.Dispose(); _bgStream = null; }
            if (_videoPlayer != null) { _videoPlayer.Dispose(); _videoPlayer = null; }
            if (_jpegParams != null) { _jpegParams.Dispose(); _jpegParams = null; }
            if (_jpegQualityParam != null) { _jpegQualityParam.Dispose(); _jpegQualityParam = null; }
            _jpegStream.Dispose();
        }
    }
}

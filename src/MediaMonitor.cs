using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace P22Display
{
    sealed class MediaSnapshot
    {
        public bool HasSession;
        public bool IsPlaying;
        public bool IsVideoMedia;
        public string SourceApp = "";
        public string Title = "";
        public string Artist = "";
        public string Album = "";
        public double DurationSec;
        public double PositionSec;
        public DateTime PositionTimestampUtc;
        public DateTime LastPlayingUtc;
        public int CoverRevision;
        public Color CoverAccentColor = Color.FromArgb(244, 244, 245);

        public double GetInterpolatedPositionSec(DateTime utcNow)
        {
            double pos = PositionSec;
            if (IsPlaying && PositionTimestampUtc != DateTime.MinValue)
            {
                double dt = (utcNow - PositionTimestampUtc).TotalSeconds;
                double maxExtrapolate = DurationSec > 0 ? (DurationSec + 10.0) : 7200.0;
                if (dt > 0 && dt <= maxExtrapolate) pos += dt;
            }
            if (DurationSec > 0 && pos > DurationSec) pos = DurationSec;
            if (pos < 0) pos = 0;
            return pos;
        }

        public float GetProgress(DateTime utcNow)
        {
            if (DurationSec <= 0.5) return 0f;
            float p = (float)(GetInterpolatedPositionSec(utcNow) / DurationSec);
            return p < 0f ? 0f : (p > 1f ? 1f : p);
        }

        public MediaSnapshot CloneMeta()
        {
            return (MediaSnapshot)MemberwiseClone();
        }
    }

    /// <summary>
    /// Native Windows SMTC (GlobalSystemMediaTransportControls) monitor.
    /// Compatible with dedicated music players (NetEase Cloud Music, QQ Music, Spotify, Kugou, Apple Music, etc.);
    /// excludes web browsers (Chrome, Edge, Firefox, etc.) so browsing web videos never hijacks the LCD.
    /// </summary>
    sealed class MediaMonitor : IDisposable
    {
        private readonly object _lock = new object();
        private MediaSnapshot _state = new MediaSnapshot();
        private Bitmap _coverSquare;
        private Bitmap _coverFull540;
        private Bitmap _coverBlurredBg;
        private string _lastTrackKey = "";
        private int _coverRevision;
        private volatile bool _disposed;
        private volatile bool _onlyAudioApps;
        private Thread _thread;

        public MediaMonitor()
        {
            _thread = new Thread(PollLoop)
            {
                IsBackground = true,
                Name = "P22SmtcMonitor"
            };
            _thread.Start();
        }

        public void SetOnlyAudioApps(bool onlyAudio)
        {
            _onlyAudioApps = onlyAudio;
        }

        public MediaSnapshot GetSnapshot()
        {
            lock (_lock) { return _state.CloneMeta(); }
        }

        public void WithCoverArt(Action<Bitmap, Bitmap, Bitmap> callback)
        {
            lock (_lock)
            {
                callback(_coverSquare, _coverFull540, _coverBlurredBg);
            }
        }

        public bool ShouldDisplayMusicMode(bool autoSwitchEnabled, int pauseGraceSec, DateTime utcNow)
        {
            if (!autoSwitchEnabled) return false;
            lock (_lock)
            {
                if (!_state.HasSession || string.IsNullOrEmpty(_state.Title)) return false;
                if (_onlyAudioApps && _state.IsVideoMedia) return false;
                if (_state.IsPlaying) return true;
                if (_state.LastPlayingUtc != DateTime.MinValue &&
                    (utcNow - _state.LastPlayingUtc).TotalSeconds <= Math.Max(1, pauseGraceSec))
                    return true;
                return false;
            }
        }

        private void PollLoop()
        {
            GlobalSystemMediaTransportControlsSessionManager mgr = null;

            while (!_disposed)
            {
                try
                {
                    if (mgr == null)
                    {
                        mgr = WaitWinRT(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), 3000);
                        if (mgr == null)
                        {
                            Thread.Sleep(2000);
                            continue;
                        }
                    }

                    GlobalSystemMediaTransportControlsSession session = PickBestSession(mgr);
                    if (session == null)
                    {
                        _lastTrackKey = "";
                        lock (_lock)
                        {
                            _state.HasSession = false;
                            _state.IsPlaying = false;
                            _state.Title = "";
                            _state.Artist = "";
                            _state.Album = "";
                            _state.SourceApp = "";
                            _state.CoverAccentColor = Color.FromArgb(244, 244, 245);
                            if (_coverSquare != null) { _coverSquare.Dispose(); _coverSquare = null; }
                            if (_coverFull540 != null) { _coverFull540.Dispose(); _coverFull540 = null; }
                            if (_coverBlurredBg != null) { _coverBlurredBg.Dispose(); _coverBlurredBg = null; }
                        }
                        Thread.Sleep(500);
                        continue;
                    }

                    var pb = session.GetPlaybackInfo();
                    bool isPlaying = pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    bool isVideo = pb != null && pb.PlaybackType.HasValue && pb.PlaybackType.Value == MediaPlaybackType.Video;

                    var props = WaitWinRT(session.TryGetMediaPropertiesAsync(), 1500);
                    string title = props != null ? (props.Title ?? "").Trim() : "";
                    string artist = props != null ? (props.Artist ?? "").Trim() : "";
                    string album = props != null ? (props.AlbumTitle ?? "").Trim() : "";
                    string appId = session.SourceAppUserModelId ?? "";

                    // Secondary video heuristic if PlaybackType is unknown
                    if (!isVideo && IsLikelyVideoPlayer(appId))
                    {
                        // Only classify as video if user asked for audio-only filtering
                        isVideo = true;
                    }

                    var tl = session.GetTimelineProperties();
                    double durSec = 0, posSec = 0;
                    DateTime posTs = DateTime.UtcNow;
                    if (tl != null)
                    {
                        durSec = (tl.EndTime - tl.StartTime).TotalSeconds;
                        posSec = (tl.Position - tl.StartTime).TotalSeconds;
                        if (durSec < 0) durSec = 0;
                        if (posSec < 0) posSec = 0;
                        if (tl.LastUpdatedTime.Year > 2000)
                            posTs = tl.LastUpdatedTime.UtcDateTime;
                    }

                    string trackKey = appId + "|" + title + "|" + artist + "|" + album;
                    bool trackChanged = trackKey != _lastTrackKey;

                    Bitmap newSquare = null;
                    Bitmap newFull540 = null;
                    Bitmap newBlurred = null;
                    Color newAccent = Color.FromArgb(244, 244, 245);
                    bool updateCover = false;

                    if (trackChanged)
                    {
                        _lastTrackKey = trackKey;
                        updateCover = true;
                        if (props != null && props.Thumbnail != null)
                        {
                            byte[] imgBytes = ReadThumbnailBytes(props.Thumbnail);
                            if (imgBytes != null && imgBytes.Length > 0)
                            {
                                BuildCoverBitmaps(imgBytes, out newSquare, out newFull540, out newBlurred, out newAccent);
                            }
                        }
                    }

                    lock (_lock)
                    {
                        if (_disposed)
                        {
                            if (newSquare != null) newSquare.Dispose();
                            if (newFull540 != null) newFull540.Dispose();
                            if (newBlurred != null) newBlurred.Dispose();
                            return;
                        }

                        _state.HasSession = true;
                        _state.IsPlaying = isPlaying;
                        _state.IsVideoMedia = isVideo;
                        _state.SourceApp = ShortAppName(appId);
                        _state.Title = title;
                        _state.Artist = artist;
                        _state.Album = album;
                        _state.DurationSec = durSec;
                        _state.PositionSec = posSec;
                        _state.PositionTimestampUtc = posTs;
                        if (isPlaying) _state.LastPlayingUtc = DateTime.UtcNow;

                        if (updateCover)
                        {
                            if (_coverSquare != null) _coverSquare.Dispose();
                            if (_coverFull540 != null) _coverFull540.Dispose();
                            if (_coverBlurredBg != null) _coverBlurredBg.Dispose();
                            _coverSquare = newSquare;
                            _coverFull540 = newFull540;
                            _coverBlurredBg = newBlurred;
                            _state.CoverAccentColor = newAccent;
                            _coverRevision++;
                            _state.CoverRevision = _coverRevision;
                        }
                    }
                }
                catch
                {
                    mgr = null;
                    Thread.Sleep(1500);
                }

                Thread.Sleep(450);
            }
        }

        private GlobalSystemMediaTransportControlsSession PickBestSession(GlobalSystemMediaTransportControlsSessionManager mgr)
        {
            GlobalSystemMediaTransportControlsSession current = null;
            try { current = mgr.GetCurrentSession(); } catch { }

            if (current != null && IsBrowserApp(current.SourceAppUserModelId ?? ""))
                current = null;

            if (current != null && IsSessionEligiblePlaying(current))
                return current;

            GlobalSystemMediaTransportControlsSession fallbackNonBrowser = current;
            try
            {
                var all = mgr.GetSessions();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var s = all[i];
                        if (s == null) continue;
                        if (IsBrowserApp(s.SourceAppUserModelId ?? "")) continue;
                        if (IsSessionEligiblePlaying(s))
                            return s;
                        if (fallbackNonBrowser == null)
                            fallbackNonBrowser = s;
                    }
                }
            }
            catch { }

            return fallbackNonBrowser;
        }

        private bool IsSessionEligiblePlaying(GlobalSystemMediaTransportControlsSession s)
        {
            try
            {
                string appId = s.SourceAppUserModelId ?? "";
                if (IsBrowserApp(appId)) return false;

                var pb = s.GetPlaybackInfo();
                if (pb == null || pb.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    return false;
                if (_onlyAudioApps)
                {
                    if (pb.PlaybackType.HasValue && pb.PlaybackType.Value == MediaPlaybackType.Video) return false;
                    if (IsLikelyVideoPlayer(appId)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        private static bool IsBrowserApp(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return false;
            string s = appId.ToLowerInvariant();
            return s.Contains("chrome") ||
                   s.Contains("msedge") ||
                   s.Contains("microsoftedge") ||
                   s.Contains("firefox") ||
                   s.Contains("brave") ||
                   s.Contains("opera") ||
                   s.Contains("vivaldi") ||
                   s.Contains("qqbrowser") ||
                   s.Contains("360se") ||
                   s.Contains("360chrome") ||
                   s.Contains("sogouexplorer") ||
                   s.Contains("yandex") ||
                   s.Contains("browser");
        }

        private static bool IsLikelyVideoPlayer(string appId)
        {
            string s = appId.ToLowerInvariant();
            return s.Contains("potplayer") || s.Contains("vlc") || s.Contains("mpv") || s.Contains("mpc-hc") || s.Contains("movies");
        }

        private static string ShortAppName(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return "";
            string s = appId;
            int bang = s.IndexOf('!');
            if (bang > 0) s = s.Substring(0, bang);
            int slash = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
            if (slash >= 0 && slash < s.Length - 1) s = s.Substring(slash + 1);
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            if (s.Length > 22) s = s.Substring(0, 22);
            return s;
        }

        private static byte[] ReadThumbnailBytes(IRandomAccessStreamReference thumbRef)
        {
            IRandomAccessStreamWithContentType ras = null;
            try
            {
                ras = WaitWinRT(thumbRef.OpenReadAsync(), 2000);
                if (ras == null || ras.Size == 0) return null;
                uint sz = (uint)Math.Min(ras.Size, 6 * 1024 * 1024);
                using (var input = ras.GetInputStreamAt(0))
                using (var reader = new DataReader(input))
                {
                    WaitWinRT(reader.LoadAsync(sz), 2000);
                    uint avail = reader.UnconsumedBufferLength;
                    if (avail == 0) return null;
                    byte[] data = new byte[avail];
                    reader.ReadBytes(data);
                    return data;
                }
            }
            catch { return null; }
            finally
            {
                if (ras != null) try { ras.Dispose(); } catch { }
            }
        }

        public static void BuildCoverBitmaps(byte[] imgBytes, out Bitmap square260, out Bitmap full540, out Bitmap blurred540, out Color accentColor)
        {
            square260 = null;
            full540 = null;
            blurred540 = null;
            accentColor = Color.FromArgb(244, 244, 245);
            try
            {
                using (var ms = new MemoryStream(imgBytes))
                using (var src = Image.FromStream(ms))
                {
                    int side = Math.Min(src.Width, src.Height);
                    int sx = (src.Width - side) / 2;
                    int sy = (src.Height - side) / 2;

                    full540 = new Bitmap(540, 540, PixelFormat.Format24bppRgb);
                    using (var gf = Graphics.FromImage(full540))
                    {
                        gf.SmoothingMode = SmoothingMode.AntiAlias;
                        gf.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        gf.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        gf.DrawImage(src, new Rectangle(0, 0, 540, 540), new Rectangle(sx, sy, side, side), GraphicsUnit.Pixel);
                    }

                    square260 = new Bitmap(260, 260, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(square260))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(full540, 0, 0, 260, 260);
                    }

                    // Fast ambient Gaussian-like blur via two-stage low-res bicubic resample
                    using (var tiny1 = new Bitmap(32, 32, PixelFormat.Format24bppRgb))
                    using (var tiny2 = new Bitmap(16, 16, PixelFormat.Format24bppRgb))
                    {
                        using (var g1 = Graphics.FromImage(tiny1))
                        {
                            g1.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g1.DrawImage(square260, 0, 0, 32, 32);
                        }
                        using (var g2 = Graphics.FromImage(tiny2))
                        {
                            g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g2.DrawImage(tiny1, 0, 0, 16, 16);
                        }

                        accentColor = ExtractVibrantAccentColor(tiny2);

                        blurred540 = new Bitmap(540, 540, PixelFormat.Format24bppRgb);
                        using (var g3 = Graphics.FromImage(blurred540))
                        {
                            g3.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g3.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g3.DrawImage(tiny2, -12, -12, 564, 564);
                            using (var dim = new SolidBrush(Color.FromArgb(148, 6, 6, 8)))
                                g3.FillRectangle(dim, 0, 0, 540, 540);
                        }
                    }
                }
            }
            catch
            {
                if (square260 != null) { square260.Dispose(); square260 = null; }
                if (full540 != null) { full540.Dispose(); full540 = null; }
                if (blurred540 != null) { blurred540.Dispose(); blurred540 = null; }
                accentColor = Color.FromArgb(244, 244, 245);
            }
        }

        /// <summary>
        /// Extracts a luminous, harmonious dominant accent color from a 16x16 cover thumbnail
        /// using 12-sector hue voting so opposing colors don't muddy into gray.
        /// Falls back to crisp monochrome white for grayscale covers.
        /// </summary>
        private static Color ExtractVibrantAccentColor(Bitmap smallBmp)
        {
            const int Buckets = 12;
            double[] wSum = new double[Buckets];
            double[] rSum = new double[Buckets];
            double[] gSum = new double[Buckets];
            double[] bSum = new double[Buckets];

            for (int y = 0; y < smallBmp.Height; y++)
            {
                for (int x = 0; x < smallBmp.Width; x++)
                {
                    Color c = smallBmp.GetPixel(x, y);
                    double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
                    double max = Math.Max(r, Math.Max(g, b));
                    double min = Math.Min(r, Math.Min(g, b));
                    double d = max - min;
                    double l = (max + min) * 0.5;
                    if (d < 0.06 || l < 0.12 || l > 0.92) continue;

                    double s = d / (1.0 - Math.Abs(2.0 * l - 1.0));
                    if (s < 0.18) continue;

                    double h;
                    if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
                    else if (max == g) h = ((b - r) / d + 2.0) * 60.0;
                    else h = ((r - g) / d + 4.0) * 60.0;

                    int bucket = ((int)(h / 30.0)) % Buckets;
                    if (bucket < 0) bucket += Buckets;

                    double lumScore = 1.0 - Math.Abs(l - 0.55) * 1.4;
                    if (lumScore < 0.2) lumScore = 0.2;
                    double w = s * s * lumScore;

                    wSum[bucket] += w;
                    rSum[bucket] += r * w;
                    gSum[bucket] += g * w;
                    bSum[bucket] += b * w;
                }
            }

            int best = -1;
            double bestW = 0.35; // require minimal chromatic presence; else treat as monochrome
            for (int i = 0; i < Buckets; i++)
            {
                if (wSum[i] > bestW) { bestW = wSum[i]; best = i; }
            }
            if (best < 0) return Color.FromArgb(244, 244, 245);

            double avgR = rSum[best] / wSum[best];
            double avgG = gSum[best] / wSum[best];
            double avgB = bSum[best] / wSum[best];

            // Convert winning RGB to HSL and lift into a vibrant dark-UI-friendly range
            double mx = Math.Max(avgR, Math.Max(avgG, avgB));
            double mn = Math.Min(avgR, Math.Min(avgG, avgB));
            double delta = mx - mn;
            double hue = 0.0;
            if (delta > 0.001)
            {
                if (mx == avgR) hue = ((avgG - avgB) / delta + (avgG < avgB ? 6.0 : 0.0)) * 60.0;
                else if (mx == avgG) hue = ((avgB - avgR) / delta + 2.0) * 60.0;
                else hue = ((avgR - avgG) / delta + 4.0) * 60.0;
            }
            double light = (mx + mn) * 0.5;
            double sat = delta > 0.001 ? delta / (1.0 - Math.Abs(2.0 * light - 1.0)) : 0.0;

            sat = Math.Max(0.54, Math.Min(0.88, sat * 1.12));
            light = Math.Max(0.60, Math.Min(0.76, light < 0.50 ? 0.64 : light));

            return HslToColor(hue, sat, light);
        }

        private static Color HslToColor(double h, double s, double l)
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

            int R = Math.Max(0, Math.Min(255, (int)Math.Round((r + m) * 255.0)));
            int G = Math.Max(0, Math.Min(255, (int)Math.Round((g + m) * 255.0)));
            int B = Math.Max(0, Math.Min(255, (int)Math.Round((b + m) * 255.0)));
            return Color.FromArgb(R, G, B);
        }

        private static T WaitWinRT<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            if (op == null) return default(T);
            using (var ev = new ManualResetEventSlim(false))
            {
                op.Completed = (info, status) => { try { ev.Set(); } catch { } };
                if (op.Status == AsyncStatus.Started)
                    ev.Wait(timeoutMs);
                try
                {
                    if (op.Status == AsyncStatus.Completed)
                        return op.GetResults();
                    try { op.Cancel(); } catch { }
                    return default(T);
                }
                finally
                {
                    try { op.Close(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            if (_thread != null && _thread.IsAlive)
            {
                try { _thread.Join(1000); } catch { }
            }
            lock (_lock)
            {
                if (_coverSquare != null) { _coverSquare.Dispose(); _coverSquare = null; }
                if (_coverFull540 != null) { _coverFull540.Dispose(); _coverFull540 = null; }
                if (_coverBlurredBg != null) { _coverBlurredBg.Dispose(); _coverBlurredBg = null; }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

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
        public bool AntiBurnIn = true;
        public int UiThemeMode = 0;         // 0=跟随系统, 1=深色, 2=浅色
        public int UiBackdropType = 3;      // 2=Mica, 4=MicaAlt, 3=Acrylic(毛玻璃)
        public string BackgroundImage = "";
        public float BackgroundDim = 0.40f;
        public string CpuSensorMatch = "CPU (Tctl/Tdie)";
        public int JpegQuality = 95;

        // v2.0 Multi-Dial Layout & Custom Positioning
        // 0=经典监控, 1=精简时钟, 2=四宫格监控, 3=双仪表盘, 4=极简纯背景, 5=黑胶音乐
        public int DialLayout = 0;
        public float TimeFontScale = 1.00f; // 0.60 .. 1.50
        public int TimeOffsetY = 0;         // -80 .. +80
        public float TempFontScale = 1.00f; // 0.60 .. 1.50
        public int TempOffsetY = 0;         // -80 .. +80

        // v2.0 Media Background Zoom / Pan / Playback Control
        public float BgZoom = 1.00f;        // 1.00 .. 2.50
        public float BgOffsetX = 0.00f;     // -1.00 .. +1.00
        public float BgOffsetY = 0.00f;     // -1.00 .. +1.00
        public float MediaSpeed = 1.00f;    // 0.50 .. 2.00
        public int VideoFps = 24;           // 10 .. 30

        // v2.0 Audio Spectrum / Visualizer (WASAPI Loopback)
        public bool AudioSpectrumEnabled = false;
        public int SpectrumStyle = 0;       // 0=外圈放射, 1=底部柱状, 2=低音光环
        public float SpectrumSensitivity = 1.20f; // 0.40 .. 2.50
        public string SpectrumColor = "#FFFFFF";

        // v2.0 Music Mode (SMTC Vinyl / Album Cover)
        public bool MusicAutoSwitch = true;
        public int MusicStyle = 0;          // 0=经典旋转黑胶, 1=模糊封面卡片, 2=专辑图铺满
        public bool MusicSpinVinyl = true;
        public bool MusicShowProgress = true;
        public bool MusicAmbientColor = true;
        public bool MusicOnlyAudioApps = false;
        public int MusicPauseGraceSec = 3;  // 1 .. 15

        // v2.0 Scene Automation & Night Auto-Dim
        public int LockDisplayAction = 1;   // 0=无动作, 1=息屏/锁屏自动黑屏, 2=切换指定方案
        public string LockPresetName = "";
        public bool FullscreenAutoSwitch = false;
        public string FullscreenPresetName = "";
        public bool GameBlurBackdrop = true;
        public int GameBgBrightness = 75;   // 20 .. 100
        public string DisplayPriority = "music,game,default";
        public bool NightDimEnabled = false;
        public int NightStartHour = 22;     // 0 .. 23
        public int NightEndHour = 7;        // 0 .. 23
        public int NightBrightness = 25;    // 0 .. 100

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
                        case "antiburnin": AntiBurnIn = ParseBool(val, true); break;
                        case "uithememode": UiThemeMode = Clamp(ParseInt(val, 0), 0, 2); break;
                        case "uibackdroptype":
                            int bd = ParseInt(val, 3);
                            UiBackdropType = (bd == 2 || bd == 3 || bd == 4) ? bd : 3;
                            break;
                        case "backgroundimage": BackgroundImage = val; break;
                        case "backgrounddim": BackgroundDim = ClampFloat(ParseFloat(val, 0.40f), 0f, 0.9f); break;
                        case "cpusensormatch": if (!string.IsNullOrEmpty(val)) CpuSensorMatch = val; break;
                        case "jpegquality": JpegQuality = Clamp(ParseInt(val, 95), 50, 100); break;

                        // v2.0 Layout & Positioning
                        case "diallayout": DialLayout = Clamp(ParseInt(val, 0), 0, 5); break;
                        case "timefontscale": TimeFontScale = ClampFloat(ParseFloat(val, 1.0f), 0.6f, 1.5f); break;
                        case "timeoffsety": TimeOffsetY = Clamp(ParseInt(val, 0), -80, 80); break;
                        case "tempfontscale": TempFontScale = ClampFloat(ParseFloat(val, 1.0f), 0.6f, 1.5f); break;
                        case "tempoffsety": TempOffsetY = Clamp(ParseInt(val, 0), -80, 80); break;

                        // v2.0 Media Controls
                        case "bgzoom": BgZoom = ClampFloat(ParseFloat(val, 1.0f), 1.0f, 2.5f); break;
                        case "bgoffsetx": BgOffsetX = ClampFloat(ParseFloat(val, 0.0f), -1.0f, 1.0f); break;
                        case "bgoffsety": BgOffsetY = ClampFloat(ParseFloat(val, 0.0f), -1.0f, 1.0f); break;
                        case "mediaspeed": MediaSpeed = ClampFloat(ParseFloat(val, 1.0f), 0.5f, 2.0f); break;
                        case "videofps": VideoFps = Clamp(ParseInt(val, 24), 10, 30); break;

                        // v2.0 Audio Spectrum
                        case "audiospectrumenabled": AudioSpectrumEnabled = ParseBool(val, false); break;
                        case "spectrumstyle": SpectrumStyle = Clamp(ParseInt(val, 0), 0, 2); break;
                        case "spectrumsensitivity": SpectrumSensitivity = ClampFloat(ParseFloat(val, 1.2f), 0.4f, 2.5f); break;
                        case "spectrumcolor": if (!string.IsNullOrEmpty(val)) SpectrumColor = val; break;

                        // v2.0 Music Mode
                        case "musicautoswitch": MusicAutoSwitch = ParseBool(val, true); break;
                        case "musicstyle": MusicStyle = Clamp(ParseInt(val, 0), 0, 2); break;
                        case "musicspinvinyl": MusicSpinVinyl = ParseBool(val, true); break;
                        case "musicshowprogress": MusicShowProgress = ParseBool(val, true); break;
                        case "musicambientcolor": MusicAmbientColor = ParseBool(val, true); break;
                        case "musiconlyaudioapps": MusicOnlyAudioApps = ParseBool(val, false); break;
                        case "musicpausegracesec": MusicPauseGraceSec = Clamp(ParseInt(val, 3), 1, 15); break;

                        // v2.0 Scene Automation
                        case "lockdisplayaction": LockDisplayAction = Clamp(ParseInt(val, 1), 0, 2); break;
                        case "lockpresetname": LockPresetName = val; break;
                        case "fullscreenautoswitch": FullscreenAutoSwitch = ParseBool(val, false); break;
                        case "fullscreenpresetname": FullscreenPresetName = val; break;
                        case "gameblurbackdrop": GameBlurBackdrop = ParseBool(val, true); break;
                        case "gamebgbrightness": GameBgBrightness = Clamp(ParseInt(val, 75), 20, 100); break;
                        case "displaypriority": DisplayPriority = string.Join(",", NormalizePriority(val)); break;
                        case "nightdimenabled": NightDimEnabled = ParseBool(val, false); break;
                        case "nightstarthour": NightStartHour = Clamp(ParseInt(val, 22), 0, 23); break;
                        case "nightendhour": NightEndHour = Clamp(ParseInt(val, 7), 0, 23); break;
                        case "nightbrightness": NightBrightness = Clamp(ParseInt(val, 25), 0, 100); break;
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
            sb.AppendLine("AntiBurnIn=" + (AntiBurnIn ? "true" : "false"));
            sb.AppendLine("UiThemeMode=" + UiThemeMode);
            sb.AppendLine("UiBackdropType=" + UiBackdropType);
            sb.AppendLine("BackgroundImage=" + (BackgroundImage ?? ""));
            sb.AppendLine("BackgroundDim=" + BackgroundDim.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("CpuSensorMatch=" + CpuSensorMatch);
            sb.AppendLine("JpegQuality=" + JpegQuality);

            sb.AppendLine();
            sb.AppendLine("[Layout]");
            sb.AppendLine("DialLayout=" + DialLayout);
            sb.AppendLine("TimeFontScale=" + TimeFontScale.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("TimeOffsetY=" + TimeOffsetY);
            sb.AppendLine("TempFontScale=" + TempFontScale.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("TempOffsetY=" + TempOffsetY);

            sb.AppendLine();
            sb.AppendLine("[MediaAndAudio]");
            sb.AppendLine("BgZoom=" + BgZoom.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("BgOffsetX=" + BgOffsetX.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("BgOffsetY=" + BgOffsetY.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("MediaSpeed=" + MediaSpeed.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("VideoFps=" + VideoFps);
            sb.AppendLine("AudioSpectrumEnabled=" + (AudioSpectrumEnabled ? "true" : "false"));
            sb.AppendLine("SpectrumStyle=" + SpectrumStyle);
            sb.AppendLine("SpectrumSensitivity=" + SpectrumSensitivity.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("SpectrumColor=" + SpectrumColor);

            sb.AppendLine();
            sb.AppendLine("[Music]");
            sb.AppendLine("MusicAutoSwitch=" + (MusicAutoSwitch ? "true" : "false"));
            sb.AppendLine("MusicStyle=" + MusicStyle);
            sb.AppendLine("MusicSpinVinyl=" + (MusicSpinVinyl ? "true" : "false"));
            sb.AppendLine("MusicShowProgress=" + (MusicShowProgress ? "true" : "false"));
            sb.AppendLine("MusicAmbientColor=" + (MusicAmbientColor ? "true" : "false"));
            sb.AppendLine("MusicOnlyAudioApps=" + (MusicOnlyAudioApps ? "true" : "false"));
            sb.AppendLine("MusicPauseGraceSec=" + MusicPauseGraceSec);

            sb.AppendLine();
            sb.AppendLine("[Automation]");
            sb.AppendLine("LockDisplayAction=" + LockDisplayAction);
            sb.AppendLine("LockPresetName=" + (LockPresetName ?? ""));
            sb.AppendLine("FullscreenAutoSwitch=" + (FullscreenAutoSwitch ? "true" : "false"));
            sb.AppendLine("FullscreenPresetName=" + (FullscreenPresetName ?? ""));
            sb.AppendLine("GameBlurBackdrop=" + (GameBlurBackdrop ? "true" : "false"));
            sb.AppendLine("GameBgBrightness=" + GameBgBrightness);
            sb.AppendLine("DisplayPriority=" + string.Join(",", NormalizePriority(DisplayPriority)));
            sb.AppendLine("NightDimEnabled=" + (NightDimEnabled ? "true" : "false"));
            sb.AppendLine("NightStartHour=" + NightStartHour);
            sb.AppendLine("NightEndHour=" + NightEndHour);
            sb.AppendLine("NightBrightness=" + NightBrightness);

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                    File.Replace(tmp, path, null, true);
                else
                    File.Move(tmp, path);
            }
            catch
            {
                File.Copy(tmp, path, true);
                try { File.Delete(tmp); } catch { }
            }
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

            DialLayout = src.DialLayout;
            TimeFontScale = src.TimeFontScale;
            TimeOffsetY = src.TimeOffsetY;
            TempFontScale = src.TempFontScale;
            TempOffsetY = src.TempOffsetY;

            BgZoom = src.BgZoom;
            BgOffsetX = src.BgOffsetX;
            BgOffsetY = src.BgOffsetY;
            MediaSpeed = src.MediaSpeed;
            VideoFps = src.VideoFps;

            AudioSpectrumEnabled = src.AudioSpectrumEnabled;
            SpectrumStyle = src.SpectrumStyle;
            SpectrumSensitivity = src.SpectrumSensitivity;
            SpectrumColor = src.SpectrumColor;

            MusicStyle = src.MusicStyle;
            MusicSpinVinyl = src.MusicSpinVinyl;
            MusicShowProgress = src.MusicShowProgress;
            MusicAmbientColor = src.MusicAmbientColor;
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

        public static string[] NormalizePriority(string csv)
        {
            // "default" is permanently locked as the lowest (3rd) fallback layer.
            // Only "music" and "game" can be reordered between slot 0 and slot 1.
            var top = new List<string>(2);
            if (!string.IsNullOrEmpty(csv))
            {
                foreach (string raw in csv.Split(','))
                {
                    string k = raw.Trim().ToLowerInvariant();
                    if ((k == "music" || k == "game") && !top.Contains(k))
                        top.Add(k);
                }
            }
            if (!top.Contains("music")) top.Add("music");
            if (!top.Contains("game")) top.Add("game");
            return new[] { top[0], top[1], "default" };
        }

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

            // Starter preset 1: Pure B&W Classic
            var mono = new AppConfig
            {
                ActivePreset = "极简黑白",
                DialLayout = 0,
                TimeColor = "#FFFFFF",
                DateColor = "#9CA3AF",
                CpuLabelColor = "#E5E7EB",
                GpuLabelColor = "#D4D4D8",
                BackgroundImage = "",
                BackgroundDim = 0.40f
            };
            mono.Save(Path.Combine(dir, "极简黑白.ini"));

            // Starter preset 2: Four-Grid Telemetry
            var grid = mono.Clone();
            grid.ActivePreset = "四宫格监控";
            grid.DialLayout = 2;
            grid.CpuLabelColor = "#38BDF8";
            grid.GpuLabelColor = "#C084FC";
            grid.Save(Path.Combine(dir, "四宫格监控.ini"));

            // Starter preset 3: Dual Arc Gauge
            var gauge = mono.Clone();
            gauge.ActivePreset = "双仪表盘";
            gauge.DialLayout = 3;
            gauge.CpuLabelColor = "#1CFFED";
            gauge.GpuLabelColor = "#F59E0B";
            gauge.Save(Path.Combine(dir, "双仪表盘.ini"));

            // Starter preset 4: Minimalist Clock
            var clock = mono.Clone();
            clock.ActivePreset = "精简时钟";
            clock.DialLayout = 1;
            clock.ShowSeconds = true;
            clock.Save(Path.Combine(dir, "精简时钟.ini"));

            // Starter preset 5: Original MSI MP4 animated background (if present)
            string msiMp4 = @"C:\Program Files (x86)\MSI_EZ_Display_P22\Default\defaultbgHW04H.mp4";
            if (File.Exists(msiMp4))
            {
                var mp4Preset = mono.Clone();
                mp4Preset.ActivePreset = "黑白 + 原版动态背景";
                mp4Preset.BackgroundImage = msiMp4;
                mp4Preset.BackgroundDim = 0.25f;
                mp4Preset.Save(Path.Combine(dir, "黑白 + 原版动态背景.ini"));
            }

            // Starter preset 6: Cyan/Violet accent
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
                var sample = new SensorData { CpuTemp = 54, GpuTemp = 46, CpuUsage = 32, GpuUsage = 48, RamUsage = 56 };
                using (var renderer = new FrameRenderer(cfg))
                {
                    if (renderer.IsVideo)
                        renderer.AdvanceVideoFrames(12);
                    using (var full = renderer.RenderBitmap(DateTime.Now, sample, null, null, 0f, false))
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
            if (string.IsNullOrEmpty(name)) return null;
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
}

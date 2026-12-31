using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace P22Display
{
    /// <summary>
    /// Authentic Windows 11 WinUI 3 Fluent Design Token Engine.
    /// Reads true 7-step WinRT UISettings AccentPalette (respects neutral/silver accents faithfully!),
    /// computes WCAG AA/AAA foreground contrast automatically, and composites official WinUI 3 neutral
    /// Layer-on-Mica / Layer-on-MicaAlt / Layer-on-Acrylic material surfaces with verified DWM HRESULT checks.
    /// </summary>
    static class UiTheme
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public const int RadiusCard = 8;
        public const int RadiusControl = 4;
        public const int RadiusInner = 4;

        public const int BackdropMica = 2;
        public const int BackdropAcrylic = 3;
        public const int BackdropMicaAlt = 4;

        public static bool IsDark { get; private set; }
        public static int ActiveBackdropType { get; private set; }
        public static int AppliedBackdropType { get; private set; }
        public static bool BackdropAvailable { get; private set; }
        public static bool HasSegoeFluentIcons { get; private set; }

        // Full 7-step WinRT SystemAccentColor Ramp
        public static Color AccentLight3, AccentLight2, AccentLight1, SystemAccent, AccentDark1, AccentDark2, AccentDark3;

        // Dynamic WinUI 3 Neutral Layer & Surface Tokens
        public static Color BgWindow;          // SolidBackgroundFillColorBase / BaseAlt
        public static Color BgContent;         // NavigationViewContentGrid Layer 1
        public static Color BgCard;            // SettingsCard default fill (CardBackgroundFillColorDefault)
        public static Color BgSubtle;          // Nested pill / track / input fill
        public static Color BgControl;         // ControlFillColorDefault
        public static Color BgControlHover;    // ControlFillColorSecondary
        public static Color BgControlPressed;  // ControlFillColorTertiary
        public static Color BgSelectedSubtle;  // Restrained selected pill fill
        public static Color BgFlyout;          // Flyout surface

        // Strokes & WinUI 3 Elevation Bevels
        public static Color BorderContent;     // ContentGrid top-left hairline
        public static Color BorderCard;        // CardStrokeColorDefault
        public static Color BorderControl;     // ControlStrokeColorDefault
        public static Color BorderControlHover;
        public static Color ElevationEdge;     // Top specular (Dark) or Bottom shadow (Light)

        // WinUI 3 Semantic Accent Roles (auto-adapted to WCAG contrast)
        public static Color Accent;            // AccentFillColorDefaultBrush (Light2 in Dark, Dark1 in Light)
        public static Color AccentHover;       // 90% opacity composited over card
        public static Color AccentPressed;     // 80% opacity composited over card
        public static Color AccentForeground;  // AccentTextFillColorPrimaryBrush (WCAG >= 4.5 on card)
        public static Color AccentIndicator;   // Active nav pill / indicator bar (WCAG >= 3.0 on surface)
        public static Color AccentText;        // TextOnAccentFillColorPrimary (auto Black/White WCAG)

        // Typography
        public static Color TextPrimary;
        public static Color TextSecondary;
        public static Color TextDim;

        // Control-specific WinUI 3 Tokens
        public static Color ToggleOffFill;
        public static Color ToggleOffBorder;
        public static Color ToggleOffKnob;
        public static Color SliderTrackBg;
        public static Color SliderThumbOuter;
        public static Color SliderThumbRim;
        public static Color InputBottomIdle;

        // Semantic Status & Danger
        public static Color DangerBg;
        public static Color DangerHover;
        public static Color DangerBorder;
        public static Color DangerText;
        public static Color StatusOk;
        public static Color StatusErr;

        static UiTheme()
        {
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    foreach (var f in fc.Families)
                    {
                        if (f.Name.Equals("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
                        {
                            HasSegoeFluentIcons = true;
                            break;
                        }
                    }
                }
            }
            catch { }

            ActiveBackdropType = BackdropAcrylic;
            ApplyPalette(0, BackdropAcrylic);
        }

        public static bool IsSystemLightTheme()
        {
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (rk != null)
                    {
                        object v = rk.GetValue("AppsUseLightTheme");
                        if (v != null) return Convert.ToInt32(v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool IsTransparencyEnabled()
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

        public static void ApplyPalette(int themeMode, int backdropType)
        {
            bool dark = themeMode == 1 || (themeMode == 0 && !IsSystemLightTheme());
            IsDark = dark;
            ActiveBackdropType = (backdropType == 2 || backdropType == 3 || backdropType == 4) ? backdropType : BackdropAcrylic;

            ReadSystemAccentRamp();

            // Pure neutral WinUI 3 surfaces composited directly from Microsoft Common_themeresources_any.xaml
            if (dark)
            {
                Color layerDefault = Color.FromArgb(76, 58, 58, 58);      // #4C3A3A3A LayerFillColorDefault
                Color cardOverlay = Color.FromArgb(13, 255, 255, 255);    // #0DFFFFFF CardBackgroundFillColorDefault
                Color ctrlOverlay = Color.FromArgb(15, 255, 255, 255);    // #0FFFFFFF ControlFillColorDefault
                Color ctrlHovOverlay = Color.FromArgb(21, 255, 255, 255); // #15FFFFFF ControlFillColorSecondary

                if (ActiveBackdropType == BackdropMicaAlt)
                {
                    // Distinct WinUI 3 Mica Alt layering: BaseAlt #0A0A0A -> LayerOnMicaBaseAlt #733A3A3A
                    BgWindow = Color.FromArgb(10, 10, 10);
                    BgContent = Over(Color.FromArgb(115, 58, 58, 58), BgWindow); // ~#202020
                    BgCard = Over(cardOverlay, BgContent);                        // ~#2B2B2B
                }
                else if (ActiveBackdropType == BackdropAcrylic)
                {
                    // Calm dark acrylic backdrop paired with Explorer-neutral dark content layer
                    BgWindow = Color.FromArgb(28, 28, 28);
                    BgContent = Over(Color.FromArgb(9, 255, 255, 255), Color.FromArgb(28, 28, 28)); // #242424
                    BgCard = Over(cardOverlay, BgContent);                                           // #2F2F2F
                }
                else
                {
                    // Standard WinUI 3 Mica: Base #202020 -> LayerFillColorDefault #4C3A3A3A -> Card #0DFFFFFF
                    BgWindow = Color.FromArgb(32, 32, 32);
                    BgContent = Over(layerDefault, BgWindow); // #282828
                    BgCard = Over(cardOverlay, BgContent);    // #333333
                }

                BgSubtle = Over(Color.FromArgb(24, 0, 0, 0), BgCard);
                BgControl = Over(ctrlOverlay, BgCard);
                BgControlHover = Over(ctrlHovOverlay, BgCard);
                BgControlPressed = Over(Color.FromArgb(8, 255, 255, 255), BgCard);
                BgSelectedSubtle = Over(Color.FromArgb(26, 255, 255, 255), BgCard);
                BgFlyout = Color.FromArgb(44, 44, 44);

                BorderContent = Over(Color.FromArgb(22, 255, 255, 255), BgContent);
                BorderCard = Over(Color.FromArgb(26, 0, 0, 0), BgCard);
                BorderControl = Over(Color.FromArgb(18, 255, 255, 255), BgControl);
                BorderControlHover = Over(Color.FromArgb(32, 255, 255, 255), BgControlHover);
                ElevationEdge = Color.FromArgb(22, 255, 255, 255);

                TextPrimary = Color.FromArgb(255, 255, 255);
                TextSecondary = Color.FromArgb(200, 200, 200);
                TextDim = Color.FromArgb(154, 154, 154);

                ToggleOffFill = Color.FromArgb(34, 34, 34);
                ToggleOffBorder = Color.FromArgb(152, 152, 152);
                ToggleOffKnob = Color.FromArgb(208, 208, 208);
                SliderTrackBg = Color.FromArgb(92, 92, 92);
                SliderThumbOuter = Color.FromArgb(69, 69, 69);
                SliderThumbRim = Color.FromArgb(100, 100, 100);
                InputBottomIdle = Color.FromArgb(154, 154, 154);

                DangerBg = Color.FromArgb(56, 32, 34);
                DangerHover = Color.FromArgb(74, 38, 40);
                DangerBorder = Color.FromArgb(94, 48, 52);
                DangerText = Color.FromArgb(255, 153, 164);

                StatusOk = Color.FromArgb(108, 203, 95);
                StatusErr = Color.FromArgb(255, 153, 164);
            }
            else
            {
                // Pure neutral WinUI 3 Light surfaces
                Color layerDefault = Color.FromArgb(128, 255, 255, 255);  // #80FFFFFF
                Color cardOverlay = Color.FromArgb(179, 255, 255, 255);   // #B3FFFFFF

                if (ActiveBackdropType == BackdropMicaAlt)
                {
                    BgWindow = Color.FromArgb(218, 218, 218); // SolidBackgroundFillColorBaseAlt #DADADA
                    BgContent = Over(Color.FromArgb(179, 255, 255, 255), BgWindow); // #F4F4F4
                    BgCard = Over(cardOverlay, BgContent);                           // #FCFCFC
                }
                else
                {
                    BgWindow = Color.FromArgb(243, 243, 243); // #F3F3F3
                    BgContent = Over(layerDefault, BgWindow); // #F9F9F9
                    BgCard = Over(cardOverlay, BgContent);    // #FDFDFD
                }

                BgSubtle = Over(Color.FromArgb(10, 0, 0, 0), BgCard);
                BgControl = Color.FromArgb(254, 254, 254);
                BgControlHover = Color.FromArgb(246, 246, 246);
                BgControlPressed = Color.FromArgb(238, 238, 238);
                BgSelectedSubtle = Color.FromArgb(242, 242, 242);
                BgFlyout = Color.FromArgb(252, 252, 252);

                BorderContent = Color.FromArgb(228, 228, 228);
                BorderCard = Over(Color.FromArgb(16, 0, 0, 0), BgCard);
                BorderControl = Color.FromArgb(216, 216, 216);
                BorderControlHover = Color.FromArgb(192, 192, 192);
                ElevationEdge = Color.FromArgb(30, 0, 0, 0);

                TextPrimary = Color.FromArgb(24, 24, 24);
                TextSecondary = Color.FromArgb(92, 92, 92);
                TextDim = Color.FromArgb(110, 110, 110); // #6E6E6E -> >5.0:1 WCAG AA on #FDFDFD/#F9F9F9

                ToggleOffFill = Color.FromArgb(246, 246, 246);
                ToggleOffBorder = Color.FromArgb(132, 132, 132);
                ToggleOffKnob = Color.FromArgb(92, 92, 92);
                SliderTrackBg = Color.FromArgb(196, 196, 196);
                SliderThumbOuter = Color.FromArgb(255, 255, 255);
                SliderThumbRim = Color.FromArgb(204, 204, 204);
                InputBottomIdle = Color.FromArgb(134, 134, 134);

                DangerBg = Color.FromArgb(253, 238, 240);
                DangerHover = Color.FromArgb(250, 222, 226);
                DangerBorder = Color.FromArgb(234, 184, 190);
                DangerText = Color.FromArgb(196, 43, 28);

                StatusOk = Color.FromArgb(15, 123, 15);
                StatusErr = Color.FromArgb(196, 43, 28);
            }

            // Official WinUI 3 Accent resource mapping + automatic WCAG contrast protection
            Accent = dark ? AccentLight2 : AccentDark1;
            AccentHover = Composite(Accent, BgCard, 0.90);
            AccentPressed = Composite(Accent, BgCard, 0.80);
            AccentText = BestTextColor(Accent);
            AccentForeground = EnsureContrast(dark ? AccentLight3 : AccentDark2, BgCard, 4.5);
            AccentIndicator = EnsureContrast(Accent, BgCard, 3.0);
        }

        public static Color GetAccentFill(Color surfaceBg, bool hover, bool down)
        {
            double op = down ? 0.80 : (hover ? 0.90 : 1.0);
            return Composite(Accent, surfaceBg, op);
        }

        public static bool ApplyWin11Backdrop(IntPtr hwnd, int leftMargin, int topMargin, int rightMargin, int bottomMargin)
        {
            if (hwnd == IntPtr.Zero) { BackdropAvailable = false; return false; }

            try
            {
                int dark = IsDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            }
            catch { }

            if (!IsTransparencyEnabled())
            {
                ResetBackdrop(hwnd);
                return false;
            }

            try
            {
                int bd = ActiveBackdropType;
                int hr = DwmSetWindowAttribute(hwnd, 38, ref bd, sizeof(int));
                if (hr < 0 && bd != BackdropMica)
                {
                    bd = BackdropMica;
                    hr = DwmSetWindowAttribute(hwnd, 38, ref bd, sizeof(int));
                }
                if (hr < 0)
                {
                    ResetBackdrop(hwnd);
                    return false;
                }

                var margins = new MARGINS { Left = leftMargin, Right = rightMargin, Top = topMargin, Bottom = bottomMargin };
                int hrExt = DwmExtendFrameIntoClientArea(hwnd, ref margins);
                if (hrExt < 0)
                {
                    ResetBackdrop(hwnd);
                    return false;
                }

                AppliedBackdropType = bd;
                BackdropAvailable = true;
                try { SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0004 | 0x0010 | 0x0020); } catch { }
                return true;
            }
            catch
            {
                ResetBackdrop(hwnd);
                return false;
            }
        }

        private static void ResetBackdrop(IntPtr hwnd)
        {
            BackdropAvailable = false;
            AppliedBackdropType = 1; // DWMSBT_NONE
            try
            {
                var zero = new MARGINS();
                DwmExtendFrameIntoClientArea(hwnd, ref zero);
                int none = 1;
                DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));
            }
            catch { }
        }

        private static void ReadSystemAccentRamp()
        {
            // 1. Primary: Official WinRT UISettings.GetColorValue(UIColorType)
            try
            {
                var ui = new UISettings();
                AccentLight3 = ToGdi(ui.GetColorValue(UIColorType.AccentLight3));
                AccentLight2 = ToGdi(ui.GetColorValue(UIColorType.AccentLight2));
                AccentLight1 = ToGdi(ui.GetColorValue(UIColorType.AccentLight1));
                SystemAccent = ToGdi(ui.GetColorValue(UIColorType.Accent));
                AccentDark1 = ToGdi(ui.GetColorValue(UIColorType.AccentDark1));
                AccentDark2 = ToGdi(ui.GetColorValue(UIColorType.AccentDark2));
                AccentDark3 = ToGdi(ui.GetColorValue(UIColorType.AccentDark3));
                return;
            }
            catch { }

            // 2. Fallback: HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent\AccentPalette
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    byte[] data = rk != null ? rk.GetValue("AccentPalette") as byte[] : null;
                    if (data != null && data.Length >= 28)
                    {
                        AccentLight3 = Color.FromArgb(255, data[0], data[1], data[2]);
                        AccentLight2 = Color.FromArgb(255, data[4], data[5], data[6]);
                        AccentLight1 = Color.FromArgb(255, data[8], data[9], data[10]);
                        SystemAccent = Color.FromArgb(255, data[12], data[13], data[14]);
                        AccentDark1 = Color.FromArgb(255, data[16], data[17], data[18]);
                        AccentDark2 = Color.FromArgb(255, data[20], data[21], data[22]);
                        AccentDark3 = Color.FromArgb(255, data[24], data[25], data[26]);
                        return;
                    }
                }
            }
            catch { }

            // 3. Fallback: DWM\AccentColor -> synthesize light/dark steps gently without hue corruption
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    object raw = rk != null ? rk.GetValue("AccentColor") : null;
                    if (raw != null)
                    {
                        uint abgr = unchecked((uint)Convert.ToInt32(raw));
                        Color baseCol = Color.FromArgb(255, (int)(abgr & 0xFF), (int)((abgr >> 8) & 0xFF), (int)((abgr >> 16) & 0xFF));
                        SetRampFromSingle(baseCol);
                        return;
                    }
                }
            }
            catch { }

            // 4. Final default Windows 11 Blue ramp
            AccentLight3 = Color.FromArgb(153, 235, 255);
            AccentLight2 = Color.FromArgb(96, 205, 255);
            AccentLight1 = Color.FromArgb(76, 194, 255);
            SystemAccent = Color.FromArgb(0, 120, 212);
            AccentDark1 = Color.FromArgb(0, 103, 192);
            AccentDark2 = Color.FromArgb(0, 62, 146);
            AccentDark3 = Color.FromArgb(0, 26, 104);
        }

        private static void SetRampFromSingle(Color baseCol)
        {
            SystemAccent = baseCol;
            AccentLight1 = Composite(Color.White, baseCol, 0.14);
            AccentLight2 = Composite(Color.White, baseCol, 0.28);
            AccentLight3 = Composite(Color.White, baseCol, 0.44);
            AccentDark1 = Composite(Color.Black, baseCol, 0.12);
            AccentDark2 = Composite(Color.Black, baseCol, 0.24);
            AccentDark3 = Composite(Color.Black, baseCol, 0.38);
        }

        private static Color ToGdi(Windows.UI.Color c) { return Color.FromArgb(255, c.R, c.G, c.B); }

        public static Color Composite(Color fg, Color bg, double opacity)
        {
            double a = Math.Max(0.0, Math.Min(1.0, opacity));
            return Color.FromArgb(
                255,
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.R * a + bg.R * (1.0 - a)))),
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.G * a + bg.G * (1.0 - a)))),
                Math.Max(0, Math.Min(255, (int)Math.Round(fg.B * a + bg.B * (1.0 - a)))));
        }

        public static Color Over(Color overlay, Color bg)
        {
            return Composite(Color.FromArgb(255, overlay.R, overlay.G, overlay.B), bg, overlay.A / 255.0);
        }

        private static double LinearChannel(byte v)
        {
            double c = v / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        public static double Luminance(Color c)
        {
            return 0.2126 * LinearChannel(c.R) + 0.7152 * LinearChannel(c.G) + 0.0722 * LinearChannel(c.B);
        }

        public static double ContrastRatio(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        public static Color BestTextColor(Color background)
        {
            return ContrastRatio(Color.Black, background) >= ContrastRatio(Color.White, background)
                ? Color.FromArgb(20, 20, 20)
                : Color.White;
        }

        public static Color EnsureContrast(Color preferred, Color background, double minimumRatio)
        {
            if (ContrastRatio(preferred, background) >= minimumRatio) return preferred;
            Color target = ContrastRatio(Color.Black, background) >= ContrastRatio(Color.White, background) ? Color.Black : Color.White;
            double lo = 0.0, hi = 1.0;
            for (int i = 0; i < 16; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (ContrastRatio(Composite(target, preferred, mid), background) >= minimumRatio) hi = mid;
                else lo = mid;
            }
            return Composite(target, preferred, hi);
        }
    }

    enum FluentIcon
    {
        None = 0,
        Display,
        Dial,
        Media,
        Music,
        Power,
        Rotate,
        Save,
        Reset,
        Folder,
        Image,
        Palette,
        Settings,
        Sliders,
        Audio,
        Sparkle,
        Hide,
        Exit,
        Document,
        Gamepad,
        Wallpaper,
        Info,
        Gallery,
        Theme,
        Lock
    }

    /// <summary>
    /// Renders authentic Windows 11 Segoe Fluent Icons glyphs (with automatic crisp vector fallback on Win10).
    /// </summary>
    static class FluentIconDrawer
    {
        public static string GetGlyph(FluentIcon icon)
        {
            switch (icon)
            {
                case FluentIcon.Display: return "\uE7F4";   // TVMonitor
                case FluentIcon.Dial: return "\uEC4A";      // SpeedHigh
                case FluentIcon.Media: return "\uEB9F";     // Photo2
                case FluentIcon.Image: return "\uEB9F";
                case FluentIcon.Music: return "\uE8D6";     // MusicNote
                case FluentIcon.Power: return "\uE7E8";     // PowerButton
                case FluentIcon.Rotate: return "\uE7AD";    // Rotate
                case FluentIcon.Save: return "\uE710";      // Add
                case FluentIcon.Reset: return "\uE7A7";     // Undo
                case FluentIcon.Folder: return "\uE8B7";    // Folder
                case FluentIcon.Palette: return "\uE790";   // Color
                case FluentIcon.Settings: return "\uE713";  // Settings
                case FluentIcon.Sliders: return "\uE9E9";   // SliderThumb / Equalizer
                case FluentIcon.Audio: return "\uE995";     // Volume3
                case FluentIcon.Sparkle: return "\uE734";   // FavoriteStar / Automation
                case FluentIcon.Hide: return "\uE921";      // ChromeMinimize
                case FluentIcon.Exit: return "\uF3B1";      // SignOut
                case FluentIcon.Document: return "\uE8A5";  // Document
                case FluentIcon.Gamepad: return "\uE7FC";   // Game
                case FluentIcon.Wallpaper: return "\uE74D"; // Delete/Clear or Picture
                case FluentIcon.Info: return "\uE946";      // Info
                case FluentIcon.Gallery: return "\uE80A";   // ViewAll
                case FluentIcon.Theme: return "\uE793";     // Light/Theme
                case FluentIcon.Lock: return "\uE72E";      // Lock
                default: return "";
            }
        }

        public static void Draw(Graphics g, FluentIcon icon, float x, float y, float size, Color color)
        {
            if (icon == FluentIcon.None) return;
            string glyph = GetGlyph(icon);
            if (UiTheme.HasSegoeFluentIcons && !string.IsNullOrEmpty(glyph))
            {
                TextRenderingHint prev = g.TextRenderingHint;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var f = new Font("Segoe Fluent Icons", size * 0.88f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(color))
                    g.DrawString(glyph, f, b, new RectangleF(x - 1f, y - 0.5f, size + 2f, size + 2f), UiUtil.SfCenter);
                g.TextRenderingHint = prev;
                return;
            }

            // Minimal crisp vector fallback for Windows 10 without Segoe Fluent Icons
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 16f, size / 16f);
            using (var pen = new Pen(color, 1.35f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawEllipse(pen, 2.5f, 2.5f, 11f, 11f);
            }
            g.Restore(st);
        }
    }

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

        public static void DrawElevationEdge(Graphics g, float x, float y, float w, float h, float r, Color col)
        {
            if (w <= r * 2f + 2f) return;
            float lineY = UiTheme.IsDark ? (y + 0.6f) : (y + h - 0.6f);
            using (var p = new Pen(col, 1f))
                g.DrawLine(p, x + r, lineY, x + w - r, lineY);
        }
    }

    sealed class FluentSectionHeader : Control
    {
        public FluentIcon Icon = FluentIcon.None;

        public FluentSectionHeader()
        {
            DoubleBuffered = true;
            Font = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);
            Height = 22;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            float textX = 0f;
            if (Icon != FluentIcon.None)
            {
                float iconSz = 15f;
                // Restrained Win11 neutral icon tint (NOT loud neon blue!)
                FluentIconDrawer.Draw(g, Icon, 0f, (Height - iconSz) * 0.5f, iconSz, UiTheme.TextSecondary);
                textX = iconSz + 7f;
            }
            using (var b = new SolidBrush(UiTheme.TextPrimary))
                g.DrawString(Text, Font, b, new RectangleF(textX, 0, Width - textX, Height), UiUtil.SfNearEllipsis);
        }
    }

    /// <summary>
    /// Authentic WinUI 3 SettingsCard container (live Light/Dark aware, 6px radius, 1px hairline).
    /// </summary>
    sealed class RoundedCard : Panel
    {
        public bool UseSubtleSurface;
        public int Radius = UiTheme.RadiusCard;

        public RoundedCard()
        {
            DoubleBuffered = true;
            BackColor = UiTheme.BgCard;
        }

        public Color CurrentFill { get { return UseSubtleSurface ? UiTheme.BgSubtle : UiTheme.BgCard; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = Parent != null ? Parent.BackColor : UiTheme.BgContent;
            using (var bg = new SolidBrush(parentBg))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            Color fillCol = CurrentFill;
            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(fillCol))
            using (var pen = new Pen(UiTheme.BorderCard, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    enum FluentButtonStyle
    {
        Standard = 0,
        Accent = 1,
        Danger = 2,
        Subtle = 3
    }

    /// <summary>
    /// Authentic WinUI 3 Button.
    /// Notice: Selected state (e.g. dial layout cards) uses restrained neutral surface + crisp 1.5px Accent border
    /// rather than flooding the UI with loud neon slabs.
    /// </summary>
    sealed class MonoButton : Control
    {
        public FluentButtonStyle ButtonStyle = FluentButtonStyle.Standard;
        public int Radius = UiTheme.RadiusControl;
        public FluentIcon Icon = FluentIcon.None;
        public bool Selected;
        private bool _hover, _down;

        public MonoButton() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.8f); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color parentBg = Parent != null ? Parent.BackColor : UiTheme.BgCard;
            using (var pbg = new SolidBrush(parentBg))
                g.FillRectangle(pbg, ClientRectangle);

            Color bg, bd, tc;
            float borderW = 1f;
            bool drawEdge = !_down;

            if (ButtonStyle == FluentButtonStyle.Accent)
            {
                bg = UiTheme.GetAccentFill(parentBg, _hover, _down);
                bd = bg;
                tc = UiTheme.BestTextColor(bg);
            }
            else if (ButtonStyle == FluentButtonStyle.Danger)
            {
                bg = _down ? UiTheme.DangerBg : (_hover ? UiTheme.DangerHover : UiTheme.DangerBg);
                bd = UiTheme.DangerBorder;
                tc = UiTheme.DangerText;
            }
            else if (Selected)
            {
                bg = _hover ? UiTheme.BgControlHover : UiTheme.BgSelectedSubtle;
                bd = UiTheme.AccentIndicator;
                borderW = 1.5f;
                tc = UiTheme.TextPrimary;
                drawEdge = false;
            }
            else if (ButtonStyle == FluentButtonStyle.Subtle)
            {
                bg = _down ? UiTheme.BgControlPressed : (_hover ? UiTheme.BgControlHover : parentBg);
                bd = (_hover || _down) ? UiTheme.BorderControl : Color.Transparent;
                tc = _hover ? UiTheme.TextPrimary : UiTheme.TextSecondary;
                drawEdge = false;
            }
            else
            {
                bg = _down ? UiTheme.BgControlPressed : (_hover ? UiTheme.BgControlHover : UiTheme.BgControl);
                bd = _hover ? UiTheme.BorderControlHover : UiTheme.BorderControl;
                tc = _down ? UiTheme.TextSecondary : UiTheme.TextPrimary;
            }

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(bg))
            {
                g.FillPath(fill, path);
                if (bd.A > 0)
                {
                    using (var pen = new Pen(bd, borderW))
                        g.DrawPath(pen, path);
                }
            }

            if (drawEdge)
            {
                Color edgeCol = ButtonStyle == FluentButtonStyle.Accent
                    ? Color.FromArgb(UiTheme.IsDark ? 55 : 30, UiTheme.IsDark ? Color.White : Color.Black)
                    : UiTheme.ElevationEdge;
                UiUtil.DrawElevationEdge(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius, edgeCol);
            }

            if (Selected && ButtonStyle == FluentButtonStyle.Standard)
            {
                // Minimal Win11 selection indicator pill on left inside template card
                using (var pill = UiUtil.RoundedRect(4.5f, (Height - 14f) * 0.5f, 3f, 14f, 1.5f))
                using (var pb = new SolidBrush(UiTheme.AccentIndicator))
                    g.FillPath(pb, pill);
            }

            Font drawFont = Font;
            bool disposeTempFont = false;
            if (Selected && !Font.Bold)
            {
                drawFont = new Font(Font.FontFamily, Font.Size, FontStyle.Bold);
                disposeTempFont = true;
            }

            try
            {
                using (var brush = new SolidBrush(tc))
                {
                    if (Icon == FluentIcon.None)
                    {
                        g.DrawString(Text, drawFont, brush, new RectangleF(0, 0, Width, Height), UiUtil.SfCenter);
                    }
                    else
                    {
                        float iconSz = Height >= 36 ? 15f : 13.5f;
                        float gap = 5.5f;
                        SizeF textSz = g.MeasureString(Text, drawFont, Width, StringFormat.GenericTypographic);
                        float totalW = iconSz + gap + textSz.Width;
                        float startX = Math.Max(7f, (Width - totalW) * 0.5f);
                        float iconY = (Height - iconSz) * 0.5f;

                        FluentIconDrawer.Draw(g, Icon, startX, iconY, iconSz, tc);
                        g.DrawString(Text, drawFont, brush, new RectangleF(startX + iconSz + gap - 1f, 0, Width - (startX + iconSz + gap) + 2f, Height), UiUtil.SfNear);
                    }
                }
            }
            finally
            {
                if (disposeTempFont) drawFont.Dispose();
            }
        }
    }

    /// <summary>
    /// Authentic Windows 11 Concentric Slider (Dark & Light mode native).
    /// </summary>
    sealed class MonoSlider : Control
    {
        private int _min = 0, _max = 100, _value = 50;
        private bool _dragging, _hover;
        public event EventHandler ValueChanged;

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int Value
        {
            get { return _value; }
            set { int v = value < _min ? _min : (value > _max ? _max : value); if (v != _value) { _value = v; Invalidate(); } }
        }

        public MonoSlider() { DoubleBuffered = true; Cursor = Cursors.Hand; Height = 24; }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) UpdateFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { _dragging = false; Invalidate(); base.OnMouseCaptureChanged(e); }

        private void UpdateFromX(int x)
        {
            float pad = 10f, trackW = Math.Max(1f, Width - pad * 2);
            float ratio = Math.Max(0f, Math.Min(1f, (x - pad) / trackW));
            int v = _min + (int)Math.Round(ratio * (_max - _min));
            if (v != _value) { _value = v; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            float pad = 10f, trackH = 4f, trackY = (Height - trackH) * 0.5f, trackW = Width - pad * 2;
            float ratio = _max > _min ? (float)(_value - _min) / (_max - _min) : 0f;
            float fillW = trackW * ratio;

            using (var bgPath = UiUtil.RoundedRect(pad, trackY, trackW, trackH, 2f))
            using (var bgBrush = new SolidBrush(UiTheme.SliderTrackBg)) g.FillPath(bgBrush, bgPath);

            if (fillW > 1f)
            {
                using (var fgPath = UiUtil.RoundedRect(pad, trackY, fillW, trackH, 2f))
                using (var fgBrush = new SolidBrush(UiTheme.Accent)) g.FillPath(fgBrush, fgPath);
            }

            float cx = pad + fillW;
            float cy = Height * 0.5f;
            float outerD = 18f;
            float innerD = _dragging ? 8.5f : (_hover ? 12f : 10f);

            using (var sh = new SolidBrush(Color.FromArgb(UiTheme.IsDark ? 65 : 28, 0, 0, 0)))
                g.FillEllipse(sh, cx - outerD * 0.5f, cy - outerD * 0.5f + 1f, outerD, outerD);
            using (var outerFill = new SolidBrush(UiTheme.SliderThumbOuter))
            using (var outerRim = new Pen(UiTheme.SliderThumbRim, 1f))
            {
                g.FillEllipse(outerFill, cx - outerD * 0.5f, cy - outerD * 0.5f, outerD, outerD);
                g.DrawEllipse(outerRim, cx - outerD * 0.5f, cy - outerD * 0.5f, outerD, outerD);
            }
            using (var innerFill = new SolidBrush(_dragging ? UiTheme.AccentPressed : (_hover ? UiTheme.AccentHover : UiTheme.Accent)))
                g.FillEllipse(innerFill, cx - innerD * 0.5f, cy - innerD * 0.5f, innerD, innerD);
        }
    }

    /// <summary>
    /// Authentic Restrained WinUI 3 Segmented Selector:
    /// Selected option uses subtle elevated surface + crisp 2.5px bottom Accent pill (NEVER loud neon blocks!).
    /// </summary>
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

        public MonoSegmented() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.4f); Height = 28; }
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
            using (var pbg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(pbg, ClientRectangle);

            using (var outer = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var bg = new SolidBrush(UiTheme.BgSubtle))
            using (var pen = new Pen(UiTheme.BorderControl, 1f)) { g.FillPath(bg, outer); g.DrawPath(pen, outer); }

            if (_items.Length == 0) return;
            float segW = (Width - 6f) / _items.Length;

            for (int i = 0; i < _items.Length; i++)
            {
                var rect = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
                bool sel = (i == _selectedIndex);
                bool hov = (i == _hoverIndex);

                if (sel)
                {
                    Color selFill = UiTheme.IsDark ? UiTheme.BgControlHover : Color.White;
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                    using (var fill = new SolidBrush(selFill))
                    using (var rim = new Pen(UiTheme.BorderControl, 1f))
                    {
                        g.FillPath(fill, sp);
                        g.DrawPath(rim, sp);
                    }
                    // Restrained Win11 2.5px bottom Accent indicator bar (WCAG contrast protected)
                    float indW = Math.Min(26f, rect.Width * 0.36f);
                    float indX = rect.X + (rect.Width - indW) * 0.5f;
                    using (var ind = UiUtil.RoundedRect(indX, rect.Bottom - 2.6f, indW, 2.2f, 1.1f))
                    using (var ib = new SolidBrush(UiTheme.EnsureContrast(UiTheme.AccentIndicator, selFill, 3.0)))
                        g.FillPath(ib, ind);
                }
                else if (hov)
                {
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                    using (var fill = new SolidBrush(UiTheme.BgControl))
                        g.FillPath(fill, sp);
                }

                Color tc = sel ? UiTheme.TextPrimary : (hov ? UiTheme.TextPrimary : UiTheme.TextSecondary);
                using (var f = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var b = new SolidBrush(tc))
                    g.DrawString(_items[i], f, b, new RectangleF(rect.X, rect.Y - 0.5f, rect.Width, rect.Height), UiUtil.SfCenter);
            }
        }
    }

    /// <summary>
    /// Authentic WinUI 3 ToggleSwitch (Dark & Light mode native).
    /// </summary>
    sealed class MonoToggle : Control
    {
        private bool _checked, _hover;
        public event EventHandler CheckedChanged;
        public bool Checked { get { return _checked; } set { if (_checked != value) { _checked = value; Invalidate(); } } }

        public MonoToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.8f); Height = 26; }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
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
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            float pw = 40f, ph = 20f, py = (Height - ph) * 0.5f;
            if (_checked)
            {
                using (var pill = UiUtil.RoundedRect(0.5f, py, pw - 1f, ph, ph * 0.5f))
                using (var fill = new SolidBrush(_hover ? UiTheme.AccentHover : UiTheme.Accent))
                    g.FillPath(fill, pill);

                float knobD = _hover ? 13f : 12f;
                using (var knob = new SolidBrush(UiTheme.AccentText))
                    g.FillEllipse(knob, pw - knobD - 4f, py + (ph - knobD) * 0.5f, knobD, knobD);
            }
            else
            {
                using (var pill = UiUtil.RoundedRect(0.5f, py + 0.5f, pw - 1.5f, ph - 1f, (ph - 1f) * 0.5f))
                using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.ToggleOffFill))
                using (var pen = new Pen(UiTheme.ToggleOffBorder, 1.2f))
                {
                    g.FillPath(fill, pill);
                    g.DrawPath(pen, pill);
                }

                float knobD = _hover ? 13f : 12f;
                using (var knob = new SolidBrush(UiTheme.ToggleOffKnob))
                    g.FillEllipse(knob, 4f, py + (ph - knobD) * 0.5f, knobD, knobD);
            }

            using (var brush = new SolidBrush(_checked ? UiTheme.TextPrimary : UiTheme.TextSecondary))
                g.DrawString(Text, Font, brush, new RectangleF(pw + 10f, 0, Width - pw - 10f, Height), UiUtil.SfNearEllipsis);
        }
    }

    sealed class ColorChip : Control
    {
        public Color SwatchColor = Color.White;
        private bool _hover;
        public ColorChip() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.5f); Size = new Size(113, 28); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var pbg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(pbg, ClientRectangle);

            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgControl))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }
            UiUtil.DrawElevationEdge(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl, UiTheme.ElevationEdge);

            int swSz = 14, swY = (Height - swSz) / 2;
            using (var sw = new SolidBrush(SwatchColor))
            using (var rim = new Pen(Color.FromArgb(UiTheme.IsDark ? 100 : 80, UiTheme.IsDark ? Color.White : Color.Black), 1f))
            { g.FillEllipse(sw, 9, swY, swSz, swSz); g.DrawEllipse(rim, 9, swY, swSz, swSz); }

            using (var tb = new SolidBrush(UiTheme.TextPrimary))
                g.DrawString(Text, Font, tb, new RectangleF(30, 0, Width - 34, Height), UiUtil.SfNear);
        }
    }

    sealed class MonoMenuRenderer : ToolStripProfessionalRenderer
    {
        public MonoMenuRenderer() : base(new MonoColorTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = UiTheme.TextPrimary;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using (var p = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
            using (var b = new SolidBrush(e.Item.Selected ? UiTheme.BgControlHover : UiTheme.BgFlyout))
                e.Graphics.FillPath(b, p);

            var mi = e.Item as ToolStripMenuItem;
            if (mi != null && mi.Checked)
            {
                using (var pill = UiUtil.RoundedRect(rect.X + 2, rect.Y + 4, 3, rect.Height - 8, 1.5f))
                using (var ab = new SolidBrush(UiTheme.Accent))
                    e.Graphics.FillPath(ab, pill);
            }
        }
    }

    sealed class MonoColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return UiTheme.BgFlyout; } }
        public override Color MenuBorder { get { return UiTheme.BorderControl; } }
        public override Color ImageMarginGradientBegin { get { return UiTheme.BgFlyout; } }
        public override Color ImageMarginGradientMiddle { get { return UiTheme.BgFlyout; } }
        public override Color ImageMarginGradientEnd { get { return UiTheme.BgFlyout; } }
    }

    sealed class MonoDropdown : Control
    {
        private string[] _items = new string[0];
        private string _selected = "";
        private bool _hover;
        private readonly ContextMenuStrip _menu;
        public event EventHandler SelectedChanged;

        public string SelectedItem
        {
            get { return _selected; }
            set { _selected = value ?? ""; SyncCheckedMenu(); Invalidate(); }
        }

        public MonoDropdown()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8.6f);
            Height = 28;
            _menu = new ContextMenuStrip
            {
                Renderer = new MonoMenuRenderer(),
                ShowImageMargin = false,
                BackColor = UiTheme.BgFlyout,
                ForeColor = UiTheme.TextPrimary,
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };
        }

        public void SyncMenuTheme()
        {
            _menu.BackColor = UiTheme.BgFlyout;
            _menu.ForeColor = UiTheme.TextPrimary;
        }

        public void SetItems(string[] items)
        {
            _items = items ?? new string[0];
            for (int i = _menu.Items.Count - 1; i >= 0; i--)
                _menu.Items[i].Dispose();
            _menu.Items.Clear();
            foreach (var it in _items)
            {
                string val = it;
                var mi = new ToolStripMenuItem(val);
                mi.Click += (s, e) =>
                {
                    _selected = val;
                    SyncCheckedMenu();
                    Invalidate();
                    if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
                };
                _menu.Items.Add(mi);
            }
            SyncCheckedMenu();
        }

        private void SyncCheckedMenu()
        {
            for (int i = 0; i < _menu.Items.Count; i++)
            {
                var mi = _menu.Items[i] as ToolStripMenuItem;
                if (mi != null)
                    mi.Checked = !string.IsNullOrEmpty(_selected) && mi.Text.Equals(_selected, StringComparison.OrdinalIgnoreCase);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _menu.Items.Count > 0)
            {
                SyncMenuTheme();
                _menu.MinimumSize = new Size(Width, 0);
                _menu.Show(this, new Point(0, Height + 3));
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var pbg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(pbg, ClientRectangle);

            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgControl))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }
            UiUtil.DrawElevationEdge(g, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl, UiTheme.ElevationEdge);

            string disp = string.IsNullOrEmpty(_selected) ? "（未选择）" : _selected;
            Color tc = string.IsNullOrEmpty(_selected) ? UiTheme.TextDim : UiTheme.TextPrimary;
            using (var b = new SolidBrush(tc))
                g.DrawString(disp, Font, b, new RectangleF(10, 0, Width - 26, Height), UiUtil.SfNearEllipsis);

            if (UiTheme.HasSegoeFluentIcons)
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var cf = new Font("Segoe Fluent Icons", 10f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var cb = new SolidBrush(UiTheme.TextSecondary))
                    g.DrawString("\uE70D", cf, cb, new RectangleF(Width - 22, 0, 18, Height), UiUtil.SfCenter);
            }
            else
            {
                int cx = Width - 14, cy = Height / 2 - 2;
                using (var pen = new Pen(UiTheme.TextSecondary, 1.4f))
                {
                    g.DrawLine(pen, cx - 4, cy, cx, cy + 4);
                    g.DrawLine(pen, cx, cy + 4, cx + 4, cy);
                }
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _menu.Dispose(); base.Dispose(disposing); }
    }

    sealed class FluentInputBox : Panel
    {
        public bool InputFocused;

        public FluentInputBox() { DoubleBuffered = true; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgContent))
                g.FillRectangle(bg, ClientRectangle);

            Color fillCol = InputFocused ? UiTheme.BgCard : UiTheme.BgSubtle;
            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(fillCol))
            using (var pen = new Pen(UiTheme.BorderControl, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            float pad = UiTheme.RadiusControl * 0.65f;
            float lineH = InputFocused ? 2f : 1f;
            using (var b = new SolidBrush(InputFocused ? UiTheme.Accent : UiTheme.InputBottomIdle))
                g.FillRectangle(b, pad, Height - lineH - 0.5f, Width - pad * 2f, lineH);
        }
    }

    sealed class PresetNameDialog : Form
    {
        private readonly TextBox _txt;
        public string PresetName { get { return _txt.Text.Trim(); } }

        public PresetNameDialog(string initialName)
        {
            Text = "保存显示与背景方案";
            ClientSize = new Size(368, 154);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = UiTheme.BgContent;
            ForeColor = UiTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label
            {
                Text = "输入方案名称（保存当前表盘、排版、背景与频谱配置）：",
                ForeColor = UiTheme.TextSecondary,
                BackColor = BackColor,
                Location = new Point(20, 18),
                Size = new Size(328, 22)
            });

            var txtBoxWrap = new FluentInputBox
            {
                Location = new Point(20, 48),
                Size = new Size(328, 34),
                BackColor = BackColor
            };
            Controls.Add(txtBoxWrap);

            _txt = new TextBox
            {
                Text = initialName ?? "",
                Location = new Point(10, 7),
                Size = new Size(308, 22),
                BackColor = UiTheme.BgSubtle,
                ForeColor = UiTheme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Microsoft YaHei UI", 10f)
            };
            _txt.GotFocus += (s, e) => { txtBoxWrap.InputFocused = true; _txt.BackColor = UiTheme.BgCard; txtBoxWrap.Invalidate(); };
            _txt.LostFocus += (s, e) => { txtBoxWrap.InputFocused = false; _txt.BackColor = UiTheme.BgSubtle; txtBoxWrap.Invalidate(); };
            txtBoxWrap.Controls.Add(_txt);

            var btnOk = new MonoButton
            {
                Text = "保存",
                Icon = FluentIcon.Save,
                ButtonStyle = FluentButtonStyle.Accent,
                Location = new Point(180, 102),
                Size = new Size(80, 32),
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                BackColor = BackColor
            };
            btnOk.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(btnOk);

            var btnCancel = new MonoButton
            {
                Text = "取消",
                Location = new Point(268, 102),
                Size = new Size(80, 32),
                BackColor = BackColor
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnCancel);

            _txt.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); }
                else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
            Shown += (s, e) => { _txt.Focus(); _txt.SelectAll(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiTheme.ApplyWin11Backdrop(Handle, 0, 0, 0, 0);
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
        private int _hoverIndex = -1;
        private bool _hoverDelete;

        public event Action<string> PresetSelected;
        public event Action<string> PresetDeleteRequested;
        public event Action AddPresetRequested;

        private const int ArrowW = 24;
        private const int TileW = 74;
        private const int ThumbSize = 62;
        private const int Gap = 12;

        public PresetGalleryControl()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 7.8f);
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
            int avail = Math.Max(TileW, Width - ArrowW * 2 - 8);
            return Math.Max(1, (avail + Gap) / (TileW + Gap));
        }

        private int TotalTiles() { return _items.Count + 1; }

        private void ClampScroll()
        {
            int maxScroll = Math.Max(0, TotalTiles() - VisibleSlots());
            if (_scrollIndex > maxScroll) _scrollIndex = maxScroll;
            if (_scrollIndex < 0) _scrollIndex = 0;
        }

        private Rectangle GetLeftArrowRect() { return new Rectangle(0, 4, ArrowW, ThumbSize); }
        private Rectangle GetRightArrowRect() { return new Rectangle(Width - ArrowW, 4, ArrowW, ThumbSize); }
        private Rectangle GetTileRect(int slotIdx) { return new Rectangle(ArrowW + 4 + slotIdx * (TileW + Gap), 1, TileW, Height - 2); }
        private Rectangle GetThumbRect(Rectangle tileRect) { return new Rectangle(tileRect.X + (tileRect.Width - ThumbSize) / 2, tileRect.Y + 3, ThumbSize, ThumbSize); }
        private Rectangle GetDeleteRect(Rectangle thumbRect) { return new Rectangle(thumbRect.Right - 16, thumbRect.Top + 2, 14, 14); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scrollIndex += (e.Delta > 0 ? -1 : 1);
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
                        else { newHover = idx; newDel = GetDeleteRect(GetThumbRect(tr)).Contains(e.Location); }
                        break;
                    }
                }
            }
            if (newHover != _hoverIndex || newDel != _hoverDelete) { _hoverIndex = newHover; _hoverDelete = newDel; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverIndex = -1; _hoverDelete = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
            if (GetLeftArrowRect().Contains(e.Location)) { _scrollIndex--; ClampScroll(); Invalidate(); return; }
            if (GetRightArrowRect().Contains(e.Location)) { _scrollIndex++; ClampScroll(); Invalidate(); return; }
            int vis = VisibleSlots();
            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                if (!tr.Contains(e.Location)) continue;
                if (idx == _items.Count) { if (AddPresetRequested != null) AddPresetRequested(); return; }
                if (GetDeleteRect(GetThumbRect(tr)).Contains(e.Location)) { if (PresetDeleteRequested != null) PresetDeleteRequested(_items[idx].Name); return; }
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
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            DrawArrow(g, GetLeftArrowRect(), true, _scrollIndex > 0, _hoverIndex == -3);
            DrawArrow(g, GetRightArrowRect(), false, _scrollIndex + VisibleSlots() < TotalTiles(), _hoverIndex == -4);

            int vis = VisibleSlots();
            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                var thumbR = GetThumbRect(tr);
                var labelR = new RectangleF(tr.X - 4, thumbR.Bottom + 3, tr.Width + 8, 16);

                if (idx == _items.Count)
                {
                    bool hov = (_hoverIndex == -2);
                    using (var p = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, UiTheme.RadiusControl))
                    using (var fill = new SolidBrush(hov ? UiTheme.BgControlHover : UiTheme.BgSubtle))
                    using (var pen = new Pen(hov ? UiTheme.Accent : UiTheme.BorderControl, 1.1f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.FillPath(fill, p);
                        g.DrawPath(pen, p);
                    }
                    FluentIconDrawer.Draw(g, FluentIcon.Save, thumbR.X + (thumbR.Width - 16) * 0.5f, thumbR.Y + (thumbR.Height - 16) * 0.5f, 16f, hov ? UiTheme.Accent : UiTheme.TextSecondary);
                    using (var tb = new SolidBrush(hov ? UiTheme.TextPrimary : UiTheme.TextDim))
                        g.DrawString("保存方案", Font, tb, labelR, UiUtil.SfCenterEllipsis);
                    continue;
                }

                var item = _items[idx];
                bool sel = item.Name.Equals(_selectedName, StringComparison.OrdinalIgnoreCase);
                bool hovered = (_hoverIndex == idx);

                GraphicsState st = g.Save();
                using (var clip = UiUtil.RoundedRect(thumbR.X, thumbR.Y, thumbR.Width, thumbR.Height, UiTheme.RadiusControl))
                {
                    g.SetClip(clip);
                    if (item.Thumb != null) g.DrawImage(item.Thumb, thumbR);
                    else g.FillRectangle(Brushes.Black, thumbR);
                }
                g.Restore(st);

                Color borderCol = sel ? UiTheme.AccentIndicator : (hovered ? UiTheme.BorderControlHover : UiTheme.BorderControl);
                using (var bp = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, UiTheme.RadiusControl))
                using (var bpen = new Pen(borderCol, sel ? 2f : 1f))
                    g.DrawPath(bpen, bp);

                if (hovered)
                {
                    var dr = GetDeleteRect(thumbR);
                    using (var db = new SolidBrush(_hoverDelete ? Color.FromArgb(225, 196, 43, 28) : Color.FromArgb(200, 32, 32, 36)))
                        g.FillEllipse(db, dr);
                    using (var xp = new Pen(Color.White, 1.3f))
                    {
                        g.DrawLine(xp, dr.X + 4, dr.Y + 4, dr.Right - 4, dr.Bottom - 4);
                        g.DrawLine(xp, dr.Right - 4, dr.Y + 4, dr.X + 4, dr.Bottom - 4);
                    }
                }

                using (var lf = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var lb = new SolidBrush(sel ? UiTheme.AccentForeground : UiTheme.TextSecondary))
                    g.DrawString(item.Name, lf, lb, labelR, UiUtil.SfCenterEllipsis);
            }
        }

        private static void DrawArrow(Graphics g, Rectangle r, bool left, bool enabled, bool hover)
        {
            Color c = !enabled ? Color.FromArgb(95, UiTheme.TextDim) : (hover ? UiTheme.Accent : UiTheme.TextSecondary);
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(c, 1.6f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                if (left) { g.DrawLine(pen, cx + 3, cy - 6, cx - 3, cy); g.DrawLine(pen, cx - 3, cy, cx + 3, cy + 6); }
                else { g.DrawLine(pen, cx - 3, cy - 6, cx + 3, cy); g.DrawLine(pen, cx + 3, cy, cx - 3, cy + 6); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { foreach (var it in _items) it.Dispose(); _items.Clear(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Authentic WinUI 3 3-slot horizontal priority bar (Dark & Light mode native).
    /// </summary>
    sealed class MonoPriorityBar : Control
    {
        private readonly string[] _order = { "music", "game", "default" };
        private int _dragIndex = -1, _hoverIndex = -1, _dragOffsetX;
        private float _dragDrawX;
        private bool _orderDirty;

        public event EventHandler OrderChanged;

        public MonoPriorityBar()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Font = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Bold);
            Height = 28;
        }

        public string OrderCsv
        {
            get { return string.Join(",", _order); }
            set
            {
                string[] norm = AppConfig.NormalizePriority(value);
                bool changed = false;
                for (int i = 0; i < 3; i++) if (_order[i] != norm[i]) { _order[i] = norm[i]; changed = true; }
                if (changed) Invalidate();
            }
        }

        private static string GetLabel(string key) { return key == "music" ? "音乐背景" : (key == "game" ? "游戏背景" : "默认背景"); }
        private static FluentIcon GetKeyIcon(string key) { return key == "music" ? FluentIcon.Music : (key == "game" ? FluentIcon.Gamepad : FluentIcon.Display); }
        private float SlotGap() { return 16f; }
        private float SlotWidth() { return Math.Max(48f, (Width - 1.5f - SlotGap() * 2f) / 3f); }
        private RectangleF GetSlotRect(int idx) { float sw = SlotWidth(); return new RectangleF(0.5f + idx * (sw + SlotGap()), 0.5f, sw, Height - 1.5f); }

        private int HitSlot(int x)
        {
            for (int i = 0; i < 3; i++) { var r = GetSlotRect(i); if (x >= r.Left - 4 && x <= r.Right + 4) return i; }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragIndex >= 0)
            {
                float sw = SlotWidth(), maxDragX = GetSlotRect(1).X;
                _dragDrawX = Math.Max(0.5f, Math.Min(maxDragX + 2f, e.X - _dragOffsetX));
                int targetIdx = (_dragDrawX + sw * 0.5f) >= ((GetSlotRect(0).Right + GetSlotRect(1).Left) * 0.5f) ? 1 : 0;
                if (targetIdx != _dragIndex)
                {
                    string tmp = _order[0]; _order[0] = _order[1]; _order[1] = tmp;
                    _dragIndex = targetIdx; _orderDirty = true;
                }
                Invalidate();
            }
            else
            {
                int h = HitSlot(e.X);
                Cursor = (h == 0 || h == 1) ? Cursors.SizeWE : Cursors.Default;
                if (h != _hoverIndex) { _hoverIndex = h; Invalidate(); }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int idx = HitSlot(e.X);
                if (idx == 0 || idx == 1)
                {
                    var r = GetSlotRect(idx);
                    _dragIndex = idx; _dragOffsetX = (int)(e.X - r.X); _dragDrawX = r.X;
                    _orderDirty = false; Capture = true; Cursor = Cursors.SizeWE; Invalidate();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { FinishDrag(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { FinishDrag(); base.OnMouseCaptureChanged(e); }
        protected override void OnMouseLeave(EventArgs e) { if (_dragIndex < 0) { _hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); } base.OnMouseLeave(e); }

        private void FinishDrag()
        {
            if (_dragIndex < 0) return;
            _dragIndex = -1; Capture = false; Invalidate();
            if (_orderDirty) { _orderDirty = false; if (OrderChanged != null) OrderChanged(this, EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgCard))
                g.FillRectangle(bg, ClientRectangle);

            float gap = SlotGap(), sw = SlotWidth();
            using (var chevPen = new Pen(UiTheme.TextDim, 1.4f))
            {
                chevPen.StartCap = LineCap.Round; chevPen.EndCap = LineCap.Round;
                for (int i = 0; i < 2; i++)
                {
                    float cx = 0.5f + (i + 1) * sw + i * gap + gap * 0.5f, cy = Height * 0.5f;
                    g.DrawLine(chevPen, cx - 2.2f, cy - 3.5f, cx + 2.2f, cy);
                    g.DrawLine(chevPen, cx + 2.2f, cy, cx - 2.2f, cy + 3.5f);
                }
            }

            for (int i = 0; i < 3; i++)
            {
                var r = GetSlotRect(i);
                if (i == _dragIndex)
                {
                    using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
                    using (var pen = new Pen(UiTheme.Accent, 1.1f)) { pen.DashStyle = DashStyle.Dash; g.DrawPath(pen, p); }
                    continue;
                }
                DrawChip(g, r, i, _order[i], i != 2 && i == _hoverIndex, false, i == 2);
            }
            if (_dragIndex >= 0) DrawChip(g, new RectangleF(_dragDrawX, 0.5f, sw, Height - 1.5f), _dragIndex, _order[_dragIndex], true, true, false);
        }

        private void DrawChip(Graphics g, RectangleF r, int rankIndex, string key, bool hover, bool dragging, bool locked)
        {
            Color bg = locked ? UiTheme.BgSubtle : (dragging ? UiTheme.Accent : (hover ? UiTheme.BgControlHover : UiTheme.BgControl));
            Color bd = locked ? UiTheme.BorderCard : (dragging ? UiTheme.Accent : (rankIndex == 0 ? Color.FromArgb(145, UiTheme.Accent) : (hover ? UiTheme.BorderControlHover : UiTheme.BorderControl)));
            Color tc = locked ? UiTheme.TextDim : (dragging ? UiTheme.AccentText : UiTheme.TextPrimary);
            Color badgeBg = locked ? UiTheme.BorderCard : (dragging ? Color.FromArgb(30, 0, 0, 0) : (rankIndex == 0 ? UiTheme.Accent : UiTheme.BorderControl));
            Color badgeTc = locked ? UiTheme.TextDim : (dragging ? UiTheme.AccentText : (rankIndex == 0 ? UiTheme.AccentText : UiTheme.TextSecondary));

            using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, dragging ? 1.4f : 1f))
            {
                if (locked) pen.DashStyle = DashStyle.Dot;
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }
            if (!locked && !dragging) UiUtil.DrawElevationEdge(g, r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl, UiTheme.ElevationEdge);

            float bSz = 16f, bx = r.X + 7f, by = r.Y + (r.Height - bSz) * 0.5f;
            using (var bb = new SolidBrush(badgeBg)) g.FillEllipse(bb, bx, by, bSz, bSz);
            using (var bf = new Font("Bahnschrift", 8.2f, FontStyle.Bold))
            using (var bt = new SolidBrush(badgeTc)) g.DrawString((rankIndex + 1).ToString(), bf, bt, new RectangleF(bx, by + 0.5f, bSz, bSz), UiUtil.SfCenter);

            float ix = bx + bSz + 4.5f, iy = r.Y + (r.Height - 13f) * 0.5f;
            FluentIconDrawer.Draw(g, GetKeyIcon(key), ix, iy, 13f, locked ? UiTheme.TextDim : (dragging ? UiTheme.AccentText : UiTheme.TextSecondary));

            using (var tb = new SolidBrush(tc))
                g.DrawString(GetLabel(key), Font, tb, new RectangleF(ix + 15f, r.Y, r.Width - (ix - r.X) - 28f, r.Height), UiUtil.SfNearEllipsis);

            if (!locked)
            {
                float gx = r.Right - 9.5f, gy = r.Y + r.Height * 0.5f;
                using (var gb = new SolidBrush(dragging ? Color.FromArgb(140, UiTheme.AccentText) : UiTheme.TextDim))
                {
                    g.FillEllipse(gb, gx, gy - 4f, 2f, 2f);
                    g.FillEllipse(gb, gx, gy - 1f, 2f, 2f);
                    g.FillEllipse(gb, gx, gy + 2f, 2f, 2f);
                }
            }
            else
            {
                FluentIconDrawer.Draw(g, FluentIcon.Lock, r.Right - 16f, r.Y + (r.Height - 12f) * 0.5f, 12f, UiTheme.TextDim);
            }
        }
    }
}

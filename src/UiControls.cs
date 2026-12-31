using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace P22Display
{
    /// <summary>
    /// Windows 11 Native Fluent Design (WinUI 3 Dark) token system & DWM chrome helper.
    /// Automatically adapts to the user's Windows 11 Accent Color (defaulting to Fluent Sky Blue #60CDFF)
    /// and applies native Win11 Mica backdrop, rounded window corners, and seamless dark caption bar.
    /// </summary>
    static class UiTheme
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public const int RadiusCard = 8;
        public const int RadiusControl = 6;
        public const int RadiusInner = 4;

        // WinUI 3 Dark Surfaces
        public static readonly Color BgWindow = Color.FromArgb(32, 32, 32);           // #202020 Mica dark base
        public static readonly Color BgCard = Color.FromArgb(43, 43, 43);             // #2B2B2B CardBackgroundFillColorDefault
        public static readonly Color BgSubtle = Color.FromArgb(36, 36, 36);           // #242424 CardBackgroundFillColorSecondary
        public static readonly Color BgControl = Color.FromArgb(50, 50, 50);          // #323232 ControlFillColorDefault
        public static readonly Color BgControlHover = Color.FromArgb(60, 60, 60);     // #3C3C3C ControlFillColorSecondary
        public static readonly Color BgControlPressed = Color.FromArgb(42, 42, 42);   // #2A2A2A ControlFillColorTertiary
        public static readonly Color BgFlyout = Color.FromArgb(44, 44, 44);           // #2C2C2C Acrylic Flyout

        // WinUI 3 Dark Strokes & Specular Elevation
        public static readonly Color BorderCard = Color.FromArgb(56, 56, 56);         // #383838 CardStrokeColorDefault
        public static readonly Color BorderControl = Color.FromArgb(66, 66, 66);      // #424242 ControlStrokeColorDefault
        public static readonly Color BorderControlHover = Color.FromArgb(82, 82, 82); // #525252
        public static readonly Color SpecularTop = Color.FromArgb(26, 255, 255, 255); // Win11 1px top elevation sheen
        public static readonly Color SpecularCard = Color.FromArgb(14, 255, 255, 255);

        // Win11 System Accent (auto-read from DWM AccentColor, normalized to WinUI 3 SystemAccentColorLight2)
        public static readonly Color Accent;
        public static readonly Color AccentHover;
        public static readonly Color AccentPressed;
        public static readonly Color AccentText = Color.FromArgb(6, 19, 26);          // #06131A TextOnAccentFillColorPrimary

        // WinUI 3 Typography
        public static readonly Color TextPrimary = Color.FromArgb(255, 255, 255);     // TextFillColorPrimary
        public static readonly Color TextSecondary = Color.FromArgb(196, 196, 200);   // TextFillColorSecondary
        public static readonly Color TextDim = Color.FromArgb(146, 146, 152);         // TextFillColorTertiary

        // Win11 Semantic Colors
        public static readonly Color DangerBg = Color.FromArgb(59, 34, 37);
        public static readonly Color DangerHover = Color.FromArgb(77, 41, 45);
        public static readonly Color DangerBorder = Color.FromArgb(96, 52, 56);
        public static readonly Color DangerText = Color.FromArgb(255, 153, 164);

        public static readonly Color StatusOk = Color.FromArgb(108, 203, 95);         // Win11 SystemFillColorSuccess
        public static readonly Color StatusErr = Color.FromArgb(255, 153, 164);       // Win11 SystemFillColorCritical

        static UiTheme()
        {
            Color baseAccent = ResolveWin11DarkAccent();
            Accent = baseAccent;
            AccentHover = ShiftLightness(baseAccent, 0.06);
            AccentPressed = ShiftLightness(baseAccent, -0.07);
        }

        private static Color ResolveWin11DarkAccent()
        {
            // Default authentic Windows 11 Fluent Sky Blue (#60CDFF)
            Color fallback = Color.FromArgb(96, 205, 255);
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (rk == null) return fallback;
                    object raw = rk.GetValue("AccentColor");
                    if (raw == null) return fallback;
                    uint abgr = unchecked((uint)Convert.ToInt32(raw));
                    int r = (int)(abgr & 0xFF);
                    int g = (int)((abgr >> 8) & 0xFF);
                    int b = (int)((abgr >> 16) & 0xFF);

                    double h, s, l;
                    RgbToHsl(r / 255.0, g / 255.0, b / 255.0, out h, out s, out l);
                    if (s < 0.14) return fallback; // grayscale Windows accent -> use crisp Fluent Blue
                    // Normalize to WinUI 3 dark-mode SystemAccentColorLight2 visibility
                    s = Math.Max(0.62, Math.Min(0.95, s * 1.05));
                    l = Math.Max(0.64, Math.Min(0.74, l < 0.56 ? 0.68 : l));
                    return HslToRgb(h, s, l);
                }
            }
            catch { return fallback; }
        }

        private static Color ShiftLightness(Color c, double deltaL)
        {
            double h, s, l;
            RgbToHsl(c.R / 255.0, c.G / 255.0, c.B / 255.0, out h, out s, out l);
            l = Math.Max(0.15, Math.Min(0.92, l + deltaL));
            return HslToRgb(h, s, l);
        }

        private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double mx = Math.Max(r, Math.Max(g, b));
            double mn = Math.Min(r, Math.Min(g, b));
            double d = mx - mn;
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

        public static void ApplyWin11WindowChrome(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4); // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
            }
            catch { }
            try
            {
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            }
            catch { }
            try
            {
                int captionColor = 0x00202020; // BGR #202020 seamless Win11 caption
                DwmSetWindowAttribute(hwnd, 35, ref captionColor, 4);
                int borderColor = 0x003D3D3D;
                DwmSetWindowAttribute(hwnd, 34, ref borderColor, 4);
            }
            catch { }
            try
            {
                int mica = 2; // DWMSBT_MAINWINDOW (Win11 22H2+ Mica)
                DwmSetWindowAttribute(hwnd, 38, ref mica, 4);
            }
            catch { }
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
        Gallery
    }

    /// <summary>
    /// Crisp DPI-independent Windows 11 Fluent outline icon renderer (1.45px rounded stroke geometry).
    /// </summary>
    static class FluentIconDrawer
    {
        public static void Draw(Graphics g, FluentIcon icon, float x, float y, float size, Color color)
        {
            if (icon == FluentIcon.None) return;
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(x, y);
            float s = size / 16f;
            g.ScaleTransform(s, s);

            using (var pen = new Pen(color, 1.45f))
            using (var brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (icon)
                {
                    case FluentIcon.Display:
                        using (var r = UiUtil.RoundedRect(1.5f, 2.2f, 13f, 8.8f, 1.8f)) g.DrawPath(pen, r);
                        g.DrawLine(pen, 5.5f, 13.6f, 10.5f, 13.6f);
                        g.DrawLine(pen, 8f, 11f, 8f, 13.6f);
                        break;

                    case FluentIcon.Dial:
                        g.DrawEllipse(pen, 1.8f, 1.8f, 12.4f, 12.4f);
                        g.DrawLine(pen, 8f, 8f, 11.2f, 5.2f);
                        g.FillEllipse(brush, 6.7f, 6.7f, 2.6f, 2.6f);
                        break;

                    case FluentIcon.Media:
                    case FluentIcon.Image:
                        using (var r = UiUtil.RoundedRect(1.8f, 2.5f, 12.4f, 11f, 2f)) g.DrawPath(pen, r);
                        g.FillEllipse(brush, 4.4f, 4.8f, 2.2f, 2.2f);
                        g.DrawLines(pen, new[] { new PointF(2.5f, 11.8f), new PointF(6.2f, 8.2f), new PointF(9.2f, 10.8f), new PointF(11.3f, 8.8f), new PointF(13.8f, 11.5f) });
                        break;

                    case FluentIcon.Music:
                        g.DrawLine(pen, 6f, 11.5f, 6f, 3.4f);
                        g.DrawLine(pen, 13f, 10.2f, 13f, 2.2f);
                        g.DrawLine(pen, 6f, 3.4f, 13f, 2.2f);
                        g.DrawEllipse(pen, 3.1f, 10.4f, 3f, 2.6f);
                        g.DrawEllipse(pen, 10.1f, 9.2f, 3f, 2.6f);
                        break;

                    case FluentIcon.Power:
                        g.DrawArc(pen, 2.6f, 2.8f, 10.8f, 10.8f, -55f, 290f);
                        g.DrawLine(pen, 8f, 1.8f, 8f, 7.6f);
                        break;

                    case FluentIcon.Rotate:
                        g.DrawArc(pen, 2.4f, 2.4f, 11.2f, 11.2f, -45f, 285f);
                        g.DrawLines(pen, new[] { new PointF(11.4f, 2.2f), new PointF(13.2f, 4.8f), new PointF(10.2f, 5.4f) });
                        break;

                    case FluentIcon.Save:
                        g.DrawLine(pen, 8f, 3f, 8f, 13f);
                        g.DrawLine(pen, 3f, 8f, 13f, 8f);
                        break;

                    case FluentIcon.Reset:
                        g.DrawArc(pen, 2.5f, 2.5f, 11f, 11f, 225f, 275f);
                        g.DrawLines(pen, new[] { new PointF(3.2f, 2.6f), new PointF(3.2f, 5.8f), new PointF(6.4f, 5.8f) });
                        break;

                    case FluentIcon.Folder:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(1.8f, 4.2f), new PointF(1.8f, 12.6f), new PointF(14.2f, 12.6f),
                            new PointF(14.2f, 5.2f), new PointF(7.6f, 5.2f), new PointF(6.1f, 3.4f),
                            new PointF(2.6f, 3.4f), new PointF(1.8f, 4.2f)
                        });
                        break;

                    case FluentIcon.Palette:
                        g.DrawArc(pen, 1.8f, 1.8f, 12.4f, 12.4f, 95f, 275f);
                        g.DrawLine(pen, 8f, 14.2f, 9.6f, 11.8f);
                        g.DrawLine(pen, 9.6f, 11.8f, 13.8f, 10.6f);
                        g.FillEllipse(brush, 4.6f, 5.2f, 1.9f, 1.9f);
                        g.FillEllipse(brush, 7.6f, 4.0f, 1.9f, 1.9f);
                        g.FillEllipse(brush, 10.4f, 5.8f, 1.9f, 1.9f);
                        break;

                    case FluentIcon.Settings:
                        g.DrawEllipse(pen, 5.4f, 5.4f, 5.2f, 5.2f);
                        for (int i = 0; i < 6; i++)
                        {
                            double a = i * Math.PI / 3.0;
                            g.DrawLine(pen,
                                8f + (float)Math.Cos(a) * 4.5f, 8f + (float)Math.Sin(a) * 4.5f,
                                8f + (float)Math.Cos(a) * 6.5f, 8f + (float)Math.Sin(a) * 6.5f);
                        }
                        break;

                    case FluentIcon.Sliders:
                        g.DrawLine(pen, 2f, 4.2f, 14f, 4.2f);
                        g.DrawLine(pen, 2f, 8.2f, 14f, 8.2f);
                        g.DrawLine(pen, 2f, 12.2f, 14f, 12.2f);
                        g.FillEllipse(brush, 4.4f, 2.7f, 3f, 3f);
                        g.FillEllipse(brush, 9.2f, 6.7f, 3f, 3f);
                        g.FillEllipse(brush, 5.6f, 10.7f, 3f, 3f);
                        break;

                    case FluentIcon.Audio:
                        g.DrawLine(pen, 2.4f, 6.6f, 2.4f, 9.4f);
                        g.DrawLine(pen, 5.2f, 4.2f, 5.2f, 11.8f);
                        g.DrawLine(pen, 8.0f, 2.2f, 8.0f, 13.8f);
                        g.DrawLine(pen, 10.8f, 4.8f, 10.8f, 11.2f);
                        g.DrawLine(pen, 13.6f, 6.6f, 13.6f, 9.4f);
                        break;

                    case FluentIcon.Sparkle:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(8f, 1.8f), new PointF(9.6f, 6.4f), new PointF(14.2f, 8f),
                            new PointF(9.6f, 9.6f), new PointF(8f, 14.2f), new PointF(6.4f, 9.6f),
                            new PointF(1.8f, 8f), new PointF(6.4f, 6.4f), new PointF(8f, 1.8f)
                        });
                        break;

                    case FluentIcon.Hide:
                        g.DrawLine(pen, 3f, 11.5f, 13f, 11.5f);
                        g.DrawLine(pen, 8f, 3.2f, 8f, 8.8f);
                        g.DrawLines(pen, new[] { new PointF(5.4f, 6.6f), new PointF(8f, 9.2f), new PointF(10.6f, 6.6f) });
                        break;

                    case FluentIcon.Exit:
                        g.DrawLines(pen, new[] { new PointF(8.5f, 2.5f), new PointF(3f, 2.5f), new PointF(3f, 13.5f), new PointF(8.5f, 13.5f) });
                        g.DrawLine(pen, 7f, 8f, 13.5f, 8f);
                        g.DrawLines(pen, new[] { new PointF(11f, 5.5f), new PointF(13.6f, 8f), new PointF(11f, 10.5f) });
                        break;

                    case FluentIcon.Document:
                        g.DrawLines(pen, new[] { new PointF(3.4f, 2f), new PointF(9.8f, 2f), new PointF(12.8f, 5f), new PointF(12.8f, 14f), new PointF(3.4f, 14f), new PointF(3.4f, 2f) });
                        g.DrawLine(pen, 5.6f, 7.6f, 10.4f, 7.6f);
                        g.DrawLine(pen, 5.6f, 10.4f, 9.2f, 10.4f);
                        break;

                    case FluentIcon.Gamepad:
                        using (var r = UiUtil.RoundedRect(1.6f, 4.2f, 12.8f, 7.8f, 3.6f)) g.DrawPath(pen, r);
                        g.DrawLine(pen, 4.5f, 8.1f, 7.1f, 8.1f);
                        g.DrawLine(pen, 5.8f, 6.8f, 5.8f, 9.4f);
                        g.FillEllipse(brush, 10.4f, 6.7f, 1.7f, 1.7f);
                        g.FillEllipse(brush, 8.9f, 8.3f, 1.7f, 1.7f);
                        break;

                    case FluentIcon.Wallpaper:
                        using (var r = UiUtil.RoundedRect(1.8f, 2.5f, 12.4f, 11f, 2f)) g.DrawPath(pen, r);
                        g.DrawLine(pen, 4.5f, 5.2f, 11.5f, 10.8f);
                        break;

                    case FluentIcon.Info:
                        g.DrawEllipse(pen, 1.8f, 1.8f, 12.4f, 12.4f);
                        g.DrawLine(pen, 8f, 7.2f, 8f, 11.4f);
                        g.FillEllipse(brush, 7.1f, 4.4f, 1.8f, 1.8f);
                        break;

                    case FluentIcon.Gallery:
                        using (var r1 = UiUtil.RoundedRect(1.8f, 2.4f, 5.2f, 5.2f, 1.3f)) g.DrawPath(pen, r1);
                        using (var r2 = UiUtil.RoundedRect(9.0f, 2.4f, 5.2f, 5.2f, 1.3f)) g.DrawPath(pen, r2);
                        using (var r3 = UiUtil.RoundedRect(1.8f, 9.4f, 5.2f, 4.6f, 1.3f)) g.DrawPath(pen, r3);
                        using (var r4 = UiUtil.RoundedRect(9.0f, 9.4f, 5.2f, 4.6f, 1.3f)) g.DrawPath(pen, r4);
                        break;
                }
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

        /// <summary>
        /// Draws the signature Windows 11 subtle top specular highlight along a rounded control's upper edge.
        /// </summary>
        public static void DrawTopSpecular(Graphics g, float x, float y, float w, float r, Color col)
        {
            if (w <= r * 2f + 2f) return;
            using (var p = new Pen(col, 1f))
                g.DrawLine(p, x + r, y + 0.6f, x + w - r, y + 0.6f);
        }
    }

    sealed class FluentSectionHeader : Control
    {
        public FluentIcon Icon = FluentIcon.None;

        public FluentSectionHeader()
        {
            DoubleBuffered = true;
            Font = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
            ForeColor = UiTheme.TextPrimary;
            BackColor = UiTheme.BgCard;
            Height = 22;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float textX = 0f;
            if (Icon != FluentIcon.None)
            {
                float iconSz = 14.5f;
                FluentIconDrawer.Draw(g, Icon, 0f, (Height - iconSz) * 0.5f, iconSz, UiTheme.Accent);
                textX = iconSz + 7f;
            }
            using (var b = new SolidBrush(ForeColor))
                g.DrawString(Text, Font, b, new RectangleF(textX, 0, Width - textX, Height), UiUtil.SfNearEllipsis);
        }
    }

    sealed class RoundedCard : Panel
    {
        public Color FillColor = UiTheme.BgCard;
        public Color BorderColor = UiTheme.BorderCard;
        public int Radius = UiTheme.RadiusCard;
        public bool DrawElevationSheen = true;

        public RoundedCard()
        {
            DoubleBuffered = true;
            BackColor = UiTheme.BgWindow;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgWindow))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
            if (DrawElevationSheen)
                UiUtil.DrawTopSpecular(e.Graphics, 0.5f, 0.5f, Width - 1.5f, Radius, UiTheme.SpecularCard);
        }
    }

    /// <summary>
    /// Windows 11 Fluent Button with WinUI 3 elevation border, top specular sheen,
    /// Accent / Standard / Danger variants, and optional crisp Fluent vector icon.
    /// </summary>
    sealed class MonoButton : Control
    {
        public Color NormalBg = UiTheme.BgControl;
        public Color HoverBg = UiTheme.BgControlHover;
        public Color BorderColor = UiTheme.BorderControl;
        public Color HoverBorderColor = UiTheme.BorderControlHover;
        public Color TextColor = UiTheme.TextPrimary;
        public int Radius = UiTheme.RadiusControl;
        public FluentIcon Icon = FluentIcon.None;
        public bool Selected;
        private bool _hover, _down;

        public MonoButton() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 9f); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool isAccentBtn = Selected || (NormalBg == UiTheme.Accent);
            Color bg;
            Color bd;
            Color tc;

            if (isAccentBtn)
            {
                bg = _down ? UiTheme.AccentPressed : (_hover ? UiTheme.AccentHover : UiTheme.Accent);
                bd = bg;
                tc = UiTheme.AccentText;
            }
            else
            {
                Color pressedBg = (NormalBg == UiTheme.BgControl) ? UiTheme.BgControlPressed : HoverBg;
                bg = _down ? pressedBg : (_hover ? HoverBg : NormalBg);
                bd = _hover ? (BorderColor == UiTheme.BorderControl ? HoverBorderColor : BorderColor) : BorderColor;
                tc = _down ? UiTheme.TextSecondary : TextColor;
            }

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            // Signature Win11 top specular bevel on raised buttons
            if (!_down)
            {
                Color sheen = isAccentBtn ? Color.FromArgb(65, 255, 255, 255) : UiTheme.SpecularTop;
                UiUtil.DrawTopSpecular(g, 0.5f, 0.5f, Width - 1.5f, Radius, sheen);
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
                        float iconSz = Height >= 38 ? 15f : 13.5f;
                        float gap = 6f;
                        SizeF textSz = g.MeasureString(Text, drawFont, Width, StringFormat.GenericTypographic);
                        float totalW = iconSz + gap + textSz.Width;
                        float startX = Math.Max(8f, (Width - totalW) * 0.5f);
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
    /// Windows 11 Native Slider with Accent filled track and iconic concentric dark/accent thumb
    /// that animates smoothly on hover and press.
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
            float pad = 10f, trackH = 4f, trackY = (Height - trackH) * 0.5f, trackW = Width - pad * 2;
            float ratio = _max > _min ? (float)(_value - _min) / (_max - _min) : 0f;
            float fillW = trackW * ratio;

            // Inactive track
            using (var bgPath = UiUtil.RoundedRect(pad, trackY, trackW, trackH, 2f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(92, 92, 96))) g.FillPath(bgBrush, bgPath);

            // Active Win11 Accent track
            if (fillW > 1f)
            {
                using (var fgPath = UiUtil.RoundedRect(pad, trackY, fillW, trackH, 2f))
                using (var fgBrush = new SolidBrush(UiTheme.Accent)) g.FillPath(fgBrush, fgPath);
            }

            // Iconic Win11 Concentric Thumb (outer dark ring + inner Accent circle)
            float cx = pad + fillW;
            float cy = Height * 0.5f;
            float outerD = 18f;
            float innerD = _dragging ? 8.5f : (_hover ? 12f : 10f);

            using (var sh = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillEllipse(sh, cx - outerD * 0.5f, cy - outerD * 0.5f + 1f, outerD, outerD);
            using (var outerFill = new SolidBrush(Color.FromArgb(69, 69, 72)))
            using (var outerRim = new Pen(Color.FromArgb(96, 96, 100), 1f))
            {
                g.FillEllipse(outerFill, cx - outerD * 0.5f, cy - outerD * 0.5f, outerD, outerD);
                g.DrawEllipse(outerRim, cx - outerD * 0.5f, cy - outerD * 0.5f, outerD, outerD);
            }
            using (var innerFill = new SolidBrush(_dragging ? UiTheme.AccentPressed : (_hover ? UiTheme.AccentHover : UiTheme.Accent)))
                g.FillEllipse(innerFill, cx - innerD * 0.5f, cy - innerD * 0.5f, innerD, innerD);
        }
    }

    /// <summary>
    /// Windows 11 Segmented / Navigation Pivot control.
    /// When IsNavBar = true, renders the signature Win11 Fluent NavBar with vector icons and
    /// a 3px rounded Accent bottom indicator bar under the active tab.
    /// </summary>
    sealed class MonoSegmented : Control
    {
        private string[] _items = new string[0];
        private FluentIcon[] _icons;
        private int _selectedIndex = 0, _hoverIndex = -1;
        public bool IsNavBar;
        public event EventHandler SelectedIndexChanged;

        public string[] Items { get { return _items; } set { _items = value ?? new string[0]; Invalidate(); } }
        public FluentIcon[] Icons { get { return _icons; } set { _icons = value; Invalidate(); } }
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set { if (value >= 0 && value < _items.Length && value != _selectedIndex) { _selectedIndex = value; Invalidate(); } }
        }

        public MonoSegmented() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.5f); Height = 28; }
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

            float outerR = IsNavBar ? UiTheme.RadiusCard : UiTheme.RadiusControl;
            Color outerBg = IsNavBar ? UiTheme.BgCard : UiTheme.BgSubtle;
            Color outerBd = IsNavBar ? UiTheme.BorderCard : UiTheme.BorderControl;

            using (var outer = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, outerR))
            using (var bg = new SolidBrush(outerBg))
            using (var pen = new Pen(outerBd, 1f)) { g.FillPath(bg, outer); g.DrawPath(pen, outer); }

            if (_items.Length == 0) return;
            float segW = (Width - 6f) / _items.Length;

            for (int i = 0; i < _items.Length; i++)
            {
                var rect = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
                bool sel = (i == _selectedIndex);
                bool hov = (i == _hoverIndex);

                if (IsNavBar)
                {
                    if (sel)
                    {
                        using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusControl))
                        using (var fill = new SolidBrush(UiTheme.BgControlHover))
                            g.FillPath(fill, sp);
                        UiUtil.DrawTopSpecular(g, rect.X, rect.Y, rect.Width, UiTheme.RadiusControl, UiTheme.SpecularTop);

                        // Iconic Windows 11 3px rounded bottom Accent indicator pill
                        float indW = Math.Min(36f, rect.Width * 0.42f);
                        float indX = rect.X + (rect.Width - indW) * 0.5f;
                        using (var ind = UiUtil.RoundedRect(indX, rect.Bottom - 3.2f, indW, 2.8f, 1.4f))
                        using (var ib = new SolidBrush(UiTheme.Accent))
                            g.FillPath(ib, ind);
                    }
                    else if (hov)
                    {
                        using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusControl))
                        using (var fill = new SolidBrush(Color.FromArgb(52, 52, 54)))
                            g.FillPath(fill, sp);
                    }

                    Color tc = sel ? UiTheme.TextPrimary : (hov ? UiTheme.TextPrimary : UiTheme.TextSecondary);
                    Color ic = sel ? UiTheme.Accent : tc;
                    FluentIcon icon = (_icons != null && i < _icons.Length) ? _icons[i] : FluentIcon.None;

                    using (var f = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                    using (var b = new SolidBrush(tc))
                    {
                        if (icon == FluentIcon.None)
                        {
                            g.DrawString(_items[i], f, b, rect, UiUtil.SfCenter);
                        }
                        else
                        {
                            float iconSz = 14f, gap = 6f;
                            SizeF textSz = g.MeasureString(_items[i], f, (int)rect.Width, StringFormat.GenericTypographic);
                            float totalW = iconSz + gap + textSz.Width;
                            float sx = rect.X + Math.Max(6f, (rect.Width - totalW) * 0.5f);
                            float sy = rect.Y + (rect.Height - iconSz) * 0.5f - 0.5f;
                            FluentIconDrawer.Draw(g, icon, sx, sy, iconSz, ic);
                            g.DrawString(_items[i], f, b, new RectangleF(sx + iconSz + gap - 1f, rect.Y - 0.5f, rect.Right - (sx + iconSz + gap) + 2f, rect.Height), UiUtil.SfNear);
                        }
                    }
                }
                else
                {
                    if (sel)
                    {
                        using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                        using (var fill = new SolidBrush(UiTheme.Accent))
                            g.FillPath(fill, sp);
                    }
                    else if (hov)
                    {
                        using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                        using (var fill = new SolidBrush(UiTheme.BgControlHover))
                            g.FillPath(fill, sp);
                    }
                    Color tc = sel ? UiTheme.AccentText : (hov ? UiTheme.TextPrimary : UiTheme.TextSecondary);
                    using (var f = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                    using (var b = new SolidBrush(tc))
                        g.DrawString(_items[i], f, b, rect, UiUtil.SfCenter);
                }
            }
        }
    }

    /// <summary>
    /// Windows 11 Native ToggleSwitch:
    /// OFF = outlined capsule (#8E8E8E border) with light-gray thumb;
    /// ON  = solid Win11 Accent capsule with dark inner thumb.
    /// </summary>
    sealed class MonoToggle : Control
    {
        private bool _checked;
        private bool _hover;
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

            float pw = 40f, ph = 20f, py = (Height - ph) * 0.5f;
            if (_checked)
            {
                using (var pill = UiUtil.RoundedRect(0.5f, py, pw - 1f, ph, ph * 0.5f))
                using (var fill = new SolidBrush(_hover ? UiTheme.AccentHover : UiTheme.Accent))
                    g.FillPath(fill, pill);

                float knobD = _hover ? 13f : 12f;
                float knobX = pw - knobD - 4f;
                float knobY = py + (ph - knobD) * 0.5f;
                using (var knob = new SolidBrush(UiTheme.AccentText))
                    g.FillEllipse(knob, knobX, knobY, knobD, knobD);
            }
            else
            {
                using (var pill = UiUtil.RoundedRect(0.5f, py + 0.5f, pw - 1.5f, ph - 1f, (ph - 1f) * 0.5f))
                using (var fill = new SolidBrush(_hover ? Color.FromArgb(52, 52, 54) : Color.FromArgb(36, 36, 38)))
                using (var pen = new Pen(_hover ? Color.FromArgb(182, 182, 186) : Color.FromArgb(146, 146, 152), 1.2f))
                {
                    g.FillPath(fill, pill);
                    g.DrawPath(pen, pill);
                }

                float knobD = _hover ? 13f : 12f;
                float knobX = 4f;
                float knobY = py + (ph - knobD) * 0.5f;
                using (var knob = new SolidBrush(_hover ? Color.FromArgb(236, 236, 240) : Color.FromArgb(204, 204, 210)))
                    g.FillEllipse(knob, knobX, knobY, knobD, knobD);
            }

            using (var brush = new SolidBrush(_checked ? UiTheme.TextPrimary : UiTheme.TextSecondary))
            {
                g.DrawString(Text, Font, brush, new RectangleF(pw + 10f, 0, Width - pw - 10f, Height), UiUtil.SfNearEllipsis);
            }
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
            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgControl))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }
            UiUtil.DrawTopSpecular(g, 0.5f, 0.5f, Width - 1.5f, UiTheme.RadiusControl, UiTheme.SpecularTop);

            int swSz = 14, swY = (Height - swSz) / 2;
            using (var sw = new SolidBrush(SwatchColor))
            using (var rim = new Pen(Color.FromArgb(100, 255, 255, 255), 1f)) { g.FillEllipse(sw, 9, swY, swSz, swSz); g.DrawEllipse(rim, 9, swY, swSz, swSz); }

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
                // Win11 Flyout vertical Accent selection pill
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
            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgControl))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }
            UiUtil.DrawTopSpecular(g, 0.5f, 0.5f, Width - 1.5f, UiTheme.RadiusControl, UiTheme.SpecularTop);

            string disp = string.IsNullOrEmpty(_selected) ? "（未选择）" : _selected;
            Color tc = string.IsNullOrEmpty(_selected) ? UiTheme.TextDim : UiTheme.TextPrimary;
            using (var b = new SolidBrush(tc))
                g.DrawString(disp, Font, b, new RectangleF(10, 0, Width - 28, Height), UiUtil.SfNearEllipsis);

            int cx = Width - 14, cy = Height / 2 - 2;
            using (var pen = new Pen(UiTheme.TextSecondary, 1.4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - 4, cy, cx, cy + 4);
                g.DrawLine(pen, cx, cy + 4, cx + 4, cy);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _menu.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>
    /// Windows 11 Fluent TextBox container with signature bottom focus accent bar.
    /// </summary>
    sealed class FluentInputBox : Panel
    {
        public bool InputFocused;

        public FluentInputBox()
        {
            DoubleBuffered = true;
            BackColor = UiTheme.BgWindow;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : UiTheme.BgWindow))
                g.FillRectangle(bg, ClientRectangle);

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(InputFocused ? Color.FromArgb(30, 30, 32) : UiTheme.BgSubtle))
            using (var pen = new Pen(UiTheme.BorderControl, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            // Win11 bottom accent line
            float pad = UiTheme.RadiusControl * 0.65f;
            float lineH = InputFocused ? 2f : 1f;
            Color lineCol = InputFocused ? UiTheme.Accent : Color.FromArgb(148, 148, 154);
            using (var b = new SolidBrush(lineCol))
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
            BackColor = UiTheme.BgWindow;
            ForeColor = UiTheme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label
            {
                Text = "输入方案名称（保存当前表盘、排版、背景与频谱配置）：",
                ForeColor = UiTheme.TextSecondary,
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
            _txt.GotFocus += (s, e) => { txtBoxWrap.InputFocused = true; _txt.BackColor = Color.FromArgb(30, 30, 32); txtBoxWrap.Invalidate(); };
            _txt.LostFocus += (s, e) => { txtBoxWrap.InputFocused = false; _txt.BackColor = UiTheme.BgSubtle; txtBoxWrap.Invalidate(); };
            txtBoxWrap.Controls.Add(_txt);

            var btnOk = new MonoButton
            {
                Text = "保存",
                Icon = FluentIcon.Save,
                Location = new Point(180, 102),
                Size = new Size(80, 32),
                NormalBg = UiTheme.Accent,
                HoverBg = UiTheme.AccentHover,
                BorderColor = UiTheme.Accent,
                TextColor = UiTheme.AccentText,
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
            UiTheme.ApplyWin11WindowChrome(Handle);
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

        private const int ArrowW = 28;
        private const int TileW = 84;
        private const int ThumbSize = 72;
        private const int Gap = 14;

        public PresetGalleryControl()
        {
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 8f);
            BackColor = UiTheme.BgCard;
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
            int avail = Math.Max(TileW, Width - ArrowW * 2 - 12);
            return Math.Max(1, (avail + Gap) / (TileW + Gap));
        }

        private int TotalTiles() { return _items.Count + 1; }

        private void ClampScroll()
        {
            int maxScroll = Math.Max(0, TotalTiles() - VisibleSlots());
            if (_scrollIndex > maxScroll) _scrollIndex = maxScroll;
            if (_scrollIndex < 0) _scrollIndex = 0;
        }

        private Rectangle GetLeftArrowRect() { return new Rectangle(0, 6, ArrowW, ThumbSize); }
        private Rectangle GetRightArrowRect() { return new Rectangle(Width - ArrowW, 6, ArrowW, ThumbSize); }

        private Rectangle GetTileRect(int slotIdx)
        {
            int x = ArrowW + 6 + slotIdx * (TileW + Gap);
            return new Rectangle(x, 2, TileW, Height - 4);
        }

        private Rectangle GetThumbRect(Rectangle tileRect)
        {
            int tx = tileRect.X + (tileRect.Width - ThumbSize) / 2;
            return new Rectangle(tx, tileRect.Y + 4, ThumbSize, ThumbSize);
        }

        private Rectangle GetDeleteRect(Rectangle thumbRect)
        {
            return new Rectangle(thumbRect.Right - 17, thumbRect.Top + 3, 14, 14);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int delta = e.Delta > 0 ? -1 : 1;
            _scrollIndex += delta;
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
                        else
                        {
                            newHover = idx;
                            newDel = GetDeleteRect(GetThumbRect(tr)).Contains(e.Location);
                        }
                        break;
                    }
                }
            }

            if (newHover != _hoverIndex || newDel != _hoverDelete)
            {
                _hoverIndex = newHover;
                _hoverDelete = newDel;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIndex = -1;
            _hoverDelete = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }

            if (GetLeftArrowRect().Contains(e.Location))
            {
                _scrollIndex--;
                ClampScroll();
                Invalidate();
                return;
            }
            if (GetRightArrowRect().Contains(e.Location))
            {
                _scrollIndex++;
                ClampScroll();
                Invalidate();
                return;
            }

            int vis = VisibleSlots();
            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                if (!tr.Contains(e.Location)) continue;

                if (idx == _items.Count)
                {
                    if (AddPresetRequested != null) AddPresetRequested();
                    return;
                }

                var delRect = GetDeleteRect(GetThumbRect(tr));
                if (delRect.Contains(e.Location))
                {
                    if (PresetDeleteRequested != null) PresetDeleteRequested(_items[idx].Name);
                    return;
                }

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

            bool canLeft = _scrollIndex > 0;
            bool canRight = _scrollIndex + VisibleSlots() < TotalTiles();
            DrawArrow(g, GetLeftArrowRect(), true, canLeft, _hoverIndex == -3);
            DrawArrow(g, GetRightArrowRect(), false, canRight, _hoverIndex == -4);

            int vis = VisibleSlots();

            for (int s = 0; s < vis; s++)
            {
                int idx = _scrollIndex + s;
                if (idx >= TotalTiles()) break;
                var tr = GetTileRect(s);
                var thumbR = GetThumbRect(tr);
                var labelR = new RectangleF(tr.X - 4, thumbR.Bottom + 3, tr.Width + 8, 17);

                if (idx == _items.Count)
                {
                    bool hov = (_hoverIndex == -2);
                    using (var p = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, UiTheme.RadiusControl))
                    using (var fill = new SolidBrush(hov ? UiTheme.BgControlHover : UiTheme.BgSubtle))
                    using (var pen = new Pen(hov ? UiTheme.Accent : UiTheme.BorderControl, 1.2f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.FillPath(fill, p);
                        g.DrawPath(pen, p);
                    }
                    int cx = thumbR.X + thumbR.Width / 2, cy = thumbR.Y + thumbR.Height / 2;
                    using (var plusPen = new Pen(hov ? UiTheme.Accent : UiTheme.TextSecondary, 1.8f))
                    {
                        plusPen.StartCap = LineCap.Round;
                        plusPen.EndCap = LineCap.Round;
                        g.DrawLine(plusPen, cx - 8, cy, cx + 8, cy);
                        g.DrawLine(plusPen, cx, cy - 8, cx, cy + 8);
                    }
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
                    if (item.Thumb != null)
                        g.DrawImage(item.Thumb, thumbR);
                    else
                        g.FillRectangle(Brushes.Black, thumbR);
                }
                g.Restore(st);

                Color borderCol = sel ? UiTheme.Accent : (hovered ? UiTheme.BorderControlHover : UiTheme.BorderControl);
                float borderW = sel ? 2.1f : 1f;
                using (var bp = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, UiTheme.RadiusControl))
                using (var bpen = new Pen(borderCol, borderW))
                    g.DrawPath(bpen, bp);

                if (hovered)
                {
                    var dr = GetDeleteRect(thumbR);
                    using (var db = new SolidBrush(_hoverDelete ? Color.FromArgb(225, 232, 60, 74) : Color.FromArgb(200, 32, 32, 36)))
                        g.FillEllipse(db, dr);
                    using (var xp = new Pen(Color.White, 1.4f))
                    {
                        g.DrawLine(xp, dr.X + 4, dr.Y + 4, dr.Right - 4, dr.Bottom - 4);
                        g.DrawLine(xp, dr.Right - 4, dr.Y + 4, dr.X + 4, dr.Bottom - 4);
                    }
                }

                using (var lf = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var lb = new SolidBrush(sel ? UiTheme.Accent : UiTheme.TextSecondary))
                    g.DrawString(item.Name, lf, lb, labelR, UiUtil.SfCenterEllipsis);
            }
        }

        private static void DrawArrow(Graphics g, Rectangle r, bool left, bool enabled, bool hover)
        {
            Color c = !enabled ? Color.FromArgb(72, 72, 78) : (hover ? UiTheme.Accent : UiTheme.TextSecondary);
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(c, 1.8f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (left)
                {
                    g.DrawLine(pen, cx + 4, cy - 7, cx - 3, cy);
                    g.DrawLine(pen, cx - 3, cy, cx + 4, cy + 7);
                }
                else
                {
                    g.DrawLine(pen, cx - 4, cy - 7, cx + 3, cy);
                    g.DrawLine(pen, cx + 3, cy, cx - 4, cy + 7);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var it in _items) it.Dispose();
                _items.Clear();
            }
            base.Dispose(disposing);
        }
    }

    sealed class CircularPreviewControl : Control
    {
        private Bitmap _frame;
        private bool _screenOn = true;
        private int _brightness = 100;
        private bool _dragging;
        private Point _lastMouse;

        public event Action<float, float> PanDelta;
        public event Action<float> ZoomDelta;

        public CircularPreviewControl()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = UiTheme.BgCard;
            Cursor = Cursors.Hand;
        }

        public void SetFrame(Bitmap bmp, bool screenOn, int brightness)
        {
            var old = _frame;
            _frame = bmp;
            _screenOn = screenOn;
            _brightness = brightness;
            if (old != null) old.Dispose();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _lastMouse = e.Location;
                Cursor = Cursors.SizeAll;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging && PanDelta != null)
            {
                float dx = (e.X - _lastMouse.X) / 110f;
                float dy = (e.Y - _lastMouse.Y) / 110f;
                _lastMouse = e.Location;
                if (Math.Abs(dx) > 0.001f || Math.Abs(dy) > 0.001f)
                    PanDelta(dx, dy);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            Cursor = Cursors.Hand;
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            _dragging = false;
            Cursor = Cursors.Hand;
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ZoomDelta != null)
                ZoomDelta(e.Delta > 0 ? 0.10f : -0.10f);
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            int pad = 16;
            int d = Math.Min(Width, Height) - pad * 2;
            int x = (Width - d) / 2, y = (Height - d) / 2;

            // Soft Win11 Fluent drop shadow under hardware bezel
            using (var sh = new SolidBrush(Color.FromArgb(65, 0, 0, 0)))
                g.FillEllipse(sh, x - 12, y - 10, d + 24, d + 26);

            using (var housing = new LinearGradientBrush(new Rectangle(x - 13, y - 13, d + 26, d + 26),
                Color.FromArgb(72, 74, 80), Color.FromArgb(26, 26, 30), 135f))
                g.FillEllipse(housing, x - 13, y - 13, d + 26, d + 26);

            using (var rimPen = new Pen(Color.FromArgb(92, 94, 102), 1.4f))
                g.DrawEllipse(rimPen, x - 13, y - 13, d + 26, d + 26);

            using (var innerRim = new SolidBrush(Color.FromArgb(10, 10, 12)))
                g.FillEllipse(innerRim, x - 4, y - 4, d + 8, d + 8);

            GraphicsState state = g.Save();
            using (var clipPath = new GraphicsPath())
            {
                clipPath.AddEllipse(x, y, d, d);
                g.SetClip(clipPath);

                if (_screenOn && _frame != null && _brightness > 0)
                {
                    g.DrawImage(_frame, x, y, d, d);
                    if (_brightness < 100)
                    {
                        int dim = Math.Min(220, (int)((100 - _brightness) * 2.1f));
                        using (var dimBrush = new SolidBrush(Color.FromArgb(dim, 0, 0, 0)))
                            g.FillRectangle(dimBrush, x, y, d, d);
                    }
                }
                else
                {
                    g.FillRectangle(Brushes.Black, x, y, d, d);
                    using (var f = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
                    using (var b = new SolidBrush(UiTheme.TextDim))
                        g.DrawString("屏幕已关闭", f, b, new RectangleF(x, y, d, d), UiUtil.SfCenter);
                }
            }
            g.Restore(state);

            using (var glassPen = new Pen(Color.FromArgb(36, 255, 255, 255), 1.2f))
                g.DrawEllipse(glassPen, x, y, d, d);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _frame != null) { _frame.Dispose(); _frame = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Windows 11 Fluent 3-slot horizontal priority bar (left = highest priority).
    /// Slots 0 & 1 ("music" / "game") can be dragged left/right; Slot 2 ("default") is permanently locked.
    /// </summary>
    sealed class MonoPriorityBar : Control
    {
        private readonly string[] _order = { "music", "game", "default" };
        private int _dragIndex = -1;
        private int _hoverIndex = -1;
        private int _dragOffsetX;
        private float _dragDrawX;
        private bool _orderDirty;

        public event EventHandler OrderChanged;

        public MonoPriorityBar()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Font = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
            BackColor = UiTheme.BgCard;
            Height = 28;
        }

        public string OrderCsv
        {
            get { return string.Join(",", _order); }
            set
            {
                string[] norm = AppConfig.NormalizePriority(value);
                bool changed = false;
                for (int i = 0; i < 3; i++)
                {
                    if (_order[i] != norm[i]) { _order[i] = norm[i]; changed = true; }
                }
                if (changed) Invalidate();
            }
        }

        private static string GetLabel(string key)
        {
            switch (key)
            {
                case "music": return "音乐背景";
                case "game": return "游戏背景";
                default: return "默认背景";
            }
        }

        private static FluentIcon GetKeyIcon(string key)
        {
            switch (key)
            {
                case "music": return FluentIcon.Music;
                case "game": return FluentIcon.Gamepad;
                default: return FluentIcon.Wallpaper;
            }
        }

        private float SlotGap() { return 18f; }
        private float SlotWidth() { return Math.Max(48f, (Width - 1.5f - SlotGap() * 2f) / 3f); }
        private RectangleF GetSlotRect(int idx)
        {
            float sw = SlotWidth();
            float x = 0.5f + idx * (sw + SlotGap());
            return new RectangleF(x, 0.5f, sw, Height - 1.5f);
        }

        private int HitSlot(int x)
        {
            for (int i = 0; i < 3; i++)
            {
                var r = GetSlotRect(i);
                if (x >= r.Left - 4 && x <= r.Right + 4) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragIndex >= 0)
            {
                float sw = SlotWidth();
                float maxDragX = GetSlotRect(1).X;
                _dragDrawX = Math.Max(0.5f, Math.Min(maxDragX + 2f, e.X - _dragOffsetX));
                float dragCenter = _dragDrawX + sw * 0.5f;
                float midBetween0And1 = (GetSlotRect(0).Right + GetSlotRect(1).Left) * 0.5f;

                int targetIdx = dragCenter >= midBetween0And1 ? 1 : 0;
                if (targetIdx != _dragIndex)
                {
                    string tmp = _order[0];
                    _order[0] = _order[1];
                    _order[1] = tmp;
                    _dragIndex = targetIdx;
                    _orderDirty = true;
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
                    _dragIndex = idx;
                    _dragOffsetX = (int)(e.X - r.X);
                    _dragDrawX = r.X;
                    _orderDirty = false;
                    Capture = true;
                    Cursor = Cursors.SizeWE;
                    Invalidate();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { FinishDrag(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { FinishDrag(); base.OnMouseCaptureChanged(e); }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_dragIndex < 0) { _hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        private void FinishDrag()
        {
            if (_dragIndex < 0) return;
            _dragIndex = -1;
            Capture = false;
            Invalidate();
            if (_orderDirty)
            {
                _orderDirty = false;
                if (OrderChanged != null) OrderChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float gap = SlotGap();
            float sw = SlotWidth();
            using (var chevPen = new Pen(UiTheme.TextDim, 1.5f))
            {
                chevPen.StartCap = LineCap.Round;
                chevPen.EndCap = LineCap.Round;
                for (int i = 0; i < 2; i++)
                {
                    float cx = 0.5f + (i + 1) * sw + i * gap + gap * 0.5f;
                    float cy = Height * 0.5f;
                    g.DrawLine(chevPen, cx - 2.5f, cy - 3.5f, cx + 2.5f, cy);
                    g.DrawLine(chevPen, cx + 2.5f, cy, cx - 2.5f, cy + 3.5f);
                }
            }

            for (int i = 0; i < 3; i++)
            {
                var r = GetSlotRect(i);
                if (i == _dragIndex)
                {
                    using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
                    using (var pen = new Pen(UiTheme.Accent, 1.1f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.DrawPath(pen, p);
                    }
                    continue;
                }
                bool isLocked = (i == 2);
                DrawChip(g, r, i, _order[i], !isLocked && (i == _hoverIndex), false, isLocked);
            }

            if (_dragIndex >= 0)
            {
                var dragRect = new RectangleF(_dragDrawX, 0.5f, sw, Height - 1.5f);
                DrawChip(g, dragRect, _dragIndex, _order[_dragIndex], true, true, false);
            }
        }

        private void DrawChip(Graphics g, RectangleF r, int rankIndex, string key, bool hover, bool dragging, bool locked)
        {
            Color bg = locked
                ? UiTheme.BgSubtle
                : (dragging ? UiTheme.Accent : (hover ? UiTheme.BgControlHover : UiTheme.BgControl));
            Color bd = locked
                ? UiTheme.BorderCard
                : (dragging ? UiTheme.Accent : (rankIndex == 0 ? Color.FromArgb(140, UiTheme.Accent) : (hover ? UiTheme.BorderControlHover : UiTheme.BorderControl)));
            Color tc = locked
                ? UiTheme.TextDim
                : (dragging ? UiTheme.AccentText : UiTheme.TextPrimary);
            Color badgeBg = locked
                ? Color.FromArgb(52, 52, 56)
                : (dragging ? Color.FromArgb(20, 32, 42) : (rankIndex == 0 ? UiTheme.Accent : Color.FromArgb(72, 72, 78)));
            Color badgeTc = locked
                ? UiTheme.TextDim
                : (dragging ? UiTheme.Accent : (rankIndex == 0 ? UiTheme.AccentText : UiTheme.TextSecondary));

            using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, dragging ? 1.4f : 1f))
            {
                if (locked) pen.DashStyle = DashStyle.Dot;
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }
            if (!locked && !dragging)
                UiUtil.DrawTopSpecular(g, r.X, r.Y, r.Width, UiTheme.RadiusControl, UiTheme.SpecularTop);

            // Rank pill (1 / 2 / 3)
            float bSz = 16f, bx = r.X + 7f, by = r.Y + (r.Height - bSz) * 0.5f;
            using (var bb = new SolidBrush(badgeBg))
                g.FillEllipse(bb, bx, by, bSz, bSz);
            using (var bf = new Font("Bahnschrift", 8.2f, FontStyle.Bold))
            using (var bt = new SolidBrush(badgeTc))
                g.DrawString((rankIndex + 1).ToString(), bf, bt, new RectangleF(bx, by + 0.5f, bSz, bSz), UiUtil.SfCenter);

            // Small Fluent icon + label
            float ix = bx + bSz + 4.5f;
            float iy = r.Y + (r.Height - 12f) * 0.5f;
            FluentIconDrawer.Draw(g, GetKeyIcon(key), ix, iy, 12f, locked ? UiTheme.TextDim : (dragging ? UiTheme.AccentText : (rankIndex == 0 ? UiTheme.Accent : UiTheme.TextSecondary)));

            using (var tb = new SolidBrush(tc))
                g.DrawString(GetLabel(key), Font, tb, new RectangleF(ix + 14.5f, r.Y, r.Width - (ix - r.X) - 26f, r.Height), UiUtil.SfNearEllipsis);

            if (!locked)
            {
                float gx = r.Right - 9.5f, gy = r.Y + r.Height * 0.5f;
                using (var gb = new SolidBrush(dragging ? Color.FromArgb(120, 6, 19, 26) : Color.FromArgb(135, 200, 200, 210)))
                {
                    g.FillEllipse(gb, gx, gy - 4f, 2.2f, 2.2f);
                    g.FillEllipse(gb, gx, gy - 1f, 2.2f, 2.2f);
                    g.FillEllipse(gb, gx, gy + 2f, 2.2f, 2.2f);
                }
            }
            else
            {
                float lx = r.Right - 13f, ly = r.Y + r.Height * 0.5f - 1f;
                using (var lp = new Pen(UiTheme.TextDim, 1.2f))
                using (var lb = new SolidBrush(UiTheme.TextDim))
                {
                    g.DrawArc(lp, lx + 1.5f, ly - 5f, 5f, 5f, 180, 180);
                    g.FillRectangle(lb, lx, ly - 1.5f, 8f, 6f);
                }
            }
        }
    }
}

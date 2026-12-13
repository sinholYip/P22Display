using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace P22Display
{
    /// <summary>
    /// Single source of truth for P22 Display monochrome design language:
    /// concentric corner radius scale (Card 12 -> Control/SubCard 8 -> Inner Pill 6)
    /// and unified surface / border / typography colors.
    /// </summary>
    static class UiTheme
    {
        public const int RadiusCard = 12;
        public const int RadiusControl = 8;
        public const int RadiusInner = 6;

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

        public static readonly Color DangerBg = Color.FromArgb(46, 28, 30);
        public static readonly Color DangerHover = Color.FromArgb(68, 34, 38);
        public static readonly Color DangerBorder = Color.FromArgb(88, 46, 50);
        public static readonly Color DangerText = Color.FromArgb(248, 176, 176);

        public static readonly Color StatusOk = Color.FromArgb(74, 222, 128);
        public static readonly Color StatusErr = Color.FromArgb(248, 113, 113);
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
    }

    sealed class RoundedCard : Panel
    {
        public Color FillColor = UiTheme.BgCard;
        public Color BorderColor = UiTheme.BorderCard;
        public int Radius = UiTheme.RadiusCard;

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
        }
    }

    sealed class MonoButton : Control
    {
        public Color NormalBg = UiTheme.BgControl;
        public Color HoverBg = UiTheme.BgControlHover;
        public Color BorderColor = UiTheme.BorderControl;
        public Color HoverBorderColor = UiTheme.BorderControlHover;
        public Color TextColor = UiTheme.TextPrimary;
        public int Radius = UiTheme.RadiusControl;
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

            Color pressedBg = (NormalBg == UiTheme.Accent)
                ? UiTheme.AccentHover
                : (NormalBg == UiTheme.BgControl ? UiTheme.BgControlPressed : HoverBg);
            Color bg = Selected ? UiTheme.Accent : (_down ? pressedBg : (_hover ? HoverBg : NormalBg));
            Color bd = Selected ? UiTheme.Accent : (_hover ? (BorderColor == UiTheme.BorderControl ? HoverBorderColor : BorderColor) : BorderColor);
            Color tc = Selected ? UiTheme.AccentText : TextColor;

            using (var path = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, Radius))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            using (var brush = new SolidBrush(tc))
            {
                if (Selected && !Font.Bold)
                {
                    using (var boldFont = new Font(Font.FontFamily, Font.Size, FontStyle.Bold))
                        g.DrawString(Text, boldFont, brush, new RectangleF(0, 0, Width, Height), UiUtil.SfCenter);
                }
                else
                {
                    g.DrawString(Text, Font, brush, new RectangleF(0, 0, Width, Height), UiUtil.SfCenter);
                }
            }
        }
    }

    sealed class MonoSlider : Control
    {
        private int _min = 0, _max = 100, _value = 50;
        private bool _dragging;
        public event EventHandler ValueChanged;

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int Value
        {
            get { return _value; }
            set { int v = value < _min ? _min : (value > _max ? _max : value); if (v != _value) { _value = v; Invalidate(); } }
        }

        public MonoSlider() { DoubleBuffered = true; Cursor = Cursors.Hand; Height = 24; }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromX(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) UpdateFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { _dragging = false; base.OnMouseCaptureChanged(e); }

        private void UpdateFromX(int x)
        {
            float pad = 8f, trackW = Math.Max(1f, Width - pad * 2);
            float ratio = Math.Max(0f, Math.Min(1f, (x - pad) / trackW));
            int v = _min + (int)Math.Round(ratio * (_max - _min));
            if (v != _value) { _value = v; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pad = 8f, trackH = 4f, trackY = (Height - trackH) * 0.5f, trackW = Width - pad * 2;
            float ratio = _max > _min ? (float)(_value - _min) / (_max - _min) : 0f;
            float fillW = trackW * ratio;

            using (var bgPath = UiUtil.RoundedRect(pad, trackY, trackW, trackH, 2f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(46, 46, 52))) g.FillPath(bgBrush, bgPath);
            if (fillW > 1f)
            {
                using (var fgPath = UiUtil.RoundedRect(pad, trackY, fillW, trackH, 2f))
                using (var fgBrush = new SolidBrush(Color.FromArgb(244, 244, 245))) g.FillPath(fgBrush, fgPath);
            }
            float thumbD = 14f, thumbX = pad + fillW - thumbD * 0.5f, thumbY = (Height - thumbD) * 0.5f;
            using (var shadow = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillEllipse(shadow, thumbX, thumbY + 1f, thumbD, thumbD);
            using (var thumbBrush = new SolidBrush(Color.FromArgb(250, 250, 250))) g.FillEllipse(thumbBrush, thumbX, thumbY, thumbD, thumbD);
        }
    }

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

        public MonoSegmented() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.5f); Height = 30; }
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
            using (var outer = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var bg = new SolidBrush(UiTheme.BgSubtle))
            using (var pen = new Pen(UiTheme.BorderControl, 1f)) { g.FillPath(bg, outer); g.DrawPath(pen, outer); }

            if (_items.Length == 0) return;
            float segW = (Width - 6f) / _items.Length;

            for (int i = 0; i < _items.Length; i++)
            {
                var rect = new RectangleF(3f + i * segW, 3f, segW, Height - 6f);
                bool sel = (i == _selectedIndex);
                if (sel)
                {
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                    using (var fill = new SolidBrush(UiTheme.Accent)) g.FillPath(fill, sp);
                }
                else if (i == _hoverIndex)
                {
                    using (var sp = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
                    using (var fill = new SolidBrush(UiTheme.BgControlHover)) g.FillPath(fill, sp);
                }
                Color tc = sel ? UiTheme.AccentText : UiTheme.TextSecondary;
                using (var f = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var b = new SolidBrush(tc)) g.DrawString(_items[i], f, b, rect, UiUtil.SfCenter);
            }
        }
    }

    sealed class MonoToggle : Control
    {
        private bool _checked;
        public event EventHandler CheckedChanged;
        public bool Checked { get { return _checked; } set { if (_checked != value) { _checked = value; Invalidate(); } } }

        public MonoToggle() { DoubleBuffered = true; Cursor = Cursors.Hand; Font = new Font("Microsoft YaHei UI", 8.8f); Height = 26; }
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
            float pw = 36f, ph = 20f, py = (Height - ph) * 0.5f;
            using (var pill = UiUtil.RoundedRect(0, py, pw, ph, ph * 0.5f))
            using (var fill = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(46, 46, 52))) g.FillPath(fill, pill);

            float knobD = 14f, knobX = _checked ? (pw - knobD - 3f) : 3f, knobY = py + 3f;
            using (var knob = new SolidBrush(_checked ? Color.FromArgb(16, 16, 18) : Color.FromArgb(150, 150, 158))) g.FillEllipse(knob, knobX, knobY, knobD, knobD);

            using (var brush = new SolidBrush(_checked ? Color.FromArgb(244, 244, 245) : Color.FromArgb(156, 156, 166)))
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
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgSubtle))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }

            int swSz = 14, swY = (Height - swSz) / 2;
            using (var sw = new SolidBrush(SwatchColor))
            using (var rim = new Pen(Color.FromArgb(95, 255, 255, 255), 1f)) { g.FillEllipse(sw, 9, swY, swSz, swSz); g.DrawEllipse(rim, 9, swY, swSz, swSz); }

            using (var tb = new SolidBrush(UiTheme.TextPrimary))
            {
                g.DrawString(Text, Font, tb, new RectangleF(30, 0, Width - 34, Height), UiUtil.SfNear);
            }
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
            var rect = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            using (var p = UiUtil.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, UiTheme.RadiusInner))
            using (var b = new SolidBrush(e.Item.Selected ? UiTheme.BgControlHover : UiTheme.BgCard))
                e.Graphics.FillPath(b, p);
        }
    }

    sealed class MonoColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return UiTheme.BgCard; } }
        public override Color MenuBorder { get { return UiTheme.BorderControl; } }
        public override Color ImageMarginGradientBegin { get { return UiTheme.BgCard; } }
        public override Color ImageMarginGradientMiddle { get { return UiTheme.BgCard; } }
        public override Color ImageMarginGradientEnd { get { return UiTheme.BgCard; } }
    }

    sealed class MonoDropdown : Control
    {
        private string[] _items = new string[0];
        private string _selected = "";
        private bool _hover;
        private readonly ContextMenuStrip _menu;
        public event EventHandler SelectedChanged;

        public string SelectedItem { get { return _selected; } set { _selected = value ?? ""; Invalidate(); } }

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
                BackColor = Color.FromArgb(24, 24, 27),
                ForeColor = Color.FromArgb(244, 244, 245),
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
                    Invalidate();
                    if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
                };
                _menu.Items.Add(mi);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _menu.Items.Count > 0)
            {
                _menu.MinimumSize = new Size(Width, 0);
                _menu.Show(this, new Point(0, Height + 2));
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var p = UiUtil.RoundedRect(0.5f, 0.5f, Width - 1.5f, Height - 1.5f, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(_hover ? UiTheme.BgControlHover : UiTheme.BgSubtle))
            using (var pen = new Pen(_hover ? UiTheme.BorderControlHover : UiTheme.BorderControl, 1f)) { g.FillPath(fill, p); g.DrawPath(pen, p); }

            string disp = string.IsNullOrEmpty(_selected) ? "（未选择）" : _selected;
            Color tc = string.IsNullOrEmpty(_selected) ? UiTheme.TextDim : UiTheme.TextPrimary;
            using (var b = new SolidBrush(tc))
                g.DrawString(disp, Font, b, new RectangleF(10, 0, Width - 28, Height), UiUtil.SfNearEllipsis);

            int cx = Width - 14, cy = Height / 2 - 2;
            using (var pen = new Pen(UiTheme.TextSecondary, 1.6f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - 4, cy, cx, cy + 4);
                g.DrawLine(pen, cx, cy + 4, cx + 4, cy);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _menu.Dispose(); base.Dispose(disposing); }
    }

    sealed class PresetNameDialog : Form
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        private readonly TextBox _txt;
        public string PresetName { get { return _txt.Text.Trim(); } }

        public PresetNameDialog(string initialName)
        {
            Text = "保存显示与背景方案";
            ClientSize = new Size(360, 148);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(18, 18, 20);
            ForeColor = Color.FromArgb(244, 244, 245);
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label
            {
                Text = "输入方案名称（保存当前表盘、排版、背景与频谱配置）：",
                ForeColor = Color.FromArgb(161, 161, 170),
                Location = new Point(20, 18),
                Size = new Size(320, 22)
            });

            var txtBoxWrap = new RoundedCard
            {
                Location = new Point(20, 46),
                Size = new Size(320, 32),
                FillColor = UiTheme.BgSubtle,
                BorderColor = UiTheme.BorderControl,
                Radius = UiTheme.RadiusControl,
                BackColor = BackColor
            };
            Controls.Add(txtBoxWrap);

            _txt = new TextBox
            {
                Text = initialName ?? "",
                Location = new Point(10, 6),
                Size = new Size(300, 22),
                BackColor = UiTheme.BgSubtle,
                ForeColor = UiTheme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Microsoft YaHei UI", 10f)
            };
            txtBoxWrap.Controls.Add(_txt);

            var btnOk = new MonoButton
            {
                Text = "保存",
                Location = new Point(176, 96),
                Size = new Size(78, 32),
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
                Location = new Point(262, 96),
                Size = new Size(78, 32),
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
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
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
            BackColor = Color.FromArgb(22, 22, 24);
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
                    using (var pen = new Pen(hov ? UiTheme.TextSecondary : UiTheme.BorderControl, 1.2f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.FillPath(fill, p);
                        g.DrawPath(pen, p);
                    }
                    int cx = thumbR.X + thumbR.Width / 2, cy = thumbR.Y + thumbR.Height / 2;
                    using (var plusPen = new Pen(hov ? UiTheme.TextPrimary : UiTheme.TextSecondary, 2f))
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
                float borderW = sel ? 2f : 1f;
                using (var bp = UiUtil.RoundedRect(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1f, thumbR.Height - 1f, UiTheme.RadiusControl))
                using (var bpen = new Pen(borderCol, borderW))
                    g.DrawPath(bpen, bp);

                if (hovered)
                {
                    var dr = GetDeleteRect(thumbR);
                    using (var db = new SolidBrush(_hoverDelete ? Color.FromArgb(220, 239, 68, 68) : Color.FromArgb(190, 24, 24, 28)))
                        g.FillEllipse(db, dr);
                    using (var xp = new Pen(Color.FromArgb(244, 244, 245), 1.4f))
                    {
                        g.DrawLine(xp, dr.X + 4, dr.Y + 4, dr.Right - 4, dr.Bottom - 4);
                        g.DrawLine(xp, dr.Right - 4, dr.Y + 4, dr.X + 4, dr.Bottom - 4);
                    }
                }

                using (var lf = new Font(Font.FontFamily, Font.Size, sel ? FontStyle.Bold : FontStyle.Regular))
                using (var lb = new SolidBrush(sel ? Color.FromArgb(244, 244, 245) : Color.FromArgb(156, 156, 166)))
                    g.DrawString(item.Name, lf, lb, labelR, UiUtil.SfCenterEllipsis);
            }
        }

        private static void DrawArrow(Graphics g, Rectangle r, bool left, bool enabled, bool hover)
        {
            Color c = !enabled ? Color.FromArgb(55, 55, 62) : (hover ? Color.FromArgb(244, 244, 245) : Color.FromArgb(161, 161, 170));
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(c, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (left)
                {
                    g.DrawLine(pen, cx + 4, cy - 8, cx - 4, cy);
                    g.DrawLine(pen, cx - 4, cy, cx + 4, cy + 8);
                }
                else
                {
                    g.DrawLine(pen, cx - 4, cy - 8, cx + 4, cy);
                    g.DrawLine(pen, cx + 4, cy, cx - 4, cy + 8);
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
            BackColor = Color.FromArgb(22, 22, 24);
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

            using (var housing = new LinearGradientBrush(new Rectangle(x - 13, y - 13, d + 26, d + 26),
                Color.FromArgb(56, 56, 62), Color.FromArgb(16, 16, 18), 135f))
                g.FillEllipse(housing, x - 13, y - 13, d + 26, d + 26);

            using (var rimPen = new Pen(Color.FromArgb(72, 72, 78), 1.5f))
                g.DrawEllipse(rimPen, x - 13, y - 13, d + 26, d + 26);

            using (var innerRim = new SolidBrush(Color.FromArgb(8, 8, 9)))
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
                    using (var b = new SolidBrush(Color.FromArgb(120, 161, 161, 170)))
                        g.DrawString("屏幕已关闭", f, b, new RectangleF(x, y, d, d), UiUtil.SfCenter);
                }
            }
            g.Restore(state);

            using (var glassPen = new Pen(Color.FromArgb(30, 255, 255, 255), 1.2f))
                g.DrawEllipse(glassPen, x, y, d, d);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _frame != null) { _frame.Dispose(); _frame = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 3-slot horizontal priority bar (left = highest priority).
    /// Slots 0 & 1 ("music" / "game") can be smoothly dragged left/right to swap priority.
    /// Slot 2 ("default") is permanently locked as the lowest fallback layer.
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
                float maxDragX = GetSlotRect(1).X; // cannot drag into locked slot 2 ("default")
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
                // Only slots 0 and 1 are draggable; slot 2 ("default") is permanently locked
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

        protected override void OnMouseUp(MouseEventArgs e)
        {
            FinishDrag();
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            FinishDrag();
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_dragIndex < 0)
            {
                _hoverIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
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
            using (var chevPen = new Pen(Color.FromArgb(115, 115, 126), 1.6f))
            {
                chevPen.StartCap = LineCap.Round;
                chevPen.EndCap = LineCap.Round;
                for (int i = 0; i < 2; i++)
                {
                    float cx = 0.5f + (i + 1) * sw + i * gap + gap * 0.5f;
                    float cy = Height * 0.5f;
                    g.DrawLine(chevPen, cx - 2.5f, cy - 4f, cx + 2.5f, cy);
                    g.DrawLine(chevPen, cx + 2.5f, cy, cx - 2.5f, cy + 4f);
                }
            }

            for (int i = 0; i < 3; i++)
            {
                var r = GetSlotRect(i);
                if (i == _dragIndex)
                {
                    using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
                    using (var pen = new Pen(UiTheme.BorderControlHover, 1.1f))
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
                ? Color.FromArgb(24, 24, 27)
                : (dragging ? UiTheme.Accent : (rankIndex == 0 ? Color.FromArgb(44, 44, 52) : (hover ? UiTheme.BgControlHover : UiTheme.BgControl)));
            Color bd = locked
                ? UiTheme.BorderCard
                : (dragging ? UiTheme.Accent : (rankIndex == 0 ? Color.FromArgb(145, 145, 158) : (hover ? UiTheme.BorderControlHover : UiTheme.BorderControl)));
            Color tc = locked
                ? UiTheme.TextDim
                : (dragging ? UiTheme.AccentText : UiTheme.TextPrimary);
            Color badgeBg = locked
                ? Color.FromArgb(40, 40, 46)
                : (dragging ? Color.FromArgb(24, 24, 28) : (rankIndex == 0 ? UiTheme.Accent : Color.FromArgb(62, 62, 70)));
            Color badgeTc = locked
                ? UiTheme.TextDim
                : (dragging ? UiTheme.Accent : (rankIndex == 0 ? UiTheme.AccentText : Color.FromArgb(212, 212, 220)));

            using (var p = UiUtil.RoundedRect(r.X, r.Y, r.Width, r.Height, UiTheme.RadiusControl))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(bd, dragging ? 1.4f : 1f))
            {
                if (locked) pen.DashStyle = DashStyle.Dot;
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }

            // Rank pill (1 / 2 / 3)
            float bSz = 16f, bx = r.X + 7f, by = r.Y + (r.Height - bSz) * 0.5f;
            using (var bb = new SolidBrush(badgeBg))
                g.FillEllipse(bb, bx, by, bSz, bSz);
            using (var bf = new Font("Bahnschrift", 8.2f, FontStyle.Bold))
            using (var bt = new SolidBrush(badgeTc))
                g.DrawString((rankIndex + 1).ToString(), bf, bt, new RectangleF(bx, by + 0.5f, bSz, bSz), UiUtil.SfCenter);

            using (var tb = new SolidBrush(tc))
                g.DrawString(GetLabel(key), Font, tb, new RectangleF(bx + bSz + 4f, r.Y, r.Width - bSz - 22f, r.Height), UiUtil.SfNearEllipsis);

            // Subtle drag-grip dots on draggable chips, or tiny padlock icon on locked slot 3
            if (!locked)
            {
                float gx = r.Right - 10f, gy = r.Y + r.Height * 0.5f;
                using (var gb = new SolidBrush(dragging ? Color.FromArgb(100, 14, 14, 16) : Color.FromArgb(120, 200, 200, 212)))
                {
                    g.FillEllipse(gb, gx, gy - 4f, 2.2f, 2.2f);
                    g.FillEllipse(gb, gx, gy - 1f, 2.2f, 2.2f);
                    g.FillEllipse(gb, gx, gy + 2f, 2.2f, 2.2f);
                }
            }
            else
            {
                // Minimalist lock badge at right edge
                float lx = r.Right - 13f, ly = r.Y + r.Height * 0.5f - 1f;
                using (var lp = new Pen(Color.FromArgb(108, 108, 118), 1.2f))
                using (var lb = new SolidBrush(Color.FromArgb(108, 108, 118)))
                {
                    g.DrawArc(lp, lx + 1.5f, ly - 5f, 5f, 5f, 180, 180);
                    g.FillRectangle(lb, lx, ly - 1.5f, 8f, 6f);
                }
            }
        }
    }
}

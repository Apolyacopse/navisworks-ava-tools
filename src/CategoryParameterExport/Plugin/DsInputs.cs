using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    internal enum DsButtonKind { Secondary, Primary }

    /// <summary>
    /// A button of the card design, drawn by itself: rounded, red (primary) or white with a grey border (secondary),
    /// darker under the mouse and when pressed, grey with readable text when unavailable, a dotted ring for keyboard
    /// focus. Still a Button underneath: Enter / Esc (AcceptButton / CancelButton), DialogResult, access keys, Space.
    /// </summary>
    internal sealed class DsButton : Button
    {
        private DsButtonKind _kind;
        private bool _hover, _down;

        public DsButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Font = DsStyle.StrongFont();
            Cursor = Cursors.Hand;
            Padding = Padding.Empty;
            MinimumSize = new Size(0, DsDraw.Px(32));
        }

        public DsButtonKind Kind { get { return _kind; } set { _kind = value; Invalidate(); } }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var t = TextRenderer.MeasureText(Text, Font);
            return new Size(Math.Max(MinimumSize.Width, t.Width + 2 * DsDraw.Px(DsStyle.Space4)), Math.Max(MinimumSize.Height, DsDraw.Px(32)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            bool primary = _kind == DsButtonKind.Primary;
            Color fill, border, text;
            if (!Enabled) { fill = DsStyle.Neutral100; border = DsStyle.Neutral200; text = DsStyle.Neutral500; }
            else if (primary) { fill = _down ? DsStyle.Brand700 : _hover ? DsStyle.Brand600 : DsStyle.Brand500; border = fill; text = DsStyle.Neutral0; }
            else { fill = _down ? DsStyle.Neutral100 : _hover ? DsStyle.Neutral50 : DsStyle.Neutral0; border = _hover || _down ? DsStyle.Neutral400 : DsStyle.Neutral300; text = DsStyle.Text; }
            float lw = Math.Max(1f, DsDraw.Scale);
            var box = new RectangleF(lw / 2f, lw / 2f, Width - lw - 1, Height - lw - 1);
            using (var path = DsDraw.Rounded(box, DsDraw.Px(DsStyle.RadiusMd)))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(border, lw)) g.DrawPath(pen, path);
            }
            if (Focused && ShowFocusCues && Enabled)
            {
                float inset = DsDraw.Px(DsStyle.Space1);       // as the cards' focus outline
                using (var path = DsDraw.Rounded(new RectangleF(inset, inset, Width - 2 * inset - 1, Height - 2 * inset - 1), DsDraw.Px(DsStyle.RadiusSm)))
                using (var pen = new Pen(primary ? DsStyle.Neutral0 : DsStyle.Brand400, lw) { DashStyle = DashStyle.Dot })
                    g.DrawPath(pen, path);
            }
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                        (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(DsDraw.Px(DsStyle.Space2), 0, Width - 2 * DsDraw.Px(DsStyle.Space2), Height), text, flags);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { _hover = _down = false; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }

    /// <summary>
    /// A label drawn without the few pixels of padding Windows adds before the text, so a caption starts on the same
    /// left edge as the cards, bars and switches of its column. Still a Label: its access key (&amp;) focuses the next control.
    /// </summary>
    internal sealed class CaptionLabel : Label
    {
        private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        public CaptionLabel(string text)
        {
            Text = text;
            AutoSize = true;
            ForeColor = DsStyle.Text;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var t = TextRenderer.MeasureText(Text, Font, Size.Empty, Flags);
            return new Size(t.Width + 2 * Inset, t.Height);
        }

        // one pixel, so a round first letter ("C", "O") is never clipped by the label's own edge
        private static int Inset { get { return Math.Max(1, DsDraw.Px(1)); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : BackColor)) e.Graphics.FillRectangle(back, ClientRectangle);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Inset, 0, Math.Max(1, Width - Inset), Height), Enabled ? ForeColor : DsStyle.Neutral500,
                                  Flags | (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix));
        }
    }

    /// <summary>
    /// The muted line of a footer (the live summary of the choices, a list's count): up to two lines, cut with an
    /// ellipsis after that, centred on the buttons' height; the whole text is also its tooltip. Never widens the window.
    /// </summary>
    internal sealed class FooterNote : Label
    {
        private static readonly ToolTip Tip = new ToolTip();

        public FooterNote()
        {
            AutoSize = false;
            UseMnemonic = false;
            ForeColor = DsStyle.TextMuted;
            Size = new Size(DsDraw.Px(60), DsDraw.Px(32));
        }

        public override Size GetPreferredSize(Size proposedSize) { return new Size(DsDraw.Px(60), DsDraw.Px(32)); }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Tip.SetToolTip(this, Text); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : BackColor)) e.Graphics.FillRectangle(back, ClientRectangle);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
            int line = TextRenderer.MeasureText("Ag", Font).Height;
            int need = TextRenderer.MeasureText(Text ?? "", Font, new Size(Math.Max(1, Width), int.MaxValue), flags).Height;
            int h = Math.Min(Math.Min(need, 2 * line), Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, (Height - h) / 2, Width, h), ForeColor, flags);
        }
    }

    /// <summary>The footer band of a card window: actions on the left, a <see cref="FooterNote"/>, the main action and Cancel on the right.</summary>
    internal static class DsFooter
    {
        public static TableLayoutPanel Build(Control[] left, FooterNote note, Button ok, Button cancel)
        {
            left = left ?? new Control[0];
            var footer = new TableLayoutPanel
            {
                ColumnCount = left.Length + 3, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                BackColor = DsStyle.Neutral50, Margin = Padding.Empty,
                Padding = new Padding(DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space3), DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space3))
            };
            footer.Paint += (s, e) => { using (var pen = new Pen(DsStyle.Neutral200, Math.Max(1f, DsDraw.Scale))) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
            for (int i = 0; i < left.Length; i++)
            {
                footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                left[i].Anchor = AnchorStyles.Left;
                left[i].Margin = new Padding(0, 0, DsDraw.Px(DsStyle.Space2), 0);
                footer.Controls.Add(left[i], i, 0);
            }
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            note.Dock = DockStyle.Fill;
            note.Margin = new Padding(left.Length > 0 ? DsDraw.Px(DsStyle.Space1) : 0, 0, 0, 0);
            footer.Controls.Add(note, left.Length, 0);
            if (ok != null)
            {
                ok.Anchor = AnchorStyles.Right;
                ok.Margin = new Padding(DsDraw.Px(DsStyle.Space3), 0, cancel != null ? DsDraw.Px(DsStyle.Space2) : 0, 0);
                footer.Controls.Add(ok, left.Length + 1, 0);
            }
            if (cancel != null)
            {
                cancel.Anchor = AnchorStyles.Right;
                cancel.Margin = Padding.Empty;
                footer.Controls.Add(cancel, left.Length + 2, 0);
            }
            return footer;
        }
    }

    /// <summary>
    /// A 0-100 slider of the card design: a thin track filled red up to a round knob. Drag or click to set it; the arrow
    /// keys step by <see cref="SmallChange"/>, Page Up / Down by <see cref="LargeChange"/>, Home / End to the ends.
    /// </summary>
    internal sealed class DsSlider : Control
    {
        private int _min, _max = 100, _value;
        private bool _drag, _hover;
        public event EventHandler ValueChanged;

        public DsSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
            SmallChange = 1;
            LargeChange = 10;
            Size = new Size(DsDraw.Px(240), DsDraw.Px(28));
            AccessibleRole = AccessibleRole.Slider;
        }

        public int SmallChange { get; set; }
        public int LargeChange { get; set; }
        public int Minimum { get { return _min; } set { _min = value; Value = _value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Value = _value; Invalidate(); } }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        private int Knob { get { return DsDraw.Px(DsStyle.Space5); } }
        private float Left0 { get { return Knob / 2f + DsDraw.Px(2); } }
        private float Right0 { get { return Width - Knob / 2f - DsDraw.Px(2); } }
        private float X(int v) { return _max == _min ? Left0 : Left0 + (Right0 - Left0) * (v - _min) / (float)(_max - _min); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            float cy = Height / 2f, th = DsDraw.Px(4), kx = X(_value);
            using (var path = DsDraw.Rounded(new RectangleF(Left0, cy - th / 2f, Right0 - Left0, th), th / 2f))
            using (var b = new SolidBrush(Enabled ? DsStyle.Neutral300 : DsStyle.Neutral200)) g.FillPath(b, path);
            if (kx > Left0)
                using (var path = DsDraw.Rounded(new RectangleF(Left0, cy - th / 2f, kx - Left0, th), th / 2f))
                using (var b = new SolidBrush(Enabled ? DsStyle.Brand500 : DsStyle.Neutral400)) g.FillPath(b, path);
            float k = Knob, lw = Math.Max(2f, 2f * DsDraw.Scale);
            var knob = new RectangleF(kx - k / 2f + lw / 2f, cy - k / 2f + lw / 2f, k - lw, k - lw);
            using (var b = new SolidBrush(DsStyle.Neutral0)) g.FillEllipse(b, knob);
            using (var pen = new Pen(!Enabled ? DsStyle.Neutral400 : _drag || _hover ? DsStyle.Brand600 : DsStyle.Brand500, lw)) g.DrawEllipse(pen, knob);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot })
                    g.DrawEllipse(pen, kx - k / 2f - DsDraw.Px(2), cy - k / 2f - DsDraw.Px(2), k + DsDraw.Px(4) - 1, k + DsDraw.Px(4) - 1);
        }

        private void SetFromX(int x)
        {
            float f = (x - Left0) / Math.Max(1f, Right0 - Left0);
            Value = _min + (int)Math.Round(Math.Max(0f, Math.Min(1f, f)) * (_max - _min));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Focus();
            _drag = true;
            Capture = true;
            SetFromX(e.X);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag) SetFromX(e.X);
            else
            {
                bool h = Math.Abs(e.X - X(_value)) <= Knob;
                if (h != _hover) { _hover = h; Invalidate(); }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; Capture = false; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (Enabled && Focused) Value += Math.Sign(e.Delta) * SmallChange; }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Value -= SmallChange; e.Handled = true; break;
                case Keys.Right: case Keys.Up: Value += SmallChange; e.Handled = true; break;
                case Keys.PageDown: Value -= LargeChange; e.Handled = true; break;
                case Keys.PageUp: Value += LargeChange; e.Handled = true; break;
                case Keys.Home: Value = _min; e.Handled = true; break;
                case Keys.End: Value = _max; e.Handled = true; break;
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccessible(this); }

        private sealed class SliderAccessible : ControlAccessibleObject
        {
            private readonly DsSlider _s;
            public SliderAccessible(DsSlider s) : base(s) { _s = s; }
            public override AccessibleRole Role { get { return AccessibleRole.Slider; } }
            public override string Value
            {
                get { return _s.Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                set { int v; if (int.TryParse(value, out v)) _s.Value = v; }
            }
        }
    }

    /// <summary>
    /// A search field of the card design: a rounded box with a magnifier, a text box without its own border, a grey
    /// hint while it is empty and a clear button (x) while it holds text. <see cref="Box"/> is the text box itself (its
    /// events and text); the access key in <see cref="Control.Text"/> (e.g. "&amp;Filter") moves the focus into it.
    /// </summary>
    internal sealed class DsSearchBox : Control
    {
        public readonly TextBox Box;
        private readonly Hint _hint;
        private readonly ClearGlyph _clear;

        public DsSearchBox(string accessKeyText, string hint, string accessibleName)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.ContainerControl, true);
            Text = accessKeyText;
            TabStop = false;
            Margin = Padding.Empty;
            BackColor = DsStyle.Neutral0;
            Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = DsStyle.Neutral0, ForeColor = DsStyle.Text, AccessibleName = accessibleName };
            _hint = new Hint(hint) { Cursor = Cursors.IBeam };
            _hint.Click += (s, e) => Box.Focus();
            _clear = new ClearGlyph { Visible = false, AccessibleName = "Clear " + DsDraw.StripMnemonic(accessKeyText).ToLowerInvariant() };
            _clear.Clicked += (s, e) => { Box.Clear(); Box.Focus(); };
            Box.TextChanged += (s, e) => { _hint.Visible = Box.TextLength == 0; _clear.Visible = Box.TextLength > 0; };
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Controls.Add(_hint);
            Controls.Add(Box);
            Controls.Add(_clear);
            Height = DsDraw.Px(32);
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Box.Font = _hint.Font = Font; PerformLayout(); }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int icon = DsDraw.Px(16), pad = DsDraw.Px(DsStyle.Space2), x = pad + icon + pad;
            int cw = DsDraw.Px(24);
            int right = Width - DsDraw.Px(DsStyle.Space1) - cw;
            Box.SetBounds(x, (Height - Box.PreferredHeight) / 2, Math.Max(DsDraw.Px(20), right - x), Box.PreferredHeight);
            int inset = DsDraw.Px(DsStyle.Space1);       // inside the border, which the hint must not cover
            _hint.SetBounds(x, inset, Math.Max(DsDraw.Px(20), right - x), Math.Max(1, Height - 2 * inset));
            _clear.SetBounds(right, (Height - cw) / 2, cw, cw);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            bool focus = Box.Focused;
            float lw = focus ? Math.Max(2f, 2f * DsDraw.Scale) : Math.Max(1f, DsDraw.Scale);
            var box = new RectangleF(lw / 2f, lw / 2f, Width - lw - 1, Height - lw - 1);
            using (var path = DsDraw.Rounded(box, DsDraw.Px(DsStyle.RadiusMd)))
            {
                using (var b = new SolidBrush(Enabled ? DsStyle.Neutral0 : DsStyle.Neutral50)) g.FillPath(b, path);
                using (var pen = new Pen(focus ? DsStyle.Brand400 : DsStyle.Neutral300, lw)) g.DrawPath(pen, path);
            }
            int icon = DsDraw.Px(16);
            DsDraw.Icon(g, DsIcon.Search, new RectangleF(DsDraw.Px(DsStyle.Space2), (Height - icon) / 2f, icon, icon), DsStyle.Neutral500);
        }

        protected override bool ProcessMnemonic(char charCode)
        {
            if (Enabled && Visible && IsMnemonic(charCode, Text)) { Box.Focus(); Box.SelectAll(); return true; }
            return false;
        }

        /// <summary>The grey hint shown while the box is empty (drawn here, so it looks the same on every Windows version).</summary>
        private sealed class Hint : Control
        {
            public Hint(string text)
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                SetStyle(ControlStyles.Selectable, false);
                Text = text;
                TabStop = false;
                AccessibleRole = AccessibleRole.StaticText;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using (var back = new SolidBrush(DsStyle.Neutral0)) e.Graphics.FillRectangle(back, ClientRectangle);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, DsStyle.TextMuted,
                                      TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }

        /// <summary>The (x) that empties the box: a click, or Space / Enter when it has the focus.</summary>
        private sealed class ClearGlyph : Control
        {
            private bool _hover;
            public event EventHandler Clicked;

            public ClearGlyph()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.Selectable | ControlStyles.StandardClick, true);
                TabStop = true;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PushButton;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var back = new SolidBrush(DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
                float d = Width - DsDraw.Px(6);
                var r = new RectangleF((Width - d) / 2f, (Height - d) / 2f, d, d);
                if (_hover || Focused) using (var b = new SolidBrush(DsStyle.Neutral100)) g.FillEllipse(b, r);
                float m = d * 0.32f;
                using (var pen = new Pen(_hover || Focused ? DsStyle.Text : DsStyle.Neutral500, Math.Max(1.4f, 1.4f * DsDraw.Scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, r.X + m, r.Y + m, r.Right - m, r.Bottom - m);
                    g.DrawLine(pen, r.Right - m, r.Y + m, r.X + m, r.Bottom - m);
                }
                if (Focused && ShowFocusCues)
                    using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot }) g.DrawEllipse(pen, r);
            }

            protected override void OnClick(EventArgs e) { base.OnClick(e); if (Clicked != null) Clicked(this, EventArgs.Empty); }
            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

            protected override bool IsInputKey(Keys keyData)
            {
                var k = keyData & Keys.KeyCode;
                return k == Keys.Space || k == Keys.Enter || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && Clicked != null) { Clicked(this, EventArgs.Empty); e.Handled = true; }
            }
        }
    }

    /// <summary>A rounded grey frame around a list or tree (which draw no border of their own); red while the list has the focus.</summary>
    internal sealed class DsFrame : Panel
    {
        public DsFrame(Control content)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = DsStyle.Neutral0;
            Padding = new Padding(DsDraw.Px(2));
            Margin = Padding.Empty;
            content.Dock = DockStyle.Fill;
            Controls.Add(content);
        }

        protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            bool focus = ContainsFocus;
            float lw = Math.Max(1f, DsDraw.Scale);
            var box = new RectangleF(lw / 2f, lw / 2f, Width - lw - 1, Height - lw - 1);
            using (var path = DsDraw.Rounded(box, DsDraw.Px(DsStyle.RadiusMd)))
            {
                using (var b = new SolidBrush(DsStyle.Neutral0)) g.FillPath(b, path);
                using (var pen = new Pen(focus ? DsStyle.Brand400 : DsStyle.Neutral300, lw)) g.DrawPath(pen, path);
            }
        }
    }

    /// <summary>
    /// A details list of the card design: a flat header band, taller rows on the corporate zebra, the selected row in
    /// pale red with a red bar, check boxes drawn as rounded squares (ticked: red with a white tick), and an optional
    /// colour chip before the first column. The native list still does the work: keyboard, Space to tick, clicks.
    /// </summary>
    internal sealed class DsListView : ListView
    {
        /// <summary>Optional colour chip before the text of the first column (the legend's category colours).</summary>
        public Func<ListViewItem, Color?> Swatch;

        /// <summary>The column that takes the width left over, so the header band always runs to the list's right edge (-1: none).</summary>
        public int StretchColumn = -1;
        private bool _stretching;
        private readonly int[] _base = new int[16];

        protected override void OnLayout(LayoutEventArgs levent) { base.OnLayout(levent); Stretch(); }
        protected override void OnClientSizeChanged(EventArgs e) { base.OnClientSizeChanged(e); Stretch(); }

        private void Stretch()
        {
            if (_stretching || StretchColumn < 0 || StretchColumn >= Columns.Count || Columns.Count > _base.Length) return;
            _stretching = true;
            try
            {
                var col = Columns[StretchColumn];
                if (_base[StretchColumn] == 0) _base[StretchColumn] = col.Width;         // its designed width is the least it gets
                int others = 0;
                foreach (ColumnHeader c in Columns) if (c != col) others += c.Width;
                int w = Math.Max(_base[StretchColumn], ClientSize.Width - others - 1);
                if (col.Width != w) col.Width = w;
            }
            finally
            {
                _stretching = false;
            }
        }

        public DsListView()
        {
            OwnerDraw = true;
            DoubleBuffered = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            // the row height comes from the small image list: 1 pixel wide, 28 high
            SmallImageList = new ImageList { ImageSize = new Size(1, DsDraw.Px(28)), ColorDepth = ColorDepth.Depth32Bit };
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(DsStyle.Neutral50)) g.FillRectangle(b, e.Bounds);
            using (var pen = new Pen(DsStyle.Neutral200, Math.Max(1f, DsDraw.Scale))) g.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var r = Rectangle.Inflate(e.Bounds, -DsDraw.Px(DsStyle.Space2), 0);
            using (var f = DsStyle.StrongFont())
                TextRenderer.DrawText(g, e.Header.Text, f, r, DsStyle.Text, Align(e.Header.TextAlign) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                                                             TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { e.DrawDefault = false; }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool selected = e.Item.Selected;
            var row = e.Bounds;
            Color fill = selected ? DsStyle.Brand50 : e.ItemIndex % 2 == 1 ? DsStyle.Neutral50 : DsStyle.Neutral0;
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, row);
            int x = row.Left + DsDraw.Px(DsStyle.Space2);
            if (e.ColumnIndex == 0)
            {
                if (selected) using (var b = new SolidBrush(DsStyle.Brand500)) g.FillRectangle(b, row.Left, row.Top, DsDraw.Px(DsStyle.Space1), row.Height);
                if (CheckBoxes)
                {
                    // where the list hit-tests its check box: before the (1 px) item image
                    var icon = e.Item.GetBounds(ItemBoundsPortion.Icon);
                    int area = Math.Max(DsDraw.Px(20), icon.Left - row.Left);
                    int s = DsDraw.Px(16);
                    var box = new RectangleF(row.Left + (area - s) / 2f + DsDraw.Px(1), row.Top + (row.Height - s) / 2f, s - 1, s - 1);
                    DsDraw.CheckSquare(g, box, e.Item.Checked, Enabled);
                    x = Math.Max(x, row.Left + area + DsDraw.Px(DsStyle.Space1));
                }
                var chip = Swatch != null ? Swatch(e.Item) : null;
                if (chip.HasValue)
                {
                    var r = new RectangleF(x, row.Top + (row.Height - DsDraw.Px(14)) / 2f, DsDraw.Px(28), DsDraw.Px(14));
                    using (var path = DsDraw.Rounded(r, DsDraw.Px(DsStyle.RadiusSm)))
                    {
                        using (var b = new SolidBrush(chip.Value)) g.FillPath(b, path);
                        using (var pen = new Pen(DsStyle.Neutral400, Math.Max(1f, DsDraw.Scale))) g.DrawPath(pen, path);
                    }
                    x += DsDraw.Px(28) + DsDraw.Px(DsStyle.Space2);
                }
            }
            var tr = new Rectangle(x, row.Top, Math.Max(0, row.Right - x - DsDraw.Px(DsStyle.Space2)), row.Height);
            var align = e.Header != null ? e.Header.TextAlign : HorizontalAlignment.Left;
            TextRenderer.DrawText(g, e.SubItem.Text, Font, tr, Enabled ? DsStyle.Text : DsStyle.Neutral500,
                                  Align(align) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (e.ColumnIndex == 0 && e.Item.Focused && Focused && ShowFocusCues)
            {
                var all = e.Item.Bounds;
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, all.Left + 1, all.Top + 1, all.Width - 3, all.Height - 3);
            }
        }

        private static TextFormatFlags Align(HorizontalAlignment a)
        {
            return a == HorizontalAlignment.Right ? TextFormatFlags.Right : a == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
        }
    }

    /// <summary>
    /// A tree of the card design for the Properties Browser: taller rows, chevrons instead of plus / minus boxes, the
    /// name in body text and its count "(n items)" muted, the selected row in pale red with a red bar. The native tree
    /// still does the work (keyboard, expanding, hit-testing); only the drawing is replaced.
    /// </summary>
    internal sealed class DsTreeView : TreeView
    {
        public DsTreeView()
        {
            DrawMode = TreeViewDrawMode.OwnerDrawAll;
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            ShowLines = false;
            ShowRootLines = true;
            ShowPlusMinus = true;
            FullRowSelect = true;
            HotTracking = false;
            Indent = DsDraw.Px(16);
            ItemHeight = DsDraw.Px(24);
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            var g = e.Graphics;
            var node = e.Node;
            if (node == null || e.Bounds.Height <= 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var row = new Rectangle(0, e.Bounds.Top, ClientSize.Width, e.Bounds.Height);
            bool selected = (e.State & TreeNodeStates.Selected) != 0 || ReferenceEquals(SelectedNode, node);
            using (var b = new SolidBrush(selected ? DsStyle.Brand50 : DsStyle.Neutral0)) g.FillRectangle(b, row);
            if (selected) using (var b = new SolidBrush(DsStyle.Brand500)) g.FillRectangle(b, row.Left, row.Top, DsDraw.Px(DsStyle.Space1), row.Height);

            int textX = node.Bounds.X;
            if (node.Nodes.Count > 0)
            {
                // the chevron sits where the tree hit-tests its plus / minus: the indent column before the text
                float cx = textX - Indent / 2f, cy = row.Top + row.Height / 2f, s = 3.5f * DsDraw.Scale;
                using (var pen = new Pen(DsStyle.Neutral500, Math.Max(1.4f, 1.5f * DsDraw.Scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (node.IsExpanded) g.DrawLines(pen, new[] { new PointF(cx - s, cy - s / 2f), new PointF(cx, cy + s / 2f), new PointF(cx + s, cy - s / 2f) });
                    else g.DrawLines(pen, new[] { new PointF(cx - s / 2f, cy - s), new PointF(cx + s / 2f, cy), new PointF(cx - s / 2f, cy + s) });
                }
            }

            string text = node.Text ?? "";
            int cut = text.LastIndexOf("  (", StringComparison.Ordinal);
            string name = cut > 0 && text.EndsWith(")", StringComparison.Ordinal) ? text.Substring(0, cut) : text;
            string count = name.Length < text.Length ? text.Substring(name.Length) : "";
            Font f = node.NodeFont ?? Font;
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            Color nameColour = !node.ForeColor.IsEmpty ? node.ForeColor : Enabled ? DsStyle.Text : DsStyle.Neutral500;
            var nr = new Rectangle(textX + DsDraw.Px(2), row.Top, Math.Max(0, row.Right - textX), row.Height);
            TextRenderer.DrawText(g, name, f, nr, nameColour, flags);
            if (count.Length > 0)
            {
                int w = TextRenderer.MeasureText(g, name, f, Size.Empty, flags).Width;
                TextRenderer.DrawText(g, count, f, new Rectangle(nr.X + w, row.Top, Math.Max(0, nr.Width - w), row.Height), DsStyle.TextMuted, flags);
            }
            if ((e.State & TreeNodeStates.Focused) != 0 && Focused && ShowFocusCues)
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, row.Left + 1, row.Top + 1, row.Width - 3, row.Height - 3);
        }
    }
}

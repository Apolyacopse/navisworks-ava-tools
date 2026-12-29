using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>Pictograms drawn by <see cref="DsDraw.Icon"/> (vector, so they stay sharp at every display scaling).</summary>
    internal enum DsIcon
    {
        None, Selection, SelectionTree, WholeModel, SheetsPerCategory, OneSheetBoq, Spreadsheet, Dwg, Dxf, Cube,
        TreeCompact, PropertyList, Palette, Shuffle, Lock, Transparency, Checklist, Search
    }

    /// <summary>
    /// Drawing helpers of the card dialogs: display scaling, rounded rectangles, pictograms, the check badge. Every colour
    /// and size comes from <see cref="DsStyle"/> (design_tokens.py); sizes are pixels at 96 dpi scaled with <see cref="Px"/>.
    /// </summary>
    internal static class DsDraw
    {
        private static float _scale = -1f;

        /// <summary>Display scaling (1.0 at 96 dpi, 1.25 at 120 dpi).</summary>
        public static float Scale
        {
            get
            {
                if (_scale > 0) return _scale;
                try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) _scale = Math.Max(1f, g.DpiX / 96f); }
                catch { _scale = 1f; }
                return _scale;
            }
        }

        public static int Px(int px) { return (int)Math.Round(px * Scale); }

        /// <summary>Separator of the parts of a summary or context line: a middle dot (a line may break after it, never before).</summary>
        public const string Dot = "\u00a0\u00a0\u00b7  ";

        /// <summary>
        /// <paramref name="text"/> shortened in the middle ("DEMO-01-02-00-HV-M…model (2).nwd") to fit <paramref name="max"/>
        /// pixels, so both the start and the end of a file name stay readable; null when not even "x…x" fits.
        /// </summary>
        public static string MiddleEllipsis(string text, Font font, int max)
        {
            const TextFormatFlags f = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            if (string.IsNullOrEmpty(text) || TextRenderer.MeasureText(text, font, Size.Empty, f).Width <= max) return text;
            int lo = 2, hi = text.Length - 1;
            string best = null;
            while (lo <= hi)
            {
                int keep = (lo + hi) / 2;
                int head = (keep + 1) / 2, tail = keep - head;
                string t = text.Substring(0, head) + "\u2026" + text.Substring(text.Length - tail);
                if (TextRenderer.MeasureText(t, font, Size.Empty, f).Width <= max) { best = t; lo = keep + 1; }
                else hi = keep - 1;
            }
            return best;
        }

        /// <summary>A check box of a list: a rounded square, red with a white tick when ticked.</summary>
        public static void CheckSquare(Graphics g, RectangleF r, bool on, bool enabled)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float lw = Math.Max(1f, Scale);
            using (var path = Rounded(r, Px(DsStyle.RadiusSm)))
            {
                if (on)
                {
                    using (var b = new SolidBrush(enabled ? DsStyle.Brand500 : DsStyle.Neutral400)) g.FillPath(b, path);
                    using (var pen = new Pen(DsStyle.Neutral0, Math.Max(1.6f, r.Width / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[]
                        {
                            new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.52f),
                            new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.70f),
                            new PointF(r.X + r.Width * 0.76f, r.Y + r.Height * 0.32f)
                        });
                }
                else
                {
                    using (var b = new SolidBrush(DsStyle.Neutral0)) g.FillPath(b, path);
                    using (var pen = new Pen(enabled ? DsStyle.Neutral500 : DsStyle.Neutral300, lw)) g.DrawPath(pen, path);
                }
            }
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Round badge with a tick (selected) or an empty ring (not selected) - the selection never shows by colour alone.</summary>
        public static void CheckBadge(Graphics g, RectangleF r, bool on, bool enabled)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (on)
            {
                using (var b = new SolidBrush(enabled ? DsStyle.Brand500 : DsStyle.Neutral400)) g.FillEllipse(b, r);
                using (var pen = new Pen(DsStyle.Neutral0, Math.Max(1.6f, r.Width / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[]
                    {
                        new PointF(r.X + r.Width * 0.27f, r.Y + r.Height * 0.52f),
                        new PointF(r.X + r.Width * 0.44f, r.Y + r.Height * 0.68f),
                        new PointF(r.X + r.Width * 0.74f, r.Y + r.Height * 0.36f)
                    });
            }
            else
            {
                using (var pen = new Pen(enabled ? DsStyle.Neutral500 : DsStyle.Neutral300, Math.Max(1f, Scale))) g.DrawEllipse(pen, r);
            }
        }

        /// <summary>Draws <paramref name="icon"/> into <paramref name="r"/> (a square) in <paramref name="c"/>; strokes only, on a 24-unit grid.</summary>
        public static void Icon(Graphics g, DsIcon icon, RectangleF r, Color c)
        {
            if (icon == DsIcon.None) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = r.Width / 24f;
            Func<float, float, PointF> P = (x, y) => new PointF(r.X + x * u, r.Y + y * u);
            Func<float, float, float, float, RectangleF> R = (x, y, w, h) => new RectangleF(r.X + x * u, r.Y + y * u, w * u, h * u);
            using (var pen = new Pen(c, Math.Max(1.2f, 1.6f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var tint = new SolidBrush(TintFor(c)))
            using (var solid = new SolidBrush(c))
            {
                switch (icon)
                {
                    case DsIcon.Selection:
                        using (var dash = new Pen(c, pen.Width) { DashStyle = DashStyle.Dash })
                        using (var path = Rounded(R(2, 3, 15, 12), 2 * u)) g.DrawPath(dash, path);
                        g.FillPolygon(solid, new[] { P(12, 10), P(21, 15), P(17, 16.5f), P(19.5f, 21), P(17.5f, 22), P(15, 17.5f), P(12, 20) });
                        break;
                    case DsIcon.SelectionTree:
                        using (var path = Rounded(R(2, 2, 9, 6), 1.5f * u)) { g.FillPath(tint, path); g.DrawPath(pen, path); }
                        g.DrawLine(pen, P(6.5f, 8), P(6.5f, 19));
                        g.DrawLine(pen, P(6.5f, 12), P(12, 12));
                        g.DrawLine(pen, P(6.5f, 19), P(12, 19));
                        using (var a = Rounded(R(12, 9, 10, 6), 1.5f * u)) g.DrawPath(pen, a);
                        using (var b = Rounded(R(12, 16, 10, 6), 1.5f * u)) g.DrawPath(pen, b);
                        break;
                    case DsIcon.WholeModel:
                    case DsIcon.Cube:
                        g.FillPolygon(tint, new[] { P(12, 2.5f), P(21, 7), P(12, 11.5f), P(3, 7) });
                        g.DrawPolygon(pen, new[] { P(12, 2.5f), P(21, 7), P(21, 17), P(12, 21.5f), P(3, 17), P(3, 7) });
                        g.DrawLines(pen, new[] { P(3, 7), P(12, 11.5f), P(21, 7) });
                        g.DrawLine(pen, P(12, 11.5f), P(12, 21.5f));
                        break;
                    case DsIcon.SheetsPerCategory:
                        foreach (var o in new[] { 6f, 3.5f, 1f })
                        {
                            using (var path = Rounded(R(1 + o, 7 - o + 1, 15, 14), 1.5f * u))
                            {
                                using (var white = new SolidBrush(DsStyle.Neutral0)) g.FillPath(white, path);
                                if (o == 1f) g.FillPath(tint, path);
                                g.DrawPath(pen, path);
                            }
                        }
                        g.DrawLine(pen, P(5, 15), P(13, 15));
                        g.DrawLine(pen, P(5, 18.5f), P(10, 18.5f));
                        break;
                    case DsIcon.OneSheetBoq:
                    case DsIcon.Spreadsheet:
                        using (var path = Rounded(R(2, 2, 17, 20), 1.5f * u)) { g.FillPath(tint, path); g.DrawPath(pen, path); }
                        g.DrawLine(pen, P(2, 8), P(19, 8));
                        g.DrawLine(pen, P(2, 13), P(19, 13));
                        g.DrawLine(pen, P(8, 2), P(8, 22));
                        if (icon == DsIcon.OneSheetBoq)
                        {
                            // the totals: a sigma in a badge at the corner
                            var badge = R(13, 13, 10, 10);
                            using (var white = new SolidBrush(DsStyle.Neutral0)) g.FillEllipse(white, badge);
                            g.FillEllipse(solid, badge);
                            using (var sp = new Pen(DsStyle.Neutral0, Math.Max(1f, 1.3f * u)) { LineJoin = LineJoin.Miter })
                                g.DrawLines(sp, new[] { P(20.5f, 15.5f), P(15.8f, 15.5f), P(18.3f, 18), P(15.8f, 20.5f), P(20.5f, 20.5f) });
                        }
                        break;
                    case DsIcon.Dwg:
                    case DsIcon.Dxf:
                        g.DrawPolygon(pen, new[] { P(4, 2), P(15, 2), P(20, 7), P(20, 22), P(4, 22) });
                        g.DrawLines(pen, new[] { P(15, 2), P(15, 7), P(20, 7) });
                        using (var f = new Font(DsStyle.FontFamily, Math.Max(5f, 4.6f * u / Scale), FontStyle.Bold))
                        {
                            string t = icon == DsIcon.Dwg ? "DWG" : "DXF";
                            var sz = g.MeasureString(t, f);
                            g.DrawString(t, f, solid, r.X + 12 * u - sz.Width / 2f, r.Y + 15 * u - sz.Height / 2f);
                        }
                        break;
                    case DsIcon.TreeCompact:
                        // one flat level: three rows with a bullet each
                        foreach (var y in new[] { 4f, 10f, 16f })
                        {
                            using (var path = Rounded(R(2, y, 5, 5), 1.2f * u)) { g.FillPath(tint, path); g.DrawPath(pen, path); }
                            g.DrawLine(pen, P(10, y + 2.5f), P(22, y + 2.5f));
                        }
                        break;
                    case DsIcon.PropertyList:
                        // tab > property = value: a card with a title band and name / value rows
                        using (var path = Rounded(R(2, 3, 20, 18), 2 * u)) { g.FillPath(tint, path); g.DrawPath(pen, path); }
                        g.DrawLine(pen, P(2, 8.5f), P(22, 8.5f));
                        g.DrawLine(pen, P(5.5f, 13), P(9, 13)); g.DrawLine(pen, P(12, 13), P(18.5f, 13));
                        g.DrawLine(pen, P(5.5f, 17), P(9, 17)); g.DrawLine(pen, P(12, 17), P(16.5f, 17));
                        break;
                    case DsIcon.Palette:
                        g.FillEllipse(tint, R(2.5f, 2.5f, 19, 19));
                        g.DrawEllipse(pen, R(2.5f, 2.5f, 19, 19));
                        foreach (var d in new[] { P(8, 8.5f), P(13.5f, 6.5f), P(17.5f, 11) }) g.FillEllipse(solid, d.X - 1.8f * u, d.Y - 1.8f * u, 3.6f * u, 3.6f * u);
                        using (var white = new SolidBrush(DsStyle.Neutral0)) g.FillEllipse(white, R(7, 13.5f, 5, 5));
                        g.DrawEllipse(pen, R(7, 13.5f, 5, 5));
                        break;
                    case DsIcon.Shuffle:
                        g.DrawLines(pen, new[] { P(3, 7), P(8, 7), P(15, 17), P(20.5f, 17) });
                        g.DrawLines(pen, new[] { P(3, 17), P(8, 17), P(15, 7), P(20.5f, 7) });
                        g.DrawLines(pen, new[] { P(18, 4.5f), P(20.5f, 7), P(18, 9.5f) });
                        g.DrawLines(pen, new[] { P(18, 14.5f), P(20.5f, 17), P(18, 19.5f) });
                        break;
                    case DsIcon.Lock:
                        using (var path = Rounded(R(4.5f, 10.5f, 15, 11), 2 * u)) { g.FillPath(tint, path); g.DrawPath(pen, path); }
                        g.DrawArc(pen, R(8, 3, 8, 9), 180, 180);
                        g.DrawLine(pen, P(8, 7.5f), P(8, 10.5f));
                        g.DrawLine(pen, P(16, 7.5f), P(16, 10.5f));
                        g.FillEllipse(solid, R(10.6f, 14.4f, 2.8f, 2.8f));
                        break;
                    case DsIcon.Transparency:
                        using (var path = Rounded(R(2.5f, 2.5f, 13, 13), 2 * u)) { g.FillPath(solid, path); }
                        using (var veil = new SolidBrush(Color.FromArgb(150, DsStyle.Neutral0)))
                        using (var path = Rounded(R(8.5f, 8.5f, 13, 13), 2 * u)) { g.FillPath(veil, path); g.DrawPath(pen, path); }
                        break;
                    case DsIcon.Checklist:
                        using (var path = Rounded(R(2, 3, 6, 6), 1.2f * u)) { g.FillPath(solid, path); }
                        using (var tick = new Pen(c == DsStyle.Neutral0 ? DsStyle.Brand500 : DsStyle.Neutral0, Math.Max(1f, 1.2f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLines(tick, new[] { P(3.4f, 6), P(4.6f, 7.2f), P(6.7f, 4.6f) });
                        using (var path = Rounded(R(2, 10.5f, 6, 6), 1.2f * u)) g.DrawPath(pen, path);
                        using (var path = Rounded(R(2, 18, 6, 4.5f), 1.2f * u)) g.DrawPath(pen, path);
                        g.DrawLine(pen, P(11, 6), P(22, 6));
                        g.DrawLine(pen, P(11, 13.5f), P(22, 13.5f));
                        g.DrawLine(pen, P(11, 20.5f), P(19, 20.5f));
                        break;
                    case DsIcon.Search:
                        g.DrawEllipse(pen, R(3, 3, 13, 13));
                        g.DrawLine(pen, P(14.5f, 14.5f), P(21, 21));
                        break;
                }
            }
        }

        /// <summary>The pale fill of a pictogram drawn in <paramref name="c"/>, from the theme.</summary>
        private static Color TintFor(Color c)
        {
            if (c.ToArgb() == DsStyle.Brand500.ToArgb()) return DsStyle.Brand50;
            if (c.ToArgb() == DsStyle.Neutral0.ToArgb()) return DsStyle.Brand400;      // white pictogram on the red header tile
            if (c.ToArgb() == DsStyle.Neutral400.ToArgb()) return DsStyle.Neutral50;   // unavailable
            return DsStyle.Neutral100;
        }

        /// <summary>Lines of at most <paramref name="max"/> characters, for tooltips (a WinForms tooltip does not wrap by itself).</summary>
        public static string Wrap(string text, int max)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var para in (text ?? "").Split('\n'))
            {
                int len = 0;
                foreach (var w in para.Split(' '))
                {
                    if (w.Length == 0) continue;
                    if (len > 0 && len + 1 + w.Length > max) { sb.Append('\n'); len = 0; }
                    else if (len > 0) { sb.Append(' '); len++; }
                    sb.Append(w);
                    len += w.Length;
                }
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        public static string StripMnemonic(string s) { return (s ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&"); }
    }

    /// <summary>
    /// One choice of a single-choice group, drawn as a card: pictogram, bold title, a short caption and a round check badge.
    /// Selected: red border and pale red fill, the badge ticked. Behaves like a radio button: one tab stop per group, the
    /// arrow keys move the choice, Space or a click picks it, the title's access key (&amp;) picks it from anywhere.
    /// </summary>
    internal sealed class OptionCard : Control
    {
        private bool _checked, _hover;
        private string _caption = "";
        internal OptionCardRow Row;

        public OptionCard(string title, string caption, DsIcon icon)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            Text = title;
            _caption = caption ?? "";
            Icon = icon;
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
            AccessibleRole = AccessibleRole.RadioButton;
            AccessibleName = DsStrings(title);
            AccessibleDescription = _caption;
        }

        private static string DsStrings(string t) { return DsDraw.StripMnemonic(t); }

        public DsIcon Icon { get; private set; }

        public string Caption
        {
            get { return _caption; }
            set { _caption = value ?? ""; AccessibleDescription = _caption; Invalidate(); }
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                TabStop = value || (Row != null && Row.SelectedIndex < 0);
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            }
        }

        private int Pad { get { return DsDraw.Px(DsStyle.Space3); } }
        private int IconSize { get { return DsDraw.Px(24); } }
        private int BadgeSize { get { return DsDraw.Px(16); } }

        /// <summary>Width of the caption (the text column); the title line also leaves room for the check badge.</summary>
        private int TextWidth(int width) { return Math.Max(DsDraw.Px(40), width - 2 * Pad - IconSize - DsDraw.Px(DsStyle.Space3)); }
        private int TitleWidth(int width) { return Math.Max(DsDraw.Px(32), TextWidth(width) - BadgeSize - DsDraw.Px(DsStyle.Space1)); }

        /// <summary>The title's size: one line when it fits on one, otherwise wrapped at <paramref name="width"/> (the same decision when measuring and drawing).</summary>
        private Size TitleSize(Font bold, int width)
        {
            string t = DsDraw.StripMnemonic(Text);
            var one = TextRenderer.MeasureText(t, bold, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (one.Width <= width) return one;
            return TextRenderer.MeasureText(t, bold, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        /// <summary>The height the card needs at <paramref name="width"/> (title and caption both wrap - no word is ever cut off).</summary>
        public int HeightFor(int width)
        {
            int tw = TextWidth(width);
            using (var bold = new Font(Font, FontStyle.Bold))
            {
                int th = TitleSize(bold, TitleWidth(width)).Height;
                int ch = _caption.Length == 0 ? 0 : TextRenderer.MeasureText(_caption, Font, new Size(tw, int.MaxValue), TextFormatFlags.WordBreak).Height;
                return 2 * Pad + Math.Max(IconSize, th + (ch > 0 ? DsDraw.Px(DsStyle.Space1) + ch : 0));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            float bw = _checked ? 2f * DsDraw.Scale : Math.Max(1f, DsDraw.Scale);
            var box = new RectangleF(bw / 2f, bw / 2f, Width - bw - 1, Height - bw - 1);
            Color fill = !Enabled ? DsStyle.Neutral50 : _checked ? DsStyle.Brand50 : DsStyle.Neutral0;
            Color border = !Enabled ? DsStyle.Neutral200 : _checked ? DsStyle.Brand500 : _hover ? DsStyle.Neutral400 : DsStyle.Neutral300;
            using (var path = DsDraw.Rounded(box, DsDraw.Px(DsStyle.RadiusMd)))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(border, bw)) g.DrawPath(pen, path);
            }
            if (Focused && ShowFocusCues)
            {
                float inset = DsDraw.Px(DsStyle.Space1) + bw;
                using (var path = DsDraw.Rounded(new RectangleF(inset, inset, Width - 2 * inset - 1, Height - 2 * inset - 1), DsDraw.Px(DsStyle.RadiusSm)))
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot })
                    g.DrawPath(pen, path);
            }
            int pad = Pad;
            DsDraw.Icon(g, Icon, new RectangleF(pad, pad, IconSize, IconSize), !Enabled ? DsStyle.Neutral400 : _checked ? DsStyle.Brand500 : DsStyle.Text);
            int tx = pad + IconSize + DsDraw.Px(DsStyle.Space3);
            int tw = TextWidth(Width);
            using (var bold = new Font(Font, FontStyle.Bold))
            {
                var tsz = TitleSize(bold, TitleWidth(Width));
                var flags = (tsz.Width <= TitleWidth(Width) && tsz.Height <= TextRenderer.MeasureText("Ag", bold).Height ? TextFormatFlags.SingleLine : TextFormatFlags.WordBreak) |
                            (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix);
                TextRenderer.DrawText(g, Text, bold, new Rectangle(tx, pad, TitleWidth(Width), tsz.Height), Enabled ? DsStyle.Text : DsStyle.Neutral500, flags);
                if (_caption.Length > 0)
                    TextRenderer.DrawText(g, _caption, Font, new Rectangle(tx, pad + tsz.Height + DsDraw.Px(DsStyle.Space1), tw, Height - pad - tsz.Height - DsDraw.Px(DsStyle.Space1)),
                                          Enabled ? DsStyle.TextMuted : DsStyle.Neutral500, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            int bs = BadgeSize;
            DsDraw.CheckBadge(g, new RectangleF(Width - pad - bs, pad, bs, bs), _checked, Enabled);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled) { Focus(); Pick(); }
        }

        private void Pick() { if (Row != null) Row.Select(this); else Checked = true; }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Row == null) return;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) { Row.Step(this, -1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) { Row.Step(this, +1); e.Handled = true; }
            else if (e.KeyCode == Keys.Space) { Pick(); e.Handled = true; }
        }

        protected override bool ProcessMnemonic(char charCode)
        {
            if (Enabled && Visible && CanSelect && IsMnemonic(charCode, Text)) { Focus(); Pick(); return true; }
            return false;
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new CardAccessible(this); }

        private sealed class CardAccessible : ControlAccessibleObject
        {
            private readonly OptionCard _card;
            public CardAccessible(OptionCard card) : base(card) { _card = card; }
            public override AccessibleRole Role { get { return AccessibleRole.RadioButton; } }
            public override string DefaultAction { get { return "Select"; } }
            public override void DoDefaultAction() { if (_card.Enabled) _card.Pick(); }
            public override AccessibleStates State
            {
                get
                {
                    var s = base.State | AccessibleStates.Focusable;
                    if (_card._checked) s |= AccessibleStates.Checked;
                    if (!_card.Enabled) s |= AccessibleStates.Unavailable;
                    return s;
                }
            }
        }
    }

    /// <summary>A row of <see cref="OptionCard"/>s of equal width: one single choice.</summary>
    internal sealed class OptionCardRow : Control
    {
        private readonly List<OptionCard> _cards = new List<OptionCard>();
        public event EventHandler SelectionChanged;

        public OptionCardRow(int width, params OptionCard[] cards)
        {
            SetStyle(ControlStyles.ContainerControl | ControlStyles.SupportsTransparentBackColor, true);
            Margin = Padding.Empty;
            TabStop = false;
            AccessibleRole = AccessibleRole.Grouping;
            foreach (var c in cards) { c.Row = this; _cards.Add(c); Controls.Add(c); }
            Width = width;
            LayoutCards();
        }

        public IList<OptionCard> Cards { get { return _cards; } }

        /// <summary>What the group chooses (its section title), for screen readers.</summary>
        public string GroupName { get { return AccessibleName; } set { AccessibleName = value; } }

        public int SelectedIndex
        {
            get { return _cards.FindIndex(c => c.Checked); }
            set { if (value >= 0 && value < _cards.Count) Select(_cards[value]); }
        }

        internal void Select(OptionCard card)
        {
            if (!card.Enabled) return;
            bool changed = !card.Checked;
            foreach (var c in _cards) c.Checked = ReferenceEquals(c, card);
            foreach (var c in _cards) c.TabStop = c.Checked;
            if (changed && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        internal void Step(OptionCard from, int step)
        {
            int i = _cards.IndexOf(from);
            for (int k = 1; k <= _cards.Count; k++)
            {
                var c = _cards[((i + step * k) % _cards.Count + _cards.Count) % _cards.Count];
                if (c.Enabled) { c.Focus(); Select(c); return; }
            }
        }

        private void LayoutCards()
        {
            int gap = DsDraw.Px(DsStyle.Space2);
            int n = Math.Max(1, _cards.Count);
            int w = (Width - gap * (n - 1)) / n;
            int h = 0;
            foreach (var c in _cards) h = Math.Max(h, c.HeightFor(w));
            for (int i = 0; i < _cards.Count; i++) _cards[i].SetBounds(i * (w + gap), 0, i == n - 1 ? Width - i * (w + gap) : w, h);
            Height = h;
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); LayoutCards(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (_cards.Count > 0 && _cards[_cards.Count - 1].Right != Width) LayoutCards(); }
        public override Size GetPreferredSize(Size proposedSize) { return new Size(Width, Height); }
    }

    /// <summary>
    /// A short single choice (2 to 4 words) as one bar of segments; the chosen segment is filled red with bold white text.
    /// One tab stop; Left / Right (and Home / End) move the choice; each label's access key picks it.
    /// </summary>
    internal sealed class SegmentedControl : Control
    {
        private readonly string[] _items;
        private int _selected, _hover = -1;
        private int[] _edges;
        public event EventHandler SelectionChanged;

        public SegmentedControl(params string[] items)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            _items = items;
            TabStop = true;
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
            AccessibleRole = AccessibleRole.Grouping;
            Measure();
        }

        /// <summary>True: no segment may be chosen (index -1), e.g. presets that light up only while the value matches one.</summary>
        public bool AllowNone { get; set; }

        /// <summary>True: the segments share the control's width equally (a bar that fills its row), instead of fitting their text.</summary>
        public bool Stretch
        {
            get { return _stretch; }
            set { _stretch = value; Measure(); Invalidate(); }
        }

        private bool _stretch;

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (value < (AllowNone ? -1 : 0) || value >= _items.Length || value == _selected) return;
                _selected = value;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.Selection, _selected);
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
            }
        }

        public string SelectedText { get { return _selected < 0 ? "" : DsDraw.StripMnemonic(_items[_selected]); } }

        private int _natural;

        private void Measure()
        {
            int pad = DsDraw.Px(DsStyle.Space3);
            _edges = new int[_items.Length + 1];
            using (var bold = new Font(Font, FontStyle.Bold))
            {
                for (int i = 0; i < _items.Length; i++)
                    _edges[i + 1] = _edges[i] + TextRenderer.MeasureText(DsDraw.StripMnemonic(_items[i]), bold).Width + 2 * pad;
            }
            _natural = _edges[_items.Length] + 1;
            if (_stretch) { Height = DsDraw.Px(32); ShareWidth(); }
            else Size = new Size(_natural, DsDraw.Px(32));
        }

        private void ShareWidth()
        {
            if (_edges == null) return;
            int w = Math.Max(1, Width - 1);
            for (int i = 0; i <= _items.Length; i++) _edges[i] = (int)Math.Round(i * w / (double)_items.Length);
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (_stretch) { ShareWidth(); Invalidate(); } }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Measure(); }
        public override Size GetPreferredSize(Size proposedSize) { return _stretch ? new Size(_natural, Height) : Size; }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _items.Length; i++) if (p.X >= _edges[i] && p.X < _edges[i + 1]) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            float lw = Math.Max(1f, DsDraw.Scale);
            var box = new RectangleF(lw / 2f, lw / 2f, Width - lw - 1, Height - lw - 1);
            float rad = DsDraw.Px(DsStyle.RadiusMd);
            using (var path = DsDraw.Rounded(box, rad))
            {
                using (var b = new SolidBrush(Enabled ? DsStyle.Neutral0 : DsStyle.Neutral50)) g.FillPath(b, path);
                var clip = g.Clip;
                g.SetClip(path);
                for (int i = 0; i < _items.Length; i++)
                {
                    var seg = new Rectangle(_edges[i], 0, _edges[i + 1] - _edges[i], Height);
                    if (i == _selected)
                        using (var b = new SolidBrush(Enabled ? DsStyle.Brand500 : DsStyle.Neutral400)) g.FillRectangle(b, seg);
                    else if (i == _hover && Enabled)
                        using (var b = new SolidBrush(DsStyle.Neutral50)) g.FillRectangle(b, seg);
                    if (i > 0 && i != _selected && i - 1 != _selected)
                        using (var pen = new Pen(DsStyle.Neutral300, lw)) g.DrawLine(pen, _edges[i], DsDraw.Px(DsStyle.Space2), _edges[i], Height - DsDraw.Px(DsStyle.Space2));
                    var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                                (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix);
                    using (var f = i == _selected ? new Font(Font, FontStyle.Bold) : new Font(Font, FontStyle.Regular))
                        TextRenderer.DrawText(g, _items[i], f, seg, i == _selected ? DsStyle.Neutral0 : Enabled ? DsStyle.Text : DsStyle.Neutral500, flags);
                    if (i == _selected && Focused && ShowFocusCues)
                    {
                        var fr = Rectangle.Inflate(seg, -DsDraw.Px(4), -DsDraw.Px(4));
                        using (var pen = new Pen(DsStyle.Neutral0, lw) { DashStyle = DashStyle.Dot }) g.DrawRectangle(pen, fr);
                    }
                }
                g.Clip = clip;
                using (var pen = new Pen(Enabled ? DsStyle.Neutral300 : DsStyle.Neutral200, lw)) g.DrawPath(pen, path);
                if (_selected < 0 && Focused && ShowFocusCues)
                {
                    // nothing chosen (a preset bar): the focus outline goes around the whole bar
                    var fr = Rectangle.Inflate(ClientRectangle, -DsDraw.Px(4), -DsDraw.Px(4));
                    using (var pen = new Pen(DsStyle.Brand400, lw) { DashStyle = DashStyle.Dot }) g.DrawRectangle(pen, fr.X, fr.Y, fr.Width - 1, fr.Height - 1);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = HitTest(e.Location); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Focus();
            int h = HitTest(e.Location);
            if (h >= 0) SelectedIndex = h;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Home: case Keys.End: return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { SelectedIndex = Math.Max(0, _selected - 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { SelectedIndex = Math.Min(_items.Length - 1, _selected + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { SelectedIndex = _items.Length - 1; e.Handled = true; }
        }

        protected override bool ProcessMnemonic(char charCode)
        {
            if (!Enabled || !Visible) return false;
            for (int i = 0; i < _items.Length; i++)
                if (IsMnemonic(charCode, _items[i])) { Focus(); SelectedIndex = i; return true; }
            return false;
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new BarAccessible(this); }

        private sealed class BarAccessible : ControlAccessibleObject
        {
            private readonly SegmentedControl _bar;
            public BarAccessible(SegmentedControl bar) : base(bar) { _bar = bar; }
            public override int GetChildCount() { return _bar._items.Length; }
            public override string Value { get { return _bar.SelectedText; } set { } }
            public override AccessibleObject GetChild(int index) { return index >= 0 && index < _bar._items.Length ? new Segment(_bar, index) : null; }
        }

        private sealed class Segment : AccessibleObject
        {
            private readonly SegmentedControl _bar;
            private readonly int _i;
            public Segment(SegmentedControl bar, int i) { _bar = bar; _i = i; }
            public override string Name { get { return DsDraw.StripMnemonic(_bar._items[_i]); } }
            public override AccessibleRole Role { get { return AccessibleRole.RadioButton; } }
            public override AccessibleObject Parent { get { return _bar.AccessibilityObject; } }
            public override string DefaultAction { get { return "Select"; } }
            public override void DoDefaultAction() { if (_bar.Enabled) _bar.SelectedIndex = _i; }
            public override Rectangle Bounds
            {
                get { return _bar.RectangleToScreen(new Rectangle(_bar._edges[_i], 0, _bar._edges[_i + 1] - _bar._edges[_i], _bar.Height)); }
            }
            public override AccessibleStates State
            {
                get
                {
                    var s = AccessibleStates.Focusable | AccessibleStates.Selectable;
                    if (_i == _bar._selected) s |= AccessibleStates.Checked | AccessibleStates.Selected;
                    if (!_bar.Enabled) s |= AccessibleStates.Unavailable;
                    return s;
                }
            }
        }
    }

    /// <summary>
    /// An on / off option drawn as a switch. It draws itself completely: on a CheckBox base Windows painted its hover
    /// animation as faint lines along the top edge of the control (seen in 1.18.0). A click or Space toggles it, its
    /// access key (&amp;) toggles it from anywhere, and screen readers hear a check box with its state.
    /// </summary>
    internal sealed class ToggleSwitch : Control
    {
        private bool _checked;
        public event EventHandler CheckedChanged;

        public ToggleSwitch(string text, bool on)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);      // a quick second click toggles again, as on a check box
            Text = text;
            _checked = on;
            TabStop = true;
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
            AccessibleRole = AccessibleRole.CheckButton;
            Size = GetPreferredSize(Size.Empty);
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        private static int TrackW { get { return DsDraw.Px(32); } }
        private int TrackH { get { return DsDraw.Px(16); } }

        /// <summary>The track starts at the control's left edge, flush with the cards, bars and labels of the column.</summary>
        private static int TrackX { get { return 0; } }

        /// <summary>Where the switch's text starts (track + 8 px = 40): options that belong to a switch are indented by this much.</summary>
        public static int TextIndent { get { return TrackX + TrackW + DsDraw.Px(DsStyle.Space2); } }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var t = TextRenderer.MeasureText(DsDraw.StripMnemonic(Text), Font);
            return new Size(TextIndent + t.Width + DsDraw.Px(DsStyle.Space1), Math.Max(DsDraw.Px(24), t.Height));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = DsDraw.StripMnemonic(Text); Size = GetPreferredSize(Size.Empty); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Size = GetPreferredSize(Size.Empty); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            int y = (Height - TrackH) / 2;
            var track = new RectangleF(TrackX, y, TrackW, TrackH);
            Color tc = !Enabled ? DsStyle.Neutral200 : _checked ? DsStyle.Brand500 : DsStyle.Neutral500;
            using (var path = DsDraw.Rounded(track, TrackH / 2f))
            using (var b = new SolidBrush(tc)) g.FillPath(b, path);
            float k = TrackH - DsDraw.Px(4);
            float inset = (TrackH - k) / 2f;                // the knob centred in the track
            float kx = _checked ? track.Right - k - inset : track.X + inset;
            using (var b = new SolidBrush(Enabled ? DsStyle.Neutral0 : DsStyle.Neutral50)) g.FillEllipse(b, kx, y + inset, k, k);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix);
            int tx = TextIndent;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(tx, 0, Width - tx, Height), Enabled ? DsStyle.Text : DsStyle.Neutral500, flags);
            if (Focused && ShowFocusCues)
            {
                // keyboard focus as a Windows check box shows it: a dotted outline around the text, inside the control
                var t = TextRenderer.MeasureText(DsDraw.StripMnemonic(Text), Font);
                int fx = tx - DsDraw.Px(2), fw = Math.Min(t.Width + DsDraw.Px(4), Width - fx - 1), fy = Math.Max(0, (Height - t.Height) / 2 - 1);
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, fx, fy, fw, Math.Min(t.Height + 1, Height - fy - 1));
            }
        }

        private void Toggle() { if (Enabled) Checked = !Checked; }

        protected override void OnClick(EventArgs e) { Focus(); Toggle(); base.OnClick(e); }
        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space && !e.Alt && !e.Control) { Toggle(); e.Handled = true; } }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool ProcessMnemonic(char charCode)
        {
            if (Enabled && Visible && CanSelect && IsMnemonic(charCode, Text)) { Focus(); Toggle(); return true; }
            return false;
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new SwitchAccessible(this); }

        private sealed class SwitchAccessible : ControlAccessibleObject
        {
            private readonly ToggleSwitch _s;
            public SwitchAccessible(ToggleSwitch s) : base(s) { _s = s; }
            public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
            public override string DefaultAction { get { return _s._checked ? "Uncheck" : "Check"; } }
            public override void DoDefaultAction() { _s.Toggle(); }
            public override AccessibleStates State
            {
                get
                {
                    var st = base.State | AccessibleStates.Focusable;
                    if (_s._checked) st |= AccessibleStates.Checked;
                    if (!_s.Enabled) st |= AccessibleStates.Unavailable;
                    return st;
                }
            }
        }
    }

    /// <summary>
    /// A small (i) that holds an explanation: shown on hover, and on click / Space / Enter for keyboard users. Replaces the
    /// paragraphs of grey hint text - the words are the same, they only appear when asked for.
    /// </summary>
    internal sealed class InfoTip : Control
    {
        private static readonly ToolTip Tip = new ToolTip { AutoPopDelay = 30000, InitialDelay = 250, ReshowDelay = 100, ShowAlways = true };
        private readonly string _text;
        private bool _hover;

        public InfoTip(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Selectable | ControlStyles.StandardClick, true);
            _text = DsDraw.Wrap(text, 64);
            Size = new Size(DsDraw.Px(16), DsDraw.Px(16));
            Margin = new Padding(DsDraw.Px(DsStyle.Space1), 0, 0, 0);
            TabStop = true;
            Cursor = Cursors.Help;
            AccessibleRole = AccessibleRole.HelpBalloon;
            AccessibleName = "More information";
            AccessibleDescription = text;
            Tip.SetToolTip(this, _text);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            float lw = Math.Max(1.2f, 1.3f * DsDraw.Scale);
            var r = new RectangleF(lw, lw, Width - 2 * lw - 1, Height - 2 * lw - 1);
            Color c = _hover || Focused ? DsStyle.Brand500 : DsStyle.Neutral500;
            using (var pen = new Pen(c, lw)) g.DrawEllipse(pen, r);
            float cx = r.X + r.Width / 2f;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - lw, r.Y + r.Height * 0.22f, 2 * lw, 2 * lw);
            using (var pen = new Pen(c, lw * 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, cx, r.Y + r.Height * 0.45f, cx, r.Y + r.Height * 0.76f);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(DsStyle.Brand400, Math.Max(1f, DsDraw.Scale)) { DashStyle = DashStyle.Dot }) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void ShowNow() { Tip.Show(_text, this, 0, Height + DsDraw.Px(4), 20000); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); ShowNow(); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); Tip.Hide(this); base.OnLostFocus(e); }

        // Space and Enter open the explanation (Enter on a focused (i) must not press the dialog's Export button)
        protected override bool IsInputKey(Keys keyData)
        {
            var k = keyData & Keys.KeyCode;
            return k == Keys.Space || k == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { ShowNow(); e.Handled = true; }
        }
    }

    /// <summary>"1  What to export": a red number badge and the section title (the family's heading bundle), an optional (i).</summary>
    internal sealed class SectionHeader : Control
    {
        private readonly int _number;

        public SectionHeader(int number, string title, string info)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _number = number;
            Text = title;
            TabStop = false;
            Font = DsStyle.HeadingFont();
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = number + ". " + title;
            Height = DsDraw.Px(24);
            if (!string.IsNullOrEmpty(info))
            {
                var tip = new InfoTip(info);
                Controls.Add(tip);
                using (var f = DsStyle.HeadingFont())
                    tip.Location = new Point(TitleX + TextRenderer.MeasureText(title, f).Width + DsDraw.Px(DsStyle.Space1), (Height - tip.Height) / 2);
            }
        }

        private int Badge { get { return DsDraw.Px(20); } }
        private int TitleX { get { return Badge + DsDraw.Px(DsStyle.Space2); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
            var br = new RectangleF(0, (Height - Badge) / 2f, Badge, Badge);
            using (var b = new SolidBrush(DsStyle.Brand500)) g.FillEllipse(b, br);
            using (var nf = DsStyle.StrongFont())
                TextRenderer.DrawText(g, _number.ToString(System.Globalization.CultureInfo.InvariantCulture), nf, Rectangle.Round(br), DsStyle.Neutral0,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(TitleX, 0, Width - TitleX, Height), DsStyle.Text,
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// The band at the top of a card dialog: a red tile with the dialog's pictogram, what it makes, and the live context
    /// line. When the context line is too long, its first part (the model file name) is shortened in the middle, so the
    /// rest ("Nothing selected", "5,187 items selected") always shows; the whole line is the tooltip.
    /// </summary>
    internal sealed class DialogHeader : Control
    {
        private readonly DsIcon _icon;
        private string _context;

        public DialogHeader(DsIcon icon, string purpose, string context, string info)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _icon = icon;
            Text = purpose;
            _context = context ?? "";
            BackColor = DsStyle.Neutral50;
            TabStop = false;
            Margin = Padding.Empty;
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = purpose + ". " + _context;
            ContextTip.SetToolTip(this, _context);       // the whole line, also when it is shortened
            Height = DsDraw.Px(60);
            if (!string.IsNullOrEmpty(info))
            {
                var tip = new InfoTip(info) { Anchor = AnchorStyles.Top | AnchorStyles.Right };
                Controls.Add(tip);
                _tip = tip;
            }
        }

        private readonly InfoTip _tip;

        private static readonly ToolTip ContextTip = new ToolTip();

        public string Context
        {
            get { return _context; }
            set { _context = value ?? ""; AccessibleName = Text + ". " + _context; ContextTip.SetToolTip(this, _context); Invalidate(); }
        }

        private string Fit(string text, int width)
        {
            const TextFormatFlags f = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            if (TextRenderer.MeasureText(text, Font, Size.Empty, f).Width <= width) return text;
            int cut = text.IndexOf(DsDraw.Dot, StringComparison.Ordinal);
            if (cut <= 0) return text;
            string rest = text.Substring(cut);
            string lead = DsDraw.MiddleEllipsis(text.Substring(0, cut), Font, width - TextRenderer.MeasureText(rest, Font, Size.Empty, f).Width);
            return lead == null ? text : lead + rest;
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_tip != null) _tip.Location = new Point(Width - DsDraw.Px(DsStyle.Space4) - _tip.Width, DsDraw.Px(DsStyle.Space3));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
            using (var pen = new Pen(DsStyle.Neutral200, Math.Max(1f, DsDraw.Scale))) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            int pad = DsDraw.Px(DsStyle.Space4);
            int tile = DsDraw.Px(36);
            var tr = new RectangleF(pad, (Height - tile) / 2f, tile, tile);
            using (var path = DsDraw.Rounded(tr, DsDraw.Px(DsStyle.RadiusMd)))
            using (var b = new SolidBrush(DsStyle.Brand500)) g.FillPath(b, path);
            float inner = tile * 0.62f;
            DsDraw.Icon(g, _icon == DsIcon.OneSheetBoq ? DsIcon.Spreadsheet : _icon, new RectangleF(tr.X + (tile - inner) / 2f, tr.Y + (tile - inner) / 2f, inner, inner), DsStyle.Neutral0);
            int tx = pad + tile + DsDraw.Px(DsStyle.Space3);
            int right = Width - pad - (_tip != null ? _tip.Width + DsDraw.Px(DsStyle.Space2) : 0);
            using (var hf = DsStyle.HeadingFont())
            {
                int h1 = TextRenderer.MeasureText(Text, hf).Height;
                int h2 = TextRenderer.MeasureText(_context.Length == 0 ? " " : _context, Font).Height;
                int top = (Height - h1 - h2 - DsDraw.Px(DsStyle.Space1)) / 2;
                TextRenderer.DrawText(g, Text, hf, new Rectangle(tx, top, right - tx, h1), DsStyle.Text, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Fit(_context, right - tx), Font, new Rectangle(tx, top + h1 + DsDraw.Px(DsStyle.Space1), right - tx, h2), DsStyle.TextMuted,
                                      TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}

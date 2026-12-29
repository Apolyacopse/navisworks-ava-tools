using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Selection, Color... and would
// make the WinForms names ambiguous (CS0104). The pane (PropertiesBrowserPane.cs) talks to Navisworks.
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>What the browser panel needs from Navisworks; implemented by <see cref="PropertiesBrowserPane"/>.</summary>
    internal interface IPropertiesBrowserHost
    {
        /// <summary>Items currently selected in Navisworks (0 when no model is open).</summary>
        int SelectionCount();

        /// <summary>Full scan of the whole model or of the selected branches. False = canceled or nothing to scan (the host told the user why).</summary>
        bool Scan(bool selectionOnly);

        /// <summary>The index of the last scan in this session, or null.</summary>
        PropertyBrowserIndex Index { get; }

        /// <summary>One line on the last scan (items, properties, time, scope).</summary>
        string ScanInfo { get; }

        /// <summary>Null while the last scan still matches the open model; otherwise why it does not.</summary>
        string Stale();

        /// <summary>Selects the scanned items with these ids (replaces the selection, or adds to it). Returns the count selected, -1 on failure.</summary>
        int Select(IList<int> itemIds, bool add, out string error);
    }

    /// <summary>
    /// AVA Properties Browser panel: property tab > property > value, with item counts, built from the in-memory index of
    /// one scan. Expanding, filtering and selecting never search the model again.
    /// </summary>
    internal sealed class PropertiesBrowserControl : UserControl
    {
        private const int MaxValuesShown = 2000;    // values listed under one property before a "more values" node
        private const int MaxFilterHits = 2000;     // filter results listed

        private enum NodeKind { Tab, Property, Value, More, Placeholder }

        private sealed class NodeInfo
        {
            public NodeKind Kind;
            public string Tab;
            public ParameterKey Key;
            public string Value;
            public bool Filled;
        }

        private readonly IPropertiesBrowserHost _host;
        private readonly DsButton _scan = new DsButton();
        private readonly SegmentedControl _scope = new SegmentedControl("Whole model", "Selection") { Stretch = true };
        private readonly StatusCard _status = new StatusCard();
        private readonly DsSearchBox _search = new DsSearchBox("&Filter", "Filter tab, property or value", "Filter tab, property or value");
        private readonly TextBox _filter;
        private readonly DsTreeView _tree = new DsTreeView();
        private readonly EmptyState _empty = new EmptyState();
        private readonly DsButton _select = new DsButton();
        private readonly DsButton _add = new DsButton();
        private readonly ToggleSwitch _onClick = new ToggleSwitch("Select on &click", true);
        private readonly Label _result = new Label();
        private readonly Timer _filterDelay = new Timer { Interval = 400 };
        private PropertyBrowserIndex _shown;

        public PropertiesBrowserControl(IPropertiesBrowserHost host)
        {
            _host = host;
            _filter = _search.Box;
            Font = DsStyle.BodyFont();
            BackColor = DsStyle.Neutral0;
            ForeColor = DsStyle.Text;
            // The Navisworks dock pane adds the control as it is: without Dock = Fill it stays at its own size in the
            // pane's corner. Below the minimum the panel scrolls instead of clipping its controls.
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
            AutoScroll = true;
            AutoScrollMinSize = new Size(Px(MinWidth), Px(MinHeight));
            var tip = new ToolTip();

            // One column, one control per row, 8 px between rows and 12 px from the pane's edges (card design, the
            // same pieces as the AVA Tools dialogs): every row starts and ends on the same edges; text rows wrap.
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Px(DsStyle.Space3)), Margin = Padding.Empty,
                BackColor = DsStyle.Neutral0
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // Row 0: what to scan - the whole model or the selected branches, as one bar across the pane.
            _scope.Dock = DockStyle.Fill;
            _scope.Margin = Padding.Empty;
            _scope.TabIndex = 0;
            _scope.AccessibleName = "Scan scope";
            tip.SetToolTip(_scope, "Whole model, or Selection: only the selected items and everything below them.");
            root.Controls.Add(_scope);

            // Row 1: Scan, across the pane.
            DsStyle.Primary(_scan);
            _scan.Text = "&Scan";
            _scan.Dock = DockStyle.Fill;
            _scan.Margin = new Padding(0, Px(DsStyle.Space2), 0, 0);
            _scan.TabIndex = 1;
            _scan.Click += (s, e) => DoScan();
            tip.SetToolTip(_scan, "Read every property of the items in scope once. Expanding, filtering and selecting then work from memory.");
            root.Controls.Add(_scan);

            // Row 2: scan status in a grey card (a warning: red card, and it says so in words).
            _status.Dock = DockStyle.Fill;
            _status.Margin = new Padding(0, Px(DsStyle.Space2), 0, 0);
            _status.AccessibleName = "Scan status";
            root.Controls.Add(_status);

            // Row 3: the filter - a search box with a hint and a clear button (x); Alt+F moves into it.
            _search.Dock = DockStyle.Fill;
            _search.Margin = new Padding(0, Px(DsStyle.Space3), 0, 0);
            _search.TabIndex = 2;
            _filter.TextChanged += (s, e) => { _filterDelay.Stop(); _filterDelay.Start(); };
            _filter.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { _filterDelay.Stop(); ApplyFilter(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { _filter.Clear(); e.SuppressKeyPress = true; }
            };
            _filterDelay.Tick += (s, e) => { _filterDelay.Stop(); ApplyFilter(); };
            tip.SetToolTip(_filter, "Part of a tab, property or value name (not case-sensitive). Enter applies at once, Esc clears.");
            root.Controls.Add(_search);

            // Row 4: the tree takes every pixel left over; an empty tree says why it is empty.
            _tree.HideSelection = false;
            _tree.ShowNodeToolTips = true;
            _tree.TabIndex = 0;
            _tree.AccessibleName = "Properties: tab, property, value";
            _tree.BeforeExpand += (s, e) => Fill(e.Node);
            _tree.NodeMouseClick += OnNodeClick;
            _tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && _tree.SelectedNode != null) { SelectNode(_tree.SelectedNode, e.Control); e.SuppressKeyPress = true; }
            };
            _tree.Dock = DockStyle.Fill;
            _empty.Dock = DockStyle.Fill;
            var treeHost = new Panel { Margin = Padding.Empty, Padding = Padding.Empty, BackColor = DsStyle.Neutral0 };
            treeHost.Controls.Add(_tree);
            treeHost.Controls.Add(_empty);
            _empty.BringToFront();
            var frame = new DsFrame(treeHost) { Dock = DockStyle.Fill, Margin = new Padding(0, Px(DsStyle.Space2), 0, 0), TabIndex = 3 };
            root.Controls.Add(frame);

            // Row 5: Select | Add to selection - equal halves of the width.
            DsStyle.Primary(_select);
            _select.Text = "Se&lect";
            _select.Dock = DockStyle.Fill;
            _select.Margin = new Padding(0, 0, Px(DsStyle.Space1), 0);
            _select.TabIndex = 0;
            _select.Click += (s, e) => { if (_tree.SelectedNode != null) SelectNode(_tree.SelectedNode, false); };
            tip.SetToolTip(_select, "Select the items under the highlighted tab, property or value (replaces the Navisworks selection).");

            DsStyle.Secondary(_add);
            _add.Text = "&Add to selection";
            _add.Dock = DockStyle.Fill;
            _add.Margin = new Padding(Px(DsStyle.Space1), 0, 0, 0);
            _add.TabIndex = 1;
            _add.Click += (s, e) => { if (_tree.SelectedNode != null) SelectNode(_tree.SelectedNode, true); };
            tip.SetToolTip(_add, "Add the items under the highlighted node to the current selection. Ctrl+click in the tree does the same.");
            var actions = Row(new Padding(0, Px(DsStyle.Space2), 0, 0), new[] { SizeType.Percent, SizeType.Percent }, _select, _add);
            actions.TabIndex = 4;
            root.Controls.Add(actions);

            // Row 6: select on click.
            _onClick.Anchor = AnchorStyles.Left;
            _onClick.Margin = new Padding(0, Px(DsStyle.Space2), 0, 0);
            _onClick.TabIndex = 5;
            tip.SetToolTip(_onClick, "On: clicking a node selects its items, Ctrl+click adds them. Off: browse without changing the selection.");
            root.Controls.Add(_onClick);

            // Row 7: what the last click selected (wraps).
            Wrap(_result, new Padding(0, Px(DsStyle.Space1), 0, 0));
            _result.ForeColor = DsStyle.TextMuted;
            _result.UseMnemonic = false;
            _result.Text = "Click a value to select its items; Ctrl+click adds them.";
            _result.AccessibleName = "Last selection";
            root.Controls.Add(_result);

            for (int i = 0; i < root.Controls.Count; i++)
                root.RowStyles.Add(root.Controls[i] == frame ? new RowStyle(SizeType.Percent, 100f) : new RowStyle(SizeType.AutoSize));
            root.RowCount = root.Controls.Count;
            for (int i = 0; i < root.Controls.Count; i++) root.Controls[i].TabIndex = i;
            Controls.Add(root);

            // Wrapping text needs a width limit, or AutoSize grows it into one long line.
            root.SizeChanged += (s, e) =>
            {
                int w = Math.Max(1, root.ClientSize.Width - root.Padding.Horizontal);
                _result.MaximumSize = new Size(w, 0);
                _status.FitHeight(w);
                ArrangeActions(actions, w);
            };

            VisibleChanged += (s, e) => { if (Visible) RefreshFromHost(); };
            Enter += (s, e) => RefreshStatus();
            RefreshFromHost();
        }

        /// <summary>Select and Add to selection side by side; one above the other when the pane is too narrow for both labels.</summary>
        private void ArrangeActions(TableLayoutPanel row, int width)
        {
            int need = _select.GetPreferredSize(Size.Empty).Width + _add.GetPreferredSize(Size.Empty).Width + Px(DsStyle.Space2);
            bool stack = width < need;
            if (stack == (row.ColumnCount == 1)) return;
            row.SuspendLayout();
            row.Controls.Clear();
            row.ColumnStyles.Clear();
            row.RowStyles.Clear();
            row.ColumnCount = stack ? 1 : 2;
            row.RowCount = stack ? 2 : 1;
            for (int i = 0; i < row.ColumnCount; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / row.ColumnCount));
            for (int i = 0; i < row.RowCount; i++) row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _select.Margin = stack ? Padding.Empty : new Padding(0, 0, Px(DsStyle.Space1), 0);
            _add.Margin = stack ? new Padding(0, Px(DsStyle.Space2), 0, 0) : new Padding(Px(DsStyle.Space1), 0, 0, 0);
            row.Controls.Add(_select, 0, 0);
            row.Controls.Add(_add, stack ? 0 : 1, stack ? 1 : 0);
            row.ResumeLayout();
        }

        private const int MinWidth = 232;         // px at 96 dpi: below this the panel scrolls sideways
        private const int MinHeight = 420;        // px at 96 dpi: below this the panel scrolls down

        private static int Px(int px) { return DsDraw.Px(px); }

        /// <summary>A one-row strip of controls; Percent columns share the width left after the AutoSize ones.</summary>
        private static TableLayoutPanel Row(Padding margin, SizeType[] columns, params Control[] controls)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = columns.Length, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Margin = margin, Padding = Padding.Empty
            };
            int percent = columns.Count(c => c == SizeType.Percent);
            foreach (var c in columns)
                row.ColumnStyles.Add(c == SizeType.Percent ? new ColumnStyle(SizeType.Percent, 100f / percent) : new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < controls.Length; i++) row.Controls.Add(controls[i], i, 0);
            return row;
        }

        private static void Wrap(Label label, Padding margin)
        {
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            label.Margin = margin;
            label.Padding = Padding.Empty;
        }

        /// <summary>
        /// The scan status: wrapped text in a rounded card with a pictogram - grey for information, pale red with a red
        /// warning sign for a warning (which also says so in words: never colour alone).
        /// </summary>
        private sealed class StatusCard : Control
        {
            private bool _warning;

            public StatusCard()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                AccessibleRole = AccessibleRole.StaticText;
                Height = Px(40);
            }

            public bool Warning { get { return _warning; } set { _warning = value; Invalidate(); } }

            private int Pad { get { return Px(DsStyle.Space2); } }
            private int Icon { get { return Px(16); } }
            private int TextX { get { return Pad + Icon + Px(DsStyle.Space2); } }

            private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            public void FitHeight(int width)
            {
                if (width <= 0) return;
                int h = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font, new Size(Math.Max(1, width - TextX - Pad), int.MaxValue), Flags).Height;
                int want = Math.Max(Icon, h) + 2 * Pad;
                if (Height != want) Height = want;
            }

            protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitHeight(Width); Invalidate(); }
            protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FitHeight(Width); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
                Color fill = _warning ? DsStyle.Danger100 : DsStyle.Neutral50, text = _warning ? DsStyle.Brand700 : DsStyle.TextMuted;
                using (var path = DsDraw.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), Px(DsStyle.RadiusMd)))
                {
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    using (var pen = new Pen(_warning ? DsStyle.Brand400 : DsStyle.Neutral200, Math.Max(1f, DsDraw.Scale))) g.DrawPath(pen, path);
                }
                var ir = new RectangleF(Pad, Pad, Icon, Icon);
                float lw = Math.Max(1.2f, 1.3f * DsDraw.Scale), cx = ir.X + ir.Width / 2f;
                Color ic = _warning ? DsStyle.Brand500 : DsStyle.Neutral500;
                using (var pen = new Pen(ic, lw) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                using (var b = new SolidBrush(ic))
                {
                    if (_warning)
                    {
                        // a warning triangle with "!"
                        g.DrawPolygon(pen, new[] { new PointF(cx, ir.Y + lw), new PointF(ir.Right - lw / 2f, ir.Bottom - lw), new PointF(ir.X + lw / 2f, ir.Bottom - lw) });
                        g.DrawLine(pen, cx, ir.Y + ir.Height * 0.38f, cx, ir.Y + ir.Height * 0.62f);
                        g.FillEllipse(b, cx - lw * 0.7f, ir.Y + ir.Height * 0.72f, lw * 1.4f, lw * 1.4f);
                    }
                    else
                    {
                        // an (i)
                        g.DrawEllipse(pen, ir.X + lw / 2f, ir.Y + lw / 2f, ir.Width - lw, ir.Height - lw);
                        g.FillEllipse(b, cx - lw * 0.7f, ir.Y + ir.Height * 0.24f, lw * 1.4f, lw * 1.4f);
                        g.DrawLine(pen, cx, ir.Y + ir.Height * 0.46f, cx, ir.Y + ir.Height * 0.74f);
                    }
                }
                TextRenderer.DrawText(g, Text, Font, new Rectangle(TextX, Pad, Math.Max(1, Width - TextX - Pad), Height - 2 * Pad), text, Flags);
            }
        }

        /// <summary>What an empty tree shows: why it is empty and what to do, centred under a pictogram.</summary>
        private sealed class EmptyState : Control
        {
            private string _title = "", _text = "";

            public EmptyState()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                BackColor = DsStyle.Neutral0;
                AccessibleRole = AccessibleRole.StaticText;
            }

            public void Show(string title, string text)
            {
                _title = title ?? "";
                _text = text ?? "";
                AccessibleName = _title + ". " + _text;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
                int icon = Px(32), w = Math.Max(1, Width - 2 * Px(DsStyle.Space4));
                const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix;
                using (var bold = DsStyle.StrongFont())
                {
                    int th = TextRenderer.MeasureText(_title, bold, new Size(w, int.MaxValue), flags).Height;
                    int bh = TextRenderer.MeasureText(_text, Font, new Size(w, int.MaxValue), flags).Height;
                    int total = icon + Px(DsStyle.Space3) + th + Px(DsStyle.Space1) + bh;
                    int y = Math.Max(Px(DsStyle.Space4), (Height - total) / 2);
                    DsDraw.Icon(g, DsIcon.PropertyList, new RectangleF((Width - icon) / 2f, y, icon, icon), DsStyle.Neutral500);
                    y += icon + Px(DsStyle.Space3);
                    TextRenderer.DrawText(g, _title, bold, new Rectangle(Px(DsStyle.Space4), y, w, th), DsStyle.Text, flags);
                    y += th + Px(DsStyle.Space1);
                    TextRenderer.DrawText(g, _text, Font, new Rectangle(Px(DsStyle.Space4), y, w, bh), DsStyle.TextMuted, flags);
                }
            }
        }

        /// <summary>The empty-tree message, and the tree itself once it has nodes.</summary>
        private void UpdateEmpty()
        {
            bool empty = _tree.Nodes.Count == 0;
            if (empty)
            {
                string f = _filter.Text.Trim();
                if (_shown == null) _empty.Show("Not scanned yet", "Press Scan: the model is read once, then nothing searches it again.");
                else if (f.Length > 0) _empty.Show("No matches", "No tab, property or value contains '" + f + "'.");
                else _empty.Show("Nothing found", "The items in scope carry no properties.");
            }
            _empty.Visible = empty;
        }

        // ------------------------------------------------------------------ follow the host's size
        // Dock = Fill is not enough on its own: a host that sets the control's size itself (Navisworks with a fixed-size
        // pane) leaves it at that size. The panel therefore also sizes itself to its parent's client area whenever the
        // parent is resized or the panel is (re)parented or shown.
        private Control _container;
        private bool _fitting;

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (_container != null) _container.ClientSizeChanged -= OnHostResized;
            _container = Parent;
            if (_container != null) _container.ClientSizeChanged += OnHostResized;
            FitToHost();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated) BeginInvoke((Action)FitToHost);   // after the host's own layout pass
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)FitToHost);
        }

        private void OnHostResized(object sender, EventArgs e)
        {
            FitToHost();
        }

        // The host set the size or Dock itself (after showing the pane): fit again once, on the next message.
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ScheduleFit();
        }

        protected override void OnDockChanged(EventArgs e)
        {
            base.OnDockChanged(e);
            ScheduleFit();
        }

        private bool _fitPending;
        private int _fitsThisSecond;
        private DateTime _fitWindow;

        private void ScheduleFit()
        {
            Control host = _container;
            if (_fitting || _fitPending || host == null || !IsHandleCreated || IsDisposed) return;
            if (Dock == DockStyle.Fill && Bounds == host.DisplayRectangle) return;
            if (Dock == DockStyle.None && Bounds == VisiblePart(host)) return;
            // Never fight a host that insists on its own size: at most 5 corrections per second.
            if (DateTime.UtcNow - _fitWindow > TimeSpan.FromSeconds(1)) { _fitWindow = DateTime.UtcNow; _fitsThisSecond = 0; }
            if (++_fitsThisSecond > 5) return;
            _fitPending = true;
            BeginInvoke((Action)(() => { _fitPending = false; FitToHost(); }));
        }

        private void FitToHost()
        {
            Control host = _container;
            if (_fitting || host == null || IsDisposed) return;
            Rectangle area = VisiblePart(host);
            if (area.Width <= 0 || area.Height <= 0) return;
            bool whole = area == host.DisplayRectangle;
            _fitting = true;
            try
            {
                // the whole host shows: fill it; a window around it cuts part of it off: only the part that shows
                if (whole && Dock != DockStyle.Fill) Dock = DockStyle.Fill;
                if (!whole && Dock != DockStyle.None) Dock = DockStyle.None;
                if (Bounds != area) Bounds = area;
            }
            finally
            {
                _fitting = false;
            }
        }

        /// <summary>
        /// The part of the host's area that is really on screen. A host can be larger than the window that shows it -
        /// in Navisworks 2027 at 150 % the right edge of the panel (Clear, the scope list, Add to selection) was cut off
        /// - so every parent window, WinForms or native, clips it to its own client area. When nothing is cut off, or
        /// the host is hidden, this is the host's own area.
        /// </summary>
        private static Rectangle VisiblePart(Control host)
        {
            Rectangle area = host.DisplayRectangle;
            if (!host.IsHandleCreated || area.Width <= 0 || area.Height <= 0) return area;
            try
            {
                Rectangle vis = host.RectangleToScreen(host.ClientRectangle);
                for (Control p = host.Parent; p != null; p = p.Parent)
                    if (p.IsHandleCreated) vis.Intersect(p.RectangleToScreen(p.ClientRectangle));
                try
                {
                    // native parents (the Navisworks pane frame), up to the top-level window
                    IntPtr h = NativeMethods.GetParent(host.Handle);
                    for (int guard = 0; h != IntPtr.Zero && guard < 32; guard++)
                    {
                        NativeMethods.RECT rc;
                        var origin = new NativeMethods.POINT();
                        if (!NativeMethods.GetClientRect(h, out rc) || !NativeMethods.ClientToScreen(h, ref origin)) break;
                        vis.Intersect(new Rectangle(origin.X, origin.Y, rc.Right - rc.Left, rc.Bottom - rc.Top));
                        if ((NativeMethods.GetWindowLong(h, NativeMethods.GWL_STYLE) & NativeMethods.WS_CHILD) == 0) break;
                        h = NativeMethods.GetParent(h);
                    }
                }
                catch (Exception)
                {
                    // no user32 (Mono): the WinForms parents above are all there is
                }
                Rectangle local = host.RectangleToClient(vis);
                local.Intersect(area);
                if (local.Width < Px(40) || local.Height < Px(40)) return area;                     // hidden or minimised: keep the host's size
                if (local.Width >= area.Width && local.Height >= area.Height) return area;          // nothing cut off
                return new Rectangle(area.X, area.Y, local.Right - area.X, local.Bottom - area.Y);    // cut on the right / at the bottom
            }
            catch (Exception)
            {
                return area;
            }
        }

        private static class NativeMethods
        {
            public const int GWL_STYLE = -16;
            public const int WS_CHILD = 0x40000000;

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            public struct RECT { public int Left, Top, Right, Bottom; }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            public struct POINT { public int X, Y; }

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern IntPtr GetParent(IntPtr hWnd);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern int GetWindowLong(IntPtr hWnd, int index);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _filterDelay.Dispose();
                if (_container != null) _container.ClientSizeChanged -= OnHostResized;
                _container = null;
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ scan and status

        private void DoScan()
        {
            bool selectionOnly = _scope.SelectedIndex == 1;
            if (selectionOnly && _host.SelectionCount() == 0)
            {
                Status("Select items in the model first (scope: Selection), or choose Whole model.");
                return;
            }
            _scan.Enabled = false;
            Cursor old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                _host.Scan(selectionOnly);
            }
            finally
            {
                Cursor.Current = old;
                _scan.Enabled = true;
            }
            RefreshFromHost();
        }

        /// <summary>Rebuilds the tree when the host holds a newer scan than the one shown.</summary>
        private void RefreshFromHost()
        {
            if (!ReferenceEquals(_shown, _host.Index))
            {
                _shown = _host.Index;
                if (_filter.Text.Trim().Length > 0) ApplyFilter(); else ShowAll();
            }
            RefreshStatus();
        }

        private void RefreshStatus()
        {
            UpdateEmpty();
            if (_shown == null)
            {
                Status("");      // the empty tree says what to do (Not scanned yet - press Scan)
                _select.Enabled = _add.Enabled = false;
                return;
            }
            string stale = _host.Stale();
            _select.Enabled = _add.Enabled = stale == null;
            Status(stale == null ? _host.ScanInfo : "MODEL CHANGED - press Scan again. " + stale, stale != null);
        }

        /// <summary>Status line; a warning is red AND says so in words (never colour alone).</summary>
        private void Status(string text, bool warning = false)
        {
            _status.Text = text;
            _status.Visible = text.Length > 0;     // no status (not scanned yet): the empty tree says what to do
            _status.Warning = warning;
            _status.AccessibleDescription = text;
        }

        // ------------------------------------------------------------------ tree

        private void ShowAll()
        {
            _tree.BeginUpdate();
            try
            {
                _tree.Nodes.Clear();
                if (_shown == null) return;
                foreach (string tab in _shown.Tabs())
                {
                    var n = new TreeNode(tab + "  (" + N(_shown.TabItemCount(tab)) + " items)")
                    {
                        Tag = new NodeInfo { Kind = NodeKind.Tab, Tab = tab },
                        ToolTipText = "Tab '" + tab + "': " + N(_shown.TabItemCount(tab)) + " item(s), " + N(_shown.Properties(tab).Count) + " propert(ies)"
                    };
                    n.Nodes.Add(Placeholder());
                    _tree.Nodes.Add(n);
                }
            }
            finally
            {
                _tree.EndUpdate();
            }
        }

        /// <summary>Lazy children: a tab's properties, or a property's values, are read from the index when first opened.</summary>
        private void Fill(TreeNode node)
        {
            var info = node.Tag as NodeInfo;
            if (info == null || info.Filled || _shown == null) return;
            info.Filled = true;
            _tree.BeginUpdate();
            try
            {
                node.Nodes.Clear();
                if (info.Kind == NodeKind.Tab)
                    foreach (var key in _shown.Properties(info.Tab))
                        node.Nodes.Add(PropertyNode(key));
                else if (info.Kind == NodeKind.Property)
                {
                    var values = _shown.Values(info.Key);
                    for (int i = 0; i < values.Count && i < MaxValuesShown; i++)
                        node.Nodes.Add(ValueNode(info.Key, values[i].Key, values[i].Value));
                    if (values.Count > MaxValuesShown)
                        node.Nodes.Add(new TreeNode("... " + N(values.Count - MaxValuesShown) + " more values - type in Filter to find one")
                        {
                            Tag = new NodeInfo { Kind = NodeKind.More },
                            ForeColor = DsStyle.TextMuted
                        });
                }
            }
            finally
            {
                _tree.EndUpdate();
            }
        }

        private TreeNode PropertyNode(ParameterKey key)
        {
            int items = _shown.PropertyItemCount(key), values = _shown.ValueCount(key);
            var n = new TreeNode(key.Name + "  (" + N(items) + " items, " + N(values) + (values == 1 ? " value)" : " values)"))
            {
                Tag = new NodeInfo { Kind = NodeKind.Property, Tab = key.Tab, Key = key },
                ToolTipText = key.Tab + " > " + key.Name + ": " + N(items) + " item(s), " + N(values) + " distinct value(s)"
            };
            n.Nodes.Add(Placeholder());
            return n;
        }

        private static TreeNode ValueNode(ParameterKey key, string value, int items)
        {
            string shown = value.Length == 0 ? "(empty)" : value.Replace("\r", " ").Replace("\n", " ");
            if (shown.Length > 200) shown = shown.Substring(0, 200) + "...";
            return new TreeNode(shown + "  (" + N(items) + ")")
            {
                Tag = new NodeInfo { Kind = NodeKind.Value, Tab = key.Tab, Key = key, Value = value },
                ToolTipText = key.Tab + " > " + key.Name + " = " + (value.Length == 0 ? "(empty)" : value) + ": " + N(items) + " item(s)"
            };
        }

        private static TreeNode Placeholder()
        {
            return new TreeNode("...") { Tag = new NodeInfo { Kind = NodeKind.Placeholder } };
        }

        private void ApplyFilter()
        {
            if (_shown == null) return;
            string text = _filter.Text.Trim();
            if (text.Length == 0)
            {
                ShowAll();
                RefreshStatus();
                return;
            }
            bool truncated;
            var hits = _shown.Find(text, MaxFilterHits, out truncated);
            _tree.BeginUpdate();
            try
            {
                _tree.Nodes.Clear();
                TreeNode tabNode = null, propNode = null;
                foreach (var h in hits)
                {
                    if (tabNode == null || ((NodeInfo)tabNode.Tag).Tab != h.Item1.Tab)
                    {
                        tabNode = new TreeNode(h.Item1.Tab + "  (" + N(_shown.TabItemCount(h.Item1.Tab)) + " items)")
                        {
                            Tag = new NodeInfo { Kind = NodeKind.Tab, Tab = h.Item1.Tab, Filled = true }
                        };
                        _tree.Nodes.Add(tabNode);
                        propNode = null;
                    }
                    if (propNode == null || !((NodeInfo)propNode.Tag).Key.Equals(h.Item1))
                    {
                        propNode = PropertyNode(h.Item1);
                        propNode.Nodes.Clear();
                        ((NodeInfo)propNode.Tag).Filled = true;    // only the matching values are listed
                        tabNode.Nodes.Add(propNode);
                    }
                    propNode.Nodes.Add(ValueNode(h.Item1, h.Item2, h.Item3));
                }
                if (hits.Count <= 300) _tree.ExpandAll();
                else foreach (TreeNode t in _tree.Nodes) t.Expand();
            }
            finally
            {
                _tree.EndUpdate();
            }
            if (_tree.Nodes.Count > 0) _tree.TopNode = _tree.Nodes[0];    // ExpandAll leaves the view scrolled down
            UpdateEmpty();
            string stale = _host.Stale();
            Status((stale == null ? "" : "MODEL CHANGED - press Scan again. ") +
                   (hits.Count == 0 ? "No tab, property or value contains '" + text + "'."
                    : truncated ? "First " + N(hits.Count) + " matching values shown - type more to narrow the filter."
                    : N(hits.Count) + " matching value(s)."), stale != null);
        }

        // ------------------------------------------------------------------ selection

        private void OnNodeClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var hit = _tree.HitTest(e.Location);
            if (hit.Node == null || hit.Location == TreeViewHitTestLocations.PlusMinus) return;
            _tree.SelectedNode = e.Node;
            if (_onClick.Checked) SelectNode(e.Node, (ModifierKeys & Keys.Control) == Keys.Control);
        }

        private void SelectNode(TreeNode node, bool add)
        {
            var info = node.Tag as NodeInfo;
            if (info == null || _shown == null) return;
            IList<int> ids;
            string what;
            switch (info.Kind)
            {
                case NodeKind.Tab: ids = _shown.ItemsOfTab(info.Tab); what = "tab '" + info.Tab + "'"; break;
                case NodeKind.Property: ids = _shown.ItemsOfProperty(info.Key); what = info.Key.Tab + " > " + info.Key.Name; break;
                case NodeKind.Value:
                    ids = _shown.ItemsOfValue(info.Key, info.Value);
                    what = info.Key.Tab + " > " + info.Key.Name + " = " + (info.Value.Length == 0 ? "(empty)" : info.Value);
                    break;
                default: return;
            }
            string stale = _host.Stale();
            if (stale != null)
            {
                RefreshStatus();
                _result.Text = "Nothing selected: the model changed since the scan. Press Scan again.";
                _result.AccessibleDescription = _result.Text;
                return;
            }
            string error;
            Cursor old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            int n;
            try { n = _host.Select(ids, add, out error); }
            finally { Cursor.Current = old; }
            _result.Text = n < 0
                ? "Selection failed: " + error + " Press Scan again if the model was changed."
                : (add ? "Added " : "Selected ") + N(ids.Count) + " item(s): " + what + (add ? " (selection now " + N(n) + ")" : "");
            _result.AccessibleDescription = _result.Text;
        }

        private static string N(int n)
        {
            return n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}

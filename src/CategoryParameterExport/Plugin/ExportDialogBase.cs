using System;
using System.Drawing;
using System.Windows.Forms;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Shared frame of the card dialogs (Export Category Parameters, IFC, DWG / DXF, Export Selection Tree, Colour by
    /// Category, Transparency): a header band (pictogram, what the dialog does, the live context), the options in one or
    /// two columns of numbered sections (cards for a single choice, a segmented bar for a short choice, switches, an (i)
    /// for every explanation), and a footer band with secondary actions on the left, a live summary of the choices and
    /// the main action / Cancel on the right. Colours, type and spacing come from <see cref="DsStyle"/> (design_tokens.py),
    /// sizes scale with the display.
    /// </summary>
    internal abstract class ExportDialogBase : Form
    {
        private readonly TableLayoutPanel _root;
        private readonly FlowLayoutPanel _columns;
        protected readonly DialogHeader Header;
        private FooterNote _summary;
        private Func<string> _summaryText;
        private string _section = "";

        /// <summary>The main action of the footer (Export, Apply...), once the footer is added (<see cref="Finish"/>).</summary>
        protected Button OkButton { get; private set; }

        /// <summary>Caption of a selection card that cannot be chosen because nothing is selected.</summary>
        protected const string SelectFirst = "Select items in Navisworks first";

        /// <summary>The parts of a summary or context line, joined with a middle dot.</summary>
        protected static string Join(params string[] parts) { return string.Join(DsDraw.Dot, parts); }

        /// <summary>The header's context line: the model file and what is selected.</summary>
        protected static string ContextLine(string modelName, int selCount)
        {
            string sel = selCount > 0 ? selCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " items selected"
                                      : "Nothing selected";
            return string.IsNullOrEmpty(modelName) ? sel : Join(modelName, sel);
        }

        protected static int Px(int px) { return DsDraw.Px(px); }

        protected ExportDialogBase(string title, DsIcon icon, string purpose, string context, string info)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            DsStyle.Form(this);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = Padding.Empty;

            _root = new TableLayoutPanel
            {
                ColumnCount = 1, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, Padding = Padding.Empty, Location = Point.Empty
            };
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Header = new DialogHeader(icon, purpose, context, info) { Dock = DockStyle.Fill, Size = new Size(Px(120), Px(60)) };
            _columns = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, Padding = new Padding(Px(DsStyle.Space4), Px(DsStyle.Space3), Px(DsStyle.Space4), Px(DsStyle.Space4))
            };
            _root.Controls.Add(Header, 0, 0);
            _root.Controls.Add(_columns, 0, 1);
        }

        /// <summary>A column of sections, <paramref name="width96"/> pixels wide at 96 dpi; columns sit side by side 24 px apart.</summary>
        protected FlowLayoutPanel AddColumn(int width96)
        {
            int w = Px(width96);
            var col = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(_columns.Controls.Count > 0 ? Px(DsStyle.Space6) : 0, 0, 0, 0), Padding = Padding.Empty,
                MinimumSize = new Size(w, 0), MaximumSize = new Size(w, 0), Tag = w
            };
            _columns.Controls.Add(col);
            return col;
        }

        protected static int WidthOf(FlowLayoutPanel col) { return (int)col.Tag; }

        /// <summary>A numbered section heading; the first in a column sits at the top, every other one 20 px below what precedes it.</summary>
        protected void Section(FlowLayoutPanel col, int number, string title, string info = null)
        {
            int above = 0;
            if (col.Controls.Count > 0)
                above = Math.Max(0, Px(DsStyle.Space5) - col.Controls[col.Controls.Count - 1].Margin.Bottom);   // the gap is 20 px whatever comes before
            col.Controls.Add(new SectionHeader(number, title, info)
            {
                Width = WidthOf(col),
                Margin = new Padding(0, above, 0, Px(DsStyle.Space2))
            });
            _section = title;
        }

        /// <summary>A single choice as a row of cards across the column; <paramref name="selected"/> is picked first.</summary>
        protected OptionCardRow Cards(FlowLayoutPanel col, int selected, params OptionCard[] cards)
        {
            var row = new OptionCardRow(WidthOf(col), cards) { Margin = new Padding(0, 0, 0, Px(DsStyle.Space2)), GroupName = _section };
            row.SelectedIndex = selected;
            row.SelectionChanged += (s, e) => UpdateSummary();
            col.Controls.Add(row);
            return row;
        }

        /// <summary>A short single choice; <paramref name="name"/> says what it chooses (for screen readers; default: the section title).</summary>
        protected SegmentedControl Segmented(int selected, string name, params string[] items)
        {
            var s = new SegmentedControl(items) { SelectedIndex = selected, AccessibleName = string.IsNullOrEmpty(name) ? _section : name };
            s.SelectionChanged += (o, e) => UpdateSummary();
            return s;
        }

        protected ToggleSwitch Toggle(string text, bool on)
        {
            var t = new ToggleSwitch(text, on);
            t.CheckedChanged += (s, e) => UpdateSummary();
            return t;
        }

        /// <summary>Controls side by side on one line, vertically centred, 8 px apart (an (i) 4 px from its option); 4 px to the next line.</summary>
        protected static TableLayoutPanel Line(int indent, params Control[] controls)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = controls.Length, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(indent, 0, 0, Px(DsStyle.Space1)), Padding = Padding.Empty
            };
            for (int i = 0; i < controls.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var c = controls[i];
                c.Anchor = AnchorStyles.Left;
                c.Margin = new Padding(i == 0 ? 0 : c is InfoTip ? Px(DsStyle.Space1) : Px(DsStyle.Space2), 0, 0, 0);
                row.Controls.Add(c, i, 0);
            }
            return row;
        }


        /// <summary>Pairs of an option and its (i) in two equal columns, so the options of every line start on the same edge.</summary>
        protected static TableLayoutPanel TwoColumns(FlowLayoutPanel col, params Control[] optionAndInfo)
        {
            int half = WidthOf(col) / 2, n = optionAndInfo.Length / 2;
            var grid = new TableLayoutPanel { ColumnCount = 2, RowCount = (n + 1) / 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, half));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, WidthOf(col) - half));
            for (int i = 0; i < n; i++) grid.Controls.Add(Line(0, optionAndInfo[2 * i], optionAndInfo[2 * i + 1]), i % 2, i / 2);
            return grid;
        }

        protected static Label Caption(string text) { return new CaptionLabel(text); }

        /// <summary>A muted line of text in a column (a state, not an explanation - those go behind an (i)).</summary>
        protected static Label Note(string text) { return new CaptionLabel(text) { ForeColor = DsStyle.TextMuted, UseMnemonic = false }; }

        protected static Button SecondaryButton(string text)
        {
            return DsStyle.Secondary(new DsButton { Text = text, AutoSize = true, Margin = Padding.Empty });
        }

        /// <summary>A drop-down list as wide as its longest item.</summary>
        protected static ComboBox Combo(string[] items, int selected)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = Padding.Empty };
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            int w = 0;
            foreach (var s in items) w = Math.Max(w, TextRenderer.MeasureText(s, c.Font).Width);
            c.Width = w + SystemInformation.VerticalScrollBarWidth + Px(16);
            return c;
        }

        /// <summary>'Element level' (shared by the exports): how far the model tree is opened. Index = <see cref="ElementDetail"/>.</summary>
        protected SegmentedControl AddDetail(FlowLayoutPanel col)
        {
            var d = Segmented(0, "Element level", "Automatic", "First ob&ject", "Ever&y part");
            col.Controls.Add(Line(0, Caption("Element level"), d, new InfoTip(
                "For models that do not come from Revit (IFC, DWG, plant CAD); a Revit element is always one element. " +
                "Automatic: one element per object; a node that only wraps the model, a storey or an assembly is opened. " +
                "First object: the first object below the layer, never opened further. " +
                "Every part: down to the last level - use it when a whole assembly comes out as one element.")));
            return d;
        }

        /// <summary>
        /// 'Reduce elements over [n] triangles' (shared by IFC and DWG / DXF): a switch, the limit and an (i) on one line,
        /// then Keep the shape / Bounding box only under the switch's text, enabled while the switch is on.
        /// </summary>
        protected Control HeavyBlock(bool on, string info, out ToggleSwitch heavy, out NumericUpDown limit, out SegmentedControl mode)
        {
            var h = Toggle("&Reduce elements over", on);
            var n = new NumericUpDown
            {
                Minimum = 5000, Maximum = 10000000, Increment = 10000, Value = 100000, ThousandsSeparator = true, Enabled = on,
                TextAlign = HorizontalAlignment.Left, AccessibleName = "Triangle limit per element"
            };
            // text + spin buttons + borders, so "10,000,000" fits at any display scaling
            n.Width = TextRenderer.MeasureText("10,000,000", n.Font).Width + SystemInformation.VerticalScrollBarWidth + Px(16);
            var m = Segmented(0, "Reduction", "&Keep the shape", "&Bounding box only");
            m.Enabled = on;
            h.CheckedChanged += (o, e) => { n.Enabled = m.Enabled = h.Checked; };
            n.ValueChanged += (o, e) => UpdateSummary();
            heavy = h; limit = n; mode = m;
            var block = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Padding = Padding.Empty };
            block.Controls.Add(Line(0, h, n, Caption("triangles"), new InfoTip(info)));
            block.Controls.Add(Line(ToggleSwitch.TextIndent, m));     // under the switch's text
            return block;
        }

        /// <summary>Adds the footer (call last): <paramref name="secondary"/> on the left, the live summary, the main action and Cancel.</summary>
        protected void Finish(Button secondary, string okText, Func<string> summary, string cancelText = "Cancel")
        {
            FinishWith(secondary == null ? new Button[0] : new[] { secondary }, okText, summary, cancelText);
        }

        /// <summary>Adds the footer (call last): <paramref name="secondaries"/> on the left, the live summary, the main action and Cancel.</summary>
        protected void FinishWith(Button[] secondaries, string okText, Func<string> summary, string cancelText = "Cancel")
        {
            _summary = new FooterNote();
            var ok = DsStyle.Primary(new DsButton { Text = okText, DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(Px(104), Px(32)) });
            var cancel = DsStyle.Secondary(new DsButton { Text = cancelText, DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(Px(88), Px(32)) });
            _root.Controls.Add(DsFooter.Build(secondaries, _summary, ok, cancel), 0, 2);
            Controls.Add(_root);
            AcceptButton = ok;
            CancelButton = cancel;
            OkButton = ok;
            _summaryText = summary;
            UpdateSummary();
            Load += (s, e) => FitToScreen();
            Shown += (s, e) => { if (ok.Enabled) ok.Focus(); };
        }

        protected void UpdateSummary()
        {
            if (_summary == null || _summaryText == null) return;
            try { _summary.Text = _summaryText(); } catch { _summary.Text = ""; }
        }

        /// <summary>
        /// On a short screen (e.g. 1366 x 768 at 125 % scaling) the dialog is never taller than the working area: the
        /// content scrolls instead, so every option and the buttons stay reachable.
        /// </summary>
        private void FitToScreen()
        {
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (Height <= area.Height) return;
            int width = Width + SystemInformation.VerticalScrollBarWidth;
            AutoSize = false;
            AutoScroll = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(width, area.Height);
            Location = new Point(area.Left + Math.Max(0, (area.Width - width) / 2), area.Top);
        }
    }
}

// WinForms side of Colour by Category. Kept free of 'using Autodesk.Navisworks.Api' on purpose: that namespace has
// types named View, Graphics, Color, Selection... which clash with System.Windows.Forms / System.Drawing (CS0104).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

namespace AvaTools.CategoryParameterExport.Plugin
{
    internal sealed class LegendRow
    {
        public string Category;
        public int Items;
        public PaletteColor Color;
    }

    /// <summary>Colour by Category (card design, frame in <see cref="ExportDialogBase"/>): items, colour mode, apply or reset.</summary>
    internal sealed class ColorByCategoryDialog : ExportDialogBase
    {
        internal sealed class Choice
        {
            public bool SelectionOnly;
            public bool SearchAgain;
            public bool FixedColours;
            public bool Reset;
        }

        private readonly OptionCardRow _items, _mode;
        private readonly ToggleSwitch _searchAgain;
        private bool _reset;

        private ColorByCategoryDialog(int selCount, string cacheInfo, string modelName)
            : base("Colour by Category", DsIcon.Palette, "Each category in its own colour in the 3D view", ContextLine(modelName, selCount),
                   "Each value of 'Element > Category' gets its own override colour. The colours are permanent overrides, saved with the file. 'Reset colours' removes them from the items in scope " +
                   "(Home > Project > Reset All > Appearances removes every override).")
        {
            string n = selCount.ToString("N0", CultureInfo.CurrentCulture);
            bool any = selCount > 0;
            var col = AddColumn(520);

            // 1 - the items (the whole model first, as before)
            Section(col, 1, "Items");
            var sel = new OptionCard("Current &selection", any ? "The " + n + " selected items" : SelectFirst, DsIcon.Selection) { Enabled = any };
            var whole = new OptionCard("&Whole model", "Every item with a category", DsIcon.WholeModel);
            _items = Cards(col, 1, sel, whole);
            // Whole model: the last search of this document is re-used unless asked to search again.
            _searchAgain = Toggle(cacheInfo == null ? "Search the whole model (first run for this file)" : "Search the model a&gain", cacheInfo == null);
            _searchAgain.Enabled = cacheInfo != null;
            if (cacheInfo != null)
            {
                col.Controls.Add(Line(0, _searchAgain, new InfoTip("Off: the items of the last search are coloured again without searching the model. " +
                                                                    "On: the model is searched again - after items were appended, deleted or edited.")));
                col.Controls.Add(Line(ToggleSwitch.TextIndent, Note(char.ToUpperInvariant(cacheInfo[0]) + cacheInfo.Substring(1))));   // under the switch's text
            }
            else col.Controls.Add(Line(0, _searchAgain));
            _items.SelectionChanged += (s, e) => { _searchAgain.Enabled = _items.SelectedIndex == 1 && cacheInfo != null; };

            // 2 - the colours
            Section(col, 2, "Colours");
            var random = new OptionCard("&Random", "A new set of colours every time", DsIcon.Shuffle);
            var fixd = new OptionCard("&Fixed", "The same colour for a category every time", DsIcon.Lock);
            _mode = Cards(col, 0, random, fixd);

            var reset = SecondaryButton("R&eset colours");
            reset.Click += (s, e) => { _reset = true; DialogResult = DialogResult.OK; Close(); };
            new ToolTip().SetToolTip(reset, "Remove the colour overrides from the items in scope.");
            Finish(reset, "&Apply colours", Summary);
        }

        private string Summary()
        {
            string items = _items.SelectedIndex == 0 ? "Current selection" : "Whole model";
            string mode = _mode.SelectedIndex == 1 ? "fixed colours" : "random colours";
            return _items.SelectedIndex == 1 && _searchAgain.Enabled && _searchAgain.Checked ? Join(items, mode, "searched again") : Join(items, mode);
        }

        /// <summary><paramref name="cacheInfo"/>: description of the remembered whole-model search, or null when there is none.</summary>
        public static Choice Ask(int selCount, string cacheInfo, string modelName = null)
        {
            using (var dlg = new ColorByCategoryDialog(selCount, cacheInfo, modelName))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                return new Choice
                {
                    SelectionOnly = dlg._items.SelectedIndex == 0, FixedColours = dlg._mode.SelectedIndex == 1, Reset = dlg._reset,
                    SearchAgain = dlg._searchAgain.Checked
                };
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(int selCount, string cacheInfo) { return new ColorByCategoryDialog(selCount, cacheInfo, "Demo Office Building.nwd"); }
    }

    /// <summary>Legend (card design): colour chip, category, item count and RGB; copied as a table for Excel.</summary>
    internal sealed class LegendForm : Form
    {
        private LegendForm(List<LegendRow> rows, ColorByCategoryDialog.Choice choice, int noCategory)
        {
            Text = "Colour by Category - legend";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            TopMost = true;
            MinimizeBox = false;
            DsStyle.Form(this);
            ClientSize = new Size(DsDraw.Px(560), DsDraw.Px(500));
            MinimumSize = new Size(DsDraw.Px(440), DsDraw.Px(360));

            string purpose = rows.Count.ToString("N0", CultureInfo.CurrentCulture) + (rows.Count == 1 ? " category, " : " categories, ") +
                             rows.Sum(r => r.Items).ToString("N0", CultureInfo.CurrentCulture) + " items coloured";
            string context = (choice.SelectionOnly ? "Current selection" : "Whole model") + DsDraw.Dot + (choice.FixedColours ? "fixed colours" : "random colours");
            var header = new DialogHeader(DsIcon.Palette, purpose, context, null) { Dock = DockStyle.Fill };

            var list = new DsListView { Swatch = it => (Color?)it.Tag, AccessibleName = "Legend: category, items, colour", StretchColumn = 0 };
            list.Columns.Add("Category", DsDraw.Px(220));
            list.Columns.Add("Items", DsDraw.Px(80), HorizontalAlignment.Right);
            list.Columns.Add("Colour (RGB)", DsDraw.Px(170));
            foreach (var r in rows)
                list.Items.Add(new ListViewItem(new[] { r.Category, r.Items.ToString("N0", CultureInfo.CurrentCulture), r.Color.Hex + "  " + r.Color.R + "," + r.Color.G + "," + r.Color.B })
                {
                    Tag = System.Drawing.Color.FromArgb(r.Color.R, r.Color.G, r.Color.B)
                });
            var frame = new DsFrame(list) { Dock = DockStyle.Fill };
            var body = new Panel
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = DsStyle.Neutral0,
                Padding = new Padding(DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space3), DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space4))    // as the dialog columns
            };
            body.Controls.Add(frame);

            string unchanged = noCategory > 0 ? noCategory.ToString("N0", CultureInfo.CurrentCulture) + " selected items without a category were left unchanged" : "";
            var note = new FooterNote { Text = unchanged };
            var copy = DsStyle.Secondary(new DsButton { Text = "&Copy legend", AutoSize = true, MinimumSize = new Size(DsDraw.Px(104), DsDraw.Px(32)) });
            copy.Click += (s, e) =>
            {
                var sb = new StringBuilder("Category\tItems\tColour\tR\tG\tB\r\n");
                foreach (var r in rows) sb.Append(r.Category).Append('\t').Append(r.Items).Append('\t').Append(r.Color.Hex).Append('\t')
                                          .Append(r.Color.R).Append('\t').Append(r.Color.G).Append('\t').Append(r.Color.B).Append("\r\n");
                string done;
                try { Clipboard.SetText(sb.ToString()); done = "Copied - paste it into Excel"; }
                catch { done = "The clipboard is busy - try again"; }
                note.Text = unchanged.Length > 0 ? done + DsDraw.Dot + unchanged : done;      // the note on unchanged items stays
            };
            var close = DsStyle.Primary(new DsButton { Text = "Close", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(DsDraw.Px(88), DsDraw.Px(32)) });

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, Padding = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, header.Height));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(header, 0, 0);
            root.Controls.Add(body, 0, 1);
            root.Controls.Add(DsFooter.Build(new Control[] { copy }, note, close, null), 0, 2);
            Controls.Add(root);
            AcceptButton = close;
            CancelButton = close;
        }

        public static void ShowLegend(List<LegendRow> rows, ColorByCategoryDialog.Choice choice, int noCategory)
        {
            using (var f = new LegendForm(rows, choice, noCategory)) f.ShowDialog();
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(List<LegendRow> rows, ColorByCategoryDialog.Choice choice, int noCategory) { return new LegendForm(rows, choice, noCategory); }
    }
}

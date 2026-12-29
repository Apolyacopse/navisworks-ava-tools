using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Shown after an export: the result of its checks (as a word and a tint), the numbers of the run, anything to look at,
    /// and the buttons that open the file or its folder. Export Category Parameters, Export to IFC and Export to DWG / DXF.
    /// </summary>
    internal sealed class ResultDialog : ExportDialogBase
    {
        /// <summary>What differs between the exports: title, icon, the meaning of the status word, the button texts.</summary>
        internal sealed class Kind
        {
            public string Title, Headline = "Export complete", CheckInfo, Meaning, OpenText;
            public DsIcon Icon;
            /// <summary>The run's log, opened by a button of its own (null = no button).</summary>
            public string LogPath;
        }

        private static Kind Workbook(string overall)
        {
            return new Kind { Title = "Export Category Parameters", Icon = DsIcon.Spreadsheet, OpenText = "Open &workbook", Meaning = MeaningOf(overall),
                CheckInfo = "The workbook checks itself: rows, quantities and units, on the Checks sheet. REVIEW = nothing is wrong with the export, but there is something to look at." };
        }

        private ResultDialog(Kind kind, string path, string overall, IList<KeyValuePair<string, string>> facts, IList<string> warnings)
            : base(kind.Title, kind.Icon, kind.Headline, System.IO.Path.GetFileName(path), null)
        {
            var col = AddColumn(560);
            Section(col, 1, "Checks", kind.CheckInfo);
            col.Controls.Add(new StatusPill(overall, kind.Meaning) { Width = WidthOf(col), Margin = new Padding(0, 0, 0, Px(DsStyle.Space2)) });
            foreach (var w in warnings) col.Controls.Add(new StatusPill("NOTE", w) { Width = WidthOf(col), Margin = new Padding(0, 0, 0, Px(DsStyle.Space2)) });

            Section(col, 2, "This export");
            int captionW = 0;
            foreach (var f in facts) captionW = Math.Max(captionW, TextRenderer.MeasureText(f.Key, Font).Width);
            foreach (var f in facts)
            {
                var k = Note(f.Key);
                k.AutoSize = false;
                k.Size = new Size(captionW, k.PreferredHeight);
                var v = new Label { Text = f.Value, AutoSize = true, MaximumSize = new Size(WidthOf(col) - captionW - Px(DsStyle.Space3), 0), ForeColor = DsStyle.Text, UseMnemonic = false, Padding = Padding.Empty };
                var line = Line(0, k, v);
                k.Anchor = v.Anchor = AnchorStyles.Left | AnchorStyles.Top;
                col.Controls.Add(line);
            }

            var folder = SecondaryButton("Open &folder");
            folder.Click += (s, e) => Open("explorer.exe", "/select,\"" + path + "\"");
            var secondaries = new List<Button> { folder };
            if (kind.LogPath != null)
            {
                var log = SecondaryButton("Open &log");
                log.Click += (s, e) => Open("notepad.exe", "\"" + kind.LogPath + "\"");
                secondaries.Add(log);
            }
            FinishWith(secondaries.ToArray(), kind.OpenText, () => "", "Close");
        }

        private static string MeaningOf(string overall)
        {
            switch (overall)
            {
                case "PASS": return "Every check of the workbook passed.";
                case "REVIEW": return "The export is complete; the Checks sheet names something to look at.";
                case "FAIL": return "A check failed. Look at the Checks sheet before using the numbers.";
                default: return "See the Checks sheet.";
            }
        }

        private void Open(string file, string arguments)
        {
            try { Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "It could not be opened:\n\n" + ex.Message, Text); }
        }

        /// <summary>True when the user wants the workbook opened.</summary>
        public static bool Show(string path, string overall, IList<KeyValuePair<string, string>> facts, IList<string> warnings)
        {
            using (var dlg = new ResultDialog(Workbook(overall), path, overall, facts, warnings)) return dlg.ShowDialog() == DialogResult.OK;
        }

        /// <summary>The result of a model export (IFC, DWG / DXF); opens the file in its own program when the user asks for it.</summary>
        public static void ShowModel(Kind kind, string path, string overall, IList<KeyValuePair<string, string>> facts, IList<string> warnings)
        {
            using (var dlg = new ResultDialog(kind, path, overall, facts, warnings))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show("Windows could not open the file:\n\n" + ex.Message + "\n\n" + path, kind.Title); }
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(Kind kind, string path, string overall, IList<KeyValuePair<string, string>> facts, IList<string> warnings) { return new ResultDialog(kind, path, overall, facts, warnings); }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(string path, string overall, IList<KeyValuePair<string, string>> facts, IList<string> warnings) { return new ResultDialog(Workbook(overall), path, overall, facts, warnings); }

        /// <summary>A status word on its tint with a sentence beside it; the meaning never depends on the colour.</summary>
        private sealed class StatusPill : Control
        {
            private readonly string _word, _text;

            public StatusPill(string word, string text)
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                _word = word; _text = text;
                TabStop = false;
                AccessibleRole = AccessibleRole.StaticText;
                AccessibleName = word + ": " + text;
            }

            private int TextX
            {
                get { using (var f = DsStyle.StrongFont()) return Px(DsStyle.Space3) + Math.Max(Px(52), TextRenderer.MeasureText(_word, f).Width) + Px(DsStyle.Space2); }
            }

            private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                int h = TextRenderer.MeasureText(_text, Font, new Size(Math.Max(1, Width - TextX - Px(DsStyle.Space3)), int.MaxValue), Wrap).Height + 2 * Px(DsStyle.Space2);
                h = Math.Max(h, Px(32));
                if (Height != h) Height = h;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var back = new SolidBrush(Parent != null ? Parent.BackColor : DsStyle.Neutral0)) g.FillRectangle(back, ClientRectangle);
                Color fill = _word == "PASS" ? DsStyle.Success100 : _word == "FAIL" ? DsStyle.Danger100 : DsStyle.Warning100;
                using (var path = DsDraw.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), Px(DsStyle.RadiusMd)))
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                int th = TextRenderer.MeasureText(_text, Font, new Size(Math.Max(1, Width - TextX - Px(DsStyle.Space3)), int.MaxValue), Wrap).Height;
                using (var f = DsStyle.StrongFont())
                    TextRenderer.DrawText(g, _word, f, new Rectangle(Px(DsStyle.Space3), (Height - th) / 2, TextX, th), DsStyle.Text, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, _text, Font, new Rectangle(TextX, (Height - th) / 2, Width - TextX - Px(DsStyle.Space3), th), DsStyle.Text, Wrap);
            }
        }
    }
}

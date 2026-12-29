using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// The categories found in scope with their element counts; the ticked ones are exported. Categories the user unticked
    /// are remembered (per Windows user), so a category seen for the first time is ticked.
    /// </summary>
    internal sealed class CategoryPickerDialog : Form
    {
        private readonly List<KeyValuePair<string, int>> _all;
        private readonly HashSet<string> _off;
        private readonly DsListView _list;
        private readonly TextBox _search;
        private readonly FooterNote _status;
        private readonly Button _ok;
        private bool _rebuilding;

        private static string MemoryPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA Tools", "CategoryParameterExport", "categories-left-out.txt"); }
        }

        private CategoryPickerDialog(List<KeyValuePair<string, int>> found, IEnumerable<string> off)
        {
            _all = found.OrderBy(kv => kv.Key, NaturalComparer.Instance).ToList();
            _off = new HashSet<string>(off, StringComparer.Ordinal);
            Text = "Export Category Parameters - choose categories";
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            DsStyle.Form(this);
            ClientSize = new Size(DsDraw.Px(560), DsDraw.Px(600));
            MinimumSize = new Size(DsDraw.Px(480), DsDraw.Px(420));

            var header = new DialogHeader(DsIcon.Checklist, "Tick the categories to export",
                _all.Count.ToString("N0") + (_all.Count == 1 ? " category" : " categories") + DsDraw.Dot + _all.Sum(kv => kv.Value).ToString("N0") + " elements",
                "Unticked categories are not read at all, so the export is faster. They are remembered for the next export and named on the Summary sheet.") { Dock = DockStyle.Fill };

            var search = new DsSearchBox("&Search", "Search categories", "Search categories") { Dock = DockStyle.Fill };
            _search = search.Box;
            _search.TextChanged += (s, e) => Rebuild();
            _list = new DsListView { CheckBoxes = true, AccessibleName = "Categories: name, elements", StretchColumn = 0 };
            _list.Columns.Add("Category", DsDraw.Px(360));
            _list.Columns.Add("Elements", DsDraw.Px(100), HorizontalAlignment.Right);
            _list.ItemChecked += (s, e) =>
            {
                if (_rebuilding) return;
                if (e.Item.Checked) _off.Remove((string)e.Item.Tag); else _off.Add((string)e.Item.Tag);
                UpdateStatus();
            };
            var frame = new DsFrame(_list) { Dock = DockStyle.Fill, Margin = new Padding(0, DsDraw.Px(DsStyle.Space2), 0, DsDraw.Px(DsStyle.Space2)) };

            var bulk = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            bulk.Controls.Add(Small("&Tick shown", () => { foreach (var kv in Listed()) _off.Remove(kv.Key); }));
            bulk.Controls.Add(Small("&Untick shown", () => { foreach (var kv in Listed()) _off.Add(kv.Key); }));

            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, BackColor = DsStyle.Neutral0,
                Padding = new Padding(DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space3), DsDraw.Px(DsStyle.Space4), DsDraw.Px(DsStyle.Space4))    // as the dialog columns
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, search.Height));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(search, 0, 0);
            body.Controls.Add(frame, 0, 1);
            body.Controls.Add(bulk, 0, 2);

            _status = new FooterNote();
            _ok = DsStyle.Primary(new DsButton { Text = "E&xport...", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(DsDraw.Px(104), DsDraw.Px(32)) });
            var cancel = DsStyle.Secondary(new DsButton { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(DsDraw.Px(88), DsDraw.Px(32)) });
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, Padding = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, header.Height));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(header, 0, 0);
            root.Controls.Add(body, 0, 1);
            root.Controls.Add(DsFooter.Build(null, _status, _ok, cancel), 0, 2);
            Controls.Add(root);
            AcceptButton = _ok;
            CancelButton = cancel;
            Shown += (s, e) => _search.Focus();
            Rebuild();
        }

        private Button Small(string text, Action act)
        {
            var b = DsStyle.Secondary(new DsButton { Text = text, AutoSize = true, MinimumSize = new Size(DsDraw.Px(96), DsDraw.Px(32)), Margin = new Padding(0, 0, DsDraw.Px(DsStyle.Space2), 0) });
            b.Click += (s, e) => { act(); Rebuild(); };
            return b;
        }

        private List<KeyValuePair<string, int>> Listed()
        {
            string q = (_search.Text ?? "").Trim();
            return q.Length == 0 ? _all : _all.Where(kv => kv.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        private void Rebuild()
        {
            _rebuilding = true;
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                _list.Items.AddRange(Listed().Select(kv => new ListViewItem(new[] { kv.Key, kv.Value.ToString("N0") }) { Tag = kv.Key, Checked = !_off.Contains(kv.Key) }).ToArray());
            }
            finally
            {
                _list.EndUpdate();
                _rebuilding = false;
            }
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            var on = _all.Where(kv => !_off.Contains(kv.Key)).ToList();
            _status.Text = on.Count.ToString("N0") + " of " + _all.Count.ToString("N0") + " categories" + DsDraw.Dot + on.Sum(kv => kv.Value).ToString("N0") + " elements";
            _ok.Enabled = on.Count > 0;
        }

        /// <summary>The categories to export, or null when the user cancels.</summary>
        public static HashSet<string> Ask(List<KeyValuePair<string, int>> found)
        {
            var remembered = new List<string>();
            try { if (File.Exists(MemoryPath)) remembered.AddRange(File.ReadAllLines(MemoryPath, Encoding.UTF8).Where(l => l.Length > 0)); } catch { }
            using (var dlg = new CategoryPickerDialog(found, remembered))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(MemoryPath));
                    File.WriteAllLines(MemoryPath, dlg._off.OrderBy(c => c, StringComparer.Ordinal), new UTF8Encoding(false));
                }
                catch
                {
                    // Remembering is a convenience only; never block the export.
                }
                return new HashSet<string>(dlg._all.Select(kv => kv.Key).Where(c => !dlg._off.Contains(c)), StringComparer.Ordinal);
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(List<KeyValuePair<string, int>> found, IEnumerable<string> off) { return new CategoryPickerDialog(found, off); }
    }
}

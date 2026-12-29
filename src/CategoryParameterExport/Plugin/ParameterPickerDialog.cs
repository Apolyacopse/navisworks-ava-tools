using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Lets the user tick the (tab, parameter) pairs to export. The list comes from a scan of the
    /// current selection; the last choice is remembered per Windows user.
    /// </summary>
    internal sealed class ParameterPickerDialog : Form
    {
        private readonly List<FoundParameter> _all;
        private readonly Dictionary<ParameterKey, bool> _ticked = new Dictionary<ParameterKey, bool>();
        private readonly ListView _list;
        private readonly TextBox _search;
        private readonly FooterNote _status;
        private readonly Button _ok;
        private bool _rebuilding;
        private readonly Func<ParameterKey, int> _distinctValues;   // optional 'Values' column

        private const string DefaultMemory = "selected-parameters.txt";

        private static string MemoryPath(string fileName)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AVA Tools", "CategoryParameterExport", fileName);
        }

        private ParameterPickerDialog(List<FoundParameter> found, int itemCount, HashSet<ParameterKey> remembered,
            string headerText, string okText, Func<ParameterKey, int> distinctValues, string purpose, string info)
        {
            _distinctValues = distinctValues;
            // Same order as the category sheets: 'Element' tab first, other tabs A-Z, properties in panel order.
            _all = found
                .OrderBy(p => string.Equals(p.Key.Tab.Trim(), "Element", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p.Key.Tab, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Key.Tab, StringComparer.Ordinal)
                .ThenBy(p => p.FirstSeen)
                .ToList();
            foreach (var p in _all) _ticked[p.Key] = remembered.Contains(p.Key);

            Text = "Export Category Parameters - choose parameters";
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            DsStyle.Form(this);
            ClientSize = new Size(DsDraw.Px(760), DsDraw.Px(600));
            MinimumSize = new Size(DsDraw.Px(600), DsDraw.Px(440));

            // header band: what to do, what was found, the (i) with the rest
            var header = new DialogHeader(DsIcon.Checklist, purpose ?? "Tick the parameters to export",
                headerText ?? (_all.Count.ToString("N0") + (_all.Count == 1 ? " parameter" : " parameters") + " found on the " + itemCount.ToString("N0") +
                               (itemCount == 1 ? " selected item" : " selected items")),
                info ?? "The BOQ is produced in full either way. The ticked parameters are remembered for the next export.")
            { Dock = DockStyle.Fill };

            // search, list, bulk actions - on the white body, 16 px from the edges
            var search = new DsSearchBox("&Search", "Search tabs and parameters", "Search tabs and parameters") { Dock = DockStyle.Fill };
            _search = search.Box;
            _search.TextChanged += (s, e) => Rebuild();

            _list = new DsListView { CheckBoxes = true, AccessibleName = "Parameters: tab, parameter, items", StretchColumn = 1 };
            _list.Columns.Add("Tab", DsDraw.Px(200));
            _list.Columns.Add("Parameter", DsDraw.Px(distinctValues == null ? 340 : 260));
            _list.Columns.Add("Items", DsDraw.Px(90), HorizontalAlignment.Right);
            if (distinctValues != null) _list.Columns.Add("Values", DsDraw.Px(80), HorizontalAlignment.Right);
            _list.ItemChecked += (s, e) =>
            {
                if (_rebuilding) return;
                _ticked[(ParameterKey)e.Item.Tag] = e.Item.Checked;
                UpdateStatus();
            };
            var frame = new DsFrame(_list) { Dock = DockStyle.Fill, Margin = new Padding(0, DsDraw.Px(DsStyle.Space2), 0, DsDraw.Px(DsStyle.Space2)) };

            var tickShown = SmallButton("&Tick shown");
            tickShown.Click += (s, e) => SetShown(true);
            var untickShown = SmallButton("&Untick shown");
            untickShown.Click += (s, e) => SetShown(false);
            var elementTab = SmallButton("&Element tab");
            elementTab.Click += (s, e) =>
            {
                foreach (var p in _all)
                    if (string.Equals(p.Key.Tab.Trim(), "Element", StringComparison.OrdinalIgnoreCase)) _ticked[p.Key] = true;
                Rebuild();
            };
            var clearAll = SmallButton("&Clear all");
            clearAll.Click += (s, e) =>
            {
                foreach (var k in _ticked.Keys.ToList()) _ticked[k] = false;
                Rebuild();
            };
            new ToolTip().SetToolTip(elementTab, "Tick every parameter of the Element tab (the others stay as they are).");
            var bulk = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            bulk.Controls.AddRange(new Control[] { tickShown, untickShown, elementTab, clearAll });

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
            _ok = DsStyle.Primary(new DsButton
            {
                Text = okText ?? "E&xport ticked parameters", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(DsDraw.Px(104), DsDraw.Px(32))
            });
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

        private static Button SmallButton(string text)
        {
            return DsStyle.Secondary(new DsButton { Text = text, AutoSize = true, MinimumSize = new Size(DsDraw.Px(96), DsDraw.Px(32)), Margin = new Padding(0, 0, DsDraw.Px(DsStyle.Space2), 0) });
        }

        private IEnumerable<FoundParameter> VisibleParameters()
        {
            string q = (_search.Text ?? "").Trim();
            if (q.Length == 0) return _all;
            return _all.Where(p => p.Key.Tab.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   p.Key.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void SetShown(bool value)
        {
            foreach (var p in VisibleParameters()) _ticked[p.Key] = value;
            Rebuild();
        }

        private void Rebuild()
        {
            _rebuilding = true;
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                var items = new List<ListViewItem>();
                foreach (var p in VisibleParameters())
                {
                    var cells = _distinctValues == null
                        ? new[] { p.Key.Tab, p.Key.Name, p.Elements.ToString("N0") }
                        : new[] { p.Key.Tab, p.Key.Name, p.Elements.ToString("N0"), _distinctValues(p.Key).ToString("N0") };
                    var it = new ListViewItem(cells) { Tag = p.Key, Checked = _ticked[p.Key] };
                    items.Add(it);
                }
                _list.Items.AddRange(items.ToArray());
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
            int n = _ticked.Count(kv => kv.Value);
            _status.Text = n.ToString("N0") + " of " + _all.Count.ToString("N0") + " parameters ticked" + DsDraw.Dot +
                           _list.Items.Count.ToString("N0") + " shown";
            _ok.Enabled = n > 0;
        }

        private List<ParameterKey> Result()
        {
            return _all.Where(p => _ticked[p.Key]).Select(p => p.Key).ToList();
        }

        /// <summary>Shows the picker; returns the ticked pairs in sheet order, or null on Cancel.</summary>
        public static List<ParameterKey> Ask(List<FoundParameter> found, int itemCount)
        {
            return Ask(found, itemCount, DefaultMemory, false, null, null, null, null, null);
        }

        /// <summary>
        /// General form: <paramref name="memoryFile"/> = remembered-choice file name (per use);
        /// <paramref name="tickAllWhenNew"/> = tick everything when nothing has been remembered yet;
        /// <paramref name="headerText"/> = the header's context line (what was found); <paramref name="purpose"/> = the
        /// header's title; <paramref name="info"/> = the header's (i); <paramref name="distinctValues"/> = optional 'Values' column.
        /// </summary>
        public static List<ParameterKey> Ask(List<FoundParameter> found, int itemCount, string memoryFile, bool tickAllWhenNew,
            string headerText, string okText, Func<ParameterKey, int> distinctValues, string purpose = null, string info = null)
        {
            string path = MemoryPath(memoryFile ?? DefaultMemory);
            bool known = File.Exists(path);
            HashSet<ParameterKey> remembered = LoadRemembered(path);
            if (!known && tickAllWhenNew) remembered = new HashSet<ParameterKey>(found.Select(p => p.Key));
            using (var dlg = new ParameterPickerDialog(found, itemCount, remembered, headerText, okText, distinctValues, purpose, info))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                List<ParameterKey> chosen = dlg.Result();
                if (chosen.Count == 0) return null;

                // Remember the choice. Pairs remembered from another model that this selection does
                // not carry are kept, so switching between models does not lose a saved choice.
                var present = new HashSet<ParameterKey>(found.Select(p => p.Key));
                var keep = chosen.Concat(remembered.Where(k => !present.Contains(k))).ToList();
                SaveRemembered(path, keep);
                return chosen;
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(List<FoundParameter> found, int itemCount, HashSet<ParameterKey> remembered, Func<ParameterKey, int> distinctValues)
        {
            return new ParameterPickerDialog(found, itemCount, remembered, null, null, distinctValues, null, null);
        }

        private static HashSet<ParameterKey> LoadRemembered(string path)
        {
            var set = new HashSet<ParameterKey>();
            try
            {
                if (!File.Exists(path)) return set;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    ParameterKey k;
                    if (ParameterKey.TryParseLine(line, out k)) set.Add(k);
                }
            }
            catch
            {
                // A missing or unreadable memory file just means nothing is pre-ticked.
            }
            return set;
        }

        private static void SaveRemembered(string path, IEnumerable<ParameterKey> keys)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, keys.Select(k => k.ToLine()), new UTF8Encoding(false));
            }
            catch
            {
                // Remembering is a convenience only; never block the export.
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>What the register workbook says about the drawing it belongs to.</summary>
    public sealed class ElementRegisterInfo
    {
        public string Drawing = "";               // DXF / DWG file name
        public string SourceFile = "";
        public string PluginVersion = "";
        public string Units = "";
        public string Layers = "";
        public string Properties = "";
        /// <summary>The DXF writer's own counts, compared on the Checks sheet with live formulas over the Elements sheet.</summary>
        public int ExpectedElements, ExpectedMeshes;
        public IDictionary<string, int> ExpectedLayerCounts = new Dictionary<string, int>();
    }

    public sealed class ElementRegisterResult
    {
        public string Path;
        public int Rows, PropertyColumns, DroppedColumns, TruncatedCells;
        public bool AllPass;
    }

    /// <summary>
    /// The element register next to a DXF / DWG export: one row per drawing element with its DXF handle (AutoCAD:
    /// select by handle, or LIST), GUID, name, category, level, layer and, by choice, its Navisworks properties - the data a
    /// DXF cannot carry. Rows stream to a side file during the export (memory stays flat); the workbook is written at the
    /// end, when every property column is known. House style: Summary, Elements, Checks (live formulas).
    /// </summary>
    public sealed class ElementRegister : IDisposable
    {
        public const string SummarySheet = "Summary";
        public const string ElementSheet = "Elements";
        public const string CheckSheet = "Checks";
        private const int FirstDataRow = 4;
        private static readonly string[] FixedHeads = { "DXF Handle", "GUID", "Name", "Category", "Level", "Layer", "Meshes", "Triangles", "Geometry Note" };
        private static readonly double[] FixedWidths = { 12.71, 38.71, 36.71, 24.71, 16.71, 28.71, 9.71, 11.71, 40.71 };

        private readonly string _sidePath;
        private readonly BinaryWriter _side;
        private readonly bool _properties;
        private readonly Dictionary<string, int> _columns = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> _columnNames = new List<string>();
        private int _rows;
        private long _meshSum;
        private bool _closed;

        /// <param name="sidePath">Temporary file for the rows (deleted at the end).</param>
        /// <param name="properties">Write the element's property tabs (as received) as columns "Tab > Property".</param>
        public ElementRegister(string sidePath, bool properties)
        {
            _sidePath = sidePath;
            _properties = properties;
            _side = new BinaryWriter(new FileStream(sidePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20), new UTF8Encoding(false));
        }

        public int Rows { get { return _rows; } }

        /// <summary>One element as written to the drawing (call from <see cref="DxfWriter.Written"/>).</summary>
        public void Add(IfcElementInput e, string handle, string layer, int meshes, int triangles)
        {
            _rows++;
            string note = "";
            foreach (var set in e.PropertySets)
                if (set.Key == "AVA Export") note = string.Join("; ", set.Value.Select(p => p.Value));
            _side.Write(handle ?? "");
            _side.Write(e.SourceGuid == Guid.Empty ? "" : e.SourceGuid.ToString("D"));
            _side.Write(e.Name ?? "");
            _side.Write(e.Category ?? "");
            _side.Write(e.Storey ?? "");
            _side.Write(layer ?? "");
            _side.Write(meshes);
            _side.Write(triangles);
            _side.Write(note);
            var cells = new List<KeyValuePair<int, string>>();
            if (_properties)
            {
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var set in e.PropertySets)
                {
                    if (set.Key == "AVA Export") continue;
                    foreach (var p in set.Value)
                    {
                        // a property name repeated on one element (composite objects) gets its own column: "(2)", "(3)"...
                        string key = set.Key + " > " + p.Key;
                        int n;
                        n = seen.TryGetValue(key, out n) ? n + 1 : 1;
                        seen[key] = n;
                        if (n > 1) key += " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                        int col;
                        if (!_columns.TryGetValue(key, out col)) { col = _columnNames.Count; _columns[key] = col; _columnNames.Add(key); }
                        cells.Add(new KeyValuePair<int, string>(col, p.Value ?? ""));
                    }
                }
            }
            _side.Write(cells.Count);
            foreach (var c in cells) { _side.Write(c.Key); _side.Write(c.Value); }
        }

        public ElementRegisterResult Build(string path, ElementRegisterInfo info, Action<string, double> progress, Func<bool> canceled)
        {
            progress = progress ?? ((s, d) => { });
            canceled = canceled ?? (() => false);
            _side.Dispose();
            _closed = true;
            int maxProps = XlsxWriter.MaxCols - FixedHeads.Length;
            int propCols = Math.Min(_columnNames.Count, maxProps);
            var result = new ElementRegisterResult { Path = path, PropertyColumns = propCols, DroppedColumns = _columnNames.Count - propCols };
            int capacity = XlsxWriter.MaxRows - FirstDataRow + 1;
            if (_rows > capacity)
                throw new InvalidOperationException("The drawing has " + _rows.ToString("N0", CultureInfo.InvariantCulture) +
                                                    " elements - more than one Excel sheet holds. Export a selection instead.");
            result.Rows = _rows;

            string tmp = path + ".partial";
            try
            {
                using (var x = new XlsxWriter(tmp))
                {
                    x.Title = "DXF Element Register";
                    var st = new Styles(x);
                    var layerRows = WriteElements(x, st, propCols, progress, canceled);
                    result.AllPass = WriteChecks(x, st, info, propCols, result.DroppedColumns, layerRows);
                    WriteSummary(x, st, info, result);
                    progress("Saving the element register", 0.99);
                    x.Close();
                    result.TruncatedCells = x.TruncatedCells;
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                try { File.Delete(_sidePath); } catch { }
            }
            return result;
        }

        public void Dispose()
        {
            if (!_closed) { try { _side.Dispose(); } catch { } }
            try { if (File.Exists(_sidePath)) File.Delete(_sidePath); } catch { }
        }

        private sealed class Styles
        {
            public readonly int Title, Sub, Link, LinkCell, Label, Value, ValueWrap, Head;
            public readonly int[] Left = new int[2], LeftWrap = new int[2], Center = new int[2], Count = new int[2];
            public readonly int Pass, Fail, Review;

            public Styles(XlsxWriter x)
            {
                Title = x.RegisterStyle(new CellStyle { FontSize = 14, Bold = true, FontColor = WorkbookBuilder.Red });
                Sub = x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.Muted });
                Link = x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true });
                LinkCell = x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true, BorderColor = WorkbookBuilder.Grid, VCenter = true });
                Label = x.RegisterStyle(new CellStyle { Bold = true, FontColor = WorkbookBuilder.Muted, VCenter = true });
                Value = x.RegisterStyle(new CellStyle { VCenter = true, Align = HAlign.Left });
                ValueWrap = x.RegisterStyle(new CellStyle { VCenter = true, Wrap = true, Align = HAlign.Left });
                Head = x.RegisterStyle(new CellStyle
                {
                    FontSize = 11, Bold = true, FontColor = WorkbookBuilder.White, FillColor = WorkbookBuilder.Red,
                    BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, Wrap = true
                });
                for (int z = 0; z < 2; z++)
                {
                    string fill = z == 1 ? WorkbookBuilder.Zebra : null;
                    Left[z] = x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, FillColor = fill });
                    LeftWrap[z] = x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, Wrap = true, FillColor = fill });
                    Center[z] = x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, FillColor = fill });
                    Count[z] = x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Right, VCenter = true, FillColor = fill, NumberFormat = "#,##0" });
                }
                Pass = x.RegisterDxfFill(WorkbookBuilder.StatusPass);
                Fail = x.RegisterDxfFill(WorkbookBuilder.StatusFail);
                Review = x.RegisterDxfFill(WorkbookBuilder.StatusReview);
            }

            public void Tints(SheetWriter w, string sqref)
            {
                w.AddStatusTint(sqref, "PASS", Pass);
                w.AddStatusTint(sqref, "FAIL", Fail);
                w.AddStatusTint(sqref, "REVIEW", Review);
            }
        }

        /// <summary>The Elements sheet, streamed from the side file. Returns layer -> rows written.</summary>
        private Dictionary<string, int> WriteElements(XlsxWriter x, Styles st, int propCols, Action<string, double> progress, Func<bool> canceled)
        {
            var w = x.AddSheet(ElementSheet, 1);
            int cols = FixedHeads.Length + propCols;
            w.ColumnWidths = FixedWidths.Concat(Enumerable.Repeat(22.71, propCols)).ToArray();
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.SetAutoFilter(3, 1, 3 + Math.Max(1, _rows), cols);
            w.BeginRow(1, 18);
            w.Text(1, "Element Register", st.Title);
            w.Text(2, "One row per drawing element. AutoCAD: the DXF handle selects the element (e.g. (handent \"1A3\") or SELECT by handle tools).", st.Sub);
            w.Link(4, SummarySheet, "A1", "<- Summary", st.Link);
            w.BeginRow(3, 30);
            for (int c = 0; c < FixedHeads.Length; c++) w.Text(c + 1, FixedHeads[c], st.Head);
            for (int c = 0; c < propCols; c++) w.Text(FixedHeads.Length + c + 1, _columnNames[c], st.Head);

            var layers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var values = new string[propCols];
            using (var r = new BinaryReader(new FileStream(_sidePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20), new UTF8Encoding(false)))
            {
                for (int i = 0; i < _rows; i++)
                {
                    if ((i & 4095) == 0)
                    {
                        if (canceled()) throw new ExportCanceledException();
                        progress("Writing the element register: row " + i.ToString("N0", CultureInfo.InvariantCulture) + " of " + _rows.ToString("N0", CultureInfo.InvariantCulture),
                                 (double)i / Math.Max(1, _rows));
                    }
                    int z = i & 1;
                    string handle = r.ReadString(), guid = r.ReadString(), name = r.ReadString(), cat = r.ReadString(), level = r.ReadString(), layer = r.ReadString();
                    int meshes = r.ReadInt32(), tris = r.ReadInt32();
                    _meshSum += meshes;
                    string note = r.ReadString();
                    Array.Clear(values, 0, values.Length);
                    int n = r.ReadInt32();
                    for (int k = 0; k < n; k++)
                    {
                        int col = r.ReadInt32();
                        string v = r.ReadString();
                        if (col < propCols) values[col] = v;
                    }
                    int count;
                    layers[layer] = layers.TryGetValue(layer, out count) ? count + 1 : 1;
                    w.BeginRow(FirstDataRow + i, null);
                    w.Text(1, handle, st.Center[z]);
                    w.Text(2, guid, st.Center[z]);
                    w.Text(3, name, st.Left[z]);
                    w.Text(4, cat, st.Left[z]);
                    w.Text(5, level, st.Left[z]);
                    w.Text(6, layer, st.Left[z]);
                    w.Number(7, meshes, st.Count[z]);
                    w.Number(8, tris, st.Count[z]);
                    w.Text(9, note, st.Left[z]);
                    for (int c = 0; c < propCols; c++) if (values[c] != null) w.Text(FixedHeads.Length + c + 1, values[c], st.Left[z]);
                }
            }
            w.Close();
            return layers;
        }

        private bool WriteChecks(XlsxWriter x, Styles st, ElementRegisterInfo info, int propCols, int dropped, Dictionary<string, int> layerRows)
        {
            var w = x.AddSheet(CheckSheet, 2);
            w.ColumnWidths = new[] { 55.71, 16.71, 16.71, 12.71 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.Landscape = false;
            w.BeginRow(1, 18);
            w.Text(1, "Element Register Checks", st.Title);
            w.Link(6, SummarySheet, "A1", "<- Summary", st.Link);
            w.BeginRow(3, 30);
            string[] h = { "Check", "Expected (from the DXF writer)", "Actual (live formula)", "Result" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], st.Head);

            string q = "'" + ElementSheet + "'!";
            string last = XlsxWriter.MaxRows.ToString(CultureInfo.InvariantCulture);
            int row = FirstDataRow, z = 0;
            bool all = true;
            Action<string, double, string, double, bool> check = (text, expected, formula, actual, review) =>
            {
                bool ok = Math.Abs(expected - actual) < 0.5;
                if (!ok && !review) all = false;
                w.BeginRow(row, null);
                w.Text(1, text, st.LeftWrap[z]);
                w.Number(2, expected, st.Count[z]);
                if (formula == null) w.Number(3, actual, st.Count[z]); else w.FormulaNumber(3, formula, actual, st.Count[z]);
                w.FormulaText(4, "IF(ABS(B" + row + "-C" + row + ")<0.5,\"PASS\",\"" + (review ? "REVIEW" : "FAIL") + "\")", ok ? "PASS" : review ? "REVIEW" : "FAIL", st.Center[z]);
                row++; z ^= 1;
            };
            check("Every element in the drawing is a row on the '" + ElementSheet + "' sheet (count of DXF handles)", info.ExpectedElements,
                  "COUNTA(" + q + "A" + FirstDataRow + ":A" + last + ")", _rows, false);
            check("Meshes: sum of the 'Meshes' column = polyface meshes in the drawing", info.ExpectedMeshes,
                  "SUM(" + q + "G" + FirstDataRow + ":G" + last + ")", _meshSum, false);
            check("Property columns left out (Excel's 16,384-column limit)", 0, null, dropped, true);
            row++;

            w.BeginRow(row++, 30);
            string[] h2 = { "Elements per layer", "In the drawing", "Rows on the sheet", "Match" };
            for (int i = 0; i < h2.Length; i++) w.Text(i + 1, h2[i], st.Head);
            z = 0;
            foreach (var kv in info.ExpectedLayerCounts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                int actual;
                layerRows.TryGetValue(kv.Key, out actual);
                // COUNTIF treats * ? ~ as wildcards: escape them so the layer name matches literally
                string crit = kv.Key.Replace("~", "~~").Replace("*", "~*").Replace("?", "~?").Replace("\"", "\"\"");
                check(kv.Key, kv.Value, "COUNTIF(" + q + "F" + FirstDataRow + ":F" + last + ",\"" + crit + "\")", actual, false);
            }
            st.Tints(w, "D" + FirstDataRow + ":D" + Math.Max(FirstDataRow, row));
            w.Close();
            return all;
        }

        private void WriteSummary(XlsxWriter x, Styles st, ElementRegisterInfo info, ElementRegisterResult result)
        {
            var w = x.AddSheet(SummarySheet, 0);
            w.ColumnWidths = new[] { 34.71, 70.71, 12.71 };
            w.Landscape = false;
            int row = 1;
            w.BeginRow(row++, 18);
            w.Text(1, "DXF / DWG Element Register", st.Title);
            row++;
            Action<string, string> kv = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, st.Label); w.Text(2, v, st.ValueWrap); };
            kv("Drawing", info.Drawing);
            kv("Source", "AVA Tools Navisworks plugin v" + info.PluginVersion + ", Export to DWG / DXF");
            kv("Source file", string.IsNullOrEmpty(info.SourceFile) ? "Not stated" : info.SourceFile);
            kv("Exported (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            kv("Drawing units", info.Units);
            kv("Layers", info.Layers);
            kv("Properties", info.Properties + (result.PropertyColumns > 0 ? " - " + result.PropertyColumns.ToString("N0", CultureInfo.InvariantCulture) + " column(s) 'Tab > Property'" : ""));
            w.BeginRow(row++, null); w.Text(1, "Elements", st.Label); w.Number(2, result.Rows, st.Value);
            w.BeginRow(row, null);
            w.Text(1, "Checks - overall result", st.Label);
            string rng = "'" + CheckSheet + "'!D:D";
            w.FormulaText(2, "IF(COUNTIF(" + rng + ",\"FAIL\")>0,\"FAIL\",IF(COUNTIF(" + rng + ",\"REVIEW\")>0,\"REVIEW\",\"PASS\"))",
                          result.AllPass ? (result.DroppedColumns > 0 ? "REVIEW" : "PASS") : "FAIL", st.Value);
            st.Tints(w, "B" + row);
            row += 2;
            w.BeginRow(row++, 24);
            string[] h = { "Sheet", "Contents", "Rows" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], st.Head);
            w.BeginRow(row++, null); w.Link(1, ElementSheet, "A1", ElementSheet, st.LinkCell);
            w.Text(2, "One row per drawing element: DXF handle, GUID, name, category, level, layer, meshes, triangles, geometry note" +
                      (result.PropertyColumns > 0 ? ", properties" : ""), st.LeftWrap[0]);
            w.Number(3, result.Rows, st.Count[0]);
            w.BeginRow(row++, null); w.Link(1, CheckSheet, "A1", CheckSheet, st.LinkCell);
            w.Text(2, "Row, mesh and per-layer counts against the drawing (PASS / FAIL / REVIEW formulas)", st.LeftWrap[0]);
            w.Text(3, "", st.Count[0]);
            row++;
            w.BeginRow(row++, null);
            w.Text(1, "Notes", st.Label);
            w.Text(2, "Values are the Navisworks Properties-panel text, unchanged. Elements that were split into several meshes (over 32,767 vertices " +
                      "or faces) have one row; the handle is the first mesh's, and every mesh carries the same GUID in its AVA_TOOLS XDATA.", st.ValueWrap);
            w.Close();
        }
    }
}

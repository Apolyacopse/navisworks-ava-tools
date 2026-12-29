using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// The optional sheets of both layouts: Type Catalogue with pictures, Value Counts, Data Quality - and their lines on
    /// Checks, Summary and Method. With every option off nothing here writes anything.
    /// </summary>
    public sealed partial class WorkbookBuilder
    {
        public const string CatalogueSheet = "Type Catalogue";
        public const string CountsSheet = "Value Counts";
        public const string QualitySheet = "Data Quality";

        private const int QualityRows = 10000;       // findings listed
        private const int QualityIds = 20;           // elements named per finding
        private const int PicW = 200, PicH = 150, PicPad = 4;

        private sealed class RegisterLine { public string Sheet, Contents, Order; public double Rows; }

        private sealed class Extras
        {
            public readonly List<RegisterLine> Register = new List<RegisterLine>();
            public bool Fail;
            // Type Catalogue
            public int Types, Pictures, CatalogueElements, RowsWritten, CatalogueLast;
            // Value Counts
            public bool Counts, CountsCut;
            public int CountRows, CountParameters;
            public long Counted, CountedInRows;
            // Data Quality
            public bool Quality;
            public int Findings, Listed;
            public List<KeyValuePair<string, int>> ByRule = new List<KeyValuePair<string, int>>();
            public List<string> NotChecked = new List<string>();
        }

        private static Dictionary<int, int> RowMap(CategoryTable t)
        {
            var m = new Dictionary<int, int>(t.Rows.Count);
            int c = t.Columns.Count - 1;                 // Source Row # is the last column of every data sheet
            for (int i = 0; i < t.Rows.Count; i++) m[(int)(double)t.Rows[i][c]] = 5 + i;
            return m;
        }

        private Extras WriteExtras(ExportInput input, List<CatStat> stats, ref int tab, ExportResult result)
        {
            var x = new Extras { RowsWritten = result.RowsWritten };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (input.Catalogue != null)
            {
                _progress("Writing the Type Catalogue", 0.85);
                WriteCatalogue(input, stats, tab++, x);
                input.Timings.Add(new KeyValuePair<string, double>("Type Catalogue sheet", sw.Elapsed.TotalSeconds));
            }
            if (_canceled()) throw new ExportCanceledException();
            if (input.ValueCounts)
            {
                sw.Restart();
                _progress("Counting values", 0.87);
                WriteValueCounts(input, tab++, x);
                input.Timings.Add(new KeyValuePair<string, double>("Value Counts sheet", sw.Elapsed.TotalSeconds));
            }
            if (_canceled()) throw new ExportCanceledException();
            if (input.DataQuality)
            {
                sw.Restart();
                _progress("Checking the data quality", 0.89);
                WriteQuality(input, tab++, x);
                input.Timings.Add(new KeyValuePair<string, double>("Data Quality sheet", sw.Elapsed.TotalSeconds));
            }
            x.Fail = (input.Catalogue != null && x.CatalogueElements != x.RowsWritten) || x.CountedInRows != x.Counted;
            result.Types = x.Types; result.Pictures = x.Pictures; result.ValueCountRows = x.CountRows; result.QualityFindings = x.Findings;
            return x;
        }

        private static string N(double v) { return v.ToString("N0", CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ Type Catalogue
        private void WriteCatalogue(ExportInput input, List<CatStat> stats, int tabOrder, Extras x)
        {
            var list = input.Catalogue;
            var byRow = new Dictionary<int, KeyValuePair<string, int>>();
            foreach (var s in stats)
                if (s.RowOf != null) foreach (var kv in s.RowOf) byRow[kv.Key] = new KeyValuePair<string, int>(s.Sheet, kv.Value);
            var id = input.Elements.ToDictionary(e => e.SourceRow, e => e);

            var w = _x.AddSheet(CatalogueSheet, tabOrder);
            w.ColumnWidths = new[] { 31.0, BoqWidth("Category", list.Select(t => t.Category)), BoqWidth("Family", list.Select(t => t.Family)), BoqWidth("Type", list.Select(t => t.Type)),
                                     10.71, 11.71, 11.71, 11.71, 14.71, 14.71, 34.71, 14.0 };
            w.FrozenRows = 3;
            w.FrozenColumns = 1;
            w.SetPrintTitles(3, 3);
            w.IgnoreNumbersStoredAsText = true;
            x.CatalogueLast = 3 + list.Count;
            w.SetAutoFilter(3, 1, x.CatalogueLast, 11);
            w.BeginRow(1, 18);
            w.Text(1, "Type Catalogue", sTitle);
            w.Link(12, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, "One line per Category + Family + Type with a 3D picture of one of its elements, drawn from the model geometry in the colours shown in Navisworks. " +
                      "Filter as you like; do not sort: pictures stay in their row.", sSub);
            w.BeginRow(3, 30);
            string[] h = { "Picture", "Category", "Family", "Type", "Elements", "Size X (m)", "Size Y (m)", "Size Z (m)", "Pictured element Id", "First row", "Note" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            int row = 4;
            foreach (var t in list)
            {
                int z = row & 1;
                w.BeginRow(row, (PicH + 2 * PicPad) * 0.75);
                w.Text(1, t.Png == null ? "No picture" : "", sDataCenter[0]);      // white, like the picture
                w.Text(2, t.Category, sBoqText[z]);
                w.Text(3, t.Family, sBoqText[z]);
                w.Text(4, t.Type, sBoqText[z]);
                w.Number(5, t.Rows.Count, sNum[z, 0]);
                for (int i = 0; i < 3; i++)
                    if (t.BoxSize == null) w.Text(6 + i, "", sNum[z, 1]); else w.Number(6 + i, Math.Round(t.BoxSize[i], 3), sNum[z, 1]);
                ElementRecord e;
                PropValue v = t.PicturedRow > 0 && id.TryGetValue(t.PicturedRow, out e) ? e.Find("Id", _o.PrimaryTab, true) : null;
                w.Text(9, v == null ? "" : v.Text, sDataCenter[z]);
                // the first row of the type on its data sheet
                KeyValuePair<string, int> first = default(KeyValuePair<string, int>);
                foreach (int r in t.Rows)
                {
                    KeyValuePair<string, int> at;
                    if (byRow.TryGetValue(r, out at) && (first.Key == null || at.Value < first.Value)) first = at;
                }
                if (first.Key == null) w.Text(10, "", sDataCenter[z]);
                else w.Link(10, first.Key, "A" + first.Value, "row " + first.Value, sLinkCenter);
                w.Text(11, t.Note, sBoqText[z]);
                if (t.Png != null)
                {
                    w.Picture(row, 1, t.Png, PicW, PicH, PicPad, (t.Category + " - " + t.Family + " - " + t.Type).Trim(' ', '-'));
                    x.Pictures++;
                }
                x.CatalogueElements += t.Rows.Count;
                row++;
            }
            w.Close();
            x.Types = list.Count;
            x.Register.Add(new RegisterLine
            {
                Sheet = CatalogueSheet, Rows = list.Count, Order = "Category, Family, Type (numbers in order)",
                Contents = "A 3D picture of every type (" + N(x.Pictures) + " of " + N(list.Count) + " types), with its elements, size and a link to its first row"
            });
        }

        // ------------------------------------------------------------------ Value Counts
        private void WriteValueCounts(ExportInput input, int tabOrder, Extras x)
        {
            bool cut;
            var list = ValueCounter.Count(input.Elements, _o, out cut);
            x.Counts = true; x.CountsCut = cut; x.CountRows = list.Count;
            var w = _x.AddSheet(CountsSheet, tabOrder);
            w.ColumnWidths = new[] { 26.71, 22.71, 36.71, 45.0, 11.71, 13.71, 12.71, 14.0 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.IgnoreNumbersStoredAsText = true;
            w.SetAutoFilter(3, 1, 3 + list.Count, 7);
            w.BeginRow(1, 18);
            w.Text(1, "Value Counts", sTitle);
            w.Link(9, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, "How many elements of a category have each value - for parameters with up to " + ValueCounter.MaxValues + " different values, at least one of them repeated. " +
                      "Finds misspelled and missing values. Counted by the plugin, letter case included." + (cut ? " List stopped at " + N(ValueCounter.MaxRows) + " rows." : ""), sSub);
            w.BeginRow(3, 30);
            string[] h = { "Category", "Tab", "Parameter", "Value", "Elements", "Elements with a value", "Share of the category" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            int row = 4;
            string block = null;
            foreach (var c in list)
            {
                if ((row & 4095) == 0 && _canceled()) throw new ExportCanceledException();
                string b = c.Category + "\u0001" + c.Tab + "\u0001" + c.Name;
                if (!string.Equals(b, block, StringComparison.Ordinal)) { block = b; x.CountParameters++; x.Counted += c.WithValue; }
                int z = row & 1;
                w.BeginRow(row, null);
                w.Text(1, c.Category, sDataLeft[z, 0]);
                w.Text(2, c.Tab, sDataLeft[z, 0]);
                w.Text(3, c.Name, sDataLeft[z, 0]);
                w.Text(4, c.Value, sDataLeft[z, 0]);
                w.Number(5, c.Elements, sNum[z, 0]);
                x.CountedInRows += c.Elements;
                w.Number(6, c.WithValue, sNum[z, 0]);
                w.FormulaNumber(7, "E" + row + "/" + c.InCategory.ToString(CultureInfo.InvariantCulture), (double)c.Elements / c.InCategory, sPct[z]);
                row++;
            }
            w.Close();
            x.Register.Add(new RegisterLine
            {
                Sheet = CountsSheet, Rows = list.Count, Order = "Category, tab, parameter; most frequent value first",
                Contents = "Elements per value for " + N(x.CountParameters) + " parameters with up to " + ValueCounter.MaxValues + " different values"
            });
        }

        // ------------------------------------------------------------------ Data Quality
        private void WriteQuality(ExportInput input, int tabOrder, Extras x)
        {
            var list = QualityRules.Find(input.Elements, _o, x.NotChecked);
            x.Quality = true; x.Findings = list.Count; x.Listed = Math.Min(QualityRows, list.Count);
            foreach (var r in QualityRules.Order) x.ByRule.Add(new KeyValuePair<string, int>(r, list.Count(f => f.Rule == r)));
            var w = _x.AddSheet(QualitySheet, tabOrder);
            w.ColumnWidths = new[] { 32.71, 24.71, 26.71, 30.71, 32.71, 10.71, 40.71, 40.71, 14.0 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.IgnoreNumbersStoredAsText = true;
            w.SetAutoFilter(3, 1, 3 + x.Listed, 8);
            w.BeginRow(1, 18);
            w.Text(1, "Data Quality", sTitle);
            w.Link(10, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, "Findings about the model, to look at before the quantities are used. Nothing was removed: every element stays in the export and the BOQ." +
                      (x.Listed < x.Findings ? " First " + N(x.Listed) + " of " + N(x.Findings) + " findings." : ""), sSub);
            w.BeginRow(3, 30);
            string[] h = { "Finding", "Category", "Family", "Type", "Value", "Elements", "Element Ids (first " + QualityIds + ")", "Source Row # (first " + QualityIds + ")" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            int row = 4;
            foreach (var f in list.Take(QualityRows))
            {
                int z = row & 1;
                w.BeginRow(row, null);
                w.Text(1, f.Rule, sDataLeft[z, 0]);
                w.Text(2, f.Category, sDataLeft[z, 0]);
                w.Text(3, f.Family, sDataLeft[z, 0]);
                w.Text(4, f.Type, sDataLeft[z, 0]);
                w.Text(5, f.Value, sDataLeft[z, 0]);
                w.Number(6, f.Elements.Count, sNum[z, 0]);
                string more = f.Elements.Count > QualityIds ? ", ..." : "";
                w.Text(7, string.Join(", ", f.Elements.Take(QualityIds).Select(e => e.Find("Id", _o.PrimaryTab, true)).Where(p => p != null).Select(p => p.Text)) + more, sDataLeft[z, 0]);
                w.Text(8, string.Join(", ", f.Elements.Take(QualityIds).Select(e => e.SourceRow.ToString(CultureInfo.InvariantCulture))) + more, sDataLeft[z, 0]);
                row++;
            }
            w.Close();
            x.Register.Add(new RegisterLine
            {
                Sheet = QualitySheet, Rows = x.Listed, Order = "Finding, then category, family, type",
                Contents = "Possible duplicates, repeated marks, missing or zero quantities, elements without a type or category, demolished elements"
            });
        }

        // ------------------------------------------------------------------ their lines on Checks and Method
        private int WriteExtraChecks(SheetWriter w, int row, Extras x)
        {
            if (x.Register.Count == 0) return row;
            w.BeginRow(row++, 30);
            string[] h = { "Extra sheets", "Counted", "Expected", "Result" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            Action<string, string, double> info = (label, formula, v) =>
            {
                w.BeginRow(row++, null);
                w.Text(1, label, sDataLeft[0, 0]);
                if (formula == null) w.Number(2, v, sDataCenter[0]); else w.FormulaNumber(2, formula, v, sDataCenter[0]);
                w.Text(3, "", sDataCenter[0]);
                w.Text(4, "INFO", sDataCenter[0]);
            };
            Action<string, string, double, double> check = (label, formula, v, expected) =>
            {
                w.BeginRow(row, null);
                w.Text(1, label, sDataLeft[0, 0]);
                w.FormulaNumber(2, formula, v, sDataCenter[0]);
                w.Number(3, expected, sDataCenter[0]);
                w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", v == expected ? "PASS" : "FAIL", sDataCenter[0]);
                row++;
            };
            if (x.CatalogueLast > 0)
            {
                check(CatalogueSheet + ": elements of all types = rows written", "SUM('" + CatalogueSheet + "'!E4:E" + Math.Max(4, x.CatalogueLast) + ")", x.CatalogueElements, x.RowsWritten);
                info(CatalogueSheet + ": types without a picture (see the Note column)", null, x.Types - x.Pictures);
            }
            if (x.Counts)
                check(CountsSheet + ": elements of all values = elements with a value, over the listed parameters",
                      "SUM('" + CountsSheet + "'!E4:E" + Math.Max(4, 3 + x.CountRows) + ")", x.CountedInRows, x.Counted);
            if (x.Quality)
                foreach (var kv in x.ByRule)
                {
                    bool not = x.NotChecked.Contains(kv.Key);
                    info(QualitySheet + ": " + kv.Key + (not ? " - not checked: no exported element carries the data" : ""), null, kv.Value);
                }
            return row + 1;
        }

        private void WriteExtraMethod(ExportInput input, Extras x, string number, Action<string> head, Action<string> para)
        {
            if (x.Register.Count == 0 && !input.Position) return;
            head(number + ". Extra sheets and columns");
            if (input.Position)
                para("'" + ElementPosition.Tab + "' tab: centre, size and lowest level of each element's Navisworks bounding box (ModelItem.BoundingBox) in metres, in the " +
                     "coordinates of the Navisworks model (calculated). The box is parallel to the X / Y / Z axes: for a turned element it is larger than the element.");
            if (x.CatalogueLast > 0)
                para(CatalogueSheet + ": every Category + Family + Type of the export. The picture is drawn by the plugin from the triangles Navisworks holds for one element of " +
                     "the type, with the parts below it, in the colours shown in Navisworks when the export ran: seen from the south-east and above, on white, dark lines at " +
                     "outline and sharp edges, scaled to fill the frame (pictures are not to one scale - use the size columns). The Navisworks view and model are not changed. An " +
                     "element more than " + MeshRenderer.LongRatio + " times longer than thick is pictured by its first piece; the Note says so. At most " + N(TypeCatalogue.MaxPictures) +
                     " pictures. Size: the pictured element's Navisworks box in metres (calculated). " + (input.PictureNote ?? ""));
            if (x.Counts)
                para(CountsSheet + ": exported parameters with at most " + ValueCounter.MaxValues + " different values in the category and at least one value on more than one element. " +
                     "Counted by the plugin while writing (fixed numbers: Excel's COUNTIF ignores letter case and reads * and ? as wildcards)." +
                     (x.CountsCut ? " The list stopped at " + N(ValueCounter.MaxRows) + " rows." : ""));
            if (x.Quality)
            {
                para(QualitySheet + ": findings about the model, not errors of the export. Rules:");
                foreach (var r in QualityRules.Order)
                    para("    " + r + ": " + QualityRules.Meaning(r) + "." + (x.NotChecked.Contains(r) ? " NOT CHECKED in this run: no exported element carries the data." : ""));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    public sealed class ExportResult
    {
        public string Path;
        public int Categories;
        public int RowsWritten;
        public int BoqRows;
        public int UnitChecksCompared;
        public int UnitCheckMismatches;
        public int TruncatedCells;
        public int IndexRows;            // Parameter Index rows (parameter columns over all category sheets)
        public int ColumnsCut;           // columns left out at Excel's column limit (0 normally)

        /// <summary>Set when the target could not be replaced and the workbook was saved as <see cref="Path"/> instead.</summary>
        public string SavedUnderNewName;

        /// <summary>Overall Checks result: PASS, REVIEW or FAIL.</summary>
        public string Overall = "";
        public int Pictures, Types, ValueCountRows, QualityFindings;
    }

    /// <summary>Thrown when the user cancels from the progress bar.</summary>
    public sealed class ExportCanceledException : Exception
    {
        public ExportCanceledException() : base("Export canceled by the user.") { }
    }

    /// <summary>Builds the consolidated workbook in the house Excel style.</summary>
    public sealed partial class WorkbookBuilder
    {
        // House palette (Design Sync house_style.py port).
        internal const string Red = "FFC70D19";
        internal const string White = "FFFFFFFF";
        internal const string Ink = "FF202020";
        internal const string Muted = "FF595959";
        internal const string LinkBlue = "FF0563C1";
        internal const string Grid = "FFD0D0D0";
        internal const string Zebra = "FFFAFAFA";
        private const string TintA = "FFFCEEE9";
        private const string TintB = "FFF4F6F8";
        internal const string StatusPass = "FFE6F4EA";    // house Low / Comply / Pass tint
        internal const string StatusFail = "FFFBE4E4";    // house High / Non-comply / Fail tint
        internal const string StatusReview = "FFFFF3CD";  // house Medium / Estimated tint

        public const string SummarySheet = "Summary";
        public const string BoqSheet = "BOQ";
        public const string CheckSheet = "Checks";
        public const string MethodSheet = "Method & Assumptions";
        public const string IndexSheet = "Parameter Index";
        public const string AllSheet = "All Elements";

        private readonly ExportOptions _o;
        private readonly Action<string, double> _progress;
        private readonly Func<bool> _canceled;

        private XlsxWriter _x;
        private int sTitle, sSub, sLink, sLinkCell, sLabel, sValue, sValueWrap, sHead;
        private int sMethodText, sMethodHead;
        private int dxPass, dxFail, dxReview;
        private readonly int[] sHeadRed = new int[2];            // [groupStart]
        private readonly int[,] sGroup = new int[3, 2];         // [tint+1, groupStart]
        private readonly int[,,] sData = new int[2, 2, 2];      // [zebra, groupStart, numeric]
        private readonly int[,] sDataLeft = new int[2, 1];      // [zebra]
        private readonly int[] sBoqText = new int[2];            // [zebra]: one-sheet BOQ text, indented like the category sheets
        private readonly int[] sDataCenter = new int[2];
        private readonly int[,,] sCell = new int[2, 2, 2];      // category data: [right-aligned, groupStart, "0.000"]; zebra and grid by conditional formatting
        private readonly int[] sPct = new int[2];
        private int sValueNum, sLinkCenter, dxZebra, dxGrid;
        private readonly int[,] sNum = new int[2, 3];             // [zebra, "#,##0" | "#,##0.000" | "#,##0.00"], right-aligned
        private int sSubText, sTotText, sSubCenter, sTotCenter;
        private readonly int[] sSubNum = new int[3], sTotNum = new int[3];
        private static readonly string[] NumFormats = { "#,##0", "#,##0.000;-#,##0.000;\"-\"", "#,##0.00" };   // quantities: a zero sum shows "-"

        public WorkbookBuilder(ExportOptions options, Action<string, double> progress, Func<bool> canceled)
        {
            _o = options ?? new ExportOptions();
            _progress = progress ?? ((s, d) => { });
            _canceled = canceled ?? (() => false);
        }

        public ExportResult Build(ExportInput input, string path)
        {
            foreach (var e in input.Elements) CategoryResolver.Resolve(e, _o);
            LeaveOutExcluded(input);
            if (input.Layout == ExportLayout.SingleSheet) return BuildAndMove(input, path, (tmp, r) => BuildSingleInto(tmp, input, r));

            var byCat = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            foreach (var e in input.Elements)
            {
                List<ElementRecord> l;
                if (!byCat.TryGetValue(e.Category, out l)) { l = new List<ElementRecord>(); byCat[e.Category] = l; }
                l.Add(e);
            }
            var cats = byCat.Keys.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ThenBy(c => c, StringComparer.Ordinal).ToList();
            var sheetNames = AssignSheetNames(cats);

            var stats = new List<CatStat>();
            return BuildAndMove(input, path, (tmp, result) =>
            {
                result.Categories = cats.Count;
                BuildInto(tmp, input, cats, byCat, sheetNames, stats, result);
            });
        }

        /// <summary>
        /// Elements of <see cref="ExportOptions.ExcludedCategories"/> (Revit 'Center Line' / 'Center line': the line geometry
        /// of a pipe, duct, fitting or conduit that is exported anyway) are taken out before any sheet is built and counted
        /// per category in <see cref="ExportInput.LeftOut"/> - Summary, Checks and Method show them.
        /// </summary>
        private void LeaveOutExcluded(ExportInput input)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var keep = new List<ElementRecord>(input.Elements.Count);
            foreach (var e in input.Elements)
            {
                if (!_o.IsExcludedCategory(e.Category)) { keep.Add(e); continue; }
                int n;
                counts.TryGetValue(e.Category, out n);
                counts[e.Category] = n + 1;
            }
            if (counts.Count == 0) return;
            input.Elements.Clear();
            input.Elements.AddRange(keep);
            input.LeftOut.AddRange(counts.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ThenBy(kv => kv.Key, StringComparer.Ordinal));
        }

        private string LeftOutText(ExportInput input)
        {
            return "Never exported: category " + ExcludedText() + " - Revit centre-line items that repeat a pipe, duct, fitting or conduit exported " +
                   "anyway (same IfcGUID, or same system, size and length). Left out in this run: " +
                   (input.LeftOut.Count == 0 ? "none" : string.Join("; ", input.LeftOut.Select(kv => "'" + kv.Key + "' " + kv.Value.ToString("N0", CultureInfo.InvariantCulture)))) +
                   " (counted on the Checks sheet).";
        }

        private string OwnTabsText()
        {
            return "the '" + _o.PrimaryTab + "' tab, then " + string.Join(", ", _o.OwnTypeTabs.Select(t => "'" + t + "'")) +
                   " (the element's own type) - never a tab of a referenced object (Reference Level, System Type, Material, host...)";
        }

        private string ExcludedText()
        {
            return string.Join(", ", _o.ExcludedCategories.Select(c => "'" + c + "'")) + " (any letter case)";
        }

        /// <summary>
        /// Writes to a temporary file and moves it into place only when complete, so a canceled or failed export never leaves a
        /// half-written workbook behind; a target locked meanwhile (opened in Excel) gets a time-stamped name instead.
        /// </summary>
        private static ExportResult BuildAndMove(ExportInput input, string path, Action<string, ExportResult> build)
        {
            var result = new ExportResult { Path = path };
            string tmp = path + ".partial";
            try
            {
                build(tmp, result);
                try
                {
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                    System.IO.File.Move(tmp, path);
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    string alt = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "",
                        System.IO.Path.GetFileNameWithoutExtension(path) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                        System.IO.Path.GetExtension(path));
                    System.IO.File.Move(tmp, alt);
                    result.Path = alt;
                    result.SavedUnderNewName = "'" + System.IO.Path.GetFileName(path) + "' could not be replaced (" + ex.Message.Trim() + ")";
                }
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            }
            return result;
        }

        private void BuildInto(string path, ExportInput input, List<string> cats, Dictionary<string, List<ElementRecord>> byCat,
            Dictionary<string, string> sheetNames, List<CatStat> stats, ExportResult result)
        {
            using (_x = new XlsxWriter(path))
            {
                _x.Title = "Category Parameter Export";
                RegisterStyles();

                int tab = 1;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double tBuild = 0, tWrite = 0;

                if (input.FastMode)
                {
                    // Fast mode: build and serialise the category sheets on several cores. Worker
                    // threads never touch the Navisworks API; this (UI) thread keeps the progress
                    // bar alive and relays Cancel through a flag.
                    var writers = new SheetWriter[cats.Count];
                    for (int i = 0; i < cats.Count; i++) writers[i] = _x.AddDetachedSheet(sheetNames[cats[i]], tab++);
                    var catStats = new CatStat[cats.Count];
                    int done = 0;
                    bool cancelFlag = false;
                    Func<bool> workerCanceled = () => System.Threading.Volatile.Read(ref cancelFlag);
                    // Largest categories first so the long ones start immediately.
                    var order = Enumerable.Range(0, cats.Count).OrderByDescending(i => byCat[cats[i]].Count).ToList();
                    var task = System.Threading.Tasks.Task.Run(() =>
                        System.Threading.Tasks.Parallel.ForEach(order,
                            new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) },
                            i =>
                            {
                                if (workerCanceled()) return;
                                var table = CategoryTableBuilder.Build(cats[i], byCat[cats[i]], _o);
                                table.SheetName = sheetNames[cats[i]];
                                WriteCategorySheet(table, writers[i], workerCanceled);
                                catStats[i] = Stat(cats[i], table, byCat[cats[i]].Count, input.Catalogue != null);
                                System.Threading.Interlocked.Increment(ref done);
                            }));
                    while (!task.Wait(250))
                    {
                        int d = System.Threading.Volatile.Read(ref done);
                        _progress("Writing category sheets in parallel (" + d + " of " + cats.Count + ")", 0.05 + 0.75 * d / Math.Max(1, cats.Count));
                        if (_canceled()) System.Threading.Volatile.Write(ref cancelFlag, true);
                    }
                    try { task.Wait(); }
                    catch (AggregateException ae)
                    {
                        var inner = ae.Flatten().InnerExceptions;
                        if (inner.All(x => x is ExportCanceledException)) throw new ExportCanceledException();
                        throw inner[0];
                    }
                    if (cancelFlag) throw new ExportCanceledException();
                    foreach (var cs in catStats) { stats.Add(cs); result.RowsWritten += cs.Rows; }
                    tBuild = sw.Elapsed.TotalSeconds;
                    input.Timings.Add(new KeyValuePair<string, double>(
                        "Build + write category sheets (parallel, " + Environment.ProcessorCount + " logical cores)", tBuild));
                }
                else
                {
                for (int i = 0; i < cats.Count; i++)
                {
                    if (_canceled()) throw new ExportCanceledException();
                    _progress("Writing sheet '" + sheetNames[cats[i]] + "'", 0.05 + 0.75 * i / Math.Max(1, cats.Count));
                    double t0 = sw.Elapsed.TotalSeconds;
                    var table = CategoryTableBuilder.Build(cats[i], byCat[cats[i]], _o);
                    double t1 = sw.Elapsed.TotalSeconds;
                    tBuild += t1 - t0;
                    table.SheetName = sheetNames[cats[i]];
                    WriteCategorySheet(table, tab++);
                    tWrite += sw.Elapsed.TotalSeconds - t1;
                    stats.Add(Stat(cats[i], table, byCat[cats[i]].Count, input.Catalogue != null));
                    result.RowsWritten += table.Rows.Count;
                }
                input.Timings.Add(new KeyValuePair<string, double>("Build category tables", tBuild));
                input.Timings.Add(new KeyValuePair<string, double>("Write category sheets", tWrite));
                }
                double tMark = sw.Elapsed.TotalSeconds;

                _progress("Building BOQ", 0.82);
                var boq = BoqBuilder.Build(cats, byCat, _o);
                result.BoqRows = boq.Count;
                WriteBoq(boq, input, tab++);
                result.IndexRows = WriteParameterIndex(stats, tab++);
                var extras = WriteExtras(input, stats, ref tab, result);
                result.ColumnsCut = stats.Sum(x => x.ColumnsCut);

                input.Timings.Add(new KeyValuePair<string, double>("BOQ", sw.Elapsed.TotalSeconds - tMark));
                tMark = sw.Elapsed.TotalSeconds;
                _progress("Running checks", 0.9);
                var uc = UnitCrossCheck(input.Elements);
                result.UnitChecksCompared = uc.Compared;
                result.UnitCheckMismatches = uc.Mismatches.Count;
                input.Timings.Add(new KeyValuePair<string, double>("Checks", sw.Elapsed.TotalSeconds - tMark));
                WriteCheck(stats, input, boq, uc, tab++, extras);
                WriteMethod(stats, input, boq, uc, tab++, extras);
                WriteSummary(stats, input, boq, uc, extras, result);

                _progress("Saving workbook", 0.97);
                tMark = sw.Elapsed.TotalSeconds;
                _x.Close();
                input.Timings.Add(new KeyValuePair<string, double>("Save workbook (shared strings, styles, zip)", sw.Elapsed.TotalSeconds - tMark));
                result.TruncatedCells = _x.TruncatedCells;
            }
        }

        // ------------------------------------------------------------------ one-sheet layout
        /// <summary>
        /// Summary, 'All Elements' (every element of every category), the grouped BOQ with totals, Parameter Index, Checks,
        /// Method & Assumptions. The BOQ quantities are live SUMIF / COUNTIF formulas over the element sheet.
        /// </summary>
        private void BuildSingleInto(string path, ExportInput input, ExportResult result)
        {
            using (_x = new XlsxWriter(path))
            {
                _x.Title = "Category Parameter Export - All Elements";
                RegisterStyles();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _progress("Preparing the All Elements sheet", 0.02);
                var arr = input.Elements.ToArray();
                var ks = new ElementKeys[arr.Length];
                if (input.FastMode) System.Threading.Tasks.Parallel.For(0, arr.Length, i => ks[i] = ElementKeys.Of(arr[i], _o));
                else for (int i = 0; i < arr.Length; i++) ks[i] = ElementKeys.Of(arr[i], _o);
                var keys = new Dictionary<ElementRecord, ElementKeys>(arr.Length);
                for (int i = 0; i < arr.Length; i++) keys[arr[i]] = ks[i];
                double tk = sw.Elapsed.TotalSeconds;
                input.Timings.Add(new KeyValuePair<string, double>("Read the key parameters of every element", tk));
                Dictionary<ElementRecord, GroupedBoqLine> lineOf;
                var lines = GroupedBoqBuilder.Build(input.Elements, keys, out lineOf);
                double tg = sw.Elapsed.TotalSeconds;
                input.Timings.Add(new KeyValuePair<string, double>("Group and sort the BOQ lines", tg - tk));
                var table = CategoryTableBuilder.BuildCombined(input.Elements, _o, keys, lineOf, input.FastMode);
                table.Category = AllSheet;
                table.SheetName = AllSheet;
                double t0 = sw.Elapsed.TotalSeconds;
                input.Timings.Add(new KeyValuePair<string, double>("Build the All Elements table (columns, rows in BOQ order)", t0 - tg));

                if (_canceled()) throw new ExportCanceledException();
                var w = _x.AddSheet(AllSheet, 1);
                WriteCategorySheet(table, w, _canceled, f => _progress("Writing the All Elements sheet", 0.05 + 0.75 * f));
                input.Timings.Add(new KeyValuePair<string, double>("Write the All Elements sheet", sw.Elapsed.TotalSeconds - t0));
                var stat = Stat("All categories", table, input.Elements.Count, input.Catalogue != null);
                // the lead columns are listed under their sheet group, not under the tab they are read from
                foreach (var x in stat.Index.Where(x => x.Column >= 2 && x.Column < 2 + CategoryTableBuilder.LeadHeaders.Length)) x.Tab = "Key parameters";
                result.Categories = input.Elements.Select(e => e.Category).Distinct(StringComparer.Ordinal).Count();
                result.RowsWritten = table.Rows.Count;
                result.ColumnsCut = table.ColumnsCut;

                _progress("Writing the BOQ", 0.82);
                double t1 = sw.Elapsed.TotalSeconds;
                var refs = WriteGroupedBoq(lines, table, 2);
                result.BoqRows = lines.Count;
                input.Timings.Add(new KeyValuePair<string, double>("BOQ", sw.Elapsed.TotalSeconds - t1));
                result.IndexRows = WriteParameterIndex(new List<CatStat> { stat }, 3,
                    "Every parameter column of the '" + AllSheet + "' sheet. Empty = no element has a value; click a column letter to jump to it.");
                int tab = 4;
                var extras = WriteExtras(input, new List<CatStat> { stat }, ref tab, result);

                _progress("Running checks", 0.9);
                var uc = UnitCrossCheck(input.Elements);
                result.UnitChecksCompared = uc.Compared;
                result.UnitCheckMismatches = uc.Mismatches.Count;
                WriteCheckSingle(input, table, lines, refs, uc, tab++, extras);
                WriteMethodSingle(input, table, lines, uc, tab++, extras);
                WriteSummarySingle(input, table, lines, uc, refs, extras, result);
                _progress("Saving workbook", 0.97);
                double t2 = sw.Elapsed.TotalSeconds;
                _x.Close();
                input.Timings.Add(new KeyValuePair<string, double>("Save workbook (shared strings, styles, zip)", sw.Elapsed.TotalSeconds - t2));
                result.TruncatedCells = _x.TruncatedCells;
            }
        }

        private sealed class BoqRefs
        {
            public int FirstRow, LastRow, GrandRow;      // item / subtotal rows FirstRow..LastRow; grand total row
            /// <summary>Last row of the line ranges in formulas: never above row 4, so no range takes in the header (no lines).</summary>
            public int RangeEnd { get { return Math.Max(4, LastRow); } }
            public int Unmeasured;                       // lines with elements that do not carry the line's quantity
            public double Length, Area, Volume;          // grand totals (cached)
        }

        /// <summary>An Excel string literal ("a""b").</summary>
        private static string Lit(string text)
        {
            return "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        }


        /// <summary>
        /// BOQ of the one-sheet layout: per category its lines (Excel outline level 1) and a subtotal row, then the grand totals
        /// and the BOQ quantity per unit. Elements, Length, Area, Volume and Measured are live formulas over 'All Elements'
        /// keyed on the BOQ Code column; BOQ Qty follows the category's unit; subtotals SUBTOTAL(9) (they follow a filter).
        /// </summary>
        private BoqRefs WriteGroupedBoq(List<GroupedBoqLine> lines, CategoryTable table, int tabOrder)
        {
            var w = _x.AddSheet(BoqSheet, tabOrder);
            // text columns as wide as their longest value (house maximum 45); a wide (CJK) character counts twice
            var notes = lines.Where(l => l.Unit != "pcs" && l.Measured < l.Members.Count)
                             .Select(l => (l.Members.Count - l.Measured).ToString(CultureInfo.InvariantCulture) + " element(s) without " + GroupedBoqBuilder.QuantityName(l.Unit) + " - not in the quantity")
                             .Concat(new[] { "mixed units: BOQ Qty per unit below", "every line in m³ (not filtered)" });
            w.ColumnWidths = new[] { BoqWidth("Code", lines.Select(l => l.Code)), BoqWidth("Category", lines.Select(l => l.Category).Concat(new[] { "Total BOQ Qty in pcs" })),
                                     BoqWidth("Family", lines.Select(l => l.Family).Concat(new[] { "Subtotal - 1,000 line(s)" })), BoqWidth("Type", lines.Select(l => l.Type)),
                                     BoqWidth("Size / Detail", lines.Select(l => l.Detail)), 10.71, 13.71, 13.71, 13.71, 12.71, 7.71, 11.71, BoqWidth("Note", notes), 3.0, 14.0 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.OutlineLevelMax = 1;
            int n = table.Columns.Count;
            int lastData = 4 + table.Rows.Count;
            string q = "'" + AllSheet + "'!";
            Func<int, string> rng = c => q + "$" + XlsxWriter.ColumnName(c) + "$5:$" + XlsxWriter.ColumnName(c) + "$" + Math.Max(5, lastData);
            string codeR = rng(n - 1), lenR = rng(4), areaR = rng(5), volR = rng(6);

            w.BeginRow(1, 18);
            w.Text(1, "Bill of Quantities (BOQ)", sTitle);
            w.Link(15, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, "One line per Category + Family + Type + Size, A-Z with numbers in order. Quantities are live sums of the '" + AllSheet +
                      "' sheet by BOQ Code; a subtotal per category and the grand totals at the end. Outline buttons 1 / 2 (top left): totals only / every line.", sSub);
            w.BeginRow(3, 30);
            string[] h = { "Code", "Category", "Family", "Type", "Size / Detail", "Elements", "Length (m)", "Area (m²)", "Volume (m³)", "BOQ Qty", "Unit",
                           "Measured", "Note" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);

            var refs = new BoqRefs { FirstRow = 4 };
            int row = 4, z = 0;
            var subRows = new List<int>();
            foreach (var block in lines.GroupBy(l => l.Category, StringComparer.Ordinal))
            {
                int first = row;
                string unit = null;
                foreach (var l in block)
                {
                    unit = l.Unit;
                    w.BeginRow(row, null, 1);
                    string r = row.ToString(CultureInfo.InvariantCulture);
                    w.Text(1, l.Code, sDataCenter[z]);
                    w.Text(2, l.Category, sBoqText[z]);
                    w.Text(3, l.Family, sBoqText[z]);
                    w.Text(4, l.Type, sBoqText[z]);
                    w.Text(5, l.Detail, sBoqText[z]);
                    w.FormulaNumber(6, "COUNTIF(" + codeR + ",$A" + r + ")", l.Members.Count, sNum[z, 0]);
                    w.FormulaNumber(7, "SUMIF(" + codeR + ",$A" + r + "," + lenR + ")", l.Length, sNum[z, 1]);
                    w.FormulaNumber(8, "SUMIF(" + codeR + ",$A" + r + "," + areaR + ")", l.Area, sNum[z, 1]);
                    w.FormulaNumber(9, "SUMIF(" + codeR + ",$A" + r + "," + volR + ")", l.Volume, sNum[z, 1]);
                    string qcol = l.Unit == "m" ? "G" : l.Unit == "m²" ? "H" : l.Unit == "m³" ? "I" : null;
                    string qrng = l.Unit == "m" ? lenR : l.Unit == "m²" ? areaR : l.Unit == "m³" ? volR : null;
                    if (qcol == null) w.FormulaNumber(10, "F" + r, l.Qty, sNum[z, 0]);
                    else w.FormulaNumber(10, "ROUND(" + qcol + r + ",2)", l.Qty, sNum[z, 2]);
                    w.Text(11, l.Unit, sDataCenter[z]);
                    if (qcol == null) w.FormulaNumber(12, "F" + r, l.Measured, sNum[z, 0]);
                    else w.FormulaNumber(12, "COUNTIFS(" + codeR + ",$A" + r + "," + qrng + ",\">-1E+300\")", l.Measured, sNum[z, 0]);
                    if (qcol == null) w.Text(13, "", sBoqText[z]);
                    else
                    {
                        string name = GroupedBoqBuilder.QuantityName(l.Unit);
                        int missing = l.Members.Count - l.Measured;
                        if (missing > 0) refs.Unmeasured++;
                        w.FormulaText(13, "IF(L" + r + "<F" + r + ",(F" + r + "-L" + r + ")&\" element(s) without " + name + " - not in the quantity\",\"\")",
                                      missing > 0 ? missing.ToString(CultureInfo.InvariantCulture) + " element(s) without " + name + " - not in the quantity" : "", sBoqText[z]);
                    }
                    z ^= 1;
                    row++;
                }
                int last = row - 1;
                // category subtotal
                w.BeginRow(row, null);
                Func<string, string> sub = c => "SUBTOTAL(9," + c + first + ":" + c + last + ")";
                w.Text(1, "", sSubText);
                w.Text(2, block.Key, sSubText);
                w.Text(3, "Subtotal - " + (last - first + 1).ToString("N0", CultureInfo.InvariantCulture) + " line(s)", sSubText);
                w.Text(4, "", sSubText);
                w.Text(5, "", sSubText);
                w.FormulaNumber(6, sub("F"), block.Sum(l => l.Members.Count), sSubNum[0]);
                w.FormulaNumber(7, sub("G"), block.Sum(l => l.Length), sSubNum[1]);
                w.FormulaNumber(8, sub("H"), block.Sum(l => l.Area), sSubNum[1]);
                w.FormulaNumber(9, sub("I"), block.Sum(l => l.Volume), sSubNum[1]);
                w.FormulaNumber(10, sub("J"), block.Sum(l => l.Qty), sSubNum[unit == "pcs" ? 0 : 2]);
                w.Text(11, unit, sSubCenter);
                w.FormulaNumber(12, sub("L"), block.Sum(l => l.Measured), sSubNum[0]);
                w.Text(13, "", sSubText);
                subRows.Add(row);
                row++;
                z = 0;
            }
            refs.LastRow = row - 1;
            w.SetAutoFilter(3, 1, refs.LastRow, 13);
            row++;
            // grand totals: SUBTOTAL(9) over every line row (subtotal rows are skipped by SUBTOTAL itself)
            refs.GrandRow = row;
            refs.Length = lines.Sum(l => l.Length); refs.Area = lines.Sum(l => l.Area); refs.Volume = lines.Sum(l => l.Volume);
            Func<string, string> all = c => "SUBTOTAL(9," + c + "4:" + c + refs.RangeEnd + ")";
            w.BeginRow(row, 20);
            w.Text(1, "", sTotText);
            w.Text(2, "Grand total", sTotText);
            w.Text(3, lines.Count.ToString("N0", CultureInfo.InvariantCulture) + " line(s) in " + subRows.Count.ToString(CultureInfo.InvariantCulture) +
                      (subRows.Count == 1 ? " category" : " categories"), sTotText);
            w.Text(4, "", sTotText);
            w.Text(5, "", sTotText);
            w.FormulaNumber(6, all("F"), lines.Sum(l => l.Members.Count), sTotNum[0]);
            w.FormulaNumber(7, all("G"), refs.Length, sTotNum[1]);
            w.FormulaNumber(8, all("H"), refs.Area, sTotNum[1]);
            w.FormulaNumber(9, all("I"), refs.Volume, sTotNum[1]);
            w.Text(10, "", sTotText);
            w.Text(11, "", sTotText);
            w.FormulaNumber(12, all("L"), lines.Sum(l => l.Measured), sTotNum[0]);
            w.Text(13, "mixed units: BOQ Qty per unit below", sTotText);
            row++;
            foreach (string unit in new[] { "pcs", "m", "m²", "m³" })
            {
                if (!lines.Any(l => l.Unit == unit)) continue;
                w.BeginRow(row, null);
                w.Text(1, "", sTotText);
                w.Text(2, "Total BOQ Qty in " + unit, sTotText);
                for (int c = 3; c <= 9; c++) w.Text(c, "", sTotText);
                w.FormulaNumber(10, "SUMIFS(J4:J" + refs.RangeEnd + ",K4:K" + refs.RangeEnd + ",\"" + unit + "\",A4:A" + refs.RangeEnd + ",\"?*\")",
                                lines.Where(l => l.Unit == unit).Sum(l => l.Qty), sTotNum[unit == "pcs" ? 0 : 2]);
                w.Text(11, unit, sTotCenter);
                w.Text(12, "", sTotText);
                w.Text(13, "every line in " + unit + " (not filtered)", sTotText);
                row++;
            }
            w.Close();
            return refs;
        }

        private void WriteCheckSingle(ExportInput input, CategoryTable table, List<GroupedBoqLine> lines, BoqRefs refs, UnitCheck uc, int tabOrder, Extras extras)
        {
            var w = _x.AddSheet(CheckSheet, tabOrder);
            w.ColumnWidths = new[] { 44.71, 18.71, 18.71, 14.71, 26.71, 30.71, 12.71, 12.71 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.Landscape = false;
            var perCat = input.Elements.GroupBy(e => e.Category, StringComparer.Ordinal).OrderBy(g => g.Key, NaturalComparer.Instance).ToList();
            w.SetAutoFilter(3, 1, 3 + perCat.Count, 4);
            w.BeginRow(1, 18);
            w.Text(1, "Independent Row-Count Cross-Foot", sTitle);
            w.Link(6, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(3, 30);
            string[] h = { "Category", "Elements read", "Rows on '" + AllSheet + "'", "Match" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            string q = "'" + AllSheet + "'!";
            string colA = q + "A5:A" + XlsxWriter.MaxRows;
            string catRange = q + "$A$5:$A$" + Math.Max(5, 4 + table.Rows.Count);
            int row = 4;
            foreach (var g in perCat)
            {
                int z = (row - 4) & 1;
                int written = table.Rows.Count(r => string.Equals(r[0] as string, g.Key, StringComparison.Ordinal));
                w.BeginRow(row, null);
                w.Text(1, g.Key, sDataLeft[z, 0]);
                w.Number(2, g.Count(), sDataCenter[z]);
                // EXACT: COUNTIF ignores letter case, so two categories that differ only in case would count each other
                w.FormulaNumber(3, "SUMPRODUCT(--EXACT(" + catRange + "," + Lit(g.Key) + "))", written, sDataCenter[z]);
                w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", g.Count() == written ? "PASS" : "FAIL", sDataCenter[z]);
                row++;
            }
            int total = input.Elements.Count;
            w.BeginRow(row, null);
            w.Text(1, "TOTAL (all categories)", sLabel);
            w.Number(2, total, sDataCenter[0]);
            w.FormulaNumber(3, "COUNTA(" + colA + ")", table.Rows.Count, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", total == table.Rows.Count ? "PASS" : "FAIL", sDataCenter[0]);
            int totalRow = row;
            row += 2;

            row = WriteAccounting(w, row, input);

            // BOQ against the element sheet: elements and quantities, unfiltered (SUMIFS over the line rows).
            string b = "'" + BoqSheet + "'!";
            string lineRows = b + "A4:A" + refs.RangeEnd;
            Func<string, string> boqSum = c => "SUMIFS(" + b + c + "4:" + c + refs.RangeEnd + "," + lineRows + ",\"?*\")";
            w.BeginRow(row++, 30);
            string[] h3 = { "BOQ against '" + AllSheet + "'", "On '" + AllSheet + "'", "On the BOQ lines", "Match" };
            for (int i = 0; i < h3.Length; i++) w.Text(i + 1, h3[i], sHead);
            Action<string, string, double, string, double, bool> pair = (label, f1, v1, f2, v2, exact) =>
            {
                w.BeginRow(row, null);
                w.Text(1, label, sDataLeft[0, 0]);
                w.FormulaNumber(2, f1, v1, sNum[0, exact ? 0 : 1]);
                w.FormulaNumber(3, f2, v2, sNum[0, exact ? 0 : 1]);
                // sums of many values in another order differ in the last digits: tolerance 1E-6 or 1E-12 of the value
                string cond = exact ? "B" + row + "=C" + row : "ABS(B" + row + "-C" + row + ")<=MAX(0.000001,ABS(B" + row + ")*1E-12)";
                w.FormulaText(4, "IF(" + cond + ",\"PASS\",\"FAIL\")", Math.Abs(v1 - v2) <= Math.Max(1e-6, Math.Abs(v1) * 1e-12) ? "PASS" : "FAIL", sDataCenter[0]);
                row++;
            };
            double len = table.Rows.Sum(r => r[3] is double ? (double)r[3] : 0), area = table.Rows.Sum(r => r[4] is double ? (double)r[4] : 0),
                   vol = table.Rows.Sum(r => r[5] is double ? (double)r[5] : 0);
            pair("Every element is on exactly one BOQ line (elements)", "C" + totalRow, table.Rows.Count, boqSum("F"), lines.Sum(l => l.Members.Count), true);
            pair("Length (m): sum of the element sheet = sum of the BOQ lines", "SUM(" + q + "D5:D" + XlsxWriter.MaxRows + ")", len, boqSum("G"), refs.Length, false);
            pair("Area (m²): sum of the element sheet = sum of the BOQ lines", "SUM(" + q + "E5:E" + XlsxWriter.MaxRows + ")", area, boqSum("H"), refs.Area, false);
            pair("Volume (m³): sum of the element sheet = sum of the BOQ lines", "SUM(" + q + "F5:F" + XlsxWriter.MaxRows + ")", vol, boqSum("I"), refs.Volume, false);
            row++;

            // Reviews: quantities that stay text, lines with unmeasured elements.
            w.BeginRow(row++, 30);
            string[] h4 = { "To review", "Count", "Expected", "Result" };
            for (int i = 0; i < h4.Length; i++) w.Text(i + 1, h4[i], sHead);
            w.BeginRow(row, null);
            w.Text(1, "Element-tab Length / Area / Volume whose text is not a recognised quantity (kept as text in the key columns)", sDataLeft[0, 0]);
            w.Number(2, table.QuantitiesKeptAsText, sDataCenter[0]);
            w.Number(3, 0, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "<=C" + row + ",\"PASS\",\"REVIEW\")", table.QuantitiesKeptAsText == 0 ? "PASS" : "REVIEW", sDataCenter[0]);
            row++;
            w.BeginRow(row, null);
            w.Text(1, "BOQ lines in m / m² / m³ with elements that do not report that quantity (see the Note column)", sDataLeft[0, 0]);
            w.FormulaNumber(2, "COUNTIF(" + b + "M4:M" + refs.RangeEnd + ",\"?*\")", refs.Unmeasured, sDataCenter[0]);
            w.Number(3, 0, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "<=C" + row + ",\"PASS\",\"REVIEW\")", refs.Unmeasured == 0 ? "PASS" : "REVIEW", sDataCenter[0]);
            row += 2;

            row = WriteExtraChecks(w, row, extras);
            row = WriteColumnLimit(w, row, table.ColumnsCut, table.ColumnsCutNames);
            row = WriteCheckTail(w, row, input, uc);
            AddStatusTints(w, "B4:H" + Math.Max(4, row));
            w.Close();
        }

        private void WriteSummarySingle(ExportInput input, CategoryTable table, List<GroupedBoqLine> lines, UnitCheck uc, BoqRefs refs, Extras extras, ExportResult result)
        {
            var w = _x.AddSheet(SummarySheet, 0);
            w.ColumnWidths = new[] { 44.71, 45.0, 30.0, 10.71 };
            w.Landscape = false;
            int row = 1;
            w.BeginRow(row++, 18);
            w.Text(1, "Category Parameter Export - All Elements", sTitle);
            row++;
            Action<string, string> kv = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Text(2, v, sValueWrap); };
            Action<string, double> kn = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Number(2, v, sValueNum); };
            kv("Source", "CategoryParameterExport Navisworks plugin v" + (input.PluginVersion ?? "?") + ", live model export");
            kv("Source file", input.SourceFile ?? "Not stated");
            kv("Project name (from file name)", input.ProjectName ?? "");
            kv("Layout", "All categories on one sheet ('" + AllSheet + "') with the grouped BOQ and totals");
            kv("Items", ItemsText(input));
            if (input.CategoryNote != null) kv("Categories", input.CategoryNote);
            kv("Parameter scope", ScopeText(input));
            kv("Mode", input.FastMode
                ? "Fast mode" + (input.VerifyAll ? " with every fast value verified" : " (sampled verification)") + " - fast-path results and measured timings on the Checks sheet"
                : "Standard mode - every value through the Navisworks Properties-panel formatter");
            kv("Property tabs read", input.PropertySourceNote ?? "Not stated");
            kv("Exported (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            kn("Categories included", input.Elements.Select(e => e.Category).Distinct(StringComparer.Ordinal).Count());
            kn("Parameter columns", table.Columns.Count(c => !c.Fixed));
            if (input.Items == ItemScope.BelowSelection) kn("Items selected", input.SelectedItems);
            kn(input.Items == ItemScope.Selection ? "Total elements requested (selection size)" : "Total elements found in scope", input.SelectionSize);
            kn("Total elements read successfully", input.Elements.Count + input.LeftOutCount);
            kn("Left out - categories never exported (" + string.Join(", ", _o.ExcludedCategories) + ")", input.LeftOutCount);
            kn("Total elements that failed to read", input.FailedReads.Count);
            kn("Rows on '" + AllSheet + "'", table.Rows.Count);
            {
                bool anyFail = extras.Fail || uc.Mismatches.Count > 0 || input.SelectionSize != input.Elements.Count + input.LeftOutCount + input.FailedReads.Count || table.ColumnsCut > 0 ||
                               input.FormatStats.Any(f => f.FastMismatches > 0);
                bool anyReview = table.QuantitiesKeptAsText > 0 || refs.Unmeasured > 0 ||
                                 (input.FastMode ? input.FormatStats.Any(f => f.PrettyPrint + f.Fallback > 0) : input.FormatStats.Any(f => f.Values != f.PanelFormatter));
                string rng = "'" + CheckSheet + "'!A:H";
                w.BeginRow(row, null);
                w.Text(1, "Checks - overall result", sLabel);
                w.FormulaText(2, "IF(COUNTIF(" + rng + ",\"FAIL\")>0,\"FAIL\",IF(COUNTIF(" + rng + ",\"REVIEW\")>0,\"REVIEW\",\"PASS\"))",
                              result.Overall = anyFail ? "FAIL" : anyReview ? "REVIEW" : "PASS", sValue);
                AddStatusTints(w, "B" + row);
                row++;
            }
            kv("BOQ", lines.Count.ToString("N0", CultureInfo.InvariantCulture) + " lines; totals: " +
                      string.Join(", ", new[] { "pcs", "m", "m²", "m³" }.Where(u => lines.Any(l => l.Unit == u))
                          .Select(u => lines.Where(l => l.Unit == u).Sum(l => l.Qty).ToString("#,##0.##", CultureInfo.InvariantCulture) + " " + u)) +
                      " (calculated - live formulas on the BOQ sheet)");
            kv("Unit cross-check", uc.Compared + " values compared, " + uc.Mismatches.Count + " mismatches (Checks sheet)");
            if (_x.TruncatedCells > 0) kn("Cells cut at Excel's 32,767-character limit", _x.TruncatedCells);
            kv("Language", "English throughout. Source parameter values keep their original text.");
            row++;
            w.SetPrintTitles(row, row);
            w.BeginRow(row++, 24);
            string[] h = { "Sheet", "Contents", "Sort / filter scope", "Rows" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            Action<string, string, string, double?> entry = (sheet, contents, scope, rows) =>
            {
                w.BeginRow(row++, null);
                w.Link(1, sheet, "A1", sheet, sLinkCell);
                w.Text(2, contents, sDataLeft[0, 0]);
                w.Text(3, scope, sDataLeft[0, 0]);
                if (rows.HasValue) w.Number(4, rows.Value, sDataCenter[0]); else w.Text(4, "", sDataCenter[0]);
            };
            entry(AllSheet, "Every element of every category: Category, Family, Type, Length, Area, Volume first, then every parameter tab A-Z",
                  "Category, Family, Type, Size; filter on row 4", table.Rows.Count);
            entry(BoqSheet, "BOQ: one line per Category + Family + Type + Size with element count, length, area, volume, subtotals and grand totals",
                  "Category, Family, Type, Size (numbers in order)", lines.Count);
            entry(IndexSheet, "Every parameter column of '" + AllSheet + "': elements with a value, fill rate, Empty / Partial / Full", "Sheet column order", table.Columns.Count(c => !c.Fixed));
            foreach (var x in extras.Register) entry(x.Sheet, x.Contents, x.Order, x.Rows);
            entry(CheckSheet, "Rows per category, element accounting, BOQ against the element sheet, column limit, unit cross-check (PASS / FAIL / REVIEW)", "n/a", null);
            entry(MethodSheet, "How this workbook was built, every default and assumption", "n/a", null);
            w.Close();
        }

        private void WriteMethodSingle(ExportInput input, CategoryTable table, List<GroupedBoqLine> lines, UnitCheck uc, int tabOrder, Extras extras)
        {
            var w = _x.AddSheet(MethodSheet, tabOrder);
            w.ColumnWidths = new[] { 110.71 };
            w.Landscape = false;
            int row = 1;
            Action<string, int, double?> line = (text, style, hh) => { w.BeginRow(row++, hh); w.Text(1, text, style); };
            Action<string> head = x => { row++; line(x, sMethodHead, 18); };
            Action<string> para = x => line(x, sMethodText, EstimateHeight(x, 110));
            line("Method & Assumptions", sTitle, 18);
            row++;
            para("Source: live Navisworks model, via the CategoryParameterExport plugin (version " + (input.PluginVersion ?? "?") +
                 ") 'Export Category Parameters' command, layout 'All categories on one sheet'. Source file: " + (input.SourceFile ?? "Not stated") + ".");
            head("0. Items exported");
            para("Items: " + ItemsText(input) + ". " + (input.ItemsNote ?? ""));
            para(LeftOutText(input));
            if (input.CategoryNote != null) para("Categories: " + input.CategoryNote);
            head("1. Category");
            para("Each element's category, first match wins: (1) " + CategoryResolver.RuleElementTab + "; (2) " + CategoryResolver.RuleCategoryTab + "; (3) " +
                 CategoryResolver.RuleAnyTab + "; (4) for an element that does not come from Revit, from its '" + SourceRules.Tab + "' tab: the IFC class, else the layer, else the kind of object" +
                 "; otherwise '" + _o.UnclassifiedCategory + "'.");
            foreach (var g in input.Elements.GroupBy(e => e.CategorySource).OrderBy(g => g.Key, StringComparer.Ordinal))
                para("    " + g.Key + ": " + g.Count().ToString(CultureInfo.InvariantCulture) + " element(s).");
            head("2. The '" + AllSheet + "' sheet");
            para("One row per element, every category on the one sheet. Columns: Category; the key parameters Family, Type, Length (m), Area (m²), " +
                 "Volume (m³); the rest of the '" + _o.PrimaryTab + "' tab; then every other tab A-Z; inside every tab the parameter names A-Z (numbers in " +
                 "names read as numbers: 'Angle 2' before 'Angle 10'); then 'BOQ Code' (the element's BOQ line) and 'Source Row #' (the element's position " +
                 "in the selection, or in the model tree). Row 3 names each tab group; row 4 is the filterable header; Category, Family and Type stay in view " +
                 "when scrolling right. Rows are sorted by Category, Family, " +
                 "Type and Size (numbers in order), then Source Row #.");
            para("Key parameters: Family and Type from " + OwnTabsText() + "; blank when none has them (a value from '" +
                 string.Join("' / '", _o.OwnTypeTabs) + "' also stays in that tab's group). Length / Area / Volume come from the '" + _o.PrimaryTab +
                 "' tab only and are numbers in m / m² / m³, read from the panel text ('3,300 m' -> 3.3; '2 455 mm' -> 2.455, calculated)" +
                 (_o.AssumeBareNumbersAreFeet ? "; a bare number is taken as Revit-internal feet (calculated)" : "") + ". A text that is not a recognised " +
                 "quantity stays as text (" + table.QuantitiesKeptAsText.ToString(CultureInfo.InvariantCulture) + " value(s); Checks sheet). Family and Type " +
                 "are not repeated in the '" + _o.PrimaryTab + "' group; Length, Area and Volume are - there as the panel text, the input of the " +
                 "number in the key column. A parameter that repeats on one element keeps every occurrence (' #2', ' #3').");
            para("Formatting: text left, number-like columns right; the alternate-row tint and the grid are conditional formats (they stay in step after " +
                 "sorting); blank = the element does not report the parameter (not written). 'Number stored as text' markers are switched off: IDs " +
                 "and values stay the Properties-panel text, unchanged.");
            head("3. Values");
            para("Parameter scope: " + ScopeText(input) + ". Property tabs: " + (input.PropertySourceNote ?? "Not stated") + ".");
            para("Every value is the text the Navisworks Properties panel shows (LcOaData.ConvertAndPrettyPrint, display units " +
                 (input.DisplayUnitsNote ?? "Not stated") + ")" + (input.FastMode ? "; fast mode read text, integer and yes/no values directly and checked a sample " +
                 "against the formatter (Checks sheet)" : "") + ". The key quantity columns are the only converted values.");
            head("4. BOQ (grouped, with totals)");
            para("Every rule below is a design default of this plugin, not a project specification.");
            para("    Lines: one per Category + Family + Type + Size / Detail. Size / Detail = first non-blank of " + string.Join(" -> ", BoqBuilder.DetailParams) +
                 " (" + OwnTabsText() + "). Order: Category, Family, Type, Size A-Z with numbers read as numbers (DN 15 < DN 20 < DN 100).");
            para("    Code: per category a prefix (a built-in list for the common Revit categories, otherwise the initials of the name) and a 4-digit number in BOQ order. The same " +
                 "code is on every element of the line ('" + AllSheet + "', column 'BOQ Code').");
            para("    Quantities: Elements = COUNTIF of the line's code on '" + AllSheet + "'; Length / Area / Volume = SUMIF of the key columns (live, m / m² / " +
                 "m³; a zero sum shows '-'). BOQ Qty by category: length for " + string.Join(", ", BoqBuilder.LengthCategories.OrderBy(x => x)) + "; area for " +
                 string.Join(", ", BoqBuilder.AreaCategories.OrderBy(x => x)) + "; volume for " + string.Join(", ", GroupedBoqBuilder.VolumeCategories.OrderBy(x => x)) +
                 "; a count (pcs) otherwise. Rounded to 2 decimals in the formula (calculated). An element without the line's quantity is counted in " +
                 "'Measured' and named in 'Note' - the line keeps its unit (the classic BOQ falls back to a count instead).");
            para("    Totals: a subtotal per category (SUBTOTAL(9): it follows an AutoFilter), the grand totals of Elements / Length / Area / Volume, and the BOQ " +
                 "Qty per unit (every line, not filtered). " + lines.Count.ToString(CultureInfo.InvariantCulture) + " line(s).");
            head("5. Checks");
            para("Rows per category on '" + AllSheet + "' (live COUNTIF) against the elements read; element accounting; the BOQ's elements, length, area and " +
                 "volume against the element sheet (live, unfiltered); quantities kept as text and lines with unmeasured elements (REVIEW); Excel's column " +
                 "limit; the unit cross-check (" + uc.Compared + " values compared, " + uc.Mismatches.Count + " mismatches).");
            WriteExtraMethod(input, extras, "6", head, para);
            w.Close();
        }

        // ------------------------------------------------------------------ styles
        private void RegisterStyles()
        {
            sTitle = _x.RegisterStyle(new CellStyle { FontSize = 14, Bold = true, FontColor = Red });
            sSub = _x.RegisterStyle(new CellStyle { FontColor = Muted });
            sLink = _x.RegisterStyle(new CellStyle { FontColor = LinkBlue, Underline = true });
            sLinkCell = _x.RegisterStyle(new CellStyle { FontColor = LinkBlue, Underline = true, BorderColor = Grid, VCenter = true });
            sLabel = _x.RegisterStyle(new CellStyle { Bold = true, FontColor = Muted, VCenter = true });
            sValue = _x.RegisterStyle(new CellStyle { VCenter = true });
            sValueWrap = _x.RegisterStyle(new CellStyle { VCenter = true, Wrap = true });
            sMethodText = _x.RegisterStyle(new CellStyle { Wrap = true, VCenter = true });
            sMethodHead = _x.RegisterStyle(new CellStyle { Bold = true, FontSize = 12.5, FontColor = Ink });   // house section label
            dxPass = _x.RegisterDxfFill(StatusPass);
            dxFail = _x.RegisterDxfFill(StatusFail);
            dxReview = _x.RegisterDxfFill(StatusReview);
            sHead = _x.RegisterStyle(new CellStyle { FontSize = 11, Bold = true, FontColor = White, FillColor = Red, BorderColor = Grid, Align = HAlign.Center, VCenter = true, Wrap = true });

            for (int g = 0; g < 2; g++)
            {
                var h = new CellStyle { FontSize = 11, Bold = true, FontColor = White, FillColor = Red, BorderColor = Grid, Align = HAlign.Center, VCenter = true, Wrap = true };
                if (g == 1) { h.LeftBorderStyle = "medium"; h.LeftBorderColor = Ink; }
                sHeadRed[g] = _x.RegisterStyle(h);

                for (int t = 0; t < 3; t++)
                {
                    var gs = new CellStyle { FontSize = 11, Bold = true, FillColor = t == 1 ? TintA : TintB, BorderColor = Grid, Align = HAlign.Center, VCenter = true, Wrap = true };
                    if (g == 1) { gs.LeftBorderStyle = "medium"; gs.LeftBorderColor = Ink; }
                    sGroup[t, g] = _x.RegisterStyle(gs);
                }
                for (int z = 0; z < 2; z++)
                    for (int n = 0; n < 2; n++)
                    {
                        var d = new CellStyle { BorderColor = Grid, Align = HAlign.Center, VCenter = true, FillColor = z == 1 ? Zebra : null, NumberFormat = n == 1 ? "0.000" : null };
                        if (g == 1) { d.LeftBorderStyle = "medium"; d.LeftBorderColor = Ink; }
                        sData[z, g, n] = _x.RegisterStyle(d);
                    }
            }
            for (int z = 0; z < 2; z++)
            {
                sDataLeft[z, 0] = _x.RegisterStyle(new CellStyle { BorderColor = Grid, Align = HAlign.Left, VCenter = true, Wrap = true, FillColor = z == 1 ? Zebra : null });
                sBoqText[z] = _x.RegisterStyle(new CellStyle { BorderColor = Grid, Align = HAlign.Left, VCenter = true, Wrap = true, FillColor = z == 1 ? Zebra : null, Indent = 1 });
                sDataCenter[z] = _x.RegisterStyle(new CellStyle { BorderColor = Grid, Align = HAlign.Center, VCenter = true, FillColor = z == 1 ? Zebra : null });
                sPct[z] = _x.RegisterStyle(new CellStyle { BorderColor = Grid, Align = HAlign.Right, VCenter = true, FillColor = z == 1 ? Zebra : null, NumberFormat = "0%" });
            }
            // Category sheets: no fill and (outside group starts) no border on the cell itself - the zebra rows and the grid come
            // from two conditional formats over the table, so blank cells need not be written and the banding survives sorting.
            for (int a = 0; a < 2; a++)
                for (int g = 0; g < 2; g++)
                    for (int n = 0; n < 2; n++)
                    {
                        var d = new CellStyle { Align = a == 1 ? HAlign.Right : HAlign.Left, VCenter = true, NumberFormat = n == 1 ? "#,##0.000" : null, Indent = 1 };
                        if (g == 1) { d.BorderColor = Grid; d.LeftBorderStyle = "medium"; d.LeftBorderColor = Ink; }
                        sCell[a, g, n] = _x.RegisterStyle(d);
                    }
            sLinkCenter = _x.RegisterStyle(new CellStyle { FontColor = LinkBlue, Underline = true, BorderColor = Grid, VCenter = true, Align = HAlign.Center });
            for (int z = 0; z < 2; z++)
                for (int f = 0; f < 3; f++)
                    sNum[z, f] = _x.RegisterStyle(new CellStyle { BorderColor = Grid, Align = HAlign.Right, VCenter = true, FillColor = z == 1 ? Zebra : null, NumberFormat = NumFormats[f] });
            sSubText = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Left, VCenter = true, FillColor = TintB, Indent = 1 });
            sSubCenter = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Center, VCenter = true, FillColor = TintB });
            sTotCenter = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Center, VCenter = true, FillColor = TintA });
            sTotText = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Left, VCenter = true, FillColor = TintA, Indent = 1 });
            for (int f = 0; f < 3; f++)
            {
                sSubNum[f] = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Right, VCenter = true, FillColor = TintB, NumberFormat = NumFormats[f] });
                sTotNum[f] = _x.RegisterStyle(new CellStyle { Bold = true, BorderColor = Grid, Align = HAlign.Right, VCenter = true, FillColor = TintA, NumberFormat = NumFormats[f] });
            }
            sValueNum = _x.RegisterStyle(new CellStyle { VCenter = true, Align = HAlign.Left, NumberFormat = "#,##0" });
            dxZebra = _x.RegisterDxf(Zebra, null);
            dxGrid = _x.RegisterDxf(null, Grid);
        }

        // ------------------------------------------------------------------ category sheets
        private void WriteCategorySheet(CategoryTable t, int tabOrder)
        {
            WriteCategorySheet(t, _x.AddSheet(t.SheetName, tabOrder), _canceled);
        }

        /// <summary>Writes one category sheet into <paramref name="w"/> (any thread in fast mode).</summary>
        private void WriteCategorySheet(CategoryTable t, SheetWriter w, Func<bool> canceled)
        {
            WriteCategorySheet(t, w, canceled, null);
        }

        private void WriteCategorySheet(CategoryTable t, SheetWriter w, Func<bool> canceled, Action<double> rowProgress)
        {
            int n = t.Columns.Count;
            var widths = new double[n + 1];
            for (int c = 0; c < n; c++) widths[c] = Width(t.Columns[c].Header, t.Rows, c, t.Columns[c].Numeric, true);
            widths[n] = 14;
            w.ColumnWidths = widths;
            w.FrozenRows = 4;
            // The element's name stays in view while scrolling right: column B when it is the 'Name' parameter.
            if (n > 2 && string.Equals((t.Columns[1].Name ?? "").Trim(), "Name", StringComparison.OrdinalIgnoreCase)) w.FrozenColumns = 2;
            // 'All Elements': Category, Family and Type stay in view.
            if (n > 3 && t.SheetName == AllSheet) w.FrozenColumns = 3;
            w.IgnoreNumbersStoredAsText = true;          // IDs and numbers are the panel text on purpose: no green triangles
            w.SetPrintTitles(4, 4);
            int lastRow = 4 + t.Rows.Count;
            w.SetAutoFilter(4, 1, lastRow, n);
            if (t.Rows.Count > 0)
            {
                w.AddExpressionFormat("A5:" + XlsxWriter.ColumnName(n) + lastRow, "MOD(ROW(),2)=0", dxZebra);
                string plain = ColumnRuns(t.Columns, lastRow);
                if (plain.Length > 0) w.AddExpressionFormat(plain, "ROW()>0", dxGrid);
            }

            int parameters = t.Columns.Count(c => !c.Fixed);
            w.BeginRow(1, 18);
            w.Text(1, t.Category, sTitle);
            w.Link(n + 2, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, t.Rows.Count.ToString("N0", CultureInfo.InvariantCulture) + " element(s) | " + parameters.ToString("N0", CultureInfo.InvariantCulture) +
                      " parameter(s) in " + t.Tabs.ToString(CultureInfo.InvariantCulture) + " tab(s) | values exactly as the Navisworks Properties panel shows them" +
                      (t.SheetName == AllSheet ? ", except Length (m) / Area (m²) / Volume (m³) in the key columns: calculated from the '" + _o.PrimaryTab + "' tab text" : "") +
                      (t.ColumnsCut > 0 ? " | " + t.ColumnsCut + " column(s) over Excel's limit left out (Checks sheet)" : ""), sSub);

            w.BeginRow(3, 24);
            for (int c = 0; c < n; c++)
            {
                var col = t.Columns[c];
                w.Text(c + 1, col.GroupLabel, sGroup[col.Tint + 1, col.GroupStart ? 1 : 0]);
            }
            w.BeginRow(4, HeaderHeight(t.Columns, widths));
            for (int c = 0; c < n; c++) w.Text(c + 1, t.Columns[c].Header, sHeadRed[t.Columns[c].GroupStart ? 1 : 0]);

            for (int r = 0; r < t.Rows.Count; r++)
            {
                if ((r & 1023) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    if (rowProgress != null) rowProgress((double)r / Math.Max(1, t.Rows.Count));
                }
                // An explicit height on every row: one line with room to breathe (1.15: 27 pt), and a spreadsheet opening the file
                // does not have to measure every row (LibreOffice, 51,941 rows: 8.6 s to load instead of 50.7 s without heights).
                w.BeginRow(5 + r, 18);
                var row = t.Rows[r];
                for (int c = 0; c < n; c++)
                {
                    var col = t.Columns[c];
                    int g = col.GroupStart ? 1 : 0;
                    object v = row[c];
                    if (v is double) { w.Number(c + 1, (double)v, sCell[1, g, col.Numeric ? 1 : 0]); continue; }
                    string text = v as string;
                    if (string.IsNullOrEmpty(text))
                    {
                        // Blank = the element does not report it. Only group-start cells are written (their heavy left line).
                        if (g == 1) w.Text(c + 1, "", sCell[0, 1, 0]);
                        continue;
                    }
                    w.Text(c + 1, text, sCell[col.RightAlign ? 1 : 0, g, 0]);
                }
            }
            w.Close();
        }

        /// <summary>The data range minus the group-start columns, as space-separated ranges ("B5:K90 M5:Z90").</summary>
        private static string ColumnRuns(List<TableColumn> cols, int lastRow)
        {
            var parts = new List<string>();
            int start = -1;
            for (int c = 0; c <= cols.Count; c++)
            {
                bool plain = c < cols.Count && !cols[c].GroupStart;
                if (plain && start < 0) start = c;
                if (!plain && start >= 0)
                {
                    parts.Add(XlsxWriter.ColumnName(start + 1) + "5:" + XlsxWriter.ColumnName(c) + lastRow);
                    start = -1;
                }
            }
            return string.Join(" ", parts);
        }

        /// <summary>Header row tall enough for the longest wrapped caption (bold Tahoma measured at 1.25 x its length).</summary>
        private static double HeaderHeight(List<TableColumn> cols, double[] widths)
        {
            int lines = 2;
            for (int c = 0; c < cols.Count; c++)
            {
                double perLine = Math.Max(1.0, widths[c] - 1.71);
                int l = (int)Math.Ceiling((cols[c].Header ?? "").Length * 1.25 / perLine);
                if (l > lines) lines = l;
            }
            return Math.Min(6, lines) * 13.5 + 10;
        }

        private static CatStat Stat(string category, CategoryTable t, int source, bool rowMap)
        {
            return new CatStat
            {
                RowOf = rowMap ? RowMap(t) : null, Category = category, Sheet = t.SheetName, Rows = t.Rows.Count, Columns = t.Columns.Count, Notes = t.Notes, Source = source,
                Parameters = t.Columns.Count(c => !c.Fixed), Tabs = t.Tabs, ColumnsCut = t.ColumnsCut, CutNames = t.ColumnsCutNames,
                Index = t.Columns.Select((c, i) => new IndexEntry { Tab = c.Tab, Name = c.Name, Column = i + 1, Filled = c.Filled, Fixed = c.Fixed }).Where(x => !x.Fixed).ToList()
            };
        }

        // ------------------------------------------------------------------ Parameter Index
        /// <summary>
        /// One row per parameter column of every category sheet: how many elements carry a value (live COUNTA of the column),
        /// the fill rate and Empty / Partial / Full - parameters no element of a category reports are found at a glance.
        /// </summary>
        private int WriteParameterIndex(List<CatStat> stats, int tabOrder, string subtitle = null)
        {
            var w = _x.AddSheet(IndexSheet, tabOrder);
            w.ColumnWidths = new[] { 26.71, 22.71, 36.71, 9.71, 13.71, 13.71, 10.71, 12.71, 14.0 };
            int total = stats.Sum(x => x.Index.Count);
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.SetAutoFilter(3, 1, 3 + total, 8);
            w.BeginRow(1, 18);
            w.Text(1, "Parameter Index", sTitle);
            w.Link(10, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(2, null);
            w.Text(1, subtitle ?? "Every parameter column of every category sheet. Empty = no element on that sheet has a value; click a column letter to jump to it.", sSub);
            w.BeginRow(3, 30);
            string[] h = { "Category", "Tab", "Parameter", "Column", "Elements with a value", "Elements on the sheet", "Filled (%)", "Coverage" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);
            int row = 4;
            foreach (var st in stats)
            {
                string q = "'" + st.Sheet.Replace("'", "''") + "'!";
                foreach (var e in st.Index)
                {
                    int z = (row - 4) & 1;
                    string col = XlsxWriter.ColumnName(e.Column);
                    w.BeginRow(row, null);
                    w.Text(1, st.Category, sDataLeft[z, 0]);
                    w.Text(2, e.Tab, sDataLeft[z, 0]);
                    w.Text(3, e.Name, sDataLeft[z, 0]);
                    w.Link(4, st.Sheet, col + "4", col, sLinkCenter);
                    w.FormulaNumber(5, "COUNTA(" + q + col + "5:" + col + XlsxWriter.MaxRows + ")", e.Filled, sDataCenter[z]);
                    w.Number(6, st.Rows, sDataCenter[z]);
                    w.FormulaNumber(7, "IF(F" + row + "=0,0,E" + row + "/F" + row + ")", st.Rows == 0 ? 0 : (double)e.Filled / st.Rows, sPct[z]);
                    w.FormulaText(8, "IF(E" + row + "=0,\"Empty\",IF(E" + row + "=F" + row + ",\"Full\",\"Partial\"))",
                                  e.Filled == 0 ? "Empty" : e.Filled == st.Rows ? "Full" : "Partial", sDataCenter[z]);
                    row++;
                }
            }
            string sq = "H4:H" + Math.Max(4, row - 1);
            w.AddStatusTint(sq, "Empty", dxFail);
            w.AddStatusTint(sq, "Partial", dxReview);
            w.AddStatusTint(sq, "Full", dxPass);
            w.Close();
            return total;
        }

        /// <summary>BOQ text column (indented): the longest value + 3, between 9 and the house maximum of 45; a wide (CJK) character counts twice.</summary>
        private static double BoqWidth(string header, IEnumerable<string> values)
        {
            Func<string, int> len = x => (x ?? "").Sum(ch => ch >= '\u2E80' ? 2 : 1);
            int n = len(header);
            foreach (var v in values) n = Math.Max(n, len(v));
            return Math.Min(Math.Max(n + 3, 9) + 0.71, 45.0);
        }

        private static double Width(string header, List<object[]> rows, int c, bool numeric, bool headerWraps)
        {
            int len = headerWraps ? (int)Math.Ceiling((header ?? "").Length / 2.0) : (header ?? "").Length;
            int sample = Math.Min(rows.Count, 300);
            for (int r = 0; r < sample; r++)
            {
                object v = rows[r][c];
                int l = v is double ? 9 : ((v as string) ?? "").Length;
                if (l > len) len = l;
            }
            if (numeric) len = Math.Max(len, 9);
            return Math.Min(Math.Max(len + 2, 9) + 0.71, 45.0);   // house MAX_COL_WIDTH = 45
        }

        private Dictionary<string, string> AssignSheetNames(List<string> cats)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SummarySheet, BoqSheet, CheckSheet, MethodSheet, IndexSheet, "History", CatalogueSheet, CountsSheet, QualitySheet };
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in cats)
            {
                string s = new string(c.Where(ch => "[]:*?/\\".IndexOf(ch) < 0 && !char.IsControl(ch)).ToArray()).Trim().Trim('\'');
                if (s.Length == 0) s = "Unnamed";
                if (s.Length > 31) s = Cut(s, 31).TrimEnd();
                string cand = s;
                int k = 2;
                while (used.Contains(cand))
                {
                    string suf = " (" + k++ + ")";
                    cand = (s.Length + suf.Length > 31 ? Cut(s, 31 - suf.Length) : s) + suf;
                }
                used.Add(cand);
                map[c] = cand;
            }
            return map;
        }

        private static string Cut(string s, int len)
        {
            if (s.Length <= len) return s;
            if (char.IsHighSurrogate(s[len - 1])) len--;   // never split a surrogate pair
            return s.Substring(0, len);
        }

        // ------------------------------------------------------------------ BOQ
        private void WriteBoq(List<BoqRow> boq, ExportInput input, int tabOrder)
        {
            var w = _x.AddSheet(BoqSheet, tabOrder);
            w.ColumnWidths = new[] { 8.71, 16.71, 23.71, 16.71, 11.71, 11.71, 11.71, 45.0, 42.71, 11.71, 8.71, 14.0 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.SetAutoFilter(3, 1, 3 + boq.Count, 11);

            w.BeginRow(1, 18);
            w.Text(1, "Bill of Quantities (BOQ)", sTitle);
            w.Link(13, SummarySheet, "A1", "<- Summary", sLink);

            string[] heads = { "#", "Project Name", "Category", "Section#1", "Scope - 1", "Scope - 2", "Code", "Description", "Detail", "Qty", "Unit" };
            w.BeginRow(3, 30);
            for (int i = 0; i < heads.Length; i++) w.Text(i + 1, heads[i], sHead);

            string project = input.ProjectName ?? "";
            for (int r = 0; r < boq.Count; r++)
            {
                var b = boq[r];
                int z = r & 1;
                w.BeginRow(4 + r, null);
                w.Number(1, r + 1, sDataCenter[z]);
                w.Text(2, project, sDataLeft[z, 0]);
                w.Text(3, b.Category, sDataLeft[z, 0]);
                w.Text(4, project, sDataLeft[z, 0]);
                w.Text(5, "", sDataCenter[z]);
                w.Text(6, "", sDataCenter[z]);
                w.Text(7, b.Code, sDataCenter[z]);
                w.Text(8, b.Description, sDataLeft[z, 0]);
                w.Text(9, b.Detail, sDataLeft[z, 0]);
                w.Number(10, b.Qty, sDataCenter[z]);
                w.Text(11, b.Unit, sDataCenter[z]);
            }
            w.Close();
        }

        // ------------------------------------------------------------------ unit cross-check
        private sealed class UnitCheck
        {
            public int Compared;
            public int NotComparable;
            public List<string[]> Mismatches = new List<string[]>();
        }

        /// <summary>
        /// Two independent paths to the same quantity: the Navisworks display string (parsed)
        /// versus the raw stored double x the element's own model-unit factor.
        /// </summary>
        private static UnitCheck UnitCrossCheck(IEnumerable<ElementRecord> elements)
        {
            var u = new UnitCheck();
            foreach (var e in elements)
                foreach (var s in e.Sets)
                    foreach (var p in s.Props)
                    {
                        if (!p.RawSi.HasValue || p.Kind == QuantityKind.None) continue;
                        ParsedQuantity q;
                        if (!QuantityParser.TryParse(p.Text, out q) || q.IsBare || q.Kind != p.Kind) { u.NotComparable++; continue; }
                        u.Compared++;
                        double tol = 0.5 * Math.Pow(10, -q.Decimals) * q.ToSiFactor + 1e-9 + 1e-6 * Math.Abs(p.RawSi.Value);
                        if (Math.Abs(q.Si - p.RawSi.Value) > tol && u.Mismatches.Count < 100000)
                            u.Mismatches.Add(new[]
                            {
                                e.SourceRow.ToString(CultureInfo.InvariantCulture), e.Category, s.TabName, p.Name, p.Text,
                                p.RawSi.Value.ToString("0.######", CultureInfo.InvariantCulture)
                            });
                    }
            return u;
        }

        // ------------------------------------------------------------------ Check
        private void WriteCheck(List<CatStat> stats, ExportInput input, List<BoqRow> boq, UnitCheck uc, int tabOrder, Extras extras)
        {
            var w = _x.AddSheet(CheckSheet, tabOrder);
            w.ColumnWidths = new[] { 34.71, 18.71, 16.71, 14.71, 26.71, 30.71, 12.71, 12.71 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.Landscape = false;
            w.SetAutoFilter(3, 1, 3 + stats.Count, 4);   // TOTAL row stays outside the filter

            w.BeginRow(1, 18);
            w.Text(1, "Independent Row-Count Cross-Foot", sTitle);
            w.Link(6, SummarySheet, "A1", "<- Summary", sLink);

            w.BeginRow(3, 30);
            string[] h = { "Category", "Source rows (selection)", "Written rows", "Match" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);

            int row = 4;
            foreach (var s in stats)
            {
                int z = (row - 4) & 1;
                w.BeginRow(row, null);
                w.Text(1, s.Category, sDataLeft[z, 0]);
                w.Number(2, s.Source, sDataCenter[z]);
                string q = "'" + s.Sheet.Replace("'", "''") + "'";
                w.FormulaNumber(3, "COUNTA(" + q + "!A5:A" + XlsxWriter.MaxRows + ")", s.Rows, sDataCenter[z]);
                w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", s.Source == s.Rows ? "PASS" : "FAIL", sDataCenter[z]);
                row++;
            }
            int last = row - 1;
            int total = stats.Sum(x => x.Source);
            w.BeginRow(row, null);
            w.Text(1, "TOTAL (all categories)", sLabel);
            w.Number(2, total, sDataCenter[0]);
            w.FormulaNumber(3, "SUM(C4:C" + last + ")", stats.Sum(x => x.Rows), sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", total == stats.Sum(x => x.Rows) ? "PASS" : "FAIL", sDataCenter[0]);
            int totalRow = row;
            row += 2;

            row = WriteAccounting(w, row, input);

            // BOQ coverage.
            w.BeginRow(row++, 30);
            string[] h3 = { "BOQ coverage", "Elements written", "Elements in BOQ groups", "Match" };
            for (int i = 0; i < h3.Length; i++) w.Text(i + 1, h3[i], sHead);
            w.BeginRow(row, null);
            w.Text(1, "Every written element belongs to exactly one BOQ row", sDataLeft[0, 0]);
            w.FormulaNumber(2, "C" + totalRow, stats.Sum(x => x.Rows), sDataCenter[0]);
            int inBoq = boq.Sum(b => b.ElementCount);
            w.Number(3, inBoq, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", inBoq == stats.Sum(x => x.Rows) ? "PASS" : "FAIL", sDataCenter[0]);
            row += 2;

            row = WriteExtraChecks(w, row, extras);
            row = WriteColumnLimit(w, row, stats.Sum(x => x.ColumnsCut), stats.Where(x => x.ColumnsCut > 0).SelectMany(x => x.CutNames.Select(nm => x.Category + ": " + nm)));
            row = WriteCheckTail(w, row, input, uc);
            AddStatusTints(w, "B4:H" + Math.Max(4, row));
            w.Close();
        }

        /// <summary>Selection size (or elements found) = items read + items failed.</summary>
        private int WriteAccounting(SheetWriter w, int row, ExportInput input)
        {
            // Selection accounting (or, for the walk scopes, every element found).
            bool walked = input.Items != ItemScope.Selection;
            w.BeginRow(row++, 30);
            string[] h2 = { walked ? "Element accounting" : "Selection accounting", walked ? "Elements found" : "Selection size", "Exported + left out + failed", "Match" };
            for (int i = 0; i < h2.Length; i++) w.Text(i + 1, h2[i], sHead);
            w.BeginRow(row, null);
            w.Text(1, (walked ? "Every element found in scope (" + ItemsText(input) + ")" : "Every selected item") +
                      " is exported, left out (categories never exported) or reported as failed", sDataLeft[0, 0]);
            w.Number(2, input.SelectionSize, sDataCenter[0]);
            int accounted = input.Elements.Count + input.LeftOutCount + input.FailedReads.Count;
            w.Number(3, accounted, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", input.SelectionSize == accounted ? "PASS" : "FAIL", sDataCenter[0]);
            row++;
            // what was left out, per category (not an error: these categories are never exported)
            foreach (var kv in input.LeftOut)
            {
                w.BeginRow(row++, null);
                w.Text(1, "  of which left out: '" + kv.Key + "' (repeats the line geometry of an exported pipe, duct, fitting or conduit)", sDataLeft[0, 0]);
                w.Number(2, kv.Value, sDataCenter[0]);
            }
            return row + 1;

        }

        /// <summary>Columns left out at Excel's 16,384-column limit (must be 0), with their names.</summary>
        private int WriteColumnLimit(SheetWriter w, int row, int cut, IEnumerable<string> cutNames)
        {
            // Excel's column limit.
            w.BeginRow(row++, 30);
            string[] h8 = { "Excel column limit", "Columns left out", "Allowed", "Result" };
            for (int i = 0; i < h8.Length; i++) w.Text(i + 1, h8[i], sHead);
            w.BeginRow(row, null);
            w.Text(1, "Every (tab, property) column fits on its sheet (Excel: 16,384 columns per sheet)", sDataLeft[0, 0]);
            w.Number(2, cut, sDataCenter[0]);
            w.Number(3, 0, sDataCenter[0]);
            w.FormulaText(4, "IF(B" + row + "<=C" + row + ",\"PASS\",\"FAIL\")", cut == 0 ? "PASS" : "FAIL", sDataCenter[0]);
            row++;
            foreach (var nm in cutNames)
            {
                w.BeginRow(row++, null);
                w.Text(1, nm, sDataLeft[0, 0]);
            }
            return row + 1;

        }

        /// <summary>Unit cross-check, value formatting per data type, timings, mismatch samples, failed reads.</summary>
        private int WriteCheckTail(SheetWriter w, int row, ExportInput input, UnitCheck uc)
        {
            // Unit cross-check.
            w.BeginRow(row++, 30);
            string[] h4 = { "Unit cross-check (Length / Area / Volume / Angle)", "Values compared", "Mismatches", "Result" };
            for (int i = 0; i < h4.Length; i++) w.Text(i + 1, h4[i], sHead);
            w.BeginRow(row, 42);
            w.Text(1, "Displayed text (parsed) vs raw stored value x model-unit factor (angles: radians -> degrees); tolerance = display rounding", sDataLeft[0, 0]);
            w.Number(2, uc.Compared, sDataCenter[0]);
            w.Number(3, uc.Mismatches.Count, sDataCenter[0]);
            w.FormulaText(4, "IF(C" + row + ">0,\"FAIL\",IF(B" + row + "=0,\"INFO\",\"PASS\"))", uc.Mismatches.Count > 0 ? "FAIL" : uc.Compared == 0 ? "INFO" : "PASS", sDataCenter[0]);
            row++;
            w.BeginRow(row++, null);
            w.Text(1, "Typed values not comparable (bare or unrecognised display text): " + uc.NotComparable.ToString(CultureInfo.InvariantCulture) +
                      (uc.Compared == 0 ? ". INFO = nothing to compare: this model holds its lengths, areas and volumes as text, not as numbers with a unit." : ""), sSub);

            // Value formatting per Navisworks data type.
            if (input.FormatStats.Count > 0 && !input.FastMode)
            {
                row++;
                w.BeginRow(row++, 30);
                string[] h6 = { "Value formatting (Navisworks data type)", "Values", "Navisworks panel formatter", "Other path", "Result" };
                for (int i = 0; i < h6.Length; i++) w.Text(i + 1, h6[i], sHead);
                int firstFmt = row;
                foreach (var f in input.FormatStats)
                {
                    int z = (row - firstFmt) & 1;
                    w.BeginRow(row, null);
                    w.Text(1, f.DataType, sDataLeft[z, 0]);
                    w.Number(2, f.Values, sDataCenter[z]);
                    w.Number(3, f.PanelFormatter, sDataCenter[z]);
                    w.Number(4, f.PrettyPrint + f.Fallback, sDataCenter[z]);
                    w.FormulaText(5, "IF(B" + row + "=C" + row + ",\"PASS\",\"REVIEW\")", f.Values == f.PanelFormatter ? "PASS" : "REVIEW", sDataCenter[z]);
                    row++;
                }
                w.BeginRow(row++, null);
                w.Text(1, "PASS = every value of that type was formatted by Navisworks' own Properties-panel formatter (LcOaData.ConvertAndPrettyPrint). " +
                          "REVIEW = some values needed LcOaData.PrettyPrint or the plugin fallback - see Method sheet section 4.", sSub);
            }
            else if (input.FormatStats.Count > 0)
            {
                row++;
                w.BeginRow(row++, 42);
                string[] h7 = { "Value formatting - FAST MODE (Navisworks data type)", "Values", "Navisworks panel formatter", "Fast path (direct read)",
                                "Fast values compared with formatter", "Mismatches", "Other path", "Result" };
                for (int i = 0; i < h7.Length; i++) w.Text(i + 1, h7[i], sHead);
                int firstFmt = row;
                foreach (var f in input.FormatStats)
                {
                    int z = (row - firstFmt) & 1;
                    w.BeginRow(row, null);
                    w.Text(1, f.DataType + (f.FastDisabled ? " (fast path switched off after a mismatch)" : ""), sDataLeft[z, 0]);
                    w.Number(2, f.Values, sDataCenter[z]);
                    w.Number(3, f.PanelFormatter, sDataCenter[z]);
                    w.Number(4, f.FastPath, sDataCenter[z]);
                    w.Number(5, f.FastVerified, sDataCenter[z]);
                    w.Number(6, f.FastMismatches, sDataCenter[z]);
                    w.Number(7, f.PrettyPrint + f.Fallback, sDataCenter[z]);
                    bool ok = f.FastMismatches == 0 && f.PrettyPrint + f.Fallback == 0;
                    w.FormulaText(8, "IF(AND(F" + row + "=0,G" + row + "=0),\"PASS\",IF(F" + row + ">0,\"FAIL\",\"REVIEW\"))",
                        ok ? "PASS" : (f.FastMismatches > 0 ? "FAIL" : "REVIEW"), sDataCenter[z]);
                    row++;
                }
                w.BeginRow(row++, 42);
                w.Text(1, (input.VerifyAll
                              ? "Full verification run: EVERY fast-path value was also formatted by Navisworks and compared. "
                              : "Sampled verification: the first 500 fast values of each type and every 50th after that were also formatted by Navisworks and compared. ") +
                          "PASS = no difference. FAIL = at least one difference: the Navisworks text was used for that value and the fast path was switched " +
                          "off for that type, but earlier unsampled values of that type may differ - re-run without Fast mode.", sSub);
                foreach (var m in input.FastMismatchSamples.Take(20))
                {
                    w.BeginRow(row++, null);
                    w.Text(1, m, sDataLeft[0, 0]);
                }
            }

            // Measured timings (fast mode).
            if (input.FastMode && input.Timings.Count > 0)
            {
                row++;
                w.BeginRow(row++, 30);
                w.Text(1, "Timing (measured)", sHead);
                w.Text(2, "Seconds", sHead);
                foreach (var t in input.Timings)
                {
                    w.BeginRow(row++, null);
                    w.Text(1, t.Key, sDataLeft[0, 0]);
                    w.Number(2, Math.Round(t.Value, 2), sDataCenter[0]);
                }
                w.BeginRow(row++, null);
                w.Text(1, "Saving the workbook is timed after this sheet is written - see the .log.txt next to the workbook.", sSub);
            }

            if (uc.Mismatches.Count > 0)
            {
                row++;
                w.BeginRow(row++, 30);
                string[] h5 = { "Mismatch sample: Source Row #", "Category", "Tab", "Property", "Displayed", "Raw x unit factor (SI)" };
                for (int i = 0; i < h5.Length; i++) w.Text(i + 1, h5[i], sHead);
                foreach (var m in uc.Mismatches.Take(50))
                {
                    w.BeginRow(row++, null);
                    for (int i = 0; i < m.Length; i++) w.Text(i + 1, m[i], sDataLeft[0, 0]);
                }
            }

            if (input.FailedReads.Count > 0)
            {
                row++;
                w.BeginRow(row++, 30);
                w.Text(1, "Items that failed to read", sHead);
                foreach (var f in input.FailedReads.Take(500))
                {
                    w.BeginRow(row++, null);
                    w.Text(1, f, sDataLeft[0, 0]);
                }
            }
            return row;
        }

        /// <summary>PASS / FAIL / REVIEW cells get the house status tint; the word stays in the cell.</summary>
        private void AddStatusTints(SheetWriter w, string sqref)
        {
            w.AddStatusTint(sqref, "PASS", dxPass);
            w.AddStatusTint(sqref, "FAIL", dxFail);
            w.AddStatusTint(sqref, "REVIEW", dxReview);
        }

        // ------------------------------------------------------------------ Method
        private void WriteMethod(List<CatStat> stats, ExportInput input, List<BoqRow> boq, UnitCheck uc, int tabOrder, Extras extras)
        {
            var w = _x.AddSheet(MethodSheet, tabOrder);
            w.ColumnWidths = new[] { 110.71 };
            w.Landscape = false;
            int row = 1;
            Action<string, int, double?> line = (text, style, h) => { w.BeginRow(row++, h); w.Text(1, text, style); };
            Action blank = () => row++;
            Action<string> head = s => { blank(); line(s, sMethodHead, 18); };
            Action<string> para = s => line(s, sMethodText, EstimateHeight(s, 110));

            line("Method & Assumptions", sTitle, 18);
            blank();
            para("Source: live Navisworks model, via the CategoryParameterExport plugin (version " + (input.PluginVersion ?? "?") +
                 ") 'Export Category Parameters' command. Source file: " + (input.SourceFile ?? "Not stated") + ".");

            head("0. Items exported");
            para("Items: " + ItemsText(input) + ".");
            para(LeftOutText(input));
            if (input.CategoryNote != null) para("Categories: " + input.CategoryNote);
            if (input.Items != ItemScope.Selection)
                para("The model tree is walked from " + (input.Items == ItemScope.WholeModel ? "every model's root" : "each selected item (a selected item inside another " +
                     "selected item is walked once)") + ". Level: " + DetailText(input) + ". File, layer and group (collection) nodes are opened; the first node below them that is none of " +
                     "these - a composite object, an instance, a geometry item - is one element (one row). Unless the level is 'First Object', a node is also opened when it " +
                     "is an IFC container, is named like its file, holds objects with data of their own or is the only branch of its file. Parts inside an element (geometry, nested family instances) are part of " +
                     "that element's row only through the element's own properties. " + (input.ItemsNote ?? ""));

            head("1. Category grouping");
            para("Each element's sheet is decided by the element's own properties, read directly from the model, first match wins: (1) " +
                 CategoryResolver.RuleElementTab + "; (2) " + CategoryResolver.RuleCategoryTab + "; (3) " + CategoryResolver.RuleAnyTab + "; (4) for an element that does not come from Revit, from its '" + SourceRules.Tab + "' tab: the IFC class, else the layer, else the kind of object" +
                 "; otherwise the element goes to '" + _o.UnclassifiedCategory + "' - a disclosed fallback, never a guess.");
            foreach (var g in input.Elements.GroupBy(e => e.CategorySource).OrderBy(g => g.Key, StringComparer.Ordinal))
                para("    " + g.Key + ": " + g.Count().ToString(CultureInfo.InvariantCulture) + " element(s).");

            head("2. Column layout: grouped by property set");
            para("Every category sheet has two header rows. Row 3 groups columns by their Navisworks property-set (tab) name - '" + _o.PrimaryTab +
                 "' always first, every other set alphabetical (A-Z). Row 4 is the filterable column header: the property name, in the order Navisworks " +
                 "reported it within that set (a property first seen on a later element is appended at the end of its set). Two sets exposing a property " +
                 "of the same name appear as two separate columns, each under its own group. The fixed 'Category' column (first) and 'Source Row #' column " +
                 "(last, a number: the item's 1-based position in the export - the Navisworks selection order, or the model tree order when the elements " +
                 "were found by walking the model) sit outside this grouping. " +
                 (_o.ExcludeCategoryTab
                     ? "The raw '" + _o.CategoryTab + "' tab is excluded because it is already represented by the 'Category' column. "
                     : "The '" + _o.CategoryTab + "' tab is exported like every other tab (nothing the Properties panel shows is dropped). ") +
                 "Adjacent sets use two light tints plus a heavier left border - no merged cells.");

            head("2a. Sheet layout");
            para("Row 1: category; row 2: element and parameter counts; row 3: tab groups; row 4: the filterable header (frozen with rows 1-3; " +
                 "the 'Name' column is frozen too when it is the first parameter). Text is left-aligned; a column whose values all read as numbers " +
                 "(first 200 values: digits with an optional unit, e.g. IDs or '3,300 m') is right-aligned - display only, every value stays the " +
                 "panel text. The alternate-row tint and the cell grid are conditional formats over the table, so they stay in step after sorting " +
                 "and blank cells (property not reported) are not written - smaller and faster files. Excel's 'number stored as text' marker is " +
                 "switched off on these sheets: IDs and numbers are kept as text on purpose (no precision loss).");
            para("The Parameter Index sheet lists every parameter column of every category sheet with the elements that carry a value (live " +
                 "COUNTA of that column), the fill rate and Empty / Partial / Full. Empty means no element on that sheet has a value for it.");

            head("2b. Repeated property tabs (composite elements)");
            para("Some elements report the same tab more than once (e.g. one per sub-part). Each repeat is kept: the 2nd and later occurrence of a property " +
                 "on the same element is suffixed ' #2', ' #3'... under the same tab group, instead of being collapsed into one cell. Elements with fewer " +
                 "occurrences show blank in the unused '#N' columns.");

            head("3. Column policy - no pruning");
            para("Every (tab, property) pair found on any element of a category is a column, including columns blank for every element. A blank cell means " +
                 "that element did not report the property.");

            head("4. Values, units and numeric conversion");
            para("Parameter scope (chosen when the export was started): " + ScopeText(input) + ".");
            if (input.Scope == ParameterScope.SelectedParameters && input.SelectedParameters != null)
            {
                para("Selected parameters (tab > parameter), in the order they were listed in the picker. A parameter that repeats on one " +
                     "element (' #2', ' #3' columns) is exported with all its occurrences:");
                foreach (var g in input.SelectedParameters.GroupBy(k => k.Tab))
                    para("    " + g.Key + ": " + string.Join(" | ", g.Select(k => k.Name)));
            }
            if (input.FastMode)
                para("FAST MODE: text, identifier, integer and yes/no values were read directly from Navisworks instead of through its formatter " +
                     "(text containing line breaks or other control characters always goes through the formatter). " +
                     (input.VerifyAll ? "Every such value was also formatted by Navisworks and compared. "
                                      : "The first 500 values of each type and every 50th after that were also formatted by Navisworks and compared. ") +
                     "Lengths, areas, volumes, angles, decimals and references always use the Navisworks formatter. The tab list is fetched once per " +
                     "element and the category sheets are prepared on several processor cores. Results per data type: Checks sheet.");
            para("Property tabs: " + (input.PropertySourceNote ?? "Not stated") + ". Tab and property names are written exactly as Navisworks shows them (no trimming).");
            para("Values: every value, whatever its data type (text, number, yes/no, length, area, volume, angle, date, reference/constant, point), is " +
                 "converted to text by Navisworks' own formatter LcOaData.ConvertAndPrettyPrint(value, element model unit, radians, unit label on) - the " +
                 "same formatting the Properties panel uses, into this session's display units (" + (input.DisplayUnitsNote ?? "Not stated") + "). If that " +
                 "call fails, LcOaData.PrettyPrint is used, then a per-type fallback; the Checks sheet counts each path per data type. A typed " +
                 "length/area/volume/angle is never written without its unit: if a formatter returns a bare number it is re-formatted from the raw value.");
            if (!_o.ConvertQuantityColumnsToNumbers)
                para("No numeric conversion: every cell, Length / Area / Volume included, is the exact Properties-panel text (e.g. '2,455 m'). " +
                     "Quantities are computed only for the BOQ sheet (section 6). Outcomes per category:");
            else
            para("Only columns named " + string.Join(" / ", _o.QuantityColumnNames) + " are candidates for conversion to a real number: when every populated value " +
                 "carries the same recognised unit suffix, the number is stored exactly as displayed and the unit moves to the header. " +
                 (_o.AssumeBareNumbersAreFeet
                     ? "When every populated value is a bare number, it is treated as Revit's internal decimal-feet value and converted to m / m² / m³, " +
                       "marked '(calculated)' in the header - an assumption valid for Revit-authored models only."
                     : "Bare-number columns are kept as text (feet assumption switched off).") +
                 " Mixed or unrecognised units keep the whole column as text, verbatim. Outcomes per category:");
            foreach (var s in stats)
            {
                para("Category '" + s.Category + "' -> sheet '" + s.Sheet + "' (" + s.Rows + " rows, " + s.Columns + " columns).");
                foreach (var n in s.Notes) para("    " + n);
            }
            para("Unit source for the independent cross-check (Checks sheet): " +
                 string.Join("; ", input.Elements.GroupBy(e => e.UnitSource ?? "n/a").OrderBy(g => g.Key, StringComparer.Ordinal)
                     .Select(g => g.Key + ": " + g.Count() + " element(s)")) +
                 ". Document units: " + (input.DocumentUnits ?? "Not stated") + ".");

            head("5. Element IDs and text");
            para("Every value except the converted quantity columns is stored as text, so long element IDs never lose precision. Text longer than " +
                 "Excel's 32,767-character cell limit is cut at the limit (count reported on the Summary sheet).");

            head("6. BOQ (Bill of Quantities) - algorithms and disclosed defaults");
            para("Every rule below is a design default of this plugin, not a specification taken from any project document - see Core/BoqBuilder.cs.");
            para("    Grouping key: Category + Description + Detail; elements sharing all three are one BOQ row.");
            para("    Description: de-duplicated join (' - ') of " + string.Join(" / ", BoqBuilder.DescriptionParams) +
                 " (" + OwnTabsText() + "; Name: '" + _o.PrimaryTab + "', else '" + _o.ItemTab + "' - the Navisworks node's own name - else '" +
                 string.Join("' / '", _o.OwnTypeTabs) + "'); falls back to the category name.");
            para("    Detail: first non-blank of " + string.Join(" -> ", BoqBuilder.DetailParams) + " (" + OwnTabsText() + "); blank if none.");
            para("    Code: sequential per category, 4 digits, prefix from a fixed table (BoqBuilder.CategoryCodePrefixes) or generated from the category name.");
            para("    Qty/Unit: total LENGTH (m) only for categories " + string.Join(", ", BoqBuilder.LengthCategories.OrderBy(x => x)) +
                 " and total AREA (m2) only for " + string.Join(", ", BoqBuilder.AreaCategories.OrderBy(x => x)) +
                 ", and only when every element in the group has a parsable 'Length' / 'Area' on the '" + _o.PrimaryTab + "' tab; otherwise total VOLUME (m3) " +
                 "when every element has a parsable '" + _o.PrimaryTab + "' tab 'Volume'; otherwise an element COUNT (pcs). All-or-nothing per group: one element " +
                 "missing the value drops the whole group to the next rule. Suffixed values are converted to the base unit" +
                 (_o.AssumeBareNumbersAreFeet ? "; bare numbers are assumed Revit-internal feet" : "; bare numbers are not accepted") +
                 ". Sums rounded to 1 decimal place (calculated).");
            para("    BOQ: " + boq.Count + " rows from " + boq.Sum(b => b.ElementCount) + " elements. Method used, by row count: " +
                 string.Join("; ", boq.GroupBy(b => b.Method).OrderBy(g => g.Key).Select(g => g.Key + " x" + g.Count())) + ".");

            head("7. Checks");
            para("The Checks sheet cross-foots, with live formulas where possible: rows per category against the rows actually present on each sheet; " +
                 "selection size (or elements found) against items read plus items failed; elements written against elements in BOQ groups; columns left " +
                 "out at Excel's 16,384-column limit (must be 0); and every typed " +
                 "length/area/volume display string against an independent computation (raw stored value x element model-unit factor). " +
                 uc.Compared + " values compared, " + uc.Mismatches.Count + " mismatches.");
            WriteExtraMethod(input, extras, "8", head, para);
            w.Close();
        }

        private static string DetailText(ExportInput input)
        {
            return input.Detail == ElementDetail.FirstObject ? "Navisworks 'First Object' level"
                 : input.Detail == ElementDetail.EveryPart ? "every part down to the last level; Revit elements whole, with their nested elements"
                 : "one row per object, wrappers and assemblies opened";
        }

        public static string ItemsText(ExportInput input)
        {
            switch (input.Items)
            {
                case ItemScope.WholeModel:
                    return "Whole model - every element of every model in the document (" + DetailText(input) + ")";
                case ItemScope.BelowSelection:
                    return "Every element at or below the " + input.SelectedItems.ToString("N0", CultureInfo.InvariantCulture) +
                           " selected item(s) (" + DetailText(input) + ")";
                default:
                    return "The selected items exactly as selected (" + input.SelectionSize.ToString("N0", CultureInfo.InvariantCulture) + ")";
            }
        }

        public static string ScopeText(ExportInput input)
        {
            const string boqNote = " The category rule and the BOQ (Description, Detail, quantities) still read the few named properties " +
                                   "they need, so the BOQ is identical to an all-tabs export; those values are not written to the category sheets.";
            switch (input.Scope)
            {
                case ParameterScope.ElementTabOnly:
                    return "'Element' tab only - the category sheets carry only the Element tab's parameters." + boqNote;
                case ParameterScope.SelectedParameters:
                    int n = input.SelectedParameters == null ? 0 : input.SelectedParameters.Count;
                    return "Selected parameters only - " + n + " (tab, parameter) pair(s) chosen in the parameter picker; the list is on the " +
                           "Method & Assumptions sheet." + boqNote;
                default:
                    return "All tabs - every tab the Navisworks Properties panel shows";
            }
        }

        private static double? EstimateHeight(string s, int widthChars)
        {
            int lines = Math.Max(1, (int)Math.Ceiling((s ?? "").Length / (widthChars * 1.05)));
            return lines <= 1 ? (double?)null : 14.5 * lines + 3;
        }

        // ------------------------------------------------------------------ Summary
        private void WriteSummary(List<CatStat> stats, ExportInput input, List<BoqRow> boq, UnitCheck uc, Extras extras, ExportResult result)
        {
            var w = _x.AddSheet(SummarySheet, 0);
            w.ColumnWidths = new[] { 44.71, 45.0, 30.0, 10.71 };
            w.Landscape = false;
            int row = 1;
            w.BeginRow(row++, 18);
            w.Text(1, "Category Parameter Export - Consolidated", sTitle);
            row++;

            Action<string, string> kv = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Text(2, v, sValueWrap); };
            Action<string, double> kn = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Number(2, v, sValueNum); };

            kv("Source", "CategoryParameterExport Navisworks plugin v" + (input.PluginVersion ?? "?") + ", live model export");
            kv("Source file", input.SourceFile ?? "Not stated");
            kv("Project name (from file name)", input.ProjectName ?? "");
            kv("Items", ItemsText(input));
            if (input.CategoryNote != null) kv("Categories", input.CategoryNote);
            kv("Parameter scope", ScopeText(input));
            kv("Mode", input.FastMode
                ? "Fast mode" + (input.VerifyAll ? " with every fast value verified" : " (sampled verification)") + " - fast-path results and measured timings on the Checks sheet"
                : "Standard mode - every value through the Navisworks Properties-panel formatter");
            kv("Property tabs read", input.PropertySourceNote ?? "Not stated");
            kv("Exported (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            kn("Categories included", stats.Count);
            kn("Parameter columns (all category sheets)", stats.Sum(s => s.Parameters));
            if (input.Items == ItemScope.BelowSelection) kn("Items selected", input.SelectedItems);
            kn(input.Items == ItemScope.Selection ? "Total elements requested (selection size)" : "Total elements found in scope", input.SelectionSize);
            kn("Total elements read successfully", input.Elements.Count + input.LeftOutCount);
            kn("Left out - categories never exported (" + string.Join(", ", _o.ExcludedCategories) + ")", input.LeftOutCount);
            kn("Total elements that failed to read", input.FailedReads.Count);
            kn("Total rows written across all category sheets", stats.Sum(s => s.Rows));
            {
                // Overall result: FAIL if any Checks cell says FAIL, else REVIEW if any says REVIEW, else PASS.
                bool anyFail = extras.Fail || uc.Mismatches.Count > 0 || input.SelectionSize != input.Elements.Count + input.LeftOutCount + input.FailedReads.Count ||
                               stats.Any(s => s.Source != s.Rows) || boq.Sum(b => b.ElementCount) != stats.Sum(s => s.Rows) ||
                               input.FormatStats.Any(f => f.FastMismatches > 0) || stats.Any(s => s.ColumnsCut > 0);
                bool anyReview = input.FastMode
                    ? input.FormatStats.Any(f => f.PrettyPrint + f.Fallback > 0)
                    : input.FormatStats.Any(f => f.Values != f.PanelFormatter);
                string cached = result.Overall = anyFail ? "FAIL" : anyReview ? "REVIEW" : "PASS";
                string rng = "'" + CheckSheet + "'!A:H";
                w.BeginRow(row, null);
                w.Text(1, "Checks - overall result", sLabel);
                w.FormulaText(2, "IF(COUNTIF(" + rng + ",\"FAIL\")>0,\"FAIL\",IF(COUNTIF(" + rng + ",\"REVIEW\")>0,\"REVIEW\",\"PASS\"))", cached, sValue);
                AddStatusTints(w, "B" + row);
                row++;
            }
            kv("Grand-total cross-foot", "See Checks sheet, row 'TOTAL (all categories)' - live formula");
            kv("BOQ rows", boq.Count.ToString(CultureInfo.InvariantCulture) + " - see BOQ sheet and Method & Assumptions section 6");
            kv("Unit cross-check", uc.Compared + " values compared, " + uc.Mismatches.Count + " mismatches (Checks sheet)");
            if (_x.TruncatedCells > 0) kn("Cells cut at Excel's 32,767-character limit", _x.TruncatedCells);
            kv("Language", "English throughout. Source parameter values keep their original text.");
            row++;

            int headRow = row;
            w.SetPrintTitles(headRow, headRow);
            w.BeginRow(row++, 24);
            string[] h = { "Sheet", "Contents", "Sort / filter scope", "Rows" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);

            Action<string, string, string, double?> entry = (sheet, contents, scope, rows) =>
            {
                w.BeginRow(row++, null);
                w.Link(1, sheet, "A1", sheet, sLinkCell);
                w.Text(2, contents, sDataLeft[0, 0]);
                w.Text(3, scope, sDataLeft[0, 0]);
                if (rows.HasValue) w.Number(4, rows.Value, sDataCenter[0]); else w.Text(4, "", sDataCenter[0]);
            };
            string order = input.Items == ItemScope.Selection ? "Selection order, filter on row 4" : "Model tree order, filter on row 4";
            foreach (var s in stats)
                entry(s.Sheet, s.Category + ": " + s.Parameters.ToString("N0", CultureInfo.InvariantCulture) + " parameters, " +
                               s.Tabs.ToString(CultureInfo.InvariantCulture) + " tabs", order, s.Rows);
            entry(BoqSheet, "Bill of quantities: one row per unique Category + Description + Detail, Qty summed across every matching element",
                "Category order, then Description, then Detail", boq.Count);
            entry(IndexSheet, "Every parameter of every category: elements with a value, fill rate, Empty / Partial / Full (finds parameters no element carries)",
                "Category, then sheet column order; filter on row 3", stats.Sum(s => s.Index.Count));
            foreach (var x in extras.Register) entry(x.Sheet, x.Contents, x.Order, x.Rows);
            entry(CheckSheet, "Row-count, selection, BOQ-coverage, column-limit and unit cross-checks (PASS/FAIL formulas)", "n/a", null);
            entry(MethodSheet, "How this workbook was built, every default and assumption", "n/a", null);
            w.Close();
        }

        private sealed class CatStat
        {
            public string Category;
            public string Sheet;
            public int Rows;
            public int Columns;
            public int Source;
            public List<string> Notes;
            public int Parameters, Tabs, ColumnsCut;
            public List<string> CutNames;
            public List<IndexEntry> Index;
            public Dictionary<int, int> RowOf;       // Source Row # -> sheet row (Type Catalogue links only)
        }

        private sealed class IndexEntry
        {
            public string Tab, Name;
            public int Column, Filled;
            public bool Fixed;
        }
    }
}

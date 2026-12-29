using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    public sealed class LinkTableResult
    {
        public string Path;
        public int ElementsRead;
        public int RowsWritten;
        public int WithoutKey;
        public int DuplicateKeys;     // extra occurrences left out (the first one is kept)
        public int BoqRows;
        public string SavedUnderNewName;
    }

    /// <summary>
    /// DataTools link table: one row per element keyed by its Item GUID, with the element's BOQ line (code,
    /// description, detail, unit) and empty columns to fill in Excel. Navisworks DataTools reads the 'AVA_Link'
    /// sheet through ODBC and shows the columns as a property tab on every matching item.
    /// </summary>
    public sealed class LinkTableBuilder
    {
        public const string SummarySheet = "Summary";
        public const string LinkSheet = "AVA_Link";      // ODBC table name: [AVA_Link$]
        public const string CheckSheet = "Checks";
        public const string MethodSheet = "Method & Assumptions";
        public const string KeyTab = "Item";
        public const string KeyProperty = "GUID";
        public const string KeyColumn = "NW_GUID";
        public const string LinkName = "AVA BOQ";

        /// <summary>The SQL for the DataTools link (the GUID is matched per item; 'Use prepared SQL' left ticked).</summary>
        public static readonly string Sql = "SELECT * FROM [" + LinkSheet + "$] WHERE " + KeyColumn + " = %prop(\"" + KeyTab + "\", \"" + KeyProperty + "\");";

        // Column name (ODBC-safe: letters, digits, underscore), display name in the Properties tab, filled by.
        private static readonly string[,] Columns =
        {
            { KeyColumn, "", "Plugin (key - do not edit)" },
            { "Category", "Category", "Plugin" },
            { "BOQ_Code", "BOQ Code", "Plugin" },
            { "BOQ_Description", "BOQ Description", "Plugin" },
            { "BOQ_Detail", "BOQ Detail", "Plugin" },
            { "BOQ_Unit", "BOQ Unit", "Plugin" },
            { "Package", "Package", "You (optional)" },
            { "Cost_Code", "Cost Code", "You (optional)" },
            { "Unit_Rate", "Unit Rate", "You (optional)" },
            { "Status", "Status", "You (optional)" },
            { "Notes", "Notes", "You (optional)" },
            { "Source_Row", "", "Plugin (position in the Navisworks selection)" }
        };
        private static readonly double[] Widths = { 38.71, 24.71, 12.71, 40.71, 30.71, 10.71, 16.71, 14.71, 12.71, 12.71, 30.71, 12.71 };

        private readonly ExportOptions _o;
        private readonly Action<string, double> _progress;
        private readonly Func<bool> _canceled;
        private XlsxWriter _x;
        private int sTitle, sLink, sLinkCell, sLabel, sValue, sValueWrap, sHead, sText, sMono, sMethodHead;
        private int dxPass, dxFail, dxReview;
        private readonly int[] sLeft = new int[2], sCenter = new int[2];

        public LinkTableBuilder(ExportOptions options, Action<string, double> progress, Func<bool> canceled)
        {
            _o = options ?? new ExportOptions();
            _progress = progress ?? ((s, d) => { });
            _canceled = canceled ?? (() => false);
        }

        private sealed class LinkRow
        {
            public ElementRecord E;
            public string Key;
            public BoqRow Boq;
        }

        public LinkTableResult Build(ExportInput input, string path)
        {
            // Category and BOQ exactly as Export Category Parameters builds them.
            foreach (var e in input.Elements) CategoryResolver.Resolve(e, _o);
            var byCat = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            foreach (var e in input.Elements)
            {
                List<ElementRecord> l;
                if (!byCat.TryGetValue(e.Category, out l)) { l = new List<ElementRecord>(); byCat[e.Category] = l; }
                l.Add(e);
            }
            var cats = byCat.Keys.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ThenBy(c => c, StringComparer.Ordinal).ToList();
            var boq = BoqBuilder.Build(cats, byCat, _o);
            var lineOf = new Dictionary<ElementRecord, BoqRow>();
            foreach (var b in boq) foreach (var m in b.Members) lineOf[m] = b;

            var result = new LinkTableResult { Path = path, ElementsRead = input.Elements.Count, BoqRows = boq.Count };
            var rows = new List<LinkRow>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var noKey = new List<ElementRecord>();
            var dups = new List<string>();
            foreach (var e in input.Elements.OrderBy(x => x.SourceRow))
            {
                var p = e.Find(KeyProperty, KeyTab, true);
                string key = p == null ? "" : p.Text.Trim();
                if (key.Length == 0) { noKey.Add(e); continue; }
                if (!seen.Add(key)) { dups.Add(key + " (Source Row #" + e.SourceRow + ")"); continue; }
                BoqRow b;
                lineOf.TryGetValue(e, out b);
                rows.Add(new LinkRow { E = e, Key = key, Boq = b });
            }
            result.RowsWritten = rows.Count;
            result.WithoutKey = noKey.Count;
            result.DuplicateKeys = dups.Count;

            string tmp = path + ".partial";
            try
            {
                using (_x = new XlsxWriter(tmp))
                {
                    _x.Title = "DataTools Link Table";
                    RegisterStyles();
                    WriteLink(rows);
                    WriteChecks(input, result, rows, noKey, dups);
                    WriteMethod(input, result);
                    WriteSummary(input, result);
                    _progress("Saving workbook", 0.97);
                    _x.Close();
                }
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

        private void RegisterStyles()
        {
            sTitle = _x.RegisterStyle(new CellStyle { FontSize = 14, Bold = true, FontColor = WorkbookBuilder.Red });
            sLink = _x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true });
            sLinkCell = _x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true, BorderColor = WorkbookBuilder.Grid, VCenter = true });
            sLabel = _x.RegisterStyle(new CellStyle { Bold = true, FontColor = WorkbookBuilder.Muted, VCenter = true });
            sValue = _x.RegisterStyle(new CellStyle { VCenter = true });
            sValueWrap = _x.RegisterStyle(new CellStyle { VCenter = true, Wrap = true });
            sText = _x.RegisterStyle(new CellStyle { Wrap = true, VCenter = true });
            sMono = _x.RegisterStyle(new CellStyle { Wrap = true, VCenter = true, BorderColor = WorkbookBuilder.Grid, FillColor = WorkbookBuilder.Zebra });
            sMethodHead = _x.RegisterStyle(new CellStyle { Bold = true, FontSize = 12.5, FontColor = WorkbookBuilder.Ink });
            sHead = _x.RegisterStyle(new CellStyle
            {
                FontSize = 11, Bold = true, FontColor = WorkbookBuilder.White, FillColor = WorkbookBuilder.Red,
                BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, Wrap = true
            });
            for (int z = 0; z < 2; z++)
            {
                string fill = z == 1 ? WorkbookBuilder.Zebra : null;
                sLeft[z] = _x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, Wrap = true, FillColor = fill });
                sCenter[z] = _x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, FillColor = fill });
            }
            dxPass = _x.RegisterDxfFill(WorkbookBuilder.StatusPass);
            dxFail = _x.RegisterDxfFill(WorkbookBuilder.StatusFail);
            dxReview = _x.RegisterDxfFill(WorkbookBuilder.StatusReview);
        }

        private void Tints(SheetWriter w, string sqref)
        {
            w.AddStatusTint(sqref, "PASS", dxPass);
            w.AddStatusTint(sqref, "FAIL", dxFail);
            w.AddStatusTint(sqref, "REVIEW", dxReview);
        }

        // ------------------------------------------------------------------ link sheet (ODBC table)
        private void WriteLink(List<LinkRow> rows)
        {
            // Row 1 = column names, data from row 2, nothing else on the sheet: ODBC reads the whole used range
            // as the table, so this sheet carries no title and no '<- Summary' link (house-style exception).
            var w = _x.AddSheet(LinkSheet, 1);
            int n = Columns.GetLength(0);
            w.ColumnWidths = Widths;
            w.Dimension = "A1:" + XlsxWriter.ColumnName(n) + (1 + rows.Count).ToString(CultureInfo.InvariantCulture);
            w.FrozenRows = 1;
            w.SetPrintTitles(1, 1);
            w.SetAutoFilter(1, 1, 1 + rows.Count, n);
            w.BeginRow(1, 24);
            for (int c = 0; c < n; c++) w.Text(c + 1, Columns[c, 0], sHead);
            for (int i = 0; i < rows.Count; i++)
            {
                if ((i & 4095) == 0)
                {
                    if (_canceled()) throw new ExportCanceledException();
                    _progress("Writing link row " + i.ToString("N0", CultureInfo.InvariantCulture), 0.6 + 0.3 * i / Math.Max(1, rows.Count));
                }
                var r = rows[i];
                int z = i & 1;
                w.BeginRow(2 + i, null);
                w.Text(1, r.Key, sCenter[z]);
                w.Text(2, r.E.Category, sLeft[z]);
                w.Text(3, r.Boq == null ? "" : r.Boq.Code, sCenter[z]);
                w.Text(4, r.Boq == null ? "" : r.Boq.Description, sLeft[z]);
                w.Text(5, r.Boq == null ? "" : r.Boq.Detail, sLeft[z]);
                w.Text(6, r.Boq == null ? "" : r.Boq.Unit, sCenter[z]);
                for (int c = 7; c <= 11; c++) w.Text(c, "", c == 9 ? sCenter[z] : sLeft[z]);
                w.Number(12, r.E.SourceRow, sCenter[z]);
            }
            w.Close();
        }

        // ------------------------------------------------------------------ checks
        private void WriteChecks(ExportInput input, LinkTableResult result, List<LinkRow> rows, List<ElementRecord> noKey, List<string> dups)
        {
            var w = _x.AddSheet(CheckSheet, 2);
            w.ColumnWidths = new[] { 45.0, 16.71, 16.71, 12.71 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.Landscape = false;
            w.BeginRow(1, 18);
            w.Text(1, "DataTools Link Table Checks", sTitle);
            w.Link(6, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(3, 30);
            string[] h = { "Check", "Expected", "Actual", "Result" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);

            string q = "'" + LinkSheet + "'!";
            int last = 1 + rows.Count;
            int row = 4;
            Action<string, Action<int>> check = (label, cells) => { w.BeginRow(row, 30); w.Text(1, label, sLeft[(row - 4) & 1]); cells(row); row++; };

            check("Every element read is a link row, or is listed below (no key / repeated key)", r =>
            {
                w.Number(2, result.ElementsRead, sCenter[0]);
                w.FormulaNumber(3, "COUNTA(" + q + "A2:A" + XlsxWriter.MaxRows + ")+" + result.WithoutKey + "+" + result.DuplicateKeys,
                    result.RowsWritten + result.WithoutKey + result.DuplicateKeys, sCenter[0]);
                w.FormulaText(4, "IF(B" + r + "=C" + r + ",\"PASS\",\"FAIL\")",
                    result.ElementsRead == result.RowsWritten + result.WithoutKey + result.DuplicateKeys ? "PASS" : "FAIL", sCenter[0]);
            });
            check("Elements without '" + KeyTab + " > " + KeyProperty + "' (cannot be linked)", r =>
            {
                w.Number(2, 0, sCenter[0]);
                w.Number(3, result.WithoutKey, sCenter[0]);
                w.FormulaText(4, "IF(C" + r + "=B" + r + ",\"PASS\",\"REVIEW\")", result.WithoutKey == 0 ? "PASS" : "REVIEW", sCenter[0]);
            });
            check("Repeated keys left out (DataTools would show the first row for both)", r =>
            {
                w.Number(2, 0, sCenter[0]);
                w.Number(3, result.DuplicateKeys, sCenter[0]);
                w.FormulaText(4, "IF(C" + r + "=B" + r + ",\"PASS\",\"REVIEW\")", result.DuplicateKeys == 0 ? "PASS" : "REVIEW", sCenter[0]);
            });
            int noCode = rows.Count(x => x.Boq == null);
            check("Link rows without a BOQ code", r =>
            {
                w.Number(2, 0, sCenter[0]);
                w.FormulaNumber(3, "COUNTBLANK(" + q + "C2:C" + Math.Max(2, last) + ")", rows.Count == 0 ? 1 : noCode, sCenter[0]);
                w.FormulaText(4, "IF(C" + r + "=B" + r + ",\"PASS\",\"FAIL\")", noCode == 0 && rows.Count > 0 ? "PASS" : "FAIL", sCenter[0]);
            });
            check("Key column header is '" + KeyColumn + "' in cell A1 (the SQL matches on it)", r =>
            {
                w.Text(2, KeyColumn, sCenter[0]);
                w.FormulaText(3, q + "A1", KeyColumn, sCenter[0]);
                w.FormulaText(4, "IF(EXACT(B" + r + ",C" + r + "),\"PASS\",\"FAIL\")", "PASS", sCenter[0]);
            });
            check("Failed reads in Navisworks", r =>
            {
                w.Number(2, 0, sCenter[0]);
                w.Number(3, input.FailedReads.Count, sCenter[0]);
                w.FormulaText(4, "IF(C" + r + "=B" + r + ",\"PASS\",\"FAIL\")", input.FailedReads.Count == 0 ? "PASS" : "FAIL", sCenter[0]);
            });

            Action<string, IEnumerable<string>> list = (title, items) =>
            {
                var l = items.Take(500).ToList();
                if (l.Count == 0) return;
                row++;
                w.BeginRow(row++, 24);
                w.Text(1, title, sHead);
                foreach (var s in l) { w.BeginRow(row++, null); w.Text(1, s, sLeft[0]); }
            };
            list("Elements without a key (first 500)", noKey.Select(e => "Source Row #" + e.SourceRow + " - " + e.Category));
            list("Repeated keys left out (first 500)", dups);
            list("Failed reads (first 500)", input.FailedReads);
            Tints(w, "B4:D" + Math.Max(4, row));
            w.Close();
        }

        // ------------------------------------------------------------------ method
        private void WriteMethod(ExportInput input, LinkTableResult result)
        {
            var w = _x.AddSheet(MethodSheet, 3);
            w.ColumnWidths = new[] { 110.71 };
            w.Landscape = false;
            int row = 1;
            Action<string, int, double?> line = (text, style, hgt) => { w.BeginRow(row++, hgt); w.Text(1, text, style); };
            Action<string> head = s => { row++; line(s, sMethodHead, 18); };
            Action<string> para = s =>
            {
                int lines = Math.Max(1, (int)Math.Ceiling((s ?? "").Length / (110 * 1.05)));
                line(s, sText, lines <= 1 ? (double?)null : 14.5 * lines + 3);
            };
            line("Method & Assumptions", sTitle, 18);
            row++;
            para("Source: live Navisworks model, 'DataTools Link Table' command of the CategoryParameterExport plugin (version " + (input.PluginVersion ?? "?") +
                 ") on the current selection. Source file: " + (input.SourceFile ?? "Not stated") + ".");
            head("1. Key");
            para("Each element is keyed by its '" + KeyTab + " > " + KeyProperty + "' property, exactly as the Properties panel shows it (Navisworks' own formatter). " +
                 "Chosen because it is unique per element; 'Element > Id' (the Revit element id) repeats across the files of a federated model. An element without " +
                 "a GUID cannot be linked and is listed on the Checks sheet; a GUID met a second time is left out (the first row would match both).");
            head("2. Pre-filled columns");
            para("Category, BOQ_Code, BOQ_Description, BOQ_Detail and BOQ_Unit are the element's line in the BOQ that Export Category Parameters builds from " +
                 "the same selection (same rules - Method sheet of that workbook, section 6). BOQ codes are numbered within each category in Description / " +
                 "Detail order, so a code can change when the selection or the model changes: re-create this table after a model update. " +
                 result.BoqRows + " BOQ line(s) for this selection.");
            head("3. Columns for you");
            para("Package, Cost_Code, Unit_Rate, Status and Notes are empty for you to fill in Excel. Keep one kind of value per column (all numbers in " +
                 "Unit_Rate, all text elsewhere): the Excel ODBC driver guesses a column's type from its first rows and can return a mixed value as empty. " +
                 "Do not rename the columns, the sheet or the key, and do not insert rows above row 1 - DataTools reads the '" + LinkSheet + "' sheet " +
                 "as a database table with row 1 as the column names.");
            head("4. Navisworks DataTools");
            para("The link (Home > Project > File Options > DataTools, or Home > Tools > DataTools for every file) reads this workbook through ODBC and shows " +
                 "the chosen columns as the '" + LinkName + "' tab on every matching item. SQL: " + Sql + " The steps are on the Summary sheet. The workbook " +
                 "is read live: save it and reopen the Navisworks file (or re-activate the link) to see edits. Not verified inside Navisworks in this version: " +
                 "the exact Excel ODBC driver name on your PC and how DataTools passes %prop to the Excel driver - test the link on one item first.");
            w.Close();
        }

        // ------------------------------------------------------------------ summary + instructions
        private void WriteSummary(ExportInput input, LinkTableResult result)
        {
            var w = _x.AddSheet(SummarySheet, 0);
            w.ColumnWidths = new[] { 30.71, 45.0, 30.0, 10.71 };
            w.Landscape = false;
            int row = 1;
            w.BeginRow(row++, 18);
            w.Text(1, "DataTools Link Table", sTitle);
            row++;
            Action<string, string> kv = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Text(2, v, sValueWrap); };
            Action<string, double> kn = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Number(2, v, sValue); };
            kv("Source", "CategoryParameterExport Navisworks plugin v" + (input.PluginVersion ?? "?") + ", live model export");
            kv("Source file", input.SourceFile ?? "Not stated");
            kv("Exported (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            kv("Key", KeyTab + " > " + KeyProperty + " -> column " + KeyColumn);
            kn("Elements in the selection", result.ElementsRead);
            kn("Link rows", result.RowsWritten);
            kn("Elements without a key", result.WithoutKey);
            kn("Repeated keys left out", result.DuplicateKeys);
            {
                string rng = "'" + CheckSheet + "'!A:D";
                bool fail = input.FailedReads.Count > 0 || result.RowsWritten == 0;
                bool review = result.WithoutKey > 0 || result.DuplicateKeys > 0;
                w.BeginRow(row, null);
                w.Text(1, "Checks - overall result", sLabel);
                w.FormulaText(2, "IF(COUNTIF(" + rng + ",\"FAIL\")>0,\"FAIL\",IF(COUNTIF(" + rng + ",\"REVIEW\")>0,\"REVIEW\",\"PASS\"))",
                    fail ? "FAIL" : review ? "REVIEW" : "PASS", sValue);
                Tints(w, "B" + row);
                row++;
            }
            row++;

            w.BeginRow(row++, 18);
            w.Text(1, "Link it in Navisworks", sMethodHead);
            string[] steps =
            {
                "1. Fill the columns you need on the '" + LinkSheet + "' sheet (Package, Cost_Code, Unit_Rate, Status, Notes), save and CLOSE the workbook.",
                "2. Navisworks: Home > Project > File Options > DataTools > New. (Home > Tools > DataTools instead = the link applies to every file.)",
                "3. Name: " + LinkName + " - this becomes the tab name in the Properties panel.",
                "4. ODBC Driver: the Microsoft Excel driver ('Excel Files'). Click Setup and select this workbook. Keep 'Use prepared SQL' ticked.",
                "5. SQL: click Edit and paste the line below (the plugin also copied it to the clipboard).",
                "6. Fields: add each Field Name from the table below with its Display Name.",
                "7. OK, tick Active in the DataTools Links list, OK. Select an item: the '" + LinkName + "' tab shows its BOQ line.",
                "8. Optional: DataTools > Export saves the link as a .datatools file - send it back and the next version can generate it for you."
            };
            foreach (var s in steps) { w.BeginRow(row++, null); w.Text(1, s, sValue); }
            w.BeginRow(row++, 34);
            w.Text(1, "SQL", sLabel);
            w.Text(2, Sql, sMono);
            row++;

            w.BeginRow(row++, 24);
            string[] fh = { "Field Name", "Display Name", "Filled by", "" };
            for (int i = 0; i < 3; i++) w.Text(i + 1, fh[i], sHead);
            for (int c = 0; c < Columns.GetLength(0); c++)
            {
                if (Columns[c, 1].Length == 0) continue;     // key and row reference: not shown in the tab
                int z = c & 1;
                w.BeginRow(row++, null);
                w.Text(1, Columns[c, 0], sLeft[z]);
                w.Text(2, Columns[c, 1], sLeft[z]);
                w.Text(3, Columns[c, 2], sLeft[z]);
            }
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
                w.Text(2, contents, sLeft[0]);
                w.Text(3, scope, sLeft[0]);
                if (rows.HasValue) w.Number(4, rows.Value, sCenter[0]); else w.Text(4, "", sCenter[0]);
            };
            entry(LinkSheet, "The DataTools table: one row per element, key " + KeyColumn + ", BOQ line, columns to fill", "Selection order; row 1 = column names", result.RowsWritten);
            entry(CheckSheet, "Key, coverage and BOQ-code checks (PASS/FAIL formulas)", "n/a", null);
            entry(MethodSheet, "Key choice, pre-filled columns, ODBC rules", "n/a", null);
            w.Close();
        }
    }
}

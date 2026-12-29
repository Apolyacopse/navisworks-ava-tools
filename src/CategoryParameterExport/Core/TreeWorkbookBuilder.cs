using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Selection Tree workbook: Summary, the tree itself with Excel row grouping (level buttons 1-8), Checks and
    /// Method & Assumptions. House style (Design Sync) - same palette as <see cref="WorkbookBuilder"/>.
    /// </summary>
    public sealed class TreeWorkbookBuilder
    {
        public const string SummarySheet = "Summary";
        public const string TreeSheet = "Selection Tree";
        public const string CheckSheet = "Checks";
        public const string MethodSheet = "Method & Assumptions";

        private const int FirstDataRow = 4;
        private const int MaxIndent = 15;   // Excel's indent limit
        private static readonly string[] ModelHeads =
        {
            "Name", "Level", "Item Type", "Tree Icon", "Children", "Hidden", "Required", "Has Geometry",
            "Source File", "Item GUID", "Node #", "Parent Node #"
        };
        private static readonly double[] ModelWidths = { 8.71, 22.71, 18.71, 10.71, 9.71, 10.71, 10.71, 34.71, 38.71, 10.71, 10.71, 14.0 };

        // Properties view: tab > property > value with the number of items carrying each.
        private static readonly string[] PropertyHeads = { "Name", "Level", "Node Type", "Children", "Items", "Node #", "Parent Node #" };
        private static readonly double[] PropertyWidths = { 8.71, 14.71, 10.71, 10.71, 10.71, 10.71, 14.0 };

        // Per view: the header row, the 'Children' column and the always-filled 'Node #' column (row-count check).
        private string[] Heads;
        private int ChildCol, NodeCol;

        private readonly Action<string, double> _progress;
        private readonly Func<bool> _canceled;
        private XlsxWriter _x;
        private int sTitle, sSub, sLink, sLinkCell, sLabel, sValue, sValueWrap, sHead, sMethodText, sMethodHead;
        private int dxPass, dxFail, dxReview;
        private readonly int[] sLeft = new int[2], sLeftWrap = new int[2], sCenter = new int[2];
        private readonly int[,,] sName = new int[2, 2, MaxIndent + 1];   // [zebra, branch(bold), indent]

        public TreeWorkbookBuilder(Action<string, double> progress, Func<bool> canceled)
        {
            _progress = progress ?? ((s, d) => { });
            _canceled = canceled ?? (() => false);
        }

        public TreeExportResult Build(TreeExportInput input, string path)
        {
            bool props = input.View == SelectionTreeView.Properties;
            Heads = props ? PropertyHeads : ModelHeads;
            ChildCol = props ? 4 : 5;
            NodeCol = props ? 6 : 11;
            var result = new TreeExportResult { Path = path, NodesRead = input.Nodes.Count };
            result.MaxDepth = input.Nodes.Count == 0 ? 0 : input.Nodes.Max(n => n.Depth);
            int capacity = XlsxWriter.MaxRows - FirstDataRow + 1;
            result.RowsWritten = Math.Min(input.Nodes.Count, capacity);
            result.RowLimitHit = input.Nodes.Count > capacity;

            string tmp = path + ".partial";
            try
            {
                using (_x = new XlsxWriter(tmp))
                {
                    _x.Title = "Selection Tree Export";
                    RegisterStyles();
                    WriteTree(input, result);
                    WriteChecks(input, result);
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

        // ------------------------------------------------------------------ styles
        private void RegisterStyles()
        {
            sTitle = _x.RegisterStyle(new CellStyle { FontSize = 14, Bold = true, FontColor = WorkbookBuilder.Red });
            sSub = _x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.Muted });
            sLink = _x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true });
            sLinkCell = _x.RegisterStyle(new CellStyle { FontColor = WorkbookBuilder.LinkBlue, Underline = true, BorderColor = WorkbookBuilder.Grid, VCenter = true });
            sLabel = _x.RegisterStyle(new CellStyle { Bold = true, FontColor = WorkbookBuilder.Muted, VCenter = true });
            sValue = _x.RegisterStyle(new CellStyle { VCenter = true });
            sValueWrap = _x.RegisterStyle(new CellStyle { VCenter = true, Wrap = true });
            sMethodText = _x.RegisterStyle(new CellStyle { Wrap = true, VCenter = true });
            sMethodHead = _x.RegisterStyle(new CellStyle { Bold = true, FontSize = 12.5, FontColor = WorkbookBuilder.Ink });
            sHead = _x.RegisterStyle(new CellStyle
            {
                FontSize = 11, Bold = true, FontColor = WorkbookBuilder.White, FillColor = WorkbookBuilder.Red,
                BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, Wrap = true
            });
            for (int z = 0; z < 2; z++)
            {
                string fill = z == 1 ? WorkbookBuilder.Zebra : null;
                sLeft[z] = _x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, FillColor = fill });
                sLeftWrap[z] = _x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, Wrap = true, FillColor = fill });
                sCenter[z] = _x.RegisterStyle(new CellStyle { BorderColor = WorkbookBuilder.Grid, Align = HAlign.Center, VCenter = true, FillColor = fill });
                for (int b = 0; b < 2; b++)
                    for (int i = 0; i <= MaxIndent; i++)
                        sName[z, b, i] = _x.RegisterStyle(new CellStyle
                        {
                            BorderColor = WorkbookBuilder.Grid, Align = HAlign.Left, VCenter = true, FillColor = fill, Bold = b == 1, Indent = i
                        });
            }
            dxPass = _x.RegisterDxfFill(WorkbookBuilder.StatusPass);
            dxFail = _x.RegisterDxfFill(WorkbookBuilder.StatusFail);
            dxReview = _x.RegisterDxfFill(WorkbookBuilder.StatusReview);
        }

        private static string ViewText(TreeExportInput input)
        {
            return input.View == SelectionTreeView.Compact ? "Compact (" + input.CompactLevel + ")" : input.View.ToString();
        }

        private void Tints(SheetWriter w, string sqref)
        {
            w.AddStatusTint(sqref, "PASS", dxPass);
            w.AddStatusTint(sqref, "FAIL", dxFail);
            w.AddStatusTint(sqref, "REVIEW", dxReview);
        }

        /// <summary>Excel row outline level for a node: depth 1 = 0 (always visible), capped at Excel's 7.</summary>
        public static int OutlineLevel(int depth)
        {
            return Math.Max(0, Math.Min(SheetWriter.MaxOutlineLevel, depth - 1));
        }

        // ------------------------------------------------------------------ tree
        private void WriteTree(TreeExportInput input, TreeExportResult result)
        {
            var w = _x.AddSheet(TreeSheet, 1);
            int n = result.RowsWritten;
            var nodes = input.Nodes;

            // Name column wide enough for the indent: a deliberate exception to the house 45 maximum (the tree
            // must stay on one line per node to read as a tree).
            int nameLen = 10;
            for (int i = 0; i < n; i++)
            {
                var t = nodes[i];
                nameLen = Math.Max(nameLen, (t.Name ?? "").Length + 2 * Math.Min(MaxIndent, t.Depth - 1));
            }
            bool props = input.View == SelectionTreeView.Properties;
            w.ColumnWidths = new[] { Math.Min(80.0, nameLen + 3.71) }.Concat(props ? PropertyWidths : ModelWidths).ToArray();
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.SetAutoFilter(3, 1, 3 + n, Heads.Length);
            w.OutlineSummaryAbove = true;
            w.OutlineLevelMax = OutlineLevel(result.MaxDepth);

            w.BeginRow(1, 18);
            w.Text(1, "Selection Tree - " + ViewText(input), sTitle);
            w.Text(2, "Nodes: " + n.ToString(CultureInfo.InvariantCulture) + " | Excel level buttons 1-8 open the tree level by level", sSub);
            w.Link(Heads.Length + 2, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(3, 30);
            for (int c = 0; c < Heads.Length; c++) w.Text(c + 1, Heads[c], sHead);

            for (int i = 0; i < n; i++)
            {
                if ((i & 4095) == 0)
                {
                    if (_canceled()) throw new ExportCanceledException();
                    _progress("Writing node " + i.ToString("N0", CultureInfo.InvariantCulture) + " of " + n.ToString("N0", CultureInfo.InvariantCulture),
                        0.6 + 0.35 * i / Math.Max(1, n));
                }
                var t = nodes[i];
                int z = i & 1;
                w.BeginRow(FirstDataRow + i, null, OutlineLevel(t.Depth));
                w.Text(1, t.Name, sName[z, t.ChildCount > 0 ? 1 : 0, Math.Min(MaxIndent, Math.Max(0, t.Depth - 1))]);
                w.Number(2, t.Level, sCenter[z]);
                if (props)
                {
                    w.Text(3, t.Kind, sLeft[z]);
                    w.Number(4, t.ChildCount, sCenter[z]);
                    if (t.ItemCount >= 0) w.Number(5, t.ItemCount, sCenter[z]); else w.Text(5, "", sCenter[z]);
                    w.Number(6, i + 1, sCenter[z]);
                    if (t.ParentIndex >= 0) w.Number(7, t.ParentIndex + 1, sCenter[z]); else w.Text(7, "", sCenter[z]);
                    continue;
                }
                w.Text(3, t.ItemType, sLeft[z]);
                w.Text(4, t.Kind, sLeft[z]);
                w.Number(5, t.ChildCount, sCenter[z]);
                w.Text(6, t.Hidden, sCenter[z]);
                w.Text(7, t.Required, sCenter[z]);
                w.Text(8, t.HasGeometry, sCenter[z]);
                w.Text(9, t.SourceFile, sLeft[z]);
                w.Text(10, t.InstanceGuid, sCenter[z]);
                w.Number(11, i + 1, sCenter[z]);
                if (t.ParentIndex >= 0) w.Number(12, t.ParentIndex + 1, sCenter[z]); else w.Text(12, "", sCenter[z]);
            }
            w.Close();
        }

        // ------------------------------------------------------------------ checks
        private void WriteChecks(TreeExportInput input, TreeExportResult result)
        {
            var w = _x.AddSheet(CheckSheet, 2);
            w.ColumnWidths = new[] { 45.0, 16.71, 16.71, 12.71 };
            w.FrozenRows = 3;
            w.SetPrintTitles(3, 3);
            w.Landscape = false;

            w.BeginRow(1, 18);
            w.Text(1, "Selection Tree Checks", sTitle);
            w.Link(6, SummarySheet, "A1", "<- Summary", sLink);
            w.BeginRow(3, 30);
            string[] h = { "Check", "Expected", "Actual", "Result" };
            for (int i = 0; i < h.Length; i++) w.Text(i + 1, h[i], sHead);

            string q = "'" + TreeSheet + "'!";
            string last = (XlsxWriter.MaxRows).ToString(CultureInfo.InvariantCulture);
            string colNode = XlsxWriter.ColumnName(NodeCol);
            int roots = input.Nodes.Take(result.RowsWritten).Count(t => t.ParentIndex < 0);
            int row = FirstDataRow;
            int z = 0;

            // 1. Every node read is a row on the sheet (live count of the always-filled 'Node #' column).
            w.BeginRow(row, null);
            w.Text(1, "Every node read is a row on the '" + TreeSheet + "' sheet", sLeftWrap[z]);
            w.Number(2, result.NodesRead, sCenter[z]);
            w.FormulaNumber(3, "COUNT(" + q + colNode + FirstDataRow + ":" + colNode + last + ")", result.RowsWritten, sCenter[z]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", result.NodesRead == result.RowsWritten ? "PASS" : "FAIL", sCenter[z]);
            row++; z ^= 1;

            // 2. Tree closure: each node is either an export root or counted once in its parent's 'Children'.
            long childSum = input.Nodes.Take(result.RowsWritten).Sum(t => (long)t.ChildCount);
            w.BeginRow(row, 30);
            w.Text(1, "Tree closure: export roots (" + roots + ") + sum of 'Children' = rows on the sheet", sLeftWrap[z]);
            w.FormulaNumber(2, "C" + (row - 1), result.RowsWritten, sCenter[z]);
            string colChild = XlsxWriter.ColumnName(ChildCol);
            w.FormulaNumber(3, roots + "+SUM(" + q + colChild + FirstDataRow + ":" + colChild + last + ")", roots + childSum, sCenter[z]);
            w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", result.RowsWritten == roots + childSum ? "PASS" : "FAIL", sCenter[z]);
            row++; z ^= 1;

            // 3. Depth vs Excel's 8 level buttons.
            w.BeginRow(row, 30);
            w.Text(1, "Tree depth within Excel's 8 level buttons (deeper levels open with button 8)", sLeftWrap[z]);
            w.Number(2, SheetWriter.MaxOutlineLevel + 1, sCenter[z]);
            w.Number(3, result.MaxDepth, sCenter[z]);   // depth inside this export (branches can start at different tree levels)
            w.FormulaText(4, "IF(C" + row + "<=B" + row + ",\"PASS\",\"REVIEW\")", result.MaxDepth <= SheetWriter.MaxOutlineLevel + 1 ? "PASS" : "REVIEW", sCenter[z]);
            row++; z ^= 1;

            // 4. Items that failed to read.
            w.BeginRow(row, null);
            w.Text(1, "Items that could not be read", sLeftWrap[z]);
            w.Number(2, 0, sCenter[z]);
            w.Number(3, input.FailedReads.Count, sCenter[z]);
            w.FormulaText(4, "IF(C" + row + "=B" + row + ",\"PASS\",\"FAIL\")", input.FailedReads.Count == 0 ? "PASS" : "FAIL", sCenter[z]);
            row += 2;

            // 5. Nodes per level.
            w.BeginRow(row++, 30);
            string[] h2 = { "Nodes per tree level", "Read from Navisworks", "Rows on the sheet", "Match" };
            for (int i = 0; i < h2.Length; i++) w.Text(i + 1, h2[i], sHead);
            var perLevel = input.Nodes.GroupBy(t => t.Level).OrderBy(g => g.Key).ToList();
            z = 0;
            foreach (var g in perLevel)
            {
                int written = input.Nodes.Take(result.RowsWritten).Count(t => t.Level == g.Key);
                w.BeginRow(row, null);
                w.Text(1, "Level " + g.Key.ToString(CultureInfo.InvariantCulture), sLeftWrap[z]);
                w.Number(2, g.Count(), sCenter[z]);
                w.FormulaNumber(3, "COUNTIF(" + q + "B" + FirstDataRow + ":B" + last + "," + g.Key.ToString(CultureInfo.InvariantCulture) + ")", written, sCenter[z]);
                w.FormulaText(4, "IF(B" + row + "=C" + row + ",\"PASS\",\"FAIL\")", g.Count() == written ? "PASS" : "FAIL", sCenter[z]);
                row++; z ^= 1;
            }

            if (input.FailedReads.Count > 0)
            {
                row++;
                w.BeginRow(row++, 30);
                w.Text(1, "Items that could not be read", sHead);
                foreach (var f in input.FailedReads.Take(500))
                {
                    w.BeginRow(row++, null);
                    w.Text(1, f, sLeft[0]);
                }
            }
            Tints(w, "B4:D" + Math.Max(4, row));
            w.Close();
        }

        // ------------------------------------------------------------------ method
        private void WriteMethod(TreeExportInput input, TreeExportResult result)
        {
            var w = _x.AddSheet(MethodSheet, 3);
            w.ColumnWidths = new[] { 110.71 };
            w.Landscape = false;
            int row = 1;
            Action<string, int, double?> line = (text, style, h) => { w.BeginRow(row++, h); w.Text(1, text, style); };
            Action<string> head = s => { row++; line(s, sMethodHead, 18); };
            Action<string> para = s =>
            {
                int lines = Math.Max(1, (int)Math.Ceiling((s ?? "").Length / (110 * 1.05)));
                line(s, sMethodText, lines <= 1 ? (double?)null : 14.5 * lines + 3);
            };

            line("Method & Assumptions", sTitle, 18);
            row++;
            para("Source: live Navisworks model, 'Export Selection Tree' command of the CategoryParameterExport plugin (version " +
                 (input.PluginVersion ?? "?") + "). Source file: " + (input.SourceFile ?? "Not stated") + ".");

            head("1. Tree view and scope");
            const string standardRead = "read with the Navisworks API (ModelItem.Children from each model's root item), parent before children, children in " +
                                        "the order Navisworks returns them. If the Selection Tree in Navisworks is sorted alphabetically (right-click > " +
                                        "Scene > Sort), the order on screen can differ.";
            switch (input.View)
            {
                case SelectionTreeView.Compact:
                    para("View: Compact, level of detail '" + input.CompactLevel + "' (Navisworks: Options Editor > Interface > Selection > Compact Tree - " +
                         "use the same setting there to compare). Navisworks describes the levels as: Models - model files only; Layers - down to the " +
                         "layer level; Objects - down to the objects level, but without the levels of instancing shown on the Standard tree. Built from " +
                         "the Standard tree (" + standardRead + ") with these rules: Models keeps file nodes; Layers keeps file and layer nodes; " +
                         "Objects keeps every node except instance (insert) nodes. A node that is left out passes its children up to its nearest kept " +
                         "ancestor. The Navisworks API does not hand out the Compact tree itself, so these rules reproduce it - compare a branch with " +
                         "the screen on first use.");
                    break;
                case SelectionTreeView.Properties:
                    para("View: Properties - property tab (level 1) > property (level 2) > value (level 3), each with the number of model items carrying " +
                         "it ('Items'). Read from every item of the Standard tree in scope (file, layer, group, instance, geometry), the tabs the " +
                         "Properties panel shows for it (ModelItem.GetUserFilteredPropertyCategories), each value as text through Navisworks' own " +
                         "Properties-panel formatter - the same text as Export Category Parameters. " + input.ItemsRead.ToString("N0", CultureInfo.InvariantCulture) +
                         " item(s) read; " + input.ParametersFound.ToString("N0", CultureInfo.InvariantCulture) + " (tab, property) pair(s) found; " +
                         (input.ChosenParameters == null ? 0 : input.ChosenParameters.Count).ToString("N0", CultureInfo.InvariantCulture) +
                         " chosen in the picker. Tabs, properties and values are sorted A-Z (case-insensitive). Items: an item counts once per tab, " +
                         "property and value, even when a property repeats on it (composite objects) - so a property's value counts can add up to more " +
                         "than its own count. A tab's count is the items carrying any property on that tab. A blank value is a row with an empty name.");
                    break;
                default:
                    para("View: Standard - the default hierarchy of the Selection Tree (file > layer > groups / instances > geometry), " + standardRead);
                    break;
            }
            para("Scope: " + (input.SelectedBranches
                ? "the " + input.SelectionSize + " selected item(s) and everything below them; " + input.NestedSelectionsSkipped +
                  " selected item(s) lay inside another selected branch and were exported once, inside that branch. 'Level' is the level in this view of the " +
                  "Selection Tree; the grouping and indent start at each selected item."
                : "the whole model (every root file of the document)."));

            head("2. Excel grouping (level buttons 1-8)");
            para("Rows are grouped with Excel's outline: a node one level deeper than its parent is grouped under it, and the +/- button sits on the " +
                 "parent's row (above its children, like the Selection Tree). Button 1 shows the top level only, button 2 the top two levels, and so on. " +
                 "Excel allows at most 8 row levels (outline levels 0-7). Levels 9 and deeper are written in full but share the 8th grouping level, so they " +
                 "open together with button 8. Deepest level in this export: " + result.MaxDepth + ". Filter the 'Level' column to show any single level.");

            head("3. Columns");
            if (input.View == SelectionTreeView.Properties)
                para("Name: the tab, property or value text, indented one step per level; bold = the node has children. Level: 1 = tab, 2 = property, " +
                     "3 = value. Node Type: Property tab / Property / Value. Children: the nodes directly below. Items: see section 1. " +
                     "Node # / Parent Node #: row reference inside this sheet (Node # n is on row n + 3).");
            else
            para("Name: the item name as the Selection Tree shows it (ModelItem.DisplayName), indented one step per level (Excel caps the indent at 15). " +
                 "Bold = the node has children. Level: 1 = the file at the top of the tree. Item Type: ModelItem.ClassDisplayName, exactly as Navisworks reports it. " +
                 "Tree Icon: derived from the Navisworks flags in this order - has a model (File), IsLayer (Layer), IsInsert (Instance), IsComposite (Composite object), " +
                 "IsCollection (Group), HasGeometry (Geometry), otherwise Item. Hidden / Required: the item's own flag (an item can also be hidden because a parent is). " +
                 "Source File: the file the item comes from (nearest model root above it). Item GUID: ModelItem.InstanceGuid as text, blank when Navisworks has none. " +
                 "Node # / Parent Node #: row reference inside this sheet (Node # n is on row n + 3).");
            if (!string.IsNullOrEmpty(input.FlagNote)) para("Flags: " + input.FlagNote);

            head("4. Checks");
            para("The Checks sheet counts the rows on the tree sheet with live formulas: rows = nodes read; tree closure (export roots + the sum of every " +
                 "node's child count = rows, so no branch was cut short); nodes per level; depth against Excel's 8 level buttons (REVIEW when deeper); " +
                 "items that could not be read." + (result.RowLimitHit
                     ? " The tree has more nodes than one Excel sheet holds (1,048,576 rows): only the first " + result.RowsWritten.ToString("N0", CultureInfo.InvariantCulture) +
                       " were written - export selected branches instead."
                     : ""));
            if (input.Timings.Count > 0)
                para("Timings: " + string.Join("; ", input.Timings.Select(t => t.Key + " " + t.Value.ToString("0.0", CultureInfo.InvariantCulture) + " s")) + ".");
            w.Close();
        }

        // ------------------------------------------------------------------ summary
        private void WriteSummary(TreeExportInput input, TreeExportResult result)
        {
            var w = _x.AddSheet(SummarySheet, 0);
            w.ColumnWidths = new[] { 40.71, 45.0, 30.0, 10.71 };
            w.Landscape = false;
            int row = 1;
            w.BeginRow(row++, 18);
            w.Text(1, "Selection Tree Export", sTitle);
            row++;
            Action<string, string> kv = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Text(2, v, sValueWrap); };
            Action<string, double> kn = (k, v) => { w.BeginRow(row++, null); w.Text(1, k, sLabel); w.Number(2, v, sValue); };

            kv("Source", "CategoryParameterExport Navisworks plugin v" + (input.PluginVersion ?? "?") + ", live model export");
            kv("Source file", input.SourceFile ?? "Not stated");
            kv("Project name (from file name)", input.ProjectName ?? "");
            kv("Tree view", ViewText(input));
            kv("Scope", input.SelectedBranches ? "Selected items and everything below them (" + input.SelectionSize + " selected)" : "Whole model");
            kv("Exported (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            kn("Nodes read", result.NodesRead);
            kn("Rows written", result.RowsWritten);
            kn("Deepest level", result.MaxDepth);
            kv("Excel grouping", "Level buttons 1-8 (top left of the '" + TreeSheet + "' sheet)" +
                                 (result.MaxDepth > SheetWriter.MaxOutlineLevel + 1 ? "; levels 9-" + result.MaxDepth + " open with button 8 (Excel limit)" : ""));
            {
                bool anyFail = result.NodesRead != result.RowsWritten || input.FailedReads.Count > 0;
                bool anyReview = result.MaxDepth > SheetWriter.MaxOutlineLevel + 1;
                string rng = "'" + CheckSheet + "'!A:D";
                w.BeginRow(row, null);
                w.Text(1, "Checks - overall result", sLabel);
                w.FormulaText(2, "IF(COUNTIF(" + rng + ",\"FAIL\")>0,\"FAIL\",IF(COUNTIF(" + rng + ",\"REVIEW\")>0,\"REVIEW\",\"PASS\"))",
                    anyFail ? "FAIL" : anyReview ? "REVIEW" : "PASS", sValue);
                Tints(w, "B" + row);
                row++;
            }
            kv("Language", "English throughout. Item names keep their original text.");
            row++;

            w.SetPrintTitles(row, row);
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
            entry(TreeSheet, "Selection Tree (" + ViewText(input) + "), one row per node, grouped by level", "Tree order; level buttons 1-8, filter on row 3", result.RowsWritten);
            entry(CheckSheet, "Row-count, tree-closure, per-level and depth checks (PASS/FAIL formulas)", "n/a", null);
            entry(MethodSheet, "How this workbook was built, every rule and limit", "n/a", null);
            w.Close();
        }
    }
}

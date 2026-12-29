using System;
using System.Collections.Generic;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>Switches that change results. Every one is disclosed on the Method sheet.</summary>
    public sealed class ExportOptions
    {
        /// <summary>
        /// A Length/Area/Volume column whose every populated value is a bare number (no unit
        /// suffix) is treated as Revit's internal decimal-feet value and converted to metric,
        /// marked "(calculated)". Also applies to BOQ quantities. Default true (Revit-authored
        /// models, as confirmed for the original export). Set false to keep such values as text.
        /// </summary>
        public bool AssumeBareNumbersAreFeet = true;

        /// <summary>Tab whose properties form the first column group (and is searched first).</summary>
        public string PrimaryTab = "Element";

        /// <summary>Tab excluded from the grouping because it is represented by the Category column.</summary>
        public string CategoryTab = "Category";

        /// <summary>
        /// false (default since 1.2.0): every cell is the exact Properties-panel text, including
        /// Length / Area / Volume ("2,455 m"). true: those columns become numbers with the unit in
        /// the header when every value shares one unit (the 1.0/1.1 behaviour).
        /// </summary>
        public bool ConvertQuantityColumnsToNumbers = false;

        /// <summary>
        /// false (default since 1.2.0): the 'Category' tab is exported like every other tab, so
        /// nothing the panel shows is dropped. true: omitted (it duplicates the Category column).
        /// </summary>
        public bool ExcludeCategoryTab = false;

        /// <summary>Property names that are candidates for numeric conversion.</summary>
        public string[] QuantityColumnNames = { "Length", "Area", "Volume" };

        /// <summary>Fallback when no rule yields a category.</summary>
        public string UnclassifiedCategory = "Unclassified";

        /// <summary>
        /// Categories never exported, compared ignoring letter case and repeated spaces. Revit's 'Center Line' /
        /// 'Center line' items repeat a pipe, duct, fitting or conduit that is exported anyway (on the HVAC model this was
        /// found on: 7,152 of 7,361 share that element's IfcGUID, the other 209 match a pipe by system, size and length).
        /// Left-out elements are counted on the Summary and Checks sheets.
        /// </summary>
        public string[] ExcludedCategories = { "Center Line" };

        /// <summary>
        /// Tabs that describe the element's own type, searched after <see cref="PrimaryTab"/> for Family, Type, Size /
        /// Detail and the classic BOQ description. Tabs of referenced objects (Reference Level, Level, System Type,
        /// Material, Phase, a host Wall...) are never searched: their Family / Type / Comments belong to the other object.
        /// </summary>
        public string[] OwnTypeTabs = { "Revit Type", "Element Type", SourceRules.Tab };

        /// <summary>The Navisworks node's own tab: its Name is the element name of last resort (classic BOQ description).</summary>
        public string ItemTab = "Item";

        public bool IsExcludedCategory(string category)
        {
            string c = NormalizeName(category);
            foreach (var x in ExcludedCategories)
                if (string.Equals(c, NormalizeName(x), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string NormalizeName(string s)
        {
            return string.Join(" ", (s ?? "").Split(new[] { ' ', '\t', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries));
        }
    }

    public sealed class TableColumn
    {
        public string Tab;          // group key (row 1 of the two header rows)
        public string Name;         // property name incl. " #N" suffix
        public string Header;       // row-2 caption (may carry a unit)
        public string GroupLabel;   // non-empty only on the first column of a group
        public bool GroupStart;     // heavier left border
        public int Tint;            // 0 / 1 alternating tint, -1 for the fixed columns
        public bool Numeric;        // values stored as double
        public bool Fixed;          // Category / Source Row #
        public bool RightAlign;     // every sampled value looks like a number (display only: values stay as read)
        public int Filled;          // elements with a non-blank value in this column
    }

    public sealed class CategoryTable
    {
        public string Category;
        public string SheetName;
        public List<TableColumn> Columns = new List<TableColumn>();
        public List<object[]> Rows = new List<object[]>();   // string or double per cell
        public List<string> Notes = new List<string>();      // per-column conversion outcomes
        public int Tabs;                                     // property tabs (column groups) on the sheet
        /// <summary>(tab, property) columns left out because the sheet would pass Excel's 16,384-column limit.</summary>
        public int ColumnsCut;
        public List<string> ColumnsCutNames = new List<string>();
        /// <summary>One-sheet layout: key Length / Area / Volume values whose text was not a recognised quantity (kept as text).</summary>
        public int QuantitiesKeptAsText;
    }

    /// <summary>Resolves an element's category. Rule order is disclosed on the Method sheet.</summary>
    public static class CategoryResolver
    {
        public const string RuleElementTab = "'Element' tab > 'Category'";
        public const string RuleCategoryTab = "'Category' tab > 'Name'";
        public const string RuleAnyTab = "first 'Category' property on any other tab";
        public const string RuleIfcClass = "IFC class (no Category property)";
        public const string RuleLayer = "layer (no Category property, no IFC class)";
        public const string RuleObjectType = "kind of object (no Category property, IFC class or layer)";
        public const string RuleNone = "no category property found";

        public static void Resolve(ElementRecord e, ExportOptions o)
        {
            PropValue p = e.Find("Category", o.PrimaryTab, true);
            if (p != null) { Set(e, p.Text, RuleElementTab); return; }
            p = e.Find("Name", o.CategoryTab, true);
            if (p != null) { Set(e, p.Text, RuleCategoryTab); return; }
            p = e.Find("Category", null, false);
            if (p != null) { Set(e, p.Text, RuleAnyTab); return; }
            // models that do not come from Revit: the 'AVA Source' tab the reader adds
            p = e.Find(SourceRules.IfcClassName, SourceRules.Tab, true);
            if (p != null) { Set(e, p.Text, RuleIfcClass); return; }
            p = e.Find(SourceRules.Layer, SourceRules.Tab, true);
            if (p != null) { Set(e, p.Text, RuleLayer); return; }
            p = e.Find(SourceRules.ObjectType, SourceRules.Tab, true);
            if (p != null) { Set(e, p.Text, RuleObjectType); return; }
            Set(e, o.UnclassifiedCategory, RuleNone);
        }

        private static void Set(ElementRecord e, string cat, string rule)
        {
            e.Category = (cat ?? string.Empty).Trim();
            if (e.Category.Length == 0) e.Category = "Unclassified";
            e.CategorySource = rule;
        }
    }

    public static class CategoryTableBuilder
    {
        public const string CategoryHeader = "Category";
        public const string SourceRowHeader = "Source Row #";

        public static CategoryTable Build(string category, IList<ElementRecord> elements, ExportOptions o)
        {
            var t = new CategoryTable { Category = category };

            // ---- Pass 1: discover (tab, property #N) pairs in the order Navisworks reports them.
            var tabOrder = new List<string>();
            var tabProps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var tabPropSeen = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var e in elements)
            {
                var occ = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var set in e.Sets)
                {
                    if (!set.Exported || IsCategoryTab(set.TabName, o)) continue;
                    List<string> names;
                    if (!tabProps.TryGetValue(set.TabName, out names))
                    {
                        names = new List<string>();
                        tabProps[set.TabName] = names;
                        tabPropSeen[set.TabName] = new HashSet<string>(StringComparer.Ordinal);
                        tabOrder.Add(set.TabName);
                    }
                    foreach (var p in set.Props)
                    {
                        string col = ColumnName(set.TabName, p.Name, occ);
                        if (tabPropSeen[set.TabName].Add(col)) names.Add(col);
                    }
                }
            }

            // Primary tab first, every other tab A-Z.
            var orderedTabs = tabOrder
                .OrderBy(x => string.Equals((x ?? "").Trim(), o.PrimaryTab, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x, StringComparer.Ordinal)
                .ToList();

            t.Columns.Add(new TableColumn { Tab = "", Name = CategoryHeader, Header = CategoryHeader, GroupLabel = CategoryHeader, GroupStart = true, Tint = -1, Fixed = true });
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            int tint = 0;
            // Excel: 16,384 columns per sheet; keep one for 'Source Row #' and one for the '<- Summary' link beside the table.
            int maxPropertyColumns = MaxColumns - 3;
            foreach (var tab in orderedTabs)
            {
                bool first = true;
                foreach (var name in tabProps[tab])
                {
                    if (t.Columns.Count - 1 >= maxPropertyColumns)
                    {
                        t.ColumnsCut++;
                        if (t.ColumnsCutNames.Count < 50) t.ColumnsCutNames.Add(tab + " > " + name);
                        index[Key(tab, name)] = -1;
                        continue;
                    }
                    index[Key(tab, name)] = t.Columns.Count;
                    t.Columns.Add(new TableColumn
                    {
                        Tab = tab, Name = name, Header = name,
                        GroupLabel = first ? tab : "", GroupStart = first, Tint = tint
                    });
                    first = false;
                }
                if (!first) t.Tabs++;
                tint = 1 - tint;
            }
            if (t.ColumnsCut > 0)
                t.Notes.Add(t.ColumnsCut + " (tab, property) column(s) left out: the sheet would pass Excel's 16,384-column limit (first: " +
                            string.Join("; ", t.ColumnsCutNames.Take(5)) + ").");
            t.Columns.Add(new TableColumn { Tab = "", Name = SourceRowHeader, Header = SourceRowHeader, GroupLabel = SourceRowHeader, GroupStart = true, Tint = -1, Fixed = true });

            // ---- Pass 2: fill rows (text exactly as Navisworks displayed it).
            int n = t.Columns.Count;
            foreach (var e in elements)
            {
                var row = new object[n];
                row[0] = e.Category;
                var occ = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var set in e.Sets)
                {
                    if (!set.Exported || IsCategoryTab(set.TabName, o)) continue;
                    foreach (var p in set.Props)
                    {
                        string col = ColumnName(set.TabName, p.Name, occ);
                        int c = index[Key(set.TabName, col)];
                        if (c >= 0) row[c] = p.Text;
                    }
                }
                row[n - 1] = (double)e.SourceRow;                  // a number (house rule: numbers as numbers)
                t.Rows.Add(row);
            }
            Describe(t);

            // ---- Numeric conversion of Length / Area / Volume columns (off by default).
            if (!o.ConvertQuantityColumnsToNumbers) return t;
            for (int c = 1; c < n - 1; c++)
            {
                var col = t.Columns[c];
                QuantityKind expected = KindFromName(col.Name, o);
                if (expected == QuantityKind.None) continue;
                ConvertColumn(t, c, expected, o);
            }
            return t;
        }

        public const string BoqCodeHeader = "BOQ Code";
        public const string KeyGroup = "Key parameters";
        public static readonly string[] LeadHeaders = { "Family", "Type", "Length (m)", "Area (m²)", "Volume (m³)" };

        /// <summary>
        /// The one-sheet layout ('All Elements'): every element of every category in one table. Columns: Category; the key
        /// parameters Family, Type (taken out of the Element tab), Length (m), Area (m²), Volume (m³) (numbers; the panel text stays in the Element group);
        /// the rest of the Element tab; every other tab A-Z; inside each tab the parameters A-Z (numbers read as numbers);
        /// then BOQ Code and Source Row #. Rows in BOQ order: Category, Family, Type, detail, then Source Row #.
        /// </summary>
        public static CategoryTable BuildCombined(IList<ElementRecord> elements, ExportOptions o, IDictionary<ElementRecord, ElementKeys> keys,
            IDictionary<ElementRecord, GroupedBoqLine> lineOf, bool parallel = false)
        {
            var t = new CategoryTable { Category = "All categories" };
            var nat = NaturalComparer.Instance;

            // ---- discover (tab, property #N) columns; the moved key values are not listed again
            var tabProps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            Action<ElementRecord, Dictionary<string, HashSet<string>>> discover = (e, into) =>
            {
                var moved = keys[e].Moved;
                var occ = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var set in e.Sets)
                {
                    if (!set.Exported || IsCategoryTab(set.TabName, o)) continue;
                    HashSet<string> names;
                    if (!into.TryGetValue(set.TabName, out names)) { names = new HashSet<string>(StringComparer.Ordinal); into[set.TabName] = names; }
                    foreach (var p in set.Props)
                    {
                        string col = ColumnName(set.TabName, p.Name, occ);     // counted with the moved ones: '#N' as on the category sheets
                        if (!moved.Contains(p)) names.Add(col);
                    }
                }
            };
            if (parallel)
            {
                // one set of columns per worker, merged at the end (the order comes from sorting below, not from discovery)
                var gate = new object();
                System.Threading.Tasks.Parallel.For(0, elements.Count, () => new Dictionary<string, HashSet<string>>(StringComparer.Ordinal),
                    (i, state, local) => { discover(elements[i], local); return local; },
                    local =>
                    {
                        lock (gate)
                            foreach (var kv in local)
                            {
                                HashSet<string> names;
                                if (!tabProps.TryGetValue(kv.Key, out names)) tabProps[kv.Key] = kv.Value;
                                else names.UnionWith(kv.Value);
                            }
                    });
            }
            else foreach (var e in elements) discover(e, tabProps);
            var orderedTabs = tabProps.Keys
                .OrderBy(x => string.Equals((x ?? "").Trim(), o.PrimaryTab, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => x, nat)
                .ToList();

            t.Columns.Add(new TableColumn { Tab = "", Name = CategoryHeader, Header = CategoryHeader, GroupLabel = CategoryHeader, GroupStart = true, Tint = -1, Fixed = true });
            for (int i = 0; i < LeadHeaders.Length; i++)
                t.Columns.Add(new TableColumn
                {
                    Tab = o.PrimaryTab, Name = LeadHeaders[i], Header = LeadHeaders[i], GroupLabel = i == 0 ? KeyGroup : "", GroupStart = i == 0,
                    Tint = 0, Numeric = i >= 2
                });
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            int maxPropertyColumns = MaxColumns - 4;            // + BOQ Code, Source Row # and the '<- Summary' link
            int tint = 1;
            foreach (var tab in orderedTabs)
            {
                bool first = true;
                foreach (var name in tabProps[tab].OrderBy(x => x, nat))
                {
                    if (t.Columns.Count - 1 >= maxPropertyColumns)
                    {
                        t.ColumnsCut++;
                        if (t.ColumnsCutNames.Count < 50) t.ColumnsCutNames.Add(tab + " > " + name);
                        index[Key(tab, name)] = -1;
                        continue;
                    }
                    index[Key(tab, name)] = t.Columns.Count;
                    t.Columns.Add(new TableColumn { Tab = tab, Name = name, Header = name, GroupLabel = first ? tab : "", GroupStart = first, Tint = tint });
                    first = false;
                }
                if (!first) t.Tabs++;
                tint = 1 - tint;
            }
            t.Tabs++;                                            // the key parameters group
            t.Columns.Add(new TableColumn { Tab = "", Name = BoqCodeHeader, Header = BoqCodeHeader, GroupLabel = BoqCodeHeader, GroupStart = true, Tint = -1, Fixed = true });
            t.Columns.Add(new TableColumn { Tab = "", Name = SourceRowHeader, Header = SourceRowHeader, GroupLabel = SourceRowHeader, GroupStart = true, Tint = -1, Fixed = true });
            if (t.ColumnsCut > 0)
                t.Notes.Add(t.ColumnsCut + " (tab, property) column(s) left out: the sheet would pass Excel's 16,384-column limit (first: " +
                            string.Join("; ", t.ColumnsCutNames.Take(5)) + ").");

            // ---- rows in BOQ order
            var ordered = elements
                .OrderBy(e => e.Category, nat).ThenBy(e => keys[e].Family, nat).ThenBy(e => keys[e].Type, nat).ThenBy(e => keys[e].Detail, nat)
                .ThenBy(e => e.SourceRow)
                .ToList();
            int n = t.Columns.Count;
            // rows are independent: built on all cores in fast mode (read-only inputs, one slot per row)
            var rows = new object[ordered.Count][];
            Action<int> build = i => rows[i] = CombinedRow(ordered[i], keys[ordered[i]], lineOf, index, n, o);
            if (parallel) System.Threading.Tasks.Parallel.For(0, rows.Length, build);
            else for (int i = 0; i < rows.Length; i++) build(i);
            t.Rows.AddRange(rows);
            foreach (var r in rows)
                for (int c = 3; c <= 5; c++) if (r[c] is string) t.QuantitiesKeptAsText++;
            Describe(t);
            return t;
        }

        private static object[] CombinedRow(ElementRecord e, ElementKeys k, IDictionary<ElementRecord, GroupedBoqLine> lineOf, Dictionary<string, int> index,
            int n, ExportOptions o)
        {
            var row = new object[n];
            row[0] = e.Category;
            row[1] = k.FamilyValue == null ? null : k.FamilyValue.Text;
            row[2] = k.TypeValue == null ? null : k.TypeValue.Text;
            row[3] = Quantity(k.Length, k.LengthSi);
            row[4] = Quantity(k.Area, k.AreaSi);
            row[5] = Quantity(k.Volume, k.VolumeSi);
            var occ = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var set in e.Sets)
            {
                if (!set.Exported || IsCategoryTab(set.TabName, o)) continue;
                foreach (var p in set.Props)
                {
                    string col = ColumnName(set.TabName, p.Name, occ);
                    if (k.Moved.Contains(p)) continue;
                    int c = index[Key(set.TabName, col)];
                    if (c >= 0) row[c] = p.Text;
                }
            }
            GroupedBoqLine line;
            row[n - 2] = lineOf.TryGetValue(e, out line) ? line.Code : "";
            row[n - 1] = (double)e.SourceRow;
            return row;
        }

        /// <summary>A key quantity: the number in m / m² / m³ when the text reads as one, else the text itself (never lost).</summary>
        private static object Quantity(PropValue p, double? si)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Text)) return null;
            if (si.HasValue) return si.Value;
            return p.Text;
        }

        /// <summary>Excel's column limit (XlsxWriter.MaxCols), kept here so Core tables never exceed it.</summary>
        public const int MaxColumns = 16384;

        /// <summary>
        /// Per column: how many elements carry a value (Parameter Index, Checks) and whether it reads as numbers - right-aligned
        /// when every one of the first 200 values looks numeric ("1493937", "3,300 m"); text stays left-aligned.
        /// </summary>
        private static void Describe(CategoryTable t)
        {
            int n = t.Columns.Count;
            for (int c = 0; c < n; c++)
            {
                var col = t.Columns[c];
                int filled = 0, sampled = 0;
                bool numeric = true;
                foreach (var row in t.Rows)
                {
                    object v = row[c];
                    if (v == null) continue;
                    string s = v as string;
                    if (s != null && s.Length == 0) continue;
                    filled++;
                    if (sampled < 200)
                    {
                        sampled++;
                        if (s != null && !QuantityParser.LooksNumeric(s)) numeric = false;
                    }
                }
                col.Filled = filled;
                col.RightAlign = col.Name != CategoryHeader && sampled > 0 && numeric;
            }
        }

        internal static bool IsCategoryTab(string tab, ExportOptions o)
        {
            return o.ExcludeCategoryTab && string.Equals((tab ?? "").Trim(), o.CategoryTab, StringComparison.OrdinalIgnoreCase);
        }

        private static string Key(string tab, string col) { return tab + "\u0001" + col; }

        /// <summary>2nd and later occurrence of the same (tab, property) on one element gets " #N".</summary>
        internal static string ColumnName(string tab, string prop, Dictionary<string, int> occ)
        {
            string k = Key(tab, prop);
            int count;
            occ.TryGetValue(k, out count);
            count++;
            occ[k] = count;
            return count == 1 ? prop : prop + " #" + count;
        }

        public static QuantityKind KindFromName(string name, ExportOptions o)
        {
            foreach (var q in o.QuantityColumnNames)
            {
                if (!string.Equals((name ?? "").Trim(), q, StringComparison.OrdinalIgnoreCase)) continue;
                switch (q.ToLowerInvariant())
                {
                    case "length": return QuantityKind.Length;
                    case "area": return QuantityKind.Area;
                    case "volume": return QuantityKind.Volume;
                }
            }
            return QuantityKind.None;
        }

        private static void ConvertColumn(CategoryTable t, int c, QuantityKind expected, ExportOptions o)
        {
            var col = t.Columns[c];
            string where = col.Name + " (" + col.Tab + " set)";
            var parsed = new List<KeyValuePair<int, ParsedQuantity>>();
            string unit = null;
            bool allSuffixed = true, allBare = true, sameUnit = true, ok = true;
            string firstBad = null;

            for (int r = 0; r < t.Rows.Count; r++)
            {
                var s = t.Rows[r][c] as string;
                if (string.IsNullOrWhiteSpace(s)) continue;
                ParsedQuantity q;
                if (!QuantityParser.TryParse(s, out q) || (!q.IsBare && q.Kind != expected))
                {
                    ok = false;
                    firstBad = s;
                    break;
                }
                if (q.IsBare) allSuffixed = false; else allBare = false;
                if (!q.IsBare)
                {
                    if (unit == null) unit = q.Unit;
                    else if (!string.Equals(unit, q.Unit, StringComparison.Ordinal)) sameUnit = false;
                }
                parsed.Add(new KeyValuePair<int, ParsedQuantity>(r, q));
            }

            if (parsed.Count == 0)
            {
                t.Notes.Add(where + ": no populated values - kept as text.");
                return;
            }
            if (!ok)
            {
                t.Notes.Add(where + ": unrecognised value \"" + firstBad + "\" - whole column kept as text, verbatim.");
                return;
            }
            if (allSuffixed && sameUnit)
            {
                foreach (var kv in parsed) t.Rows[kv.Key][c] = kv.Value.Number;
                col.Numeric = true;
                col.Header = col.Name + " (" + unit + ")";
                t.Notes.Add(where + ": every populated value carried '" + unit + "' - stored as a number exactly as displayed, unit moved to the header.");
                return;
            }
            if (allBare)
            {
                if (!o.AssumeBareNumbersAreFeet)
                {
                    t.Notes.Add(where + ": no unit suffix on any populated value - kept as text (bare-number assumption switched off).");
                    return;
                }
                double f = QuantityParser.BareFeetFactor(expected);
                foreach (var kv in parsed) t.Rows[kv.Key][c] = kv.Value.Number * f;
                col.Numeric = true;
                string si = QuantityParser.SiUnitLabel(expected);
                col.Header = col.Name + " (" + si + ") (calculated)";
                t.Notes.Add(where + ": no unit suffix on any populated value - assumed Revit-internal feet and converted to " + si +
                            " (calculated, factor " + f.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ").");
                return;
            }
            t.Notes.Add(where + ": mixed units (or suffixed and bare values mixed) - kept as text, verbatim.");
        }
    }
}

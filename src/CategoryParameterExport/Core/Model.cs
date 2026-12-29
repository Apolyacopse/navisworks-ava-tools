// Navisworks-independent data model. Everything in Core/ compiles without the
// Navisworks API so it can be exercised by the fixture runner in tests/.
using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>Physical kind of a typed Navisworks value.</summary>
    public enum QuantityKind
    {
        None = 0,
        Length = 1,
        Area = 2,
        Volume = 3,
        Angle = 4
    }

    /// <summary>One property value exactly as read from the model.</summary>
    public sealed class PropValue
    {
        public PropValue(string name, string text, QuantityKind kind, double? rawSi)
        {
            Name = name ?? string.Empty;
            Text = text ?? string.Empty;
            Kind = kind;
            RawSi = rawSi;
        }

        /// <summary>Property display name as Navisworks reports it.</summary>
        public string Name { get; private set; }

        /// <summary>Text as Navisworks displays it (units included for typed values).</summary>
        public string Text { get; private set; }

        /// <summary>Kind of the underlying VariantData (None for untyped values).</summary>
        public QuantityKind Kind { get; private set; }

        /// <summary>
        /// Independent value computed from the raw stored double: m / m2 / m3 via the element's
        /// own model unit, or degrees for an angle (stored in radians). Used only as a
        /// cross-check against Text; null when not a typed quantity or the unit is unknown.
        /// </summary>
        public double? RawSi { get; private set; }
    }

    /// <summary>One property tab (Navisworks PropertyCategory) occurrence on an element.</summary>
    public sealed class PropertySet
    {
        public PropertySet(string tabName)
        {
            TabName = tabName ?? string.Empty;
            Props = new List<PropValue>();
            Exported = true;
        }

        public string TabName { get; private set; }
        public List<PropValue> Props { get; private set; }

        /// <summary>
        /// false = read only for the category rule and the BOQ (Description / Detail / quantities)
        /// and never written to a category sheet. Used by the 'Element tab only' scope so the BOQ is
        /// identical whichever scope is chosen.
        /// </summary>
        public bool Exported { get; set; }
    }

    /// <summary>Which property tabs become columns on the category sheets.</summary>
    public enum ParameterScope
    {
        /// <summary>Every tab the Properties panel shows.</summary>
        AllTabs = 0,

        /// <summary>Only the 'Element' tab.</summary>
        ElementTabOnly = 1,

        /// <summary>Only the (tab, parameter) pairs the user ticked in the parameter picker.</summary>
        SelectedParameters = 2
    }

    /// <summary>Which model items become rows.</summary>
    public enum ItemScope
    {
        /// <summary>Exactly the items in the Navisworks selection, in selection order.</summary>
        Selection = 0,

        /// <summary>Every element found below the selected items (and selected elements themselves), in tree order.</summary>
        BelowSelection = 1,

        /// <summary>Every element of every model in the document, in tree order.</summary>
        WholeModel = 2
    }

    /// <summary>How far the model tree is opened to find the elements.</summary>
    public enum ElementDetail
    {
        /// <summary>One row per real object: wrappers and assemblies are opened when the parts have data of their own.</summary>
        Automatic = 0,
        /// <summary>The first object below the file, layer and group nodes (every version before 1.22).</summary>
        FirstObject = 1,
        /// <summary>Every part of every object down to the last level; Revit elements stay whole, with their nested elements.</summary>
        EveryPart = 2
    }

    /// <summary>How the elements are laid out in the workbook.</summary>
    public enum ExportLayout
    {
        /// <summary>One sheet per category, the classic BOQ (DataTools Link uses the same codes).</summary>
        PerCategory = 0,

        /// <summary>Every element of every category on one sheet ('All Elements'), with the grouped BOQ with totals.</summary>
        SingleSheet = 1
    }

    /// <summary>One (tab, parameter) pair as the Properties panel names it.</summary>
    public struct ParameterKey : IEquatable<ParameterKey>
    {
        public ParameterKey(string tab, string name) { Tab = tab ?? ""; Name = name ?? ""; }
        public readonly string Tab;
        public readonly string Name;
        public bool Equals(ParameterKey o) { return string.Equals(Tab, o.Tab, StringComparison.Ordinal) && string.Equals(Name, o.Name, StringComparison.Ordinal); }
        public override bool Equals(object obj) { return obj is ParameterKey && Equals((ParameterKey)obj); }
        public override int GetHashCode() { unchecked { return Tab.GetHashCode() * 397 ^ Name.GetHashCode(); } }
        public override string ToString() { return Tab + " > " + Name; }

        /// <summary>Line format of the remembered-selection file: tab, TAB character, name.</summary>
        public string ToLine() { return Tab.Replace("\t", " ") + "\t" + Name.Replace("\t", " "); }

        public static bool TryParseLine(string line, out ParameterKey key)
        {
            key = default(ParameterKey);
            if (string.IsNullOrEmpty(line)) return false;
            int i = line.IndexOf('\t');
            if (i < 0) return false;
            key = new ParameterKey(line.Substring(0, i), line.Substring(i + 1));
            return true;
        }
    }

    /// <summary>A parameter found by the selection scan, for the picker.</summary>
    public sealed class FoundParameter
    {
        public ParameterKey Key;
        public int Elements;       // selected items that carry it
        public int FirstSeen;      // discovery order (keeps the panel's property order)
    }

    /// <summary>One selected model item.</summary>
    public sealed class ElementRecord
    {
        public ElementRecord(int sourceRow)
        {
            SourceRow = sourceRow;
            Sets = new List<PropertySet>();
            Category = string.Empty;
            CategorySource = string.Empty;
        }

        /// <summary>1-based position of the item in the Navisworks selection.</summary>
        public int SourceRow { get; private set; }

        /// <summary>Resolved category (sheet name source).</summary>
        public string Category { get; set; }

        /// <summary>Which rule resolved the category (for the Method sheet counts).</summary>
        public string CategorySource { get; set; }

        /// <summary>Unit resolution outcome: "model", "document" or "unresolved".</summary>
        public string UnitSource { get; set; }

        public List<PropertySet> Sets { get; private set; }

        /// <summary>The element's Navisworks box in metres (min x, y, z, max x, y, z); null = not read or none.</summary>
        public double[] Box { get; set; }

        /// <summary>
        /// First non-blank value of <paramref name="propName"/>, searching the preferred
        /// tab first and then every other tab in the order Navisworks reported them.
        /// </summary>
        public PropValue Find(string propName, string preferredTab, bool preferredTabOnly)
        {
            if (preferredTab != null)
            {
                foreach (var set in Sets)
                {
                    if (!Eq(set.TabName, preferredTab)) continue;
                    foreach (var p in set.Props)
                        if (Eq(p.Name, propName) && !string.IsNullOrWhiteSpace(p.Text)) return p;
                }
                if (preferredTabOnly) return null;
            }
            foreach (var set in Sets)
            {
                if (preferredTab != null && Eq(set.TabName, preferredTab)) continue;
                foreach (var p in set.Props)
                    if (Eq(p.Name, propName) && !string.IsNullOrWhiteSpace(p.Text)) return p;
            }
            return null;
        }

        /// <summary>
        /// First non-blank value of <paramref name="propName"/> on the element's own tabs only: the preferred tab, then
        /// each of <paramref name="ownTabs"/> in order. Never a tab of a referenced object (Reference Level, System Type,
        /// Material...), whose Family / Type / Comments describe that other object.
        /// </summary>
        public PropValue FindOwn(string propName, string preferredTab, IList<string> ownTabs)
        {
            PropValue p = Find(propName, preferredTab, true);
            if (p != null || ownTabs == null) return p;
            foreach (var tab in ownTabs)
            {
                p = Find(propName, tab, true);
                if (p != null) return p;
            }
            return null;
        }

        // Names are stored exactly as Navisworks reports them (leading/trailing spaces
        // included); lookups by rule name ignore case and surrounding whitespace.
        private static bool Eq(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), System.StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Everything the reader hands to the workbook builder.</summary>
    public sealed class ExportInput
    {
        public ExportInput()
        {
            Elements = new List<ElementRecord>();
            FailedReads = new List<string>();
            FormatStats = new List<FormatStat>();
            FastMismatchSamples = new List<string>();
            Timings = new List<KeyValuePair<string, double>>();
            LeftOut = new List<KeyValuePair<string, int>>();
        }

        /// <summary>Elements read but not exported (<see cref="ExportOptions.ExcludedCategories"/>), per category; set by the workbook builder.</summary>
        public List<KeyValuePair<string, int>> LeftOut { get; private set; }

        /// <summary>Sum of <see cref="LeftOut"/>.</summary>
        public int LeftOutCount { get { int n = 0; foreach (var kv in LeftOut) n += kv.Value; return n; } }

        public string ProjectName { get; set; }
        public string SourceFile { get; set; }
        public string PluginVersion { get; set; }
        public string DisplayUnitsNote { get; set; }
        public string DocumentUnits { get; set; }

        /// <summary>Items to read: the selection size, or the elements found by the walk (BelowSelection / WholeModel).</summary>
        public int SelectionSize { get; set; }

        /// <summary>Which items became rows.</summary>
        public ItemScope Items { get; set; }

        public ElementDetail Detail { get; set; }

        /// <summary>One sheet per category, or every element on one sheet.</summary>
        public ExportLayout Layout { get; set; }

        /// <summary>Items the user had selected (0 for the whole model).</summary>
        public int SelectedItems { get; set; }

        /// <summary>Walk scopes: how the elements were found (counts of nodes visited, containers opened, nested selections dropped).</summary>
        public string ItemsNote { get; set; }
        public List<ElementRecord> Elements { get; private set; }

        /// <summary>Fast mode switched on for this run.</summary>
        public bool FastMode { get; set; }

        /// <summary>Fast mode with every fast value verified against the formatter.</summary>
        public bool VerifyAll { get; set; }

        /// <summary>First mismatches between the fast path and the formatter (fast mode).</summary>
        public List<string> FastMismatchSamples { get; private set; }

        /// <summary>Measured phase durations: (phase, seconds). Always recorded.</summary>
        public List<KeyValuePair<string, double>> Timings { get; private set; }

        /// <summary>Scope = SelectedParameters: the chosen pairs, in picker order (for the Method sheet).</summary>
        public List<ParameterKey> SelectedParameters { get; set; }

        /// <summary>Tabs exported to the category sheets (chosen by the user at run time).</summary>
        public ParameterScope Scope { get; set; }

        /// <summary>Elements without a Revit category: they carry the 'AVA Source' tab (<see cref="SourceRules"/>).</summary>
        public int OtherSources { get; set; }

        /// <summary>Revit elements whose type parameters come from the type node above them.</summary>
        public int TypeFromNode { get; set; }

        /// <summary>Which Navisworks property set list was read (panel-filtered or all).</summary>
        public string PropertySourceNote { get; set; }

        /// <summary>How each value was turned into text, per Navisworks data type.</summary>
        public List<FormatStat> FormatStats { get; private set; }

        /// <summary>Type Catalogue: every type with its picture, in sheet order; null = sheet not wanted.</summary>
        public List<TypeEntry> Catalogue { get; set; }

        /// <summary>How long the pictures took and how many failed, for the Method sheet and the log.</summary>
        public string PictureNote { get; set; }

        public bool ValueCounts { get; set; }
        public bool DataQuality { get; set; }

        /// <summary>The 'AVA Position' tab was added to the elements.</summary>
        public bool Position { get; set; }

        /// <summary>Categories the user left out in the category picker, with their element counts; null = every category.</summary>
        public string CategoryNote { get; set; }

        /// <summary>One line per item that could not be read (source row + reason).</summary>
        public List<string> FailedReads { get; private set; }
    }

    /// <summary>Formatting outcome for one Navisworks data type.</summary>
    public sealed class FormatStat
    {
        public string DataType;
        public long Values;
        public long PanelFormatter;   // LcOaData.ConvertAndPrettyPrint
        public long PrettyPrint;      // LcOaData.PrettyPrint (no unit conversion)
        public long Fallback;         // plugin's own per-type formatting

        // Fast mode only.
        public long FastPath;         // values produced by the direct typed read
        public long FastVerified;     // fast values also run through the formatter and compared
        public long FastMismatches;   // compared values that differed (formatter text was used)
        public bool FastDisabled;     // fast path switched off for this type after a mismatch
    }

    /// <summary>Choices made in the start dialog.</summary>
    public sealed class RunOptions
    {
        public ParameterScope Scope = ParameterScope.AllTabs;

        /// <summary>Which items become rows.</summary>
        public ItemScope Items = ItemScope.Selection;

        /// <summary>One sheet per category, or every element on one sheet.</summary>
        public ExportLayout Layout = ExportLayout.PerCategory;

        public ElementDetail Detail = ElementDetail.Automatic;

        /// <summary>Leave out items hidden in the current view.</summary>
        public bool SkipHidden;

        /// <summary>
        /// Fast mode: text / integer / yes-no values are read directly instead of through the
        /// Navisworks formatter (a verified sample is still compared against the formatter),
        /// the tab list is fetched once per element, phases are timed and the category
        /// sheets are prepared on several cores.
        /// </summary>
        public bool FastMode;

        /// <summary>Fast mode: compare EVERY fast value with the formatter (slow; one-off proof).</summary>
        public bool VerifyAll;

        /// <summary>Show the list of categories before reading and export only the ticked ones.</summary>
        public bool PickCategories;

        // ---- extra sheets / columns; all off = the workbook of 1.19.0
        public bool Catalogue, ValueCounts, DataQuality, Position;

        /// <summary>Scope = SelectedParameters: the ticked (tab, parameter) pairs.</summary>
        public HashSet<ParameterKey> SelectedParameters;
    }
}

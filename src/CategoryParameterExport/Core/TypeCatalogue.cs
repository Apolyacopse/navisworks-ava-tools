using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>One line of the Type Catalogue: a Category + Family + Type, its elements and the picture of one of them.</summary>
    public sealed class TypeEntry
    {
        public string Category = "", Family = "", Type = "";
        /// <summary>Source Row # of every element of the type, ascending.</summary>
        public readonly List<int> Rows = new List<int>();
        /// <summary>PNG of the pictured element; null = none (<see cref="Note"/> says why).</summary>
        public byte[] Png;
        /// <summary>Source Row # of the pictured element (0 = none).</summary>
        public int PicturedRow;
        /// <summary>Size of the pictured element's Navisworks box along X, Y, Z in metres; null = not known.</summary>
        public double[] BoxSize;
        public string Note = "";
    }

    public static class TypeCatalogue
    {
        /// <summary>Pictures per workbook; further types are listed without one (file size, time).</summary>
        public const int MaxPictures = 3000;
        /// <summary>Picture size in the file (twice the size on the sheet, sharp when zoomed or at 150 % scaling).</summary>
        public const int PictureWidth = 400, PictureHeight = 300;

        /// <summary>Types of the exported elements in catalogue order: Category, Family, Type, numbers in order.</summary>
        public static List<TypeEntry> Group(ExportInput input, ExportOptions o)
        {
            var map = new Dictionary<string, TypeEntry>(StringComparer.Ordinal);
            foreach (var e in input.Elements)
            {
                CategoryResolver.Resolve(e, o);
                if (o.IsExcludedCategory(e.Category)) continue;
                PropValue f = e.FindOwn("Family", o.PrimaryTab, o.OwnTypeTabs), t = e.FindOwn("Type", o.PrimaryTab, o.OwnTypeTabs);
                string fam = f == null ? "" : f.Text.Trim(), type = t == null ? "" : t.Text.Trim();
                string key = e.Category + "\u0001" + fam + "\u0001" + type;
                TypeEntry x;
                if (!map.TryGetValue(key, out x)) map[key] = x = new TypeEntry { Category = e.Category, Family = fam, Type = type };
                x.Rows.Add(e.SourceRow);
            }
            var nat = NaturalComparer.Instance;
            foreach (var x in map.Values) x.Rows.Sort();
            return map.Values.OrderBy(x => x.Category, nat).ThenBy(x => x.Family, nat).ThenBy(x => x.Type, nat).ToList();
        }
    }

    /// <summary>'Position and size': the element's Navisworks box as its own parameter tab.</summary>
    public static class ElementPosition
    {
        public const string Tab = "AVA Position";

        public static void Add(ElementRecord e)
        {
            if (e.Box == null) return;
            var set = new PropertySet(Tab);
            string[] ax = { "X", "Y", "Z" };
            for (int i = 0; i < 3; i++) set.Props.Add(new PropValue("Centre " + ax[i] + " (m)", Text((e.Box[i] + e.Box[i + 3]) / 2), QuantityKind.None, null));
            for (int i = 0; i < 3; i++) set.Props.Add(new PropValue("Size " + ax[i] + " (m)", Text(e.Box[i + 3] - e.Box[i]), QuantityKind.None, null));
            set.Props.Add(new PropValue("Bottom Z (m)", Text(e.Box[2]), QuantityKind.None, null));
            e.Sets.Add(set);
        }

        private static string Text(double v) { return (Math.Round(v, 3, MidpointRounding.AwayFromZero) + 0.0).ToString("0.000", CultureInfo.InvariantCulture); }
    }

    /// <summary>How often each value of a parameter occurs in a category.</summary>
    public sealed class ValueCount
    {
        public string Category, Tab, Name, Value;
        public int Elements, WithValue, InCategory;
    }

    public static class ValueCounter
    {
        /// <summary>A parameter with more different values than this is not a list worth counting.</summary>
        public const int MaxValues = 50;
        public const int MaxRows = 200000;

        private sealed class Slot
        {
            public string Tab, Name;
            public int Filled, Order;
            public Dictionary<string, int> Values = new Dictionary<string, int>(StringComparer.Ordinal);    // null = too many
        }

        /// <summary>
        /// Per category every exported parameter with at most <see cref="MaxValues"/> different values, at least one of them on
        /// more than one element (a parameter that is different on every element, like an ID, is no list).
        /// </summary>
        public static List<ValueCount> Count(IList<ElementRecord> elements, ExportOptions o, out bool cut)
        {
            var cats = new Dictionary<string, Dictionary<string, Slot>>(StringComparer.Ordinal);
            var size = new Dictionary<string, int>(StringComparer.Ordinal);
            var occ = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in elements)
            {
                Dictionary<string, Slot> slots;
                if (!cats.TryGetValue(e.Category, out slots)) cats[e.Category] = slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
                int n;
                size.TryGetValue(e.Category, out n);
                size[e.Category] = n + 1;
                occ.Clear();
                foreach (var set in e.Sets)
                {
                    if (!set.Exported || CategoryTableBuilder.IsCategoryTab(set.TabName, o)) continue;
                    foreach (var p in set.Props)
                    {
                        string name = CategoryTableBuilder.ColumnName(set.TabName, p.Name, occ);
                        if (string.IsNullOrWhiteSpace(p.Text)) continue;
                        string key = set.TabName + "\u0001" + name;
                        Slot s;
                        if (!slots.TryGetValue(key, out s)) slots[key] = s = new Slot { Tab = set.TabName, Name = name, Order = slots.Count };
                        s.Filled++;
                        if (s.Values == null) continue;
                        int k;
                        s.Values.TryGetValue(p.Text, out k);
                        s.Values[p.Text] = k + 1;
                        if (s.Values.Count > MaxValues) s.Values = null;
                    }
                }
            }
            var nat = NaturalComparer.Instance;
            var list = new List<ValueCount>();
            cut = false;
            foreach (var cat in cats.Keys.OrderBy(c => c, nat))
                foreach (var s in cats[cat].Values
                    .Where(s => s.Values != null && s.Filled > s.Values.Count)
                    .OrderBy(s => string.Equals((s.Tab ?? "").Trim(), o.PrimaryTab, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(s => s.Tab, nat).ThenBy(s => s.Name, nat))
                {
                    if (list.Count + s.Values.Count > MaxRows) { cut = true; return list; }
                    foreach (var kv in s.Values.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, nat))
                        list.Add(new ValueCount { Category = cat, Tab = s.Tab, Name = s.Name, Value = kv.Key, Elements = kv.Value, WithValue = s.Filled, InCategory = size[cat] });
                }
            return list;
        }
    }

    /// <summary>One finding about the model (never an error of the export; the elements stay in the workbook).</summary>
    public sealed class QualityFinding
    {
        public string Rule, Category = "", Family = "", Type = "", Value = "";
        public List<ElementRecord> Elements = new List<ElementRecord>();
    }

    /// <summary>Data Quality: what a take-off should know about the model before the quantities are used.</summary>
    public static class QualityRules
    {
        public const string SameGuid = "Same IfcGUID on several elements";
        public const string SamePlace = "Same type at the same place (possible duplicate)";
        public const string SameMark = "Same Mark on several elements";
        public const string NoQuantity = "No quantity for the BOQ unit";
        public const string ZeroQuantity = "Length, Area or Volume is zero";
        public const string NoType = "No Family and no Type";
        public const string NoCategory = "No category";
        public const string Demolished = "Demolished";

        public static readonly string[] Order = { SameGuid, SamePlace, SameMark, NoQuantity, ZeroQuantity, NoType, NoCategory, Demolished };

        public static string Meaning(string rule)
        {
            switch (rule)
            {
                case SameGuid: return "The same Revit / IFC element may be in the model twice (a file appended twice, two exports of one model): counted twice in the BOQ";
                case SamePlace: return "Same Category, Family and Type, and the same Navisworks box to 1 mm: probably modelled or appended twice";
                case SameMark: return "A mark is meant to be unique inside its category";
                case NoQuantity: return "The category is measured in m, m² or m³, but these elements report no such value on the Element tab";
                case ZeroQuantity: return "The Element tab says 0";
                case NoType: return "Not enough information to price the element";
                case NoCategory: return "No category property was found (sheet 'Unclassified')";
                default: return "Element tab > Phase Demolished holds a phase: normally not part of new work";
            }
        }

        /// <summary>Findings by rule, and the rules that could not be checked because their data was not read.</summary>
        public static List<QualityFinding> Find(IList<ElementRecord> elements, ExportOptions o, List<string> notChecked)
        {
            var found = new List<QualityFinding>();
            var guid = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var mark = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var place = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var noQty = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var zero = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var noType = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var noCat = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            var demo = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
            bool anyGuid = false, anyMark = false, anyBox = false, anyPhase = false;
            Action<Dictionary<string, List<ElementRecord>>, string, ElementRecord> put = (d, k, e) =>
            {
                List<ElementRecord> l;
                if (!d.TryGetValue(k, out l)) d[k] = l = new List<ElementRecord>();
                l.Add(e);
            };
            foreach (var e in elements)
            {
                var k = ElementKeys.Of(e, o);
                string type = e.Category + "\u0001" + k.Family + "\u0001" + k.Type;
                PropValue p = e.Find("IfcGUID", o.PrimaryTab, true);
                if (p != null) { anyGuid = true; put(guid, "\u0001\u0001\u0001" + p.Text.Trim(), e); }
                p = e.Find("Mark", o.PrimaryTab, true);
                if (p != null) { anyMark = true; put(mark, e.Category + "\u0001\u0001\u0001" + p.Text.Trim(), e); }
                if (e.Box != null)
                {
                    anyBox = true;
                    put(place, type + "\u0001" + string.Join(", ", e.Box.Select(v => (Math.Round(v, 3) + 0.0).ToString("0.000", CultureInfo.InvariantCulture))), e);
                }
                string unit = GroupedBoqBuilder.UnitOf(e.Category);
                if ((unit == "m" && !k.LengthSi.HasValue) || (unit == "m²" && !k.AreaSi.HasValue) || (unit == "m³" && !k.VolumeSi.HasValue))
                    put(noQty, type + "\u0001" + GroupedBoqBuilder.QuantityName(unit) + " (" + unit + ")", e);
                string z = string.Join(", ", new[] { k.LengthSi == 0 ? "Length" : null, k.AreaSi == 0 ? "Area" : null, k.VolumeSi == 0 ? "Volume" : null }.Where(x => x != null));
                if (z.Length > 0) put(zero, type + "\u0001" + z + " = 0", e);
                if (k.Family.Length == 0 && k.Type.Length == 0) put(noType, e.Category + "\u0001\u0001\u0001", e);
                if (e.CategorySource == CategoryResolver.RuleNone) put(noCat, e.Category + "\u0001\u0001\u0001", e);
                p = e.Find("Phase Demolished", o.PrimaryTab, true);
                if (p != null) { anyPhase = true; if (!IsNone(p.Text)) put(demo, type + "\u0001" + p.Text.Trim(), e); }
            }
            Action<string, Dictionary<string, List<ElementRecord>>, int> take = (rule, d, least) =>
            {
                var nat = NaturalComparer.Instance;
                foreach (var kv in d.Where(kv => kv.Value.Count >= least)
                                    .Select(kv => new { P = kv.Key.Split('\u0001'), kv.Value })
                                    .OrderBy(x => x.P[0], nat).ThenBy(x => x.P[1], nat).ThenBy(x => x.P[2], nat).ThenBy(x => x.P[3], nat))
                {
                    var f = new QualityFinding { Rule = rule, Category = kv.P[0], Family = kv.P[1], Type = kv.P[2], Value = kv.P[3], Elements = kv.Value };
                    if (f.Category.Length == 0) f.Category = string.Join(", ", kv.Value.Select(e => e.Category).Distinct(StringComparer.Ordinal).Take(3));
                    found.Add(f);
                }
            };
            take(SameGuid, guid, 2); take(SamePlace, place, 2); take(SameMark, mark, 2); take(NoQuantity, noQty, 1);
            take(ZeroQuantity, zero, 1); take(NoType, noType, 1); take(NoCategory, noCat, 1); take(Demolished, demo, 1);
            if (elements.Count > 0)
            {
                if (!anyGuid) notChecked.Add(SameGuid);
                if (!anyBox) notChecked.Add(SamePlace);
                if (!anyMark) notChecked.Add(SameMark);
                if (!anyPhase) notChecked.Add(Demolished);
            }
            return found;
        }

        private static bool IsNone(string s)
        {
            s = (s ?? "").Trim();
            return s.Length == 0 || string.Equals(s, "None", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "<None>", StringComparison.OrdinalIgnoreCase) || s == "-1";
        }
    }
}

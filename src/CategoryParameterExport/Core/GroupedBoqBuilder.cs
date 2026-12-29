using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>The key values of one element, read once and shared by the 'All Elements' sheet and the grouped BOQ.</summary>
    public sealed class ElementKeys
    {
        public string Family = "", Type = "", Detail = "";
        /// <summary>The Family / Type values as read (exact panel text for the sheet; the keys above are trimmed for grouping).</summary>
        public PropValue FamilyValue, TypeValue;
        /// <summary>The Element-tab Length / Area / Volume as read (null when the element does not report it).</summary>
        public PropValue Length, Area, Volume;
        /// <summary>The same in m / m² / m³ when the text could be read as a quantity; null otherwise.</summary>
        public double? LengthSi, AreaSi, VolumeSi;
        /// <summary>The Family / Type values shown in the lead columns, so the sheet does not repeat them in their tab group.</summary>
        public readonly HashSet<PropValue> Moved = new HashSet<PropValue>();

        public static ElementKeys Of(ElementRecord e, ExportOptions o)
        {
            var k = new ElementKeys();
            // Family / Type: the Element tab, else the element's own type tab (Revit Type) - never a referenced object's tab.
            PropValue f = e.FindOwn("Family", o.PrimaryTab, o.OwnTypeTabs), t = e.FindOwn("Type", o.PrimaryTab, o.OwnTypeTabs);
            k.FamilyValue = f;
            k.TypeValue = t;
            k.Family = f == null ? "" : f.Text.Trim();
            k.Type = t == null ? "" : t.Text.Trim();
            k.Detail = BoqBuilder.Detail(e, o);
            // Quantities: the Element tab only (another tab's 'Length' can mean something else).
            k.Length = e.Find("Length", o.PrimaryTab, true);
            k.Area = e.Find("Area", o.PrimaryTab, true);
            k.Volume = e.Find("Volume", o.PrimaryTab, true);
            double si;
            if (k.Length != null && BoqBuilder.TrySi(k.Length, QuantityKind.Length, o, out si)) k.LengthSi = si;
            if (k.Area != null && BoqBuilder.TrySi(k.Area, QuantityKind.Area, o, out si)) k.AreaSi = si;
            if (k.Volume != null && BoqBuilder.TrySi(k.Volume, QuantityKind.Volume, o, out si)) k.VolumeSi = si;
            // Only the Element tab's Family / Type move to the front (exact text, not repeated). Length / Area / Volume stay in
            // the Element group as the panel text: the key columns are converted numbers (calculated), the input stays visible.
            // A value from the Revit Type tab stays in that group too.
            foreach (var set in e.Sets)
            {
                if (!string.Equals((set.TabName ?? "").Trim(), o.PrimaryTab, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var p in set.Props)
                    if (ReferenceEquals(p, f) || ReferenceEquals(p, t)) k.Moved.Add(p);
            }
            return k;
        }
    }

    public sealed class GroupedBoqLine
    {
        public string Code, Category, Family, Type, Detail;
        public List<ElementRecord> Members = new List<ElementRecord>();
        public double Length, Area, Volume;            // sums over the elements that report the quantity (m, m², m³)
        public int LengthCount, AreaCount, VolumeCount; // elements that report it
        public string Unit;                            // "m", "m²", "m³" or "pcs"
        /// <summary>The line quantity in <see cref="Unit"/>, rounded to 2 decimals (calculated); pcs = element count.</summary>
        public double Qty;
        /// <summary>Elements that carry the quantity of <see cref="Unit"/> (all of them for pcs).</summary>
        public int Measured;
    }

    /// <summary>
    /// The grouped BOQ of the one-sheet layout: one line per Category + Family + Type + Detail (size), every line with its
    /// element count and its length, area and volume totals over the elements that report them. The line's BOQ quantity
    /// follows the category: length for linear categories, area for area categories, volume for volume categories, a count
    /// otherwise - and an element without that quantity is counted as unmeasured, never moves the line to another unit.
    /// Sorted A-Z with numbers read as numbers (<see cref="NaturalComparer"/>). Every rule is a plugin default, disclosed.
    /// </summary>
    public static class GroupedBoqBuilder
    {
        /// <summary>Categories whose BOQ quantity is a volume (m³). Linear and area categories: <see cref="BoqBuilder"/>.</summary>
        public static readonly HashSet<string> VolumeCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Structural Foundations", "Structural Columns", "Structural Framing"
        };

        public static string UnitOf(string category)
        {
            if (BoqBuilder.LengthCategories.Contains(category)) return "m";
            if (BoqBuilder.AreaCategories.Contains(category)) return "m²";
            if (VolumeCategories.Contains(category)) return "m³";
            return "pcs";
        }

        /// <summary>Lines in BOQ order and, per element, its line. <paramref name="keys"/> = <see cref="ElementKeys.Of"/> per element.</summary>
        public static List<GroupedBoqLine> Build(IList<ElementRecord> elements, IDictionary<ElementRecord, ElementKeys> keys, out Dictionary<ElementRecord, GroupedBoqLine> lineOf)
        {
            var groups = new Dictionary<string, GroupedBoqLine>(StringComparer.Ordinal);
            foreach (var e in elements)
            {
                var k = keys[e];
                string id = e.Category + "\u0001" + k.Family + "\u0001" + k.Type + "\u0001" + k.Detail;
                GroupedBoqLine line;
                if (!groups.TryGetValue(id, out line))
                {
                    line = new GroupedBoqLine { Category = e.Category, Family = k.Family, Type = k.Type, Detail = k.Detail, Unit = UnitOf(e.Category) };
                    groups[id] = line;
                }
                line.Members.Add(e);
                if (k.LengthSi.HasValue) { line.Length += k.LengthSi.Value; line.LengthCount++; }
                if (k.AreaSi.HasValue) { line.Area += k.AreaSi.Value; line.AreaCount++; }
                if (k.VolumeSi.HasValue) { line.Volume += k.VolumeSi.Value; line.VolumeCount++; }
            }
            var nat = NaturalComparer.Instance;
            var lines = groups.Values
                .OrderBy(l => l.Category, nat).ThenBy(l => l.Family, nat).ThenBy(l => l.Type, nat).ThenBy(l => l.Detail, nat)
                .ToList();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string cat = null, prefix = null;
            int seq = 0;
            lineOf = new Dictionary<ElementRecord, GroupedBoqLine>();
            foreach (var l in lines)
            {
                if (!string.Equals(l.Category, cat, StringComparison.Ordinal)) { cat = l.Category; prefix = BoqBuilder.Prefix(cat, used); seq = 0; }
                l.Code = prefix + (++seq).ToString("D4", CultureInfo.InvariantCulture);
                switch (l.Unit)
                {
                    case "m": l.Qty = Round2(l.Length); l.Measured = l.LengthCount; break;
                    case "m²": l.Qty = Round2(l.Area); l.Measured = l.AreaCount; break;
                    case "m³": l.Qty = Round2(l.Volume); l.Measured = l.VolumeCount; break;
                    default: l.Qty = l.Members.Count; l.Measured = l.Members.Count; break;
                }
                foreach (var e in l.Members) lineOf[e] = l;
            }
            return lines;
        }

        /// <summary>
        /// 2 decimals, half away from zero, on the decimal value Excel sees (15 significant digits) - the same result as the
        /// sheet's ROUND(...,2). Rounding the binary double directly turns 4.225 (stored as 4.22499...) into 4.22 where Excel
        /// shows 4.23, so the cached BOQ would change when the workbook recalculates.
        /// </summary>
        public static double Round2(double x)
        {
            if (double.IsNaN(x) || double.IsInfinity(x) || Math.Abs(x) > 1e15) return Math.Round(x, 2, MidpointRounding.AwayFromZero);
            decimal d = decimal.Parse(x.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            return (double)Math.Round(d, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>The quantity name a unit measures ("Length" for m...).</summary>
        public static string QuantityName(string unit)
        {
            switch (unit)
            {
                case "m": return "Length";
                case "m²": return "Area";
                case "m³": return "Volume";
                default: return "";
            }
        }
    }
}

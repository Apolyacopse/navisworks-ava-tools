using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AvaTools.CategoryParameterExport.Core
{
    public sealed class BoqRow
    {
        public string Category;
        public string Code;
        public string Description;
        public string Detail;
        public double Qty;
        public string Unit;
        public string Method;       // count / length / area / volume
        public int ElementCount;

        /// <summary>The elements grouped into this row (for per-element BOQ codes, e.g. the DataTools link table).</summary>
        public List<ElementRecord> Members;
    }

    /// <summary>
    /// Bill of quantities: one row per unique Category + Description + Detail.
    /// Every table below is a design default of this plugin, not a project specification.
    /// </summary>
    public static class BoqBuilder
    {
        public static readonly string[] DescriptionParams = { "Name", "Type", "Family" };
        public static readonly string[] DetailParams = { "Size", "Overall Size", "Comments", "Comment", "Service Type", "Type Comments", "Description" };

        /// <summary>
        /// Every property name the category rule and the BOQ look up. With the 'Element tab only'
        /// scope these are still read from the other tabs (not exported) so the BOQ does not change.
        /// </summary>
        public static readonly HashSet<string> RuleLookupNames = new HashSet<string>(
            DescriptionParams.Concat(DetailParams).Concat(new[] { "Category", "Name", "Length", "Area", "Volume" }),
            StringComparer.OrdinalIgnoreCase);

        /// <summary>Categories measured by total length (m) when every element in the group has a parsable Length.</summary>
        public static readonly HashSet<string> LengthCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Cable Trays", "Conduits", "Pipes", "Ducts", "Flex Ducts", "Flex Pipes", "Wires", "Cable Tray Runs", "Conduit Runs"
        };

        /// <summary>Categories measured by total area (m²) when every element in the group has a parsable Area.</summary>
        public static readonly HashSet<string> AreaCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Floors", "Ceilings", "Roofs", "Walls"
        };

        public static readonly Dictionary<string, string> CategoryCodePrefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Cable Tray Fittings", "CTF" }, { "Cable Trays", "CT" }, { "Communication Devices", "COM" },
            { "Conduit Fittings", "CNF" }, { "Conduits", "CND" }, { "Data Devices", "DAT" },
            { "Electrical Equipment", "EEQ" }, { "Electrical Fixtures", "EFX" }, { "Fire Alarm Devices", "FAD" },
            { "Lighting Devices", "LDV" }, { "Lighting Fixtures", "LFX" }, { "Specialty Equipment", "SE" },
            { "Security Devices", "SEC" }, { "Nurse Call Devices", "NCD" }, { "Telephone Devices", "TEL" },
            { "Mechanical Equipment", "MEQ" }, { "Wires", "WIR" }, { "Pipes", "PIP" }, { "Ducts", "DCT" },
            { "Generic Models", "GEN" }
        };

        public static List<BoqRow> Build(IList<string> categoryOrder, IDictionary<string, List<ElementRecord>> byCategory, ExportOptions o)
        {
            var result = new List<BoqRow>();
            var usedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cat in categoryOrder)
            {
                string prefix = Prefix(cat, usedPrefixes);
                var groups = new Dictionary<string, List<ElementRecord>>(StringComparer.Ordinal);
                var keys = new Dictionary<string, string[]>(StringComparer.Ordinal);
                foreach (var e in byCategory[cat])
                {
                    string desc = Description(e, cat, o);
                    string det = Detail(e, o);
                    string k = desc + "\u0001" + det;
                    List<ElementRecord> list;
                    if (!groups.TryGetValue(k, out list))
                    {
                        list = new List<ElementRecord>();
                        groups[k] = list;
                        keys[k] = new[] { desc, det };
                    }
                    list.Add(e);
                }

                int seq = 0;
                foreach (var k in keys.Keys
                    .OrderBy(x => keys[x][0], StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => keys[x][1], StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x, StringComparer.Ordinal))
                {
                    var members = groups[k];
                    var row = new BoqRow
                    {
                        Category = cat,
                        Code = prefix + (++seq).ToString("D4", CultureInfo.InvariantCulture),
                        Description = keys[k][0],
                        Detail = keys[k][1],
                        ElementCount = members.Count,
                        Members = members
                    };
                    Measure(row, cat, members, o);
                    result.Add(row);
                }
            }
            return result;
        }

        private static void Measure(BoqRow row, string cat, List<ElementRecord> members, ExportOptions o)
        {
            double sum;
            if (LengthCategories.Contains(cat) && TrySum(members, "Length", QuantityKind.Length, o, out sum))
            {
                row.Qty = Math.Round(sum, 1, MidpointRounding.AwayFromZero); row.Unit = "m"; row.Method = "length";
                return;
            }
            if (AreaCategories.Contains(cat) && TrySum(members, "Area", QuantityKind.Area, o, out sum))
            {
                row.Qty = Math.Round(sum, 1, MidpointRounding.AwayFromZero); row.Unit = "m2"; row.Method = "area";
                return;
            }
            if (TrySum(members, "Volume", QuantityKind.Volume, o, out sum))
            {
                row.Qty = Math.Round(sum, 1, MidpointRounding.AwayFromZero); row.Unit = "m3"; row.Method = "volume";
                return;
            }
            row.Qty = members.Count; row.Unit = "pcs"; row.Method = "count";
        }

        /// <summary>All-or-nothing: one element without a parsable value fails the whole group.</summary>
        private static bool TrySum(List<ElementRecord> members, string prop, QuantityKind kind, ExportOptions o, out double sum)
        {
            sum = 0;
            foreach (var e in members)
            {
                double si;
                if (!TrySi(e.Find(prop, o.PrimaryTab, true), kind, o, out si)) return false;
                sum += si;
            }
            return true;
        }

        public static bool TrySi(PropValue p, QuantityKind kind, ExportOptions o, out double si)
        {
            si = 0;
            if (p == null) return false;
            ParsedQuantity q;
            if (!QuantityParser.TryParse(p.Text, out q)) return false;
            if (q.IsBare)
            {
                if (!o.AssumeBareNumbersAreFeet) return false;
                si = q.Number * QuantityParser.BareFeetFactor(kind);
                return true;
            }
            if (q.Kind != kind) return false;
            si = q.Si;
            return true;
        }

        public static string Description(ElementRecord e, string category, ExportOptions o)
        {
            var parts = new List<string>();
            // not from Revit: the type the source names, not the item's own name (every pipe or pump of an IFC file has another one)
            var type = e.Find(SourceRules.Type, SourceRules.Tab, true);
            if (type != null) return type.Text.Trim();
            foreach (var n in DescriptionParams)
            {
                // the element's own tabs only. Name: Element, then the Navisworks node's own name (Item), then Revit Type.
                var p = string.Equals(n, "Name", StringComparison.OrdinalIgnoreCase)
                    ? e.Find(n, o.PrimaryTab, true) ?? e.Find(n, o.ItemTab, true) ?? e.FindOwn(n, o.PrimaryTab, o.OwnTypeTabs)
                    : e.FindOwn(n, o.PrimaryTab, o.OwnTypeTabs);
                if (p == null) continue;
                string v = p.Text.Trim();
                if (v.Length == 0) continue;
                if (parts.Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase))) continue;
                parts.Add(v);
            }
            return parts.Count == 0 ? category : string.Join(" - ", parts);
        }

        public static string Detail(ElementRecord e, ExportOptions o)
        {
            foreach (var n in DetailParams)
            {
                var p = e.FindOwn(n, o.PrimaryTab, o.OwnTypeTabs);
                if (p != null && p.Text.Trim().Length > 0) return p.Text.Trim();
            }
            return string.Empty;
        }

        public static string Prefix(string category, HashSet<string> used)
        {
            string p;
            if (!CategoryCodePrefixes.TryGetValue(category, out p)) p = GenerateFallbackPrefix(category);
            string candidate = p;
            int n = 2;
            while (!used.Add(candidate)) candidate = p + n++;
            return candidate;
        }

        /// <summary>"Plumbing Fixtures" -> "PF"; "Furniture" -> "FUR"; non-letters ignored.</summary>
        public static string GenerateFallbackPrefix(string category)
        {
            var words = (category ?? "").Split(new[] { ' ', '-', '_', '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => new string(w.Where(char.IsLetter).ToArray()))
                .Where(w => w.Length > 0).ToList();
            if (words.Count == 0) return "X";
            var sb = new StringBuilder();
            if (words.Count == 1) sb.Append(words[0].Substring(0, Math.Min(3, words[0].Length)));
            else foreach (var w in words.Take(4)) sb.Append(w[0]);
            return sb.ToString().ToUpperInvariant();
        }
    }
}

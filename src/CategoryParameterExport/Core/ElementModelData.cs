using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// The model data the exporters turn into structure (types, systems, materials, classification, base quantities, the
    /// element's own IFC class), read from an element's property tabs. Values are taken as shown; nothing is guessed.
    /// </summary>
    public sealed class ElementModelData
    {
        public string Family = "", Type = "", TypeId = "", TypeGuid = "", Material = "";
        /// <summary>Revit's "Export to IFC As" (element, else type) and "IFC Predefined Type".</summary>
        public string IfcClass = "", IfcPredefined = "";
        /// <summary>System name -> Revit system classification ("" when not shown) and the property it came from.</summary>
        public readonly List<string[]> Systems = new List<string[]>();
        /// <summary>Classification system, code, title.</summary>
        public readonly List<string[]> Codes = new List<string[]>();
        /// <summary>Length / Area / Volume / Perimeter with a unit: property name, SI value, text as shown.</summary>
        public readonly List<Tuple<string, double, string>> Quantities = new List<Tuple<string, double, string>>();

        private static readonly string[] TypeTabs = { "Revit Type", "Element Type" };
        private static readonly string[] MaterialProperties = { "Material", "Structural Material", "IfcMaterial" };
        private static readonly string[] QuantityProperties = { "Length", "Area", "Volume", "Perimeter" };
        private static readonly Regex Reference = new Regex("^(?:LcRevitElement\\()?[A-Za-z ]+ \"(.*)\", #-?\\d+\\)?$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        public static ElementModelData Read(IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            var d = new ElementModelData();
            Dictionary<string, string> element = null, type = null, source = null;
            foreach (var s in sets)
            {
                if (element == null && string.Equals(s.Key, "Element", StringComparison.OrdinalIgnoreCase)) element = Index(s.Value);
                else if (type == null && TypeTabs.Any(t => string.Equals(s.Key, t, StringComparison.OrdinalIgnoreCase))) type = Index(s.Value);
                else if (source == null && s.Key == SourceRules.Tab) source = Index(s.Value);
            }
            Func<string, string> el = n => Get(element, n), ty = n => Get(type, n);
            d.Family = First(el("Family"), ty("Family"), ty("Family Name"));
            d.Type = First(el("Type"), ty("Name"), ty("Type Name"));
            if (source != null)
            {
                // not from Revit: the IFC class it has in its own file; a type only where the file names one (an item's name is not a type)
                d.IfcClass = Get(source, SourceRules.IfcClassName);
                if (d.Type.Length == 0 && Get(source, SourceRules.TypeSource) != SourceRules.FromName) d.Type = Get(source, SourceRules.Type);
            }
            d.TypeId = ty("Id");
            d.TypeGuid = ty("Type IfcGUID");
            foreach (string v in new[] { el("Export to IFC As"), ty("Export Type to IFC As") })
                if (d.IfcClass.Length == 0 && v.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase)) d.IfcClass = v;
            foreach (string v in new[] { el("IFC Predefined Type"), ty("Type IFC Predefined Type") })
                if (d.IfcPredefined.Length == 0 && v.Length > 0 && !v.Equals("NOTDEFINED", StringComparison.OrdinalIgnoreCase)) d.IfcPredefined = v;
            foreach (string p in MaterialProperties)
            {
                string v = NameOf(el(p));
                if (v.Length == 0 || v == "<Unnamed>" || v == "Undefined" || v == "<By Category>") continue;
                d.Material = v;
                break;
            }
            string cls = el("System Classification");
            foreach (string name in el("System Name").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal))
                d.Systems.Add(new[] { name, cls, "System Name" });
            if (d.Systems.Count == 0 && el("Service Type").Length > 0) d.Systems.Add(new[] { el("Service Type"), "", "Service Type" });
            string omni = First(ty("OmniClass Number"), el("OmniClass Number")), uni = First(ty("Assembly Code"), el("Assembly Code"));
            if (omni.Length > 0) d.Codes.Add(new[] { "OmniClass", omni, First(ty("OmniClass Title"), el("OmniClass Title")) });
            if (uni.Length > 0) d.Codes.Add(new[] { "Uniformat", uni, First(ty("Assembly Description"), el("Assembly Description")) });
            foreach (string p in QuantityProperties)
            {
                ParsedQuantity q;
                string v = el(p);
                if (v.Length > 0 && QuantityParser.TryParse(v, out q) && !q.IsBare && q.Si >= 0 && !double.IsNaN(q.Si) &&
                    q.Kind == (p == "Area" ? QuantityKind.Area : p == "Volume" ? QuantityKind.Volume : QuantityKind.Length))
                    d.Quantities.Add(Tuple.Create(p, q.Si, v));
            }
            return d;
        }

        /// <summary>The name in a Revit reference as Navisworks shows it - 'LcRevitElement(Material "Steel", #23)' - else the text itself.</summary>
        public static string NameOf(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var m = Reference.Match(value.Trim());
            return (m.Success ? m.Groups[1].Value : value).Trim();
        }

        /// <summary>"Family:Type" as Revit's own IFC export names types; the part that exists when one is missing; "" without both.</summary>
        public string TypeName
        {
            get { return Family.Length > 0 && Type.Length > 0 ? Family + ":" + Type : Family + Type; }
        }

        private static Dictionary<string, string> Index(List<KeyValuePair<string, string>> props)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in props)
                if (!string.IsNullOrWhiteSpace(p.Value) && !d.ContainsKey(p.Key ?? "")) d[p.Key ?? ""] = p.Value.Trim();
            return d;
        }

        private static string Get(Dictionary<string, string> d, string name)
        {
            string v;
            return d != null && d.TryGetValue(name, out v) ? v : "";
        }

        private static string First(params string[] v) { return v.FirstOrDefault(s => s.Length > 0) ?? ""; }
    }
}

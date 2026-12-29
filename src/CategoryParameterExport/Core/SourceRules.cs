using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Elements that do not come from Revit (IFC, DWG, DGN, plant and mechanical CAD) have no 'Element' tab, so no Category,
    /// Family, Type or Level. This adds one tab, 'AVA Source', that says where the element stands in the Navisworks tree, and
    /// from it every export takes the category: IFC class, else layer, else the kind of object. Values are copied from
    /// Navisworks, never guessed; an element with a Revit category is left exactly as it is.
    /// </summary>
    public static class SourceRules
    {
        public const string Tab = "AVA Source";
        public const string ModelFile = "Model File", Path = "Path", Layer = "Layer", Storey = "Storey", ObjectType = "Object Type",
                            IfcClassName = "IFC Class", Type = "Type", TypeSource = "Type Source";
        public const string FromName = "Item name";

        /// <summary>Properties whose value names the IFC class.</summary>
        private static readonly string[] IfcClassProperties = { "IFC Class", "IfcClass", "IfcEntity", "IFC Entity", "Entity", "IfcType", "IFC Type", "IfcExportAs", "Export to IFC As", "Class", "Type" };
        /// <summary>Properties whose value names the element's type.</summary>
        private static readonly string[] TypeProperties = { "ObjectType", "Object Type", "Type Name", "TypeName", "IfcTypeName", "Block Name", "Part Family Longname", "Long Description" };
        private static readonly Regex IfcName = new Regex("^Ifc[A-Za-z]{3,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        /// <summary>The instance number some programs end a name with: "Wall:200mm:345678", "Pump [1234]".</summary>
        private static readonly Regex InstanceNumber = new Regex("(:\\d{3,}|\\s*\\[#?\\d+\\])$", RegexOptions.CultureInvariant);

        /// <summary>IFC classes that hold other elements: opened, never written as one element.</summary>
        private static readonly HashSet<string> Spatial = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IfcProject", "IfcProjectLibrary", "IfcSite", "IfcBuilding", "IfcBuildingStorey", "IfcFacility", "IfcFacilityPart", "IfcFacilityPartCommon", "IfcBridge", "IfcBridgePart",
            "IfcRoad", "IfcRoadPart", "IfcRailway", "IfcRailwayPart", "IfcMarineFacility", "IfcMarinePart", "IfcGroup", "IfcZone", "IfcSystem", "IfcDistributionSystem"
        };

        /// <summary>Tabs Navisworks shows on any item: they do not make a node an object with data of its own.</summary>
        private static readonly HashSet<string> GeneralTabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "Item", "Geometry", "Material", "Materials", "Autodesk Material", "Transform", "TimeLiner", "Entity Handle", "Layer", "Insert", "Block", "DWG Header", "Document", "File",
            "Hyperlinks", "Comments", "Color", "Colour", "Category", Tab, "AVA Position", "AVA Export"
        };

        public static bool IsIfcName(string s) { return s != null && IfcName.IsMatch(s.Trim()); }

        public static bool IsSpatial(string ifcClass) { return ifcClass != null && Spatial.Contains(ifcClass.Trim()); }

        public static bool IsStorey(string ifcClass) { return ifcClass != null && ifcClass.Trim().Equals("IfcBuildingStorey", StringComparison.OrdinalIgnoreCase); }

        /// <summary>Tabs that hold the parameters of a Revit element's type.</summary>
        public static bool IsTypeTab(string tab) { return Same(tab, "Revit Type") || Same(tab, "Element Type"); }

        public static bool IsGeneralTab(string tab) { return GeneralTabs.Contains((tab ?? "").Trim()); }

        /// <summary>A node called like its file ("Model.nwc" / "Model") is the file once more, not an element.</summary>
        public static bool IsNamedAsFile(string name, string file)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || string.IsNullOrEmpty(file)) return false;
            string f = file.Substring(file.LastIndexOfAny(new[] { '\\', '/' }) + 1).Trim();
            return name.Equals(f, StringComparison.OrdinalIgnoreCase) || Base(name).Equals(Base(f), StringComparison.OrdinalIgnoreCase);
        }

        private static string Base(string f)
        {
            int dot = f.LastIndexOf('.');
            return dot > 0 && f.Length - dot <= 5 ? f.Substring(0, dot) : f;
        }

        /// <summary>True when the element has a Revit category: nothing is added to it.</summary>
        public static bool HasRevitCategory(IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            foreach (var s in sets)
                if (Same(s.Key, "Element"))
                    foreach (var p in s.Value) if (Same(p.Key, "Category") && !string.IsNullOrWhiteSpace(p.Value)) return true;
            return false;
        }

        /// <summary>Where a node stands in the tree, read by the caller.</summary>
        public sealed class Place
        {
            public string File = "", Path = "", Layer = "", Storey = "", Kind = "", Name = "";
            public bool Insert;
        }

        /// <summary>The 'AVA Source' tab of an element: only properties that have a value.</summary>
        public static List<KeyValuePair<string, string>> Build(Place at, IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            var r = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) r.Add(new KeyValuePair<string, string>(k, v.Trim())); };
            var list = sets as IList<KeyValuePair<string, List<KeyValuePair<string, string>>>> ?? sets.ToList();
            string ifc = IsIfcName(at.Kind) ? at.Kind : FirstOf(list, IfcClassProperties, IsIfcName);
            string property, type = FirstOf(list, TypeProperties, v => v.Trim().Length > 0 && !IsIfcName(v), out property), source = property;
            string layer = at.Layer.Length > 0 ? at.Layer : FirstOf(list, new[] { "Layer" }, v => v.Trim().Length > 0);
            if (type.Length == 0 && at.Name.Trim().Length > 0)
            {
                type = InstanceNumber.Replace(at.Name.Trim(), "");
                source = at.Insert ? "Block or cell name" : FromName;
            }
            add(ModelFile, at.File);
            add(Path, at.Path);
            add(Layer, layer);
            add(Storey, at.Storey);
            add(ObjectType, at.Kind);
            add(IfcClassName, ifc.Length > 0 ? IfcClassMap.CanonicalName(ifc.Trim()) : "");
            add(Type, type);
            if (type.Length > 0) add(TypeSource, source);
            return r;
        }

        /// <summary>The element's category by the rules of the Excel export; "" when nothing names one.</summary>
        public static string CategoryOf(IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            var e = new ElementRecord(1);
            foreach (var s in sets)
            {
                var ps = new PropertySet(s.Key);
                foreach (var p in s.Value) ps.Props.Add(new PropValue(p.Key, p.Value, QuantityKind.None, null));
                e.Sets.Add(ps);
            }
            CategoryResolver.Resolve(e, new ExportOptions());
            return e.CategorySource == CategoryResolver.RuleNone ? "" : e.Category;
        }

        private static string FirstOf(IList<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets, string[] names, Func<string, bool> fits)
        {
            string p;
            return FirstOf(sets, names, fits, out p);
        }

        private static string FirstOf(IList<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets, string[] names, Func<string, bool> fits, out string property)
        {
            foreach (string n in names)
                foreach (var s in sets)
                    foreach (var p in s.Value)
                        if (Same(p.Key, n) && p.Value != null && fits(p.Value)) { property = s.Key + " > " + p.Key; return p.Value.Trim(); }
            property = "";
            return "";
        }

        private static bool Same(string a, string b) { return string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase); }
    }
}

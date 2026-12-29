using System;
using System.Collections.Generic;
using System.Reflection;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;

namespace AvaTools.CategoryParameterExport.Plugin
{
    internal enum NodeKind
    {
        /// <summary>A file, layer, group, storey or wrapper: opened, not an element.</summary>
        Open,
        /// <summary>One element with everything below it.</summary>
        Element,
        /// <summary>An assembly with data of its own whose parts have data of their own: both.</summary>
        ElementAndOpen
    }

    /// <summary>
    /// What counts as one element, for every export. Navisworks' own flags (file, layer, group) decide first; a node with a
    /// Revit category is one element, as before. For everything else the flags are not enough: some files hold the whole model
    /// in one group, block or IFC container without a flag, which used to come out as a single element with the model's name.
    /// Such a node is opened when it is an IFC container (project, site, building, storey), is named like its file, holds
    /// objects with data of their own, or is the only branch of its file.
    /// </summary>
    internal sealed class ObjectRules
    {
        private readonly ElementDetail _detail;
        /// <summary>Nodes opened by the rules above (not by a Navisworks flag), and assemblies written together with their parts.</summary>
        public int WrappersOpened, Assemblies;

        public ObjectRules(ElementDetail detail) { _detail = detail; }

        private static PropertyInfo P(string name) { return typeof(ModelItem).GetProperty(name, BindingFlags.Public | BindingFlags.Instance); }
        // Read by reflection once per run: absent members are treated as false, never guessed.
        private static readonly PropertyInfo Layer = P("IsLayer"), Collection = P("IsCollection"), Insert = P("IsInsert"), Hidden = P("IsHidden"), Kind = P("ClassDisplayName");

        /// <summary>The members the walk cannot do without.</summary>
        public static bool Available { get { return Layer != null && Collection != null; } }

        private static bool Flag(PropertyInfo p, ModelItem item)
        {
            try { return p != null && (bool)p.GetValue(item, null); } catch { return false; }
        }

        public static bool IsHidden(ModelItem item) { return Flag(Hidden, item); }
        public static bool IsLayer(ModelItem item) { return Flag(Layer, item); }
        public static bool IsInsert(ModelItem item) { return Flag(Insert, item); }
        public static bool IsFile(ModelItem item) { try { return item.HasModel; } catch { return false; } }
        public static string KindOf(ModelItem item) { try { return Kind == null ? "" : (Kind.GetValue(item, null) as string) ?? ""; } catch { return ""; } }
        public static string NameOf(ModelItem item) { try { return item.DisplayName ?? ""; } catch { return ""; } }

        /// <summary>A file, layer or group by Navisworks' own flags.</summary>
        public static bool IsContainer(ModelItem item) { return IsFile(item) || IsLayer(item) || Flag(Collection, item); }

        /// <summary>The children as a list; the caller releases them.</summary>
        public static List<ModelItem> KidsOf(ModelItem item)
        {
            var kids = new List<ModelItem>();
            var children = item.Children;
            foreach (ModelItem c in children) kids.Add(c);
            (children as IDisposable)?.Dispose();
            return kids;
        }

        /// <param name="kids">The item's children. A Revit element that is opened keeps only its nested Revit elements here.</param>
        /// <param name="alone">The item is the only branch below its file.</param>
        /// <param name="file">Name of the file the item is in.</param>
        public NodeKind Decide(ModelItem item, List<ModelItem> kids, bool alone, string file, out bool revit)
        {
            revit = false;
            if (IsFile(item) || IsLayer(item)) return NodeKind.Open;
            if (Flag(Collection, item)) return NodeKind.Open;
            if (_detail == ElementDetail.FirstObject) { revit = true; return NodeKind.Element; }     // nested elements as before 1.22
            if (kids.Count == 0) { return NodeKind.Element; }
            if (SourceReader.HasRevitCategory(item))
            {
                revit = true;
                if (_detail != ElementDetail.EveryPart || !kids.Exists(SourceReader.HasRevitCategory)) return NodeKind.Element;
                foreach (var k in kids) if (!SourceReader.HasRevitCategory(k)) Release(k);
                kids.RemoveAll(k => !SourceReader.HasRevitCategory(k));
                Assemblies++;
                return NodeKind.ElementAndOpen;
            }
            string kind = KindOf(item);
            if (SourceRules.IsSpatial(kind) || SourceRules.IsNamedAsFile(NameOf(item), file)) { WrappersOpened++; return NodeKind.Open; }
            HashSet<string> own = SourceReader.OwnTabs(item);
            if (_detail != ElementDetail.EveryPart && !ObjectsBelow(kids, own) && !(alone && Branches(kids))) return NodeKind.Element;
            // project, level, category, family and type nodes above Revit elements only sort them, whatever data they show
            if (own.Count == 0 || LeadsToRevit(kids) || SourceRules.IsSpatial(SourceReader.IfcClassOf(item))) { WrappersOpened++; return NodeKind.Open; }
            Assemblies++;
            return NodeKind.ElementAndOpen;
        }

        /// <summary>Some node below is an object of its own: a file or layer, an IFC class, a Revit element, or data the parent does not have.</summary>
        private static bool ObjectsBelow(List<ModelItem> kids, HashSet<string> parentTabs)
        {
            var stack = new Stack<KeyValuePair<ModelItem, bool>>();           // item, wrapper made here (released here)
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push(new KeyValuePair<ModelItem, bool>(kids[i], false));
            bool found = false;
            while (stack.Count > 0)
            {
                var f = stack.Pop();
                if (!found)
                {
                    ModelItem it = f.Key;
                    var below = KidsOf(it);
                    if (IsFile(it) || IsLayer(it) || SourceRules.IsIfcName(KindOf(it)) || SourceReader.HasRevitCategory(it)) found = true;
                    else
                        // a bare solid that repeats its parent's tabs is a piece of the parent, not an object
                        foreach (string tab in SourceReader.OwnTabs(it))
                            if (below.Count > 0 || !parentTabs.Contains(tab)) { found = true; break; }
                    for (int i = below.Count - 1; i >= 0; i--) stack.Push(new KeyValuePair<ModelItem, bool>(below[i], true));
                }
                if (f.Value) Release(f.Key);
            }
            return found;
        }

        /// <summary>The first nodes below reach a Revit element (depth first, at most 300 nodes looked at).</summary>
        private static bool LeadsToRevit(List<ModelItem> kids)
        {
            var stack = new Stack<KeyValuePair<ModelItem, bool>>();           // item, wrapper made here (released here)
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push(new KeyValuePair<ModelItem, bool>(kids[i], false));
            bool found = false;
            int looked = 0;
            while (stack.Count > 0)
            {
                var f = stack.Pop();
                if (!found && ++looked <= 300)
                {
                    if (SourceReader.HasRevitCategory(f.Key)) found = true;
                    else
                    {
                        var below = KidsOf(f.Key);
                        for (int i = below.Count - 1; i >= 0; i--) stack.Push(new KeyValuePair<ModelItem, bool>(below[i], true));
                    }
                }
                if (f.Value) Release(f.Key);
            }
            return found;
        }

        /// <summary>Two or more children, directly or at the end of a chain of single children.</summary>
        private static bool Branches(List<ModelItem> kids)
        {
            if (kids.Count != 1) return kids.Count > 1;
            var below = KidsOf(kids[0]);
            try { return Branches(below); }
            finally { foreach (var k in below) Release(k); }
        }

        public static void Release(ModelItem item) { try { item.Dispose(); } catch { } }
    }

    /// <summary>Reads what <see cref="SourceRules"/> needs from a Navisworks item.</summary>
    internal static class SourceReader
    {
        public static bool HasRevitCategory(ModelItem item) { return RevitCategory(item).Length > 0; }

        /// <summary>Element > Category as text; "" when the item has none.</summary>
        public static string RevitCategory(ModelItem item)
        {
            DataProperty dp = null;
            VariantData v = null;
            try
            {
                using (var all = item.PropertyCategories)
                {
                    dp = all.FindPropertyByDisplayName("Element", "Category");
                    if (dp == null) return "";
                    v = dp.Value;
                    // plain text is the panel text itself; anything else goes through Navisworks' panel formatter
                    return v == null ? "" : ((v.DataType == VariantDataType.DisplayString ? v.ToDisplayString() : NavisworksElementReader.PanelText(v, null)) ?? "").Trim();
                }
            }
            catch
            {
                return "";
            }
            finally
            {
                try { if (v != null) v.Dispose(); } catch { }
                try { if (dp != null) dp.Dispose(); } catch { }
            }
        }

        /// <summary>Tabs that belong to this item itself, without the ones Navisworks shows on everything.</summary>
        public static HashSet<string> OwnTabs(ModelItem item)
        {
            var r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string tab in NavisworksElementReader.TabNames(item))
                if (!SourceRules.IsGeneralTab(tab)) r.Add(tab.Trim());
            return r;
        }

        /// <summary>The IFC class an item's own properties name; "" when none does.</summary>
        public static string IfcClassOf(ModelItem item)
        {
            try
            {
                var sets = new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
                NavisworksElementReader.ReadPanelTabs(item, null, sets);
                foreach (var p in SourceRules.Build(new SourceRules.Place(), sets)) if (p.Key == SourceRules.IfcClassName) return p.Value;
            }
            catch { }
            return "";
        }

        // Neighbours in the tree share their parent, so the climb is done once per parent.
        private static ModelItem _parent;
        private static SourceRules.Place _above;

        /// <summary>Call at the start of an export: nothing is remembered from another document.</summary>
        public static void Reset() { _parent = null; _above = null; _typeNode = null; _typeSets = null; }

        /// <summary>The item's place in the tree.</summary>
        public static SourceRules.Place PlaceOf(ModelItem item)
        {
            ModelItem parent = null;
            try { parent = item.Parent; } catch { }
            if (parent == null) _above = new SourceRules.Place();
            else if (_parent == null || _above == null || !_parent.Equals(parent)) _above = Above(item);
            _parent = parent;
            return new SourceRules.Place { Name = ObjectRules.NameOf(item), Kind = ObjectRules.KindOf(item), Insert = ObjectRules.IsInsert(item),
                                           File = _above.File, Path = _above.Path, Layer = _above.Layer, Storey = _above.Storey };
        }

        private static ModelItem _typeNode;
        private static object _typeSets;

        /// <summary>
        /// The type parameters of a Revit element that has no type tab of its own, from the type node above it (some converters
        /// write them only there). <paramref name="read"/> is called once per type node; null = none, or the element has its own.
        /// </summary>
        public static List<T> TypeTabsOf<T>(ModelItem item, Func<ModelItem, List<T>> read) where T : class
        {
            ModelItem parent = null;
            try { parent = item.Parent; } catch { }
            if (parent == null) return null;
            if (_typeNode == null || !(_typeSets is List<T>) || !_typeNode.Equals(parent))
            {
                _typeNode = parent;
                _typeSets = NavisworksElementReader.TabNames(parent).Exists(SourceRules.IsTypeTab) ? read(parent) : new List<T>();
            }
            var sets = (List<T>)_typeSets;
            return sets.Count == 0 || NavisworksElementReader.TabNames(item).Exists(SourceRules.IsTypeTab) ? null : sets;
        }

        private static SourceRules.Place Above(ModelItem item)
        {
            var at = new SourceRules.Place();
            var names = new List<string>();
            ModelItem cur = null;
            try
            {
                cur = item.Parent;
                while (cur != null)
                {
                    string name = ObjectRules.NameOf(cur), kind = ObjectRules.KindOf(cur);
                    if (at.File.Length == 0 && ObjectRules.IsFile(cur)) at.File = FileOf(cur);
                    else if (at.File.Length == 0)
                    {
                        if (at.Layer.Length == 0 && ObjectRules.IsLayer(cur)) at.Layer = name;
                        if (at.Storey.Length == 0 && (SourceRules.IsStorey(kind) || (!ObjectRules.IsLayer(cur) && SourceRules.IsStorey(IfcClassOf(cur))))) at.Storey = name;
                    }
                    names.Add(name.Length > 0 ? name : "(" + kind + ")");
                    ModelItem up = cur.Parent;
                    ObjectRules.Release(cur);
                    cur = up;
                }
            }
            catch
            {
                // what was read so far is still true
            }
            names.Reverse();
            at.Path = string.Join(" > ", names);
            return at;
        }

        /// <summary>The file name of a file node (its model's file, else its own name).</summary>
        public static string FileOf(ModelItem file)
        {
            try
            {
                string f = file.Model == null ? "" : file.Model.FileName ?? "";
                f = f.Substring(f.LastIndexOfAny(new[] { '\\', '/' }) + 1);
                if (f.Length > 0) return f;
            }
            catch { }
            return ObjectRules.NameOf(file);
        }

        private sealed class TextTab { public KeyValuePair<string, List<KeyValuePair<string, string>>> Tab; }

        /// <summary>Adds what the element's own tabs lack: the type parameters of a Revit element, the 'AVA Source' tab of any other.</summary>
        public static void AddTo(ModelItem item, Units? units, List<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            if (SourceRules.HasRevitCategory(sets))
            {
                var type = TypeTabsOf(item, node =>
                {
                    var all = new List<TextTab>();
                    var read = new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
                    NavisworksElementReader.ReadPanelTabs(node, units, read);
                    foreach (var t in read) if (SourceRules.IsTypeTab(t.Key)) all.Add(new TextTab { Tab = t });
                    return all;
                });
                if (type != null) foreach (var t in type) sets.Add(t.Tab);
                return;
            }
            sets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(SourceRules.Tab, SourceRules.Build(PlaceOf(item), sets)));
        }

        /// <summary>The panel's tabs as text plus, without a Revit category, the 'AVA Source' tab.</summary>
        public static List<KeyValuePair<string, List<KeyValuePair<string, string>>>> SetsOf(ModelItem item, Units? units)
        {
            var sets = new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
            NavisworksElementReader.ReadPanelTabs(item, units, sets);
            AddTo(item, units, sets);
            return sets;
        }

        /// <summary>The category every export gives this item: Revit category, else by the rules for other sources; "" = none.</summary>
        public static string CategoryOf(ModelItem item)
        {
            string c = RevitCategory(item);
            if (c.Length > 0) return c;
            try { return SourceRules.CategoryOf(SetsOf(item, null)); } catch { return ""; }
        }
    }
}

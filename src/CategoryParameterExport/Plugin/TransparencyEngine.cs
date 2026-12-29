using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Transparency overrides with an exact undo: before the first change, every geometry item under the selection has
    /// its current transparency remembered (one entry per geometry item for the Navisworks session, never overwritten by
    /// later changes); Restore puts those values back. Colour overrides are not touched. Must run on the UI thread.
    /// Navisworks members not in every API version (ModelItem.Geometry, ModelGeometry.PermanentTransparency,
    /// DocumentModels.OverridePermanentTransparency / ResetPermanentMaterials) are reached by reflection.
    /// </summary>
    internal static class TransparencyEngine
    {
        internal sealed class Entry
        {
            public ModelItem Item;      // the geometry item (wrapper kept for the restore call)
            public double? Original;    // transparency before the first change (0-1); null = could not be read
        }

        internal sealed class Result
        {
            public int Selected, Geometry, NewlyRemembered, Restored, Unknown, NotRemembered, Calls;
            public string Note = "";
            public List<ModelItem> UnknownItems = new List<ModelItem>();   // restore: original not readable -> reset offered
        }

        // Session memory: geometry key -> entries (a list only when two different items share a key).
        private static Dictionary<string, List<Entry>> _memory = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
        private static string _memoryDocument;

        /// <summary>Geometry items remembered for this document (0 after another document was opened).</summary>
        public static int Remembered(string documentKey)
        {
            return _memoryDocument == documentKey ? _memory.Values.Sum(l => l.Count) : 0;
        }

        /// <summary>Sets <paramref name="transparency"/> (0 = opaque, 1 = fully transparent) on every geometry item under the selection.</summary>
        public static Result Apply(Document doc, string documentKey, ICollection<ModelItem> selection, double transparency,
            Action<string, double> progress, Func<bool> canceled)
        {
            if (_memoryDocument != documentKey) { _memory.Clear(); _memoryDocument = documentKey; }
            var r = new Result { Selected = selection.Count };
            var targets = new List<ModelItem>();
            if (!GeometryAvailable)
            {
                // Without ModelItem.Geometry nothing can be read or remembered: override the selected items directly
                // (Navisworks applies it to everything below them); Restore then offers 'Reset appearance'.
                targets.AddRange(selection);
                r.Geometry = targets.Count;
                r.Unknown = targets.Count;
                if (!Override(doc, targets, transparency, ref r.Note)) return r;
                r.Calls = 1;
                return r;
            }
            Collect(doc, selection, progress, canceled, 0.0, 0.7, (key, item, geometry) =>
            {
                targets.Add(item);
                Entry e = Find(key, item);
                if (e != null) return true;                      // remembered by an earlier change: keep its original
                double? original = TransparencyOf(geometry);
                if (!original.HasValue) r.Unknown++;
                List<Entry> list;
                if (!_memory.TryGetValue(key, out list)) { list = new List<Entry>(1); _memory[key] = list; }
                list.Add(new Entry { Item = item, Original = original });
                r.NewlyRemembered++;
                return true;                                     // kept: the wrapper is needed for the restore
            });
            r.Geometry = targets.Count;
            if (targets.Count == 0) { r.Note = "No geometry found under the selection."; return r; }
            progress("Applying " + Percent(transparency), 0.75);
            if (!Override(doc, targets, transparency, ref r.Note)) return r;
            r.Calls = 1;
            progress("Done", 1.0);
            return r;
        }

        /// <summary>
        /// Puts back the remembered transparency: of the geometry under <paramref name="selection"/>, or of everything
        /// remembered when <paramref name="selection"/> is null. Restored items are forgotten.
        /// </summary>
        public static Result Restore(Document doc, string documentKey, ICollection<ModelItem> selection,
            Action<string, double> progress, Func<bool> canceled)
        {
            var r = new Result { Selected = selection == null ? 0 : selection.Count };
            if (_memoryDocument != documentKey) { _memory.Clear(); _memoryDocument = documentKey; }
            // Chosen entries leave the memory only after their value was put back (Cancel / error keeps them).
            var chosen = new List<KeyValuePair<string, Entry>>();
            if (selection == null)
            {
                foreach (var kv in _memory) foreach (var e in kv.Value) chosen.Add(new KeyValuePair<string, Entry>(kv.Key, e));
            }
            else
            {
                var picked = new HashSet<Entry>();                // Entry is our own class: reference hash, no Navisworks call
                Collect(doc, selection, progress, canceled, 0.0, 0.6, (key, item, geometry) =>
                {
                    r.Geometry++;
                    Entry e = Find(key, item);
                    if (e == null) { r.NotRemembered++; return false; }
                    if (picked.Add(e)) chosen.Add(new KeyValuePair<string, Entry>(key, e));
                    return false;                                // the remembered wrapper is used, not this one
                });
            }
            if (selection == null) r.Geometry = chosen.Count;

            // One override call per distinct original value; no Cancel from here on (a few calls), so memory and model agree.
            var groups = new Dictionary<long, List<KeyValuePair<string, Entry>>>();
            foreach (var kv in chosen)
            {
                if (!kv.Value.Original.HasValue) { r.UnknownItems.Add(kv.Value.Item); Forget(kv); continue; }
                long k = (long)Math.Round(kv.Value.Original.Value * 1e6);
                List<KeyValuePair<string, Entry>> g;
                if (!groups.TryGetValue(k, out g)) { g = new List<KeyValuePair<string, Entry>>(); groups[k] = g; }
                g.Add(kv);
            }
            int done = 0;
            foreach (var g in groups.OrderByDescending(x => x.Value.Count))
            {
                progress("Restoring", 0.6 + 0.4 * done++ / Math.Max(1, groups.Count));
                if (!Override(doc, g.Value.Select(x => x.Value.Item).ToList(), g.Key / 1e6, ref r.Note)) return r;
                foreach (var kv in g.Value) Forget(kv);
                r.Restored += g.Value.Count;
                r.Calls++;
            }
            r.Unknown = r.UnknownItems.Count;
            progress("Done", 1.0);
            return r;
        }

        /// <summary>Removes every permanent override (colour and transparency) from these items - the fallback when no original is known.</summary>
        public static bool ResetAppearance(Document doc, ICollection<ModelItem> items, ref string note)
        {
            object models = doc.Models;
            MethodInfo m = models.GetType().GetMethods().FirstOrDefault(x => x.Name == "ResetPermanentMaterials" && x.GetParameters().Length == 1);
            if (m == null) { note = "DocumentModels.ResetPermanentMaterials is not available in this Navisworks version."; return false; }
            m.Invoke(models, new[] { Argument(m.GetParameters()[0].ParameterType, items) });
            return true;
        }

        // ------------------------------------------------------------------ walking the selection

        /// <summary>
        /// Every geometry item at or under the selected items, with its canonical key (<see cref="CanonicalKey"/>) - the
        /// same key whichever selected item the walk starts from, and never the Navisworks wrapper's hash code.
        /// <paramref name="visit"/> returns true to keep the wrapper (otherwise it is released).
        /// </summary>
        private static void Collect(Document doc, ICollection<ModelItem> selection, Action<string, double> progress, Func<bool> canceled, double from, double to,
            Func<string, ModelItem, object, bool> visit)
        {
            int visited = 0, done = 0;
            var siblings = new SiblingCache();
            var stack = new Stack<Tuple<ModelItem, string, bool>>();
            foreach (ModelItem root in selection)
            {
                if (canceled()) throw new ExportCanceledException();
                stack.Push(Tuple.Create(root, CanonicalKey(doc, root, siblings), true));
                while (stack.Count > 0)
                {
                    var t = stack.Pop();
                    ModelItem it = t.Item1;
                    string key = t.Item2;
                    if ((visited++ & 1023) == 0)
                    {
                        if (canceled()) throw new ExportCanceledException();
                        progress("Reading the selection: " + visited.ToString("N0", CultureInfo.InvariantCulture) + " item(s)",
                            from + (to - from) * done / Math.Max(1, selection.Count));
                    }
                    bool keep = t.Item3;                           // selected items belong to the caller
                    object geometry = GeometryOf(it);
                    if (geometry != null && visit(key, it, geometry)) keep = true;
                    List<ModelItem> kids = new List<ModelItem>();
                    try
                    {
                        var children = it.Children;
                        foreach (ModelItem c in children) kids.Add(c);
                        (children as IDisposable)?.Dispose();
                    }
                    catch { }
                    for (int k = kids.Count - 1; k >= 0; k--)
                        stack.Push(Tuple.Create(kids[k], ChildKey(kids[k], key, k), false));
                    if (!keep) { try { ((IDisposable)it).Dispose(); } catch { } }
                }
                done++;
            }
        }

        /// <summary>Key of a child reached from its parent: its own GUID, else the parent's key + its position.</summary>
        private static string ChildKey(ModelItem child, string parentKey, int index)
        {
            Guid g = Guid.Empty;
            try { g = child.InstanceGuid; } catch { }
            return g != Guid.Empty ? g.ToString("N") : parentKey + "/" + index.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Canonical key of any item: its instance GUID; else its parent's canonical key + its position among the parent's
        /// children; a model root: its name + its position among the loaded models. Same rule as <see cref="ChildKey"/>,
        /// so an item has one key whether it is selected itself or reached from a selected parent (1.13.0 test: an
        /// element without a GUID otherwise got two keys and two different "previous" values).
        /// </summary>
        private static string CanonicalKey(Document doc, ModelItem item, SiblingCache siblings)
        {
            Guid g = Guid.Empty;
            try { g = item.InstanceGuid; } catch { }
            if (g != Guid.Empty) return g.ToString("N");
            // Climb to the nearest ancestor with a GUID (or the model root), then come back down by child positions.
            var chain = new List<ModelItem> { item };
            string key = null;
            while (key == null)
            {
                ModelItem cur = chain[chain.Count - 1];
                ModelItem parent = null;
                try { parent = cur.Parent; } catch { }
                if (parent == null) { key = ModelRootKey(doc, cur); break; }
                Guid pg = Guid.Empty;
                try { pg = parent.InstanceGuid; } catch { }
                chain.Add(parent);
                if (pg != Guid.Empty) key = pg.ToString("N");
            }
            for (int i = chain.Count - 2; i >= 0; i--)
                key = key + "/" + siblings.IndexOf(key, chain[i + 1], chain[i]).ToString(CultureInfo.InvariantCulture);
            for (int i = 1; i < chain.Count; i++) { try { ((IDisposable)chain[i]).Dispose(); } catch { } }
            return key;
        }

        private static string ModelRootKey(Document doc, ModelItem root)
        {
            string name = "";
            try { name = root.DisplayName ?? ""; } catch { }
            int index = 0, found = -1;
            try
            {
                foreach (Model m in doc.Models)
                {
                    ModelItem r = null;
                    try { r = m.RootItem; } catch { }
                    if (found < 0 && r != null && r.Equals(root)) found = index;
                    index++;
                }
            }
            catch { }
            return "model" + found.ToString(CultureInfo.InvariantCulture) + ":" + name;
        }

        /// <summary>
        /// Position of a child among its parent's children; each parent's children are listed once per run, and the search
        /// starts after the last match (selections usually come in tree order), so a large selection stays near linear.
        /// </summary>
        private sealed class SiblingCache
        {
            private sealed class Kids { public List<ModelItem> Items = new List<ModelItem>(); public int Last = -1; }
            private readonly Dictionary<string, Kids> _byParent = new Dictionary<string, Kids>(StringComparer.Ordinal);

            public int IndexOf(string parentKey, ModelItem parent, ModelItem child)
            {
                Kids kids;
                if (!_byParent.TryGetValue(parentKey, out kids))
                {
                    kids = new Kids();
                    try
                    {
                        var children = parent.Children;
                        foreach (ModelItem c in children) kids.Items.Add(c);
                        (children as IDisposable)?.Dispose();
                    }
                    catch { }
                    _byParent[parentKey] = kids;
                }
                int n = kids.Items.Count;
                for (int step = 1; step <= n; step++)
                {
                    int i = (kids.Last + step) % n;
                    bool same = false;
                    try { same = kids.Items[i].Equals(child); } catch { }
                    if (same) { kids.Last = i; return i; }
                }
                return -1;
            }
        }

        private static void Forget(KeyValuePair<string, Entry> kv)
        {
            List<Entry> list;
            if (!_memory.TryGetValue(kv.Key, out list)) return;
            list.Remove(kv.Value);
            if (list.Count == 0) _memory.Remove(kv.Key);
        }

        /// <summary>The remembered entry for this item: same key AND ModelItem.Equals (two items sharing a key stay apart).</summary>
        private static Entry Find(string key, ModelItem item)
        {
            List<Entry> list;
            if (!_memory.TryGetValue(key, out list)) return null;
            foreach (var e in list)
            {
                try { if (e.Item.Equals(item)) return e; } catch { }
            }
            return null;
        }

        // ------------------------------------------------------------------ Navisworks members by reflection

        private static PropertyInfo _geometryProp;
        private static bool _geometryLooked;
        private static readonly Dictionary<Type, PropertyInfo> TransparencyProps = new Dictionary<Type, PropertyInfo>();

        /// <summary>ModelItem.Geometry (null for items without geometry, or when the API lacks the property).</summary>
        private static object GeometryOf(ModelItem item)
        {
            if (!_geometryLooked) { _geometryProp = Prop(typeof(ModelItem), "Geometry"); _geometryLooked = true; }
            if (_geometryProp == null) return null;
            try { return _geometryProp.GetValue(item, null); } catch { return null; }
        }

        /// <summary>Whether this Navisworks version exposes ModelItem.Geometry (without it nothing can be remembered).</summary>
        public static bool GeometryAvailable
        {
            get { if (!_geometryLooked) { _geometryProp = Prop(typeof(ModelItem), "Geometry"); _geometryLooked = true; } return _geometryProp != null; }
        }

        /// <summary>Current permanent transparency of a geometry (0-1): PermanentTransparency, else ActiveTransparency.</summary>
        private static double? TransparencyOf(object geometry)
        {
            Type t = geometry.GetType();
            PropertyInfo p;
            if (!TransparencyProps.TryGetValue(t, out p))
            {
                p = Prop(t, "PermanentTransparency") ?? Prop(t, "ActiveTransparency");
                TransparencyProps[t] = p;
            }
            if (p == null) return null;
            try { return Convert.ToDouble(p.GetValue(geometry, null), CultureInfo.InvariantCulture); } catch { return null; }
        }

        private static bool Override(Document doc, List<ModelItem> items, double transparency, ref string note)
        {
            object models = doc.Models;
            MethodInfo m = models.GetType().GetMethods().FirstOrDefault(x => x.Name == "OverridePermanentTransparency" && x.GetParameters().Length == 2);
            if (m == null) { note = "DocumentModels.OverridePermanentTransparency is not available in this Navisworks version."; return false; }
            m.Invoke(models, new[] { Argument(m.GetParameters()[0].ParameterType, items), (object)Math.Max(0.0, Math.Min(1.0, transparency)) });
            return true;
        }

        /// <summary>The item list in the type the API method takes (IEnumerable of ModelItem, or a ModelItemCollection).</summary>
        private static object Argument(Type parameterType, ICollection<ModelItem> items)
        {
            if (parameterType.IsAssignableFrom(typeof(List<ModelItem>))) return items as List<ModelItem> ?? new List<ModelItem>(items);
            var c = new ModelItemCollection();
            foreach (var i in items) c.Add(i);
            return c;
        }

        /// <summary>Public instance property, most-derived declaration first (Type.GetProperty throws on redeclared ones).</summary>
        private static PropertyInfo Prop(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                  .FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0 && x.CanRead);
                if (p != null) return p;
            }
            return null;
        }

        internal static string Percent(double t)
        {
            return Math.Round(t * 100).ToString("0", CultureInfo.InvariantCulture) + " %";
        }
    }
}

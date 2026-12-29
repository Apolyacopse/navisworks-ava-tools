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
    /// Walks the Standard Selection Tree (ModelItem.Children from each model root) depth-first, parent before
    /// children, and feeds every item either to a <see cref="TreeProjector"/> (Standard / Compact views) or to an
    /// <see cref="IPropertySink"/> (Properties view, AVA Properties Browser). Must run on the Navisworks UI thread.
    /// </summary>
    internal static class SelectionTreeReader
    {
        // Flags read by reflection so the plugin builds and runs on Navisworks versions that lack one of them;
        // a missing property is reported as "Not available", never guessed.
        private static readonly string[] FlagNames = { "IsHidden", "IsRequired", "HasGeometry", "IsLayer", "IsInsert", "IsComposite", "IsCollection" };
        private static readonly Dictionary<string, PropertyInfo> Flags = FlagNames.ToDictionary(
            n => n, n => typeof(ModelItem).GetProperty(n, BindingFlags.Public | BindingFlags.Instance));

        private sealed class Frame
        {
            public ModelItem Item;
            public int ParentId = -1;   // projector offer id of the Standard parent (-1 = export root)
            public int RootLevel = 1;   // export roots: their level in the chosen view
            public string Source;
            public Units? Units;
            public double Lo, Hi;       // share of the whole tree this subtree stands for (progress estimate)
            public bool Keep;           // export roots: their wrappers are used in hash sets, never disposed
        }

        /// <summary>
        /// Reads the tree for <paramref name="view"/>. Standard / Compact: the nodes are in the returned input.
        /// Properties: the values are in <paramref name="properties"/>; the caller builds the nodes after the picker.
        /// </summary>
        public static TreeExportInput Read(Document doc, ModelItemCollection selection, bool selectedBranches, SelectionTreeView view,
            CompactTreeLevel compactLevel, Action<string, double> progress, Func<bool> canceled, out PropertyTreeIndex properties)
        {
            properties = view == SelectionTreeView.Properties ? new PropertyTreeIndex() : null;
            return Walk(doc, selection, selectedBranches, view, compactLevel, properties, null, progress, canceled);
        }

        /// <summary>
        /// Properties of every item in scope into <paramref name="sink"/> (one BeginItem / EndItem per item, tree order).
        /// <paramref name="keep"/> receives each item right after its BeginItem, so the n-th kept item is item id n of
        /// the sink; kept wrappers are not released (the caller selects them later).
        /// </summary>
        public static TreeExportInput ReadProperties(Document doc, ModelItemCollection selection, bool selectedBranches, IPropertySink sink,
            Action<ModelItem> keep, Action<string, double> progress, Func<bool> canceled)
        {
            return Walk(doc, selection, selectedBranches, SelectionTreeView.Properties, CompactTreeLevel.Objects, sink, keep, progress, canceled);
        }

        private static TreeExportInput Walk(Document doc, ModelItemCollection selection, bool selectedBranches, SelectionTreeView view,
            CompactTreeLevel compactLevel, IPropertySink index, Action<ModelItem> keep, Action<string, double> progress, Func<bool> canceled)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var input = new TreeExportInput { View = view, CompactLevel = compactLevel, SelectedBranches = selectedBranches };
            bool props = view == SelectionTreeView.Properties;
            var projector = props ? null : new TreeProjector(view, compactLevel, input.Nodes);
            int itemsRead = 0;

            // Selected branches: the first PrepShare of the bar is the selection check (one climb per selected item).
            double prep = selectedBranches ? PrepShare : 0.0;
            var roots = selectedBranches
                ? SelectedRoots(doc, selection, projector, input, progress, canceled)
                : ModelRoots(doc);
            for (int i = 0; i < roots.Count; i++)
            {
                roots[i].Lo = (double)i / roots.Count;
                roots[i].Hi = (double)(i + 1) / roots.Count;
            }

            // Fewer blocking garbage collections while hundreds of thousands of wrappers are created (restored below).
            System.Runtime.GCLatencyMode oldGc = System.Runtime.GCSettings.LatencyMode;
            try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
            int gen2Start = GC.CollectionCount(2);
            long lastTicks = 0;
            const int Checkpoint = 25000;
            int visited = 0;
            var stack = new Stack<Frame>();
            try
            {
                // No root lies inside another root (nested selections and nested model roots are dropped above),
                // so the walk needs no per-node "is this a root" lookup.
                foreach (var root in roots)
                {
                    stack.Push(root);
                    while (stack.Count > 0)
                    {
                        var f = stack.Pop();
                        if ((visited & 1023) == 0)
                        {
                            if (canceled()) throw new ExportCanceledException();
                            // Position in the tree, not node count: each subtree gets an equal share of its parent's
                            // share, so the bar moves steadily to the end instead of crawling towards a limit.
                            progress("Reading the Selection Tree: " + visited.ToString("N0", CultureInfo.InvariantCulture) + " item(s)", 0.6 * (prep + (1 - prep) * f.Lo));
                        }
                        if (visited > 0 && visited % Checkpoint == 0)
                        {
                            long now = watch.ElapsedTicks;
                            double sec = (now - lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                            lastTicks = now;
                            input.Diagnostics.Add(string.Format(CultureInfo.InvariantCulture,
                                "items {0,9:N0} | total {1,7:0.0} s | last {2:N0} items {3,6:0.0} s ({4,8:N0} items/s) | managed memory {5,6:N0} MB | gen-2 GCs {6}",
                                visited, watch.Elapsed.TotalSeconds, Checkpoint, sec, sec > 0 ? Checkpoint / sec : 0,
                                GC.GetTotalMemory(false) / 1048576.0, GC.CollectionCount(2) - gen2Start));
                        }
                        visited++;

                        int id = -1;
                        bool descend = true;
                        List<ModelItem> kids;
                        try
                        {
                            ModelItem it = f.Item;
                            string source = it.HasModel ? FileOf(it) : f.Source;
                            Units? units = f.Units;
                            if (it.HasModel)
                            {
                                try { units = it.Model.Units; } catch { }
                            }
                            if (props)
                            {
                                index.BeginItem();
                                itemsRead++;
                                if (keep != null) { keep(it); f.Keep = true; }
                                try { NavisworksElementReader.ReadPanelValues(it, units, index.Add); }
                                finally { index.EndItem(); }
                            }
                            else
                            {
                                var node = Describe(it, source);
                                id = projector.Offer(node, f.ParentId, f.RootLevel);
                                descend = projector.Descends(node.Kind);
                            }
                            kids = new List<ModelItem>();
                            if (descend)
                            {
                                var children = it.Children;
                                foreach (ModelItem c in children) kids.Add(c);
                                (children as IDisposable)?.Dispose();
                            }
                            f.Source = source;
                            f.Units = units;
                        }
                        catch (Exception ex)
                        {
                            input.FailedReads.Add("Item " + visited.ToString(CultureInfo.InvariantCulture) + " (tree order): " + ex.GetType().Name + " - " + ex.Message);
                            Release(f);
                            continue;
                        }
                        // Release the Navisworks wrapper now: every wrapper has a finalizer, and leaving hundreds of
                        // thousands of them to the garbage collector slows the export more the further it gets.
                        Release(f);

                        double step = kids.Count == 0 ? 0 : (f.Hi - f.Lo) / kids.Count;
                        for (int k = kids.Count - 1; k >= 0; k--)
                        {
                            stack.Push(new Frame
                            {
                                Item = kids[k], ParentId = id, Source = f.Source, Units = f.Units,
                                Lo = f.Lo + step * k, Hi = f.Lo + step * (k + 1)
                            });
                        }
                    }
                }
            }
            finally
            {
                try { System.Runtime.GCSettings.LatencyMode = oldGc; } catch { }
            }
            if (props) input.ItemsRead = itemsRead;
            input.Diagnostics.Add(string.Format(CultureInfo.InvariantCulture, "read finished: {0:N0} items visited, {1:N0} nodes in this view, {2:0.0} s; gen-2 GCs {3}",
                visited, input.Nodes.Count, watch.Elapsed.TotalSeconds, GC.CollectionCount(2) - gen2Start));

            var missing = FlagNames.Where(n => Flags[n] == null).ToList();
            input.FlagNote = missing.Count == 0
                ? "every item flag (" + string.Join(", ", FlagNames) + ") was available in this Navisworks version."
                : "not available in this Navisworks version, written as 'Not available': " + string.Join(", ", missing) + ".";
            input.Timings.Add(new KeyValuePair<string, double>("Read Selection Tree", watch.Elapsed.TotalSeconds));
            return input;
        }

        private const double PrepShare = 0.15;

        /// <summary>
        /// The selected items that have no selected ancestor (each branch once), or every top-level model root when
        /// <paramref name="selection"/> is null. Same linear check as the Selection Tree export, with progress and Cancel.
        /// </summary>
        internal static List<ModelItem> TopLevelItems(Document doc, ModelItemCollection selection, Action<string, double> progress, Func<bool> canceled,
            out int nestedSkipped)
        {
            var input = new TreeExportInput();
            var frames = selection == null ? ModelRoots(doc) : SelectedRoots(doc, selection, null, input, progress, canceled);
            nestedSkipped = input.NestedSelectionsSkipped;
            return frames.Select(f => f.Item).ToList();
        }

        /// <summary>Whole model: each top-level model's root item once.</summary>
        private static List<Frame> ModelRoots(Document doc)
        {
            var roots = new List<Frame>();
            foreach (Model m in doc.Models)
            {
                ModelItem r = m.RootItem;
                if (r == null || r.Parent != null) continue;    // nested files are reached through their parent
                if (roots.Any(x => x.Item.Equals(r))) continue;
                roots.Add(new Frame { Item = r, RootLevel = 1, Source = "", Units = NavisworksElementReader.UnitsOf(r, doc), Keep = true });
            }
            return roots;
        }

        /// <summary>
        /// Selected branches: every selected item that has no selected ancestor, with its level, source file and units.
        /// One climb to the model root per selected item (file, units and the nested-selection check share it), with
        /// progress and Cancel, every parent wrapper released at once. Selected items are found through
        /// <see cref="SelectionLookup"/>, not a HashSet of ModelItem: that would rely on the Navisworks wrapper's hash code
        /// (1.12.2: a Category selection from the Properties tab - every element - sat at 0.00 % for over 10 minutes here).
        /// </summary>
        private static List<Frame> SelectedRoots(Document doc, ModelItemCollection selection, TreeProjector projector, TreeExportInput input,
            Action<string, double> progress, Func<bool> canceled)
        {
            int n = selection.Count;
            input.SelectionSize = n;
            var roots = new List<Frame>();
            var selected = new SelectionLookup();
            int i = 0;
            foreach (ModelItem item in selection)
            {
                if ((i & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress("Checking the selection: " + i.ToString("N0", CultureInfo.InvariantCulture) + " of " + n.ToString("N0", CultureInfo.InvariantCulture),
                        0.6 * PrepShare * 0.2 * i / Math.Max(1, n));
                }
                i++;
                if (!selected.Add(item)) input.NestedSelectionsSkipped++;   // the same item twice in the selection
            }

            Units? docUnits = null;
            try { docUnits = doc.Units; } catch { }
            i = 0;
            foreach (ModelItem item in selected.Items)
            {
                if ((i & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress("Checking the selection: " + i.ToString("N0", CultureInfo.InvariantCulture) + " of " + selected.Items.Count.ToString("N0", CultureInfo.InvariantCulture),
                        0.6 * PrepShare * (0.2 + 0.8 * i / Math.Max(1, selected.Items.Count)));
                }
                i++;
                int shownAncestors = 0;
                bool nested = false;
                string source = null;
                Units? units = null;
                try { if (item.HasModel && item.Model != null) units = item.Model.Units; } catch { }
                ModelItem p = ParentOf(item);
                while (p != null)
                {
                    try
                    {
                        if (projector == null || projector.Keeps(KindOf(p))) shownAncestors++;
                        if (!nested && selected.Contains(p)) nested = true;
                        if (source == null || units == null)
                        {
                            bool hasModel = false;
                            try { hasModel = p.HasModel; } catch { }
                            if (hasModel)
                            {
                                if (source == null) source = FileOf(p);
                                if (units == null) { try { units = p.Model.Units; } catch { } }
                            }
                        }
                    }
                    catch { }
                    // A nested item is skipped anyway; its level and file are not needed.
                    if (nested) { Dispose(p); break; }
                    ModelItem up = ParentOf(p);
                    Dispose(p);
                    p = up;
                }
                if (nested) { input.NestedSelectionsSkipped++; continue; }
                roots.Add(new Frame
                {
                    Item = item, RootLevel = shownAncestors + 1, Source = source ?? "", Units = units ?? docUnits, Keep = true
                });
            }
            return roots;
        }

        private static ModelItem ParentOf(ModelItem item)
        {
            try { return item.Parent; } catch { return null; }
        }

        private static void Dispose(ModelItem item)
        {
            try { ((IDisposable)item).Dispose(); } catch { }
        }

        /// <summary>
        /// The selected items, found by their own key (instance GUID + name) and confirmed with ModelItem.Equals - never by
        /// the wrapper's hash code. Elements carry unique GUIDs, so a bucket holds one item; group nodes without a GUID
        /// share a bucket only when they also share a name.
        /// </summary>
        private sealed class SelectionLookup
        {
            private readonly Dictionary<string, List<ModelItem>> _buckets = new Dictionary<string, List<ModelItem>>(StringComparer.Ordinal);
            public readonly List<ModelItem> Items = new List<ModelItem>();

            /// <summary>False when the same item is already in.</summary>
            public bool Add(ModelItem item)
            {
                string key = Key(item);
                List<ModelItem> bucket;
                if (!_buckets.TryGetValue(key, out bucket)) { bucket = new List<ModelItem>(1); _buckets[key] = bucket; }
                else if (bucket.Any(x => Same(x, item))) return false;
                bucket.Add(item);
                Items.Add(item);
                return true;
            }

            public bool Contains(ModelItem item)
            {
                List<ModelItem> bucket;
                return _buckets.TryGetValue(Key(item), out bucket) && bucket.Any(x => Same(x, item));
            }

            private static string Key(ModelItem item)
            {
                Guid g;
                string name;
                try { g = item.InstanceGuid; } catch { g = Guid.Empty; }
                try { name = item.DisplayName ?? ""; } catch { name = ""; }
                return g.ToString("N") + "|" + name;
            }

            private static bool Same(ModelItem a, ModelItem b)
            {
                try { return a.Equals(b); } catch { return false; }
            }
        }

        /// <summary>One Standard-tree node with its name, type, flags and tree icon kind.</summary>
        private static SelectionTreeNode Describe(ModelItem it, string source)
        {
            var node = new SelectionTreeNode();
            node.Name = it.DisplayName ?? "";
            node.ItemType = it.ClassDisplayName ?? "";
            node.SourceFile = source;
            Guid g = it.InstanceGuid;
            node.InstanceGuid = g == Guid.Empty ? "" : g.ToString("D");
            node.Hidden = Text(Flag("IsHidden", it));
            node.Required = Text(Flag("IsRequired", it));
            bool? geo = Flag("HasGeometry", it);
            node.HasGeometry = Text(geo);
            node.Kind = KindOf(it, geo);
            return node;
        }

        private static string KindOf(ModelItem it)
        {
            return KindOf(it, Flag("HasGeometry", it));
        }

        /// <summary>Tree icon kind from the Navisworks item flags (order: file, layer, instance, composite, group, geometry).</summary>
        private static string KindOf(ModelItem it, bool? geo)
        {
            bool hasModel;
            try { hasModel = it.HasModel; } catch { hasModel = false; }
            return hasModel ? TreeKinds.File
                : Flag("IsLayer", it) == true ? TreeKinds.Layer
                : Flag("IsInsert", it) == true ? TreeKinds.Insert
                : Flag("IsComposite", it) == true ? TreeKinds.Composite
                : Flag("IsCollection", it) == true ? TreeKinds.Group
                : geo == true ? TreeKinds.Geometry
                : TreeKinds.Item;
        }

        private static void Release(Frame f)
        {
            if (f.Keep) return;
            try { f.Item.Dispose(); } catch { }
            f.Item = null;
        }

        private static bool? Flag(string name, ModelItem item)
        {
            PropertyInfo p = Flags[name];
            if (p == null) return null;
            try { return (bool)p.GetValue(item, null); } catch { return null; }
        }

        private static string Text(bool? b)
        {
            return b.HasValue ? (b.Value ? "Yes" : "No") : "Not available";
        }

        private static string FileOf(ModelItem item)
        {
            try
            {
                string f = item.Model != null ? item.Model.FileName : null;
                return string.IsNullOrEmpty(f) ? "" : System.IO.Path.GetFileName(f);
            }
            catch
            {
                return "";
            }
        }
    }
}

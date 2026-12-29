using System;
using System.Collections.Generic;
using System.Globalization;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Finds the elements for 'Export Category Parameters', the link table and Colour by Category: every element of the whole
    /// model, or every element at or below the selected items. What is opened and what is one element is decided by
    /// <see cref="ObjectRules"/>. Tree order; each element once (a selected item inside another selected item is dropped by
    /// <see cref="SelectionTreeReader.TopLevelItems"/>).
    /// </summary>
    internal static class ElementCollector
    {
        internal sealed class Result
        {
            public readonly List<ModelItem> Items = new List<ModelItem>();
            /// <summary>The items without the assemblies whose parts are listed too: none of them lies inside another.</summary>
            public readonly List<ModelItem> Parts = new List<ModelItem>();
            public int Roots, Visited, Containers, NestedSkipped, HiddenSkipped, Wrappers, Assemblies;

            public string Note()
            {
                Func<int, string> n = v => v.ToString("N0", CultureInfo.InvariantCulture);
                return n(Visited) + " tree node(s) visited from " + n(Roots) + " starting item(s); " + n(Containers) + " file / layer / group node(s) opened; " +
                       n(Items.Count) + " element(s) found" +
                       (Wrappers > 0 ? "; " + n(Wrappers) + " of the nodes opened are wrappers without a Navisworks flag (IFC containers, a node named like its file, or a node holding other objects)" : "") +
                       (Assemblies > 0 ? "; " + n(Assemblies) + " assemblies with data of their own are exported together with their parts (a quantity on both is counted twice)" : "") +
                       (HiddenSkipped > 0 ? "; " + n(HiddenSkipped) + " hidden node(s) left out with everything below them" : "") +
                       (NestedSkipped > 0 ? "; " + n(NestedSkipped) + " selected item(s) lay inside another selected item and were walked once" : "") + ".";
            }
        }

        private sealed class Frame
        {
            public ModelItem Item;
            public double Lo, Hi;
            public bool Root;            // a starting item: may belong to the user's selection, never disposed here
            public bool Alone;           // the only branch below its file
            public string File = "";
        }

        /// <summary>Selected items that are a file, layer or group - or, in a small selection, a wrapper - and not an element.</summary>
        public static int CountContainers(ModelItemCollection selection)
        {
            if (selection == null) return 0;
            SourceReader.Reset();
            int n = 0, i = 0;
            bool small = selection.Count <= 20;                          // a wrapper is one node over many; no need to test a long list
            var rules = new ObjectRules(ElementDetail.Automatic);
            foreach (ModelItem item in selection)
            {
                if (++i > 5000) break;                                   // enough to know
                if (ObjectRules.IsContainer(item)) { n++; continue; }
                if (!small) continue;
                var kids = ObjectRules.KidsOf(item);
                bool revit, alone;
                string file;
                StartOf(item, out alone, out file);
                if (rules.Decide(item, kids, alone, file, out revit) == NodeKind.Open) n++;
                foreach (var k in kids) ObjectRules.Release(k);
            }
            return n;
        }

        /// <summary>For an item the walk starts at: the file it is in, and whether it is that file's only branch.</summary>
        internal static void StartOf(ModelItem item, out bool alone, out string file)
        {
            alone = true;
            file = "";
            if (ObjectRules.IsFile(item)) { file = SourceReader.FileOf(item); return; }
            try
            {
                for (ModelItem up = item.Parent; up != null; up = up.Parent)
                {
                    if (alone)
                    {
                        var kids = ObjectRules.KidsOf(up);
                        alone = kids.Count == 1;
                        foreach (var k in kids) ObjectRules.Release(k);
                    }
                    if (ObjectRules.IsFile(up)) { file = SourceReader.FileOf(up); return; }
                }
            }
            catch { }
            alone = false;                                               // no file above it: nothing is known about the rest
        }

        /// <param name="selection">null = the whole model; otherwise the elements at or below these items.</param>
        /// <param name="progress">0..1 of this phase.</param>
        /// <param name="limit">Stop after this many elements (0 = all).</param>
        public static Result Collect(Document doc, ModelItemCollection selection, Action<string, double> progress, Func<bool> canceled,
            ElementDetail detail = ElementDetail.Automatic, bool skipHidden = false, int limit = 0)
        {
            int nested;
            List<ModelItem> roots = SelectionTreeReader.TopLevelItems(doc, selection, (t, f) => progress(t, 0.1 * Math.Max(0, Math.Min(1, f / 0.09))),
                                                                      canceled, out nested);
            Result r = CollectBelow(roots, progress, canceled, detail, skipHidden, limit);
            r.NestedSkipped = nested;
            return r;
        }

        /// <summary>The elements at or below these items; none of them lies inside another.</summary>
        public static Result CollectBelow(List<ModelItem> roots, Action<string, double> progress, Func<bool> canceled, ElementDetail detail, bool skipHidden, int limit)
        {
            if (!ObjectRules.Available)
                throw new InvalidOperationException("This Navisworks version does not expose ModelItem.IsLayer / IsCollection, so elements cannot be found " +
                                                    "by walking the model. Select the elements (Selection Resolution 'First Object') and choose 'Selection only'.");
            SourceReader.Reset();
            var result = new Result { Roots = roots.Count };
            var rules = new ObjectRules(detail);
            var stack = new Stack<Frame>();
            for (int i = roots.Count - 1; i >= 0; i--)
            {
                var f = new Frame { Item = roots[i], Lo = (double)i / roots.Count, Hi = (double)(i + 1) / roots.Count, Root = true };
                if (roots.Count <= 20) StartOf(roots[i], out f.Alone, out f.File);
                stack.Push(f);
            }
            while (stack.Count > 0 && (limit <= 0 || result.Items.Count < limit))
            {
                var f = stack.Pop();
                result.Visited++;
                if ((result.Visited & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress("Finding the elements: " + result.Items.Count.ToString("N0", CultureInfo.InvariantCulture) + " found", 0.1 + 0.9 * f.Lo);
                }
                ModelItem it = f.Item;
                if (skipHidden && ObjectRules.IsHidden(it)) { result.HiddenSkipped++; continue; }
                List<ModelItem> kids = ObjectRules.KidsOf(it);
                bool file = ObjectRules.IsFile(it), revit;
                string name = file ? SourceReader.FileOf(it) : f.File;
                NodeKind kind = rules.Decide(it, kids, f.Alone || file, name, out revit);
                if (kind != NodeKind.Open) result.Items.Add(it);           // kept for reading
                if (kind == NodeKind.Element)
                {
                    result.Parts.Add(it);
                    foreach (var k in kids) ObjectRules.Release(k);
                    continue;
                }
                result.Containers++;
                if (kind == NodeKind.Open && !f.Root) ObjectRules.Release(it);     // containers are not read: release the wrapper now
                double step = kids.Count == 0 ? 0 : (f.Hi - f.Lo) / kids.Count;
                for (int k = kids.Count - 1; k >= 0; k--)
                    stack.Push(new Frame { Item = kids[k], Lo = f.Lo + step * k, Hi = f.Lo + step * (k + 1), Alone = (f.Alone || file) && kids.Count == 1, File = name });
            }
            result.Wrappers = rules.WrappersOpened;
            result.Assemblies = rules.Assemblies;
            progress("Elements found: " + result.Items.Count.ToString("N0", CultureInfo.InvariantCulture), 1.0);
            return result;
        }
    }
}

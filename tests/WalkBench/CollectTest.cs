// ElementCollector on the fake API (tree: file > Category > Family > Type > element > solid, built from the fixture) plus a
// hand-built tree with layers, a block insert, a nested model file, an empty group and a composite inside a composite.
// Ground truth is computed here from the fake nodes, independently of the collector:
//   - whole model = every "Element" node in depth-first tree order, each once;
//   - below the selection = for each selected node with no selected ancestor (selection order), the First-Object
//     elements below it in tree order;
//   - the category reader on the collected elements gives each element exactly the values it gives that element when it
//     is selected directly.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class CollectTest
{
    private static int _fails;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what);
        if (!ok) _fails++;
    }

    public static int Run(Document doc, List<FakeNode> elements, List<FakeNode> types)
    {
        FakeNode root = doc.Models[0].Root;

        // ---- 1. whole model
        var truth = new List<int>();
        Dfs(root, n => { if (n.ClassName == "Element") { truth.Add(n.Id); return false; } return true; });
        foreach (bool weak in new[] { false, true })
        {
            Fake.WeakHash = weak;
            Fake.Calls = 0;
            var progress = new List<double>();
            var sw = Stopwatch.StartNew();
            var r = ElementCollector.Collect(doc, null, (t, f) => progress.Add(f), () => false);
            sw.Stop();
            var got = r.Items.Select(i => i.N.Id).ToList();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "whole model, {0} hash: {1:N0} elements in {2:0.00} s, API calls {3:N0}, progress updates {4}; {5}",
                weak ? "weak" : "good", got.Count, sw.Elapsed.TotalSeconds, Fake.Calls, progress.Count, r.Note()));
            Check(got.SequenceEqual(truth), "whole model: every element once, in tree order (" + truth.Count.ToString("N0", CultureInfo.InvariantCulture) + ")");
            Check(progress.Count > 10 && progress.Zip(progress.Skip(1), (a, b) => b >= a - 1e-12).All(x => x) && Math.Abs(progress.Last() - 1.0) < 1e-9,
                  "whole model: progress rises steadily to 1");
        }
        Fake.WeakHash = false;

        // ---- 2. below the selection: every 37th Type node, plus elements inside the first two selected types (nested
        // selections: walked once), plus one element of an unselected type, plus a geometry node (a part of an element)
        var picked = new List<FakeNode>();
        for (int i = 0; i < types.Count; i += 37) picked.Add(types[i]);
        picked.Add(types[0].Kids[0]);
        if (types.Count > 37) picked.Add(types[37].Kids[0]);
        var loose = types[1].Kids[0];
        picked.Add(loose);
        var part = types[2].Kids[0].Kids[0];                    // a Solid below an element: an element itself (First Object below it is itself)
        picked.Add(part);
        var sel = new ModelItemCollection();
        foreach (var p in picked) sel.Add(new ModelItem(p));
        var pickedSet = new HashSet<FakeNode>(picked);
        var expected = new List<int>();
        var seenRoots = new HashSet<FakeNode>();
        foreach (var p in picked)
        {
            bool nested = false;
            for (var a = p.Parent; a != null; a = a.Parent) if (pickedSet.Contains(a)) { nested = true; break; }
            if (nested || !seenRoots.Add(p)) continue;
            Dfs(p, n => { if (n.ClassName == "Element" || n.ClassName == "Geometry") { expected.Add(n.Id); return false; } return true; });
        }
        Fake.Calls = 0;
        var below = ElementCollector.Collect(doc, sel, (t, f) => { }, () => false);
        var belowIds = below.Items.Select(i => i.N.Id).ToList();
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "below {0} selected item(s): {1:N0} elements, API calls {2:N0}; {3}", picked.Count, belowIds.Count, Fake.Calls, below.Note()));
        Check(belowIds.SequenceEqual(expected), "below the selection: elements of every selected branch once, nested selections walked once (" +
              expected.Count.ToString("N0", CultureInfo.InvariantCulture) + ")");
        Check(below.NestedSkipped == 2, "below the selection: the 2 selections inside a selected type are reported as nested (" + below.NestedSkipped + ")");

        // ---- 3. hand-built tree: file > layer > {insert > solid, solid, group(empty), group > composite > composite, nested file > layer > solid}
        var mini = new Document();
        int id = 90000000;
        Func<FakeNode, string, string, FakeNode> add = (parent, cls, name) =>
        {
            var n = new FakeNode { Id = id++, Parent = parent, ClassName = cls, Name = name };
            if (parent != null) parent.Kids.Add(n);
            return n;
        };
        var file = add(null, "File", "site.dwg");
        file.Model = new Model { Root = file, File = "site.dwg" };
        mini.Models.List.Add(file.Model);
        var layer = add(file, "Layer", "E-LIGHT");
        var insert = add(layer, "Insert", "Luminaire block");
        add(insert, "Geometry", "Solid");
        var lineOnLayer = add(layer, "Geometry", "Polyline");
        add(layer, "Group", "Empty group");
        var grp = add(layer, "Group", "Group");
        var outer = add(grp, "Element", "Curtain wall");
        add(outer, "Element", "Panel (nested)");
        var nestedFile = add(layer, "File", "xref.dwg");
        nestedFile.Model = new Model { Root = nestedFile, File = "xref.dwg" };
        var xlayer = add(nestedFile, "Layer", "X-POWER");
        var xsolid = add(xlayer, "Geometry", "Box");
        var miniTruth = new List<int> { insert.Id, lineOnLayer.Id, outer.Id, xsolid.Id };
        var m = ElementCollector.Collect(mini, null, (t, f) => { }, () => false).Items.Select(i => i.N.Id).ToList();
        Check(m.SequenceEqual(miniTruth), "layers, block insert, geometry on a layer, empty group, nested composite, nested model file: " +
              string.Join(", ", m) + " (expected " + string.Join(", ", miniTruth) + ")");

        // ---- 4. the reader on the collected elements = the reader on the same elements selected directly
        var opts = new RunOptions { Scope = ParameterScope.AllTabs, FastMode = true };
        var whole = ElementCollector.Collect(doc, null, (t, f) => { }, () => false);
        var fromWalk = NavisworksElementReader.Read(doc, whole.Items, opts, (t, f) => { }, () => false);
        var direct = new ModelItemCollection();
        foreach (var e in elements) direct.Add(new ModelItem(e));
        var fromSel = NavisworksElementReader.Read(doc, direct, opts, (t, f) => { }, () => false);
        var a1 = new Dictionary<int, string>();
        for (int k = 0; k < fromWalk.Elements.Count; k++) a1[whole.Items[k].N.Id] = Digest(fromWalk.Elements[k]);
        int same = 0, differ = 0;
        for (int k = 0; k < fromSel.Elements.Count; k++)
        {
            string d;
            if (a1.TryGetValue(elements[k].Id, out d) && d == Digest(fromSel.Elements[k])) same++; else differ++;
        }
        Check(differ == 0 && same == elements.Count && fromWalk.FailedReads.Count == 0,
              "reader: every collected element has exactly the values it has when selected (" + same.ToString("N0", CultureInfo.InvariantCulture) + " same, " + differ + " different)");
        Check(fromWalk.Elements.Select(e => e.SourceRow).SequenceEqual(Enumerable.Range(1, fromWalk.Elements.Count)), "reader: Source Row # = 1..n in tree order");

        // ---- 5. Cancel during the walk
        long calls0 = Fake.Calls;
        bool canceled = false;
        try { ElementCollector.Collect(doc, null, (t, f) => { }, () => Fake.Calls - calls0 > 20000); }
        catch (ExportCanceledException) { canceled = true; }
        Check(canceled && Fake.Calls - calls0 < 40000, "Cancel stops the walk within 256 nodes (" + (Fake.Calls - calls0).ToString("N0", CultureInfo.InvariantCulture) + " calls)");

        Console.WriteLine(_fails == 0 ? "ALL CHECKS PASSED" : "FAILED: " + _fails);
        return _fails == 0 ? 0 : 1;
    }

    /// <summary>Depth-first, children in order; <paramref name="open"/> returns false to stop below a node.</summary>
    private static void Dfs(FakeNode n, Func<FakeNode, bool> open)
    {
        if (!open(n)) return;
        foreach (var k in n.Kids) Dfs(k, open);
    }

    private static string Digest(ElementRecord e)
    {
        var sb = new StringBuilder();
        foreach (var s in e.Sets)
        {
            sb.Append('[').Append(s.TabName).Append(s.Exported ? "" : "(hidden)").Append(']');
            foreach (var p in s.Props) sb.Append(p.Name).Append('=').Append(p.Text).Append('|');
        }
        return sb.ToString();
    }
}

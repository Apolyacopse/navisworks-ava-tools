// Export to IFC walk on the fake API + fake COM geometry: runs the plugin's IfcElementWalker / IfcGeometryReader /
// IfcWriter over the model built from the fixture and reports what the 1.14.0 hang depends on: how many items are read
// as one element, the largest element, and the most triangle callbacks between two progress updates.
//   --root-guid            the model root carries an instance GUID (like some NWD / NWC file nodes)
//   --assembly N           add one node with a GUID and N geometry children (a large assembly / container)
//   --nested               every 10th element gets a nested child element with its own GUID
//   --max-fragments N      the walker's container limit (default 20,000; 1.14.0 had none)
//   --cancel-after-calls N press Cancel after N triangle callbacks
//   --heavy N              elements over N triangles written as their bounding box
//   --turned               half of the elements stand at an angle, a quarter also tilted
//   --polyface --no-blocks  the older DXF object, no blocks
//   output *.dxf           the same walk into the DXF writer (--max-mesh N: polyface split limit, default 32,767)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class IfcWalkTest
{
    public static int Run(string[] args, Document doc, List<FakeNode> elements, string output)
    {
        FakeNode root = doc.Models[0].Root;
        if (args.Contains("--root-guid")) root.Guid = new Guid("11111111-2222-3333-4444-555555555555");
        int nextId = 10000000;
        int assembly = Opt(args, "--assembly", 0);
        if (assembly > 0)
        {
            var a = new FakeNode { Id = nextId++, Parent = root, Name = "Big assembly", ClassName = "Assembly", Guid = new Guid("aaaaaaaa-0000-0000-0000-000000000001") };
            a.Tabs.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>("Element", new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Category", "Generic Models") }));
            for (int i = 0; i < assembly; i++) a.Kids.Add(new FakeNode { Id = nextId++, Parent = a, Name = "Solid", ClassName = "Geometry" });
            root.Kids.Add(a);
        }
        if (args.Contains("--nested"))
            for (int i = 0; i < elements.Count; i += 10)
            {
                var host = elements[i];
                var nested = new FakeNode { Id = nextId++, Parent = host, Name = "Nested " + i, ClassName = "Element", Guid = new Guid(0x7000000 + i, 1, 1, new byte[8]) };
                nested.Kids.Add(new FakeNode { Id = nextId++, Parent = nested, Name = "Solid", ClassName = "Geometry" });
                host.Kids.Add(nested);
            }

        FakeCom.Turned = args.Contains("--turned");
        var options = new IfcWalkOptions { MaxFragmentsPerElement = Opt(args, "--max-fragments", 20000), Properties = IfcPropertyScope.AllTabs,
                                           HeavyElementLimit = Opt(args, "--heavy", 0), HeavyAsBox = args.Contains("--heavy-box") };
        var log = new StringBuilder();
        bool dxf = output.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase);
        if (dxf) options.LocalOrigin = false;          // the DXF default: Navisworks coordinates
        var map = new IfcClassMap();
        var walker = new IfcElementWalker(doc, options, map.IsSkipped, origin => dxf
            ? (IElementSink)new DxfWriter(output + ".partial", new DxfExportOptions { Origin = origin, SourceFile = "fake.nwd", MaxMeshVertices = Opt(args, "--max-mesh", 32767),
                  Objects = args.Contains("--polyface") ? DxfObjectType.Polyface : DxfObjectType.Mesh, Blocks = !args.Contains("--no-blocks") })
            : new IfcWriter(output + ".partial", new IfcExportOptions { ProjectName = "Walk test", SourceFile = "fake.nwd", Origin = origin }, map),
            s => log.AppendLine(s));
        int nested0;
        var roots = SelectionTreeReader.TopLevelItems(doc, null, (t, f) => { }, () => false, out nested0);
        long cancelAfter = Opt(args, "--cancel-after-calls", 0);
        long lastCalls = 0, maxGap = 0, progressCalls = 0, beats = 0;
        double cancelAsked = -1, canceledAt = -1;
        var sw = Stopwatch.StartNew();
        FakeCom.TriangleCalls = 0;
        Func<bool> canceled = () =>
        {
            if (cancelAfter > 0 && FakeCom.TriangleCalls >= cancelAfter) { if (cancelAsked < 0) cancelAsked = FakeCom.TriangleCalls; return true; }
            return false;
        };
        string outcome = "completed";
        try
        {
            walker.Run(roots, frac => { progressCalls++; maxGap = Math.Max(maxGap, FakeCom.TriangleCalls - lastCalls); lastCalls = FakeCom.TriangleCalls; },
                       canceled, () => beats++);
            maxGap = Math.Max(maxGap, FakeCom.TriangleCalls - lastCalls);
        }
        catch (ExportCanceledException) { outcome = "canceled"; canceledAt = FakeCom.TriangleCalls; }
        IfcExportResult r = null;
        DxfExportResult dr = null;
        if (outcome == "completed" && walker.Sink != null)
        {
            if (dxf) dr = ((DxfWriter)walker.Sink).Finish(); else r = ((IfcWriter)walker.Sink).Finish();
            File.Copy(output + ".partial", output, true);
        }
        else if (walker.Sink != null) walker.Sink.Dispose();
        File.Delete(output + ".partial");

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "{0} in {1:0.0} s | elements written {2:N0} | largest element '{3}' {4:N0} triangles | containers walked into {5} | triangle callbacks {6:N0} | " +
            "most callbacks between two progress updates {7:N0} | progress updates {8:N0} | fragments left to child elements {9:N0} | {10}",
            outcome, sw.Elapsed.TotalSeconds, walker.Sink == null ? 0 : walker.Sink.Elements, walker.LargestElement,
            walker.LargestElementTriangles, walker.Containers, FakeCom.TriangleCalls, maxGap, progressCalls, walker.ExcludedFragments, walker.GeometryCheckLine()));
        if (outcome == "canceled")
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Cancel requested at callback {0:N0}, honoured at callback {1:N0} (+{2:N0}, one fragment = 12)",
                cancelAsked, canceledAt, canceledAt - cancelAsked));
        foreach (var line in log.ToString().Split('\n').Where(l => l.Trim().Length > 0).Take(3)) Console.WriteLine("  log: " + line.Trim());
        foreach (var h in walker.Reduced) Console.WriteLine("  reduced: '" + h.Item1 + "' " + h.Item3.ToString("N0", CultureInfo.InvariantCulture) + " -> " + h.Item4.ToString("N0", CultureInfo.InvariantCulture) + " triangles (" + h.Item5 + ")");
        if (walker.Heaviest.Count > 0) Console.WriteLine("  heaviest: " + string.Join("; ", walker.Heaviest.Take(3).Select(h => h.Item1 + " " + h.Item3)));
        if (dr != null) Console.WriteLine("  dxf: meshes " + dr.Meshes + ", split elements " + dr.SplitElements + ", vertices " + dr.Vertices + ", faces " + dr.Faces + ", layers " + dr.Layers + ", hidden edges " + dr.HiddenEdges + ", blocks " + dr.Blocks + ", inserts " + dr.Inserts + ", bytes " + dr.Bytes);
        if (r != null) Console.WriteLine("  ifc: shapes " + r.Shapes + ", placed again " + r.PlacedCopies + ", types " + r.Types + ", bytes " + r.Bytes);
        if (r != null) Console.WriteLine("  storeys: from Level " + r.StoreyFromProperty + ", derived " + r.StoreyFromElevation + ", below lowest " + r.StoreyBelowLowest + ", none " + r.StoreyNoLevels);

        // expected world box per GUID element: its own geometry (child elements' subtrees excluded)
        using (var w = new StreamWriter(output + ".expected.tsv", false, new UTF8Encoding(false)))
            foreach (var e in elements.Concat(elements.SelectMany(x => x.Kids).Where(k => k.Guid != Guid.Empty)))
            {
                if (e.Guid == Guid.Empty) continue;
                var own = Own(e).ToList();
                if (own.Count == 0) continue;
                double[] lo = { 1e300, 1e300, 1e300 }, hi = { -1e300, -1e300, -1e300 };
                foreach (var g in own) { var p = FakeCom.WorldBox(g); for (int i = 0; i < 3; i++) { lo[i] = Math.Min(lo[i], p[i]); hi[i] = Math.Max(hi[i], p[i + 3]); } }
                w.WriteLine(e.Guid.ToString("D") + "\t" + string.Join(",", lo.Concat(hi).Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
            }
        return 0;
    }

    private static IEnumerable<FakeNode> Own(FakeNode e)
    {
        if (e.HasGeometry) yield return e;
        foreach (var k in e.Kids) { if (k.Guid != Guid.Empty) continue; foreach (var g in Own(k)) yield return g; }
    }

    private static int Opt(string[] a, string name, int dflt) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? int.Parse(a[i + 1], CultureInfo.InvariantCulture) : dflt; }
}

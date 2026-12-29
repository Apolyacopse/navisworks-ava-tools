// Type Catalogue pictures and element boxes on the fake API + fake COM geometry (--pictures [folder]): one picture per type,
// from the right element, in the bodies' own colours; another element of the type when the first has no geometry; too detailed
// elements and types without geometry say why; Cancel; and nothing in the model is changed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class PictureTest
{
    private static int _fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) _fails++; }

    public static int Run(Document doc, List<FakeNode> elements, string folder)
    {
        FakeGeometry.Colours = true;
        var items = ElementCollector.Collect(doc, null, (t, f) => { }, () => false).Items;
        var input = NavisworksElementReader.Read(doc, items, new RunOptions { FastMode = true, Scope = ParameterScope.ElementTabOnly }, (t, f) => { }, () => false);
        var types = TypeCatalogue.Group(input, new ExportOptions());
        Check(types.Sum(t => t.Rows.Count) == input.Elements.Count, types.Count + " types hold every element once");

        // prepared cases: first element without geometry; no element with geometry; an element of 6,000 bodies
        var big = types.Where(t => t.Rows.Count > 3).ToList();
        TypeEntry second = big[0], none = types.First(t => t.Rows.Count <= 3), heavy = types.Last(t => t.Rows.Count == 1 && t != none);
        Action<int> strip = r => Strip(items[r - 1].N);
        strip(second.Rows[0]);
        foreach (int r in none.Rows) strip(r);
        var host = items[heavy.Rows[0] - 1].N;
        for (int i = 0; i < 6000; i++) host.Kids.Add(new FakeNode { Id = 20000000 + i, Parent = host, Name = "Solid", ClassName = "Geometry" });

        int over = DocumentModels.OverrideCalls, reset = DocumentModels.ResetCalls;
        var sw = Stopwatch.StartNew();
        var p = new TypePictures(doc);
        var steps = new List<double>();
        p.Take(types, items, (t, f) => steps.Add(f), () => false);
        Console.WriteLine("  " + string.Join("\n  ", p.Log));
        Check(p.Taken == types.Count - 2 && types.Count(t => t.Png != null) == p.Taken, p.Taken + " pictures in " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s, one per type but the two prepared ones");
        Check(second.Png != null && second.PicturedRow == second.Rows[1], "first element without geometry: the second one is pictured (Source Row # " + second.PicturedRow + ")");
        Check(none.Png == null && none.Note == "No 3D geometry" && p.NoGeometry == 1, "no geometry on any element: '" + none.Note + "'");
        Check(heavy.Png == null && p.Failed == 1 && heavy.Note.Contains("5,000"), "6,000 bodies: '" + heavy.Note + "'");
        Check(types.Where(t => t.Png != null && t != second).All(t => t.PicturedRow == t.Rows[0]), "otherwise the type's first element");
        int wrong = 0;
        foreach (var t in types.Where(t => t.Png != null))
        {
            var b = FakeCom.BoxOf(items[t.PicturedRow - 1].N);
            var want = new[] { b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z };
            double f = NavisworksElementReader.ToMeters(doc.Units);
            for (int i = 0; i < 3; i++) if (Math.Abs(t.BoxSize[i] - want[i] * f) > 1e-9) { wrong++; break; }
        }
        Check(wrong == 0, "size of every pictured element = its own box in metres");
        Check(steps.Zip(steps.Skip(1), (a, b) => b >= a).All(x => x), "progress rises");
        Check(DocumentModels.OverrideCalls == over && DocumentModels.ResetCalls == reset, "no override, reset or other change of the model");

        int n = TypePictures.ReadBoxes(doc, input, items, (t, f) => { }, () => false);
        int bad = 0;
        foreach (var e in input.Elements)
        {
            var b = FakeCom.BoxOf(items[e.SourceRow - 1].N);
            if ((b == null) != (e.Box == null)) bad++;
            else if (b != null && Math.Abs(e.Box[0] - b.Min.X * NavisworksElementReader.ToMeters(doc.Units)) > 1e-6) bad++;
        }
        Check(bad == 0, n.ToString("N0") + " boxes, each on its own element");

        int asked = 0;
        bool canceled = false;
        try { new TypePictures(doc).Take(types, items, (t, f) => { }, () => ++asked > 50); } catch (ExportCanceledException) { canceled = true; }
        Check(canceled, "Cancel stops the pictures");
        if (folder != null)
        {
            Directory.CreateDirectory(folder);
            foreach (var t in types.Where(t => t.Png != null).Take(12)) File.WriteAllBytes(Path.Combine(folder, "row-" + t.PicturedRow + ".png"), t.Png);
        }
        Console.WriteLine(_fails == 0 ? "ALL CHECKS PASSED" : "FAILED: " + _fails);
        return _fails == 0 ? 0 : 1;
    }

    private static void Strip(FakeNode n) { foreach (var k in n.Kids) Strip(k); if (n.ClassName == "Geometry") n.ClassName = "Empty"; }
}

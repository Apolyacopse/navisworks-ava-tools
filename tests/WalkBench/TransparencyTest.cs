// Apply / restore script for the plugin's TransparencyEngine on the fake model: overlapping and repeated changes,
// a partial restore and a full restore; after each step every geometry item is compared with the value it must have.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Plugin;

internal static class TransparencyTest
{
    private static int _failures;

    public static int Run(Document doc, List<FakeNode> elements, List<FakeNode> types)
    {
        const string key = "fake-doc";
        var geometry = elements.SelectMany(e => e.Kids).Where(k => k.HasGeometry).ToList();
        for (int i = 0; i < geometry.Count; i++)
        {
            geometry[i].OriginalTransparency = i % 7 == 0 ? 0.3 : 0.0;      // some "glass" in the model
            if (i % 5 == 0) geometry[i].ColourOverride = "#C70D19";         // Colour by Category was run before
        }
        int colours = geometry.Count(g => g.ColourOverride != null);
        Action<string, double> progress = (t, f) => { };
        Func<bool> canceled = () => false;
        Func<IEnumerable<FakeNode>, List<ModelItem>> wrap = nodes => nodes.Select(n => new ModelItem(n)).ToList();   // fresh wrappers, like a new selection
        var expected = geometry.ToDictionary(g => g, g => g.OriginalTransparency);
        Func<FakeNode, IEnumerable<FakeNode>> geoUnder = n => Below(n).Where(x => x.HasGeometry);

        // A = elements of the first category; B = every Type node of that category + 100 other Type nodes (overlaps A).
        FakeNode cat = elements[0].Parent.Parent.Parent;
        var a = elements.Where(e => e.Parent.Parent.Parent == cat).ToList();
        var b = types.Where(t => t.Parent.Parent == cat).Concat(types.Where(t => t.Parent.Parent != cat).Take(100)).ToList();
        Console.WriteLine("model: " + elements.Count + " elements, " + geometry.Count + " geometry items, " + geometry.Count(g => g.OriginalTransparency > 0) +
                          " originally transparent, " + colours + " with a colour override; A = " + a.Count + " elements, B = " + b.Count + " Type nodes");

        Step(doc, "1 apply 50 % to A", () => TransparencyEngine.Apply(doc, key, wrap(a), 0.5, progress, canceled), a.SelectMany(geoUnder), 0.5, expected, geometry);
        Step(doc, "2 apply 80 % to B (overlaps A)", () => TransparencyEngine.Apply(doc, key, wrap(b), 0.8, progress, canceled), b.SelectMany(geoUnder), 0.8, expected, geometry);
        Step(doc, "3 apply 20 % to A again", () => TransparencyEngine.Apply(doc, key, wrap(a), 0.2, progress, canceled), a.SelectMany(geoUnder), 0.2, expected, geometry);
        var half = a.Where((e, i) => i % 2 == 0).ToList();
        Restore(doc, "4 restore selected: half of A", () => TransparencyEngine.Restore(doc, key, wrap(half), progress, canceled), half.SelectMany(geoUnder), expected, geometry);
        Restore(doc, "5 restore all", () => TransparencyEngine.Restore(doc, key, null, progress, canceled), geometry, expected, geometry);
        Check("colour overrides untouched", geometry.Count(g => g.ColourOverride != null) == colours);
        Check("memory empty after restore all", TransparencyEngine.Remembered(key) == 0);
        var r6 = TransparencyEngine.Restore(doc, key, wrap(half), progress, canceled);
        Check("6 restore with nothing remembered: restored 0, not remembered " + r6.NotRemembered, r6.Restored == 0 && r6.NotRemembered == half.SelectMany(geoUnder).Count());

        // Stress: every element selected, apply then restore all.
        var sw = Stopwatch.StartNew();
        Fake.Calls = 0;
        var all = wrap(elements);
        var ra = TransparencyEngine.Apply(doc, key, all, 0.6, progress, canceled);
        double tApply = sw.Elapsed.TotalSeconds; long cApply = Fake.Calls;
        Fake.Calls = 0; sw.Restart();
        var rr = TransparencyEngine.Restore(doc, key, null, progress, canceled);
        Console.WriteLine("stress: apply to " + all.Count + " elements -> " + ra.Geometry + " geometry, " + ra.Calls + " override call(s), " + cApply.ToString("N0") +
                          " API calls, " + tApply.ToString("0.00") + " s; restore all -> " + rr.Restored + " restored in " + rr.Calls + " call(s), " +
                          Fake.Calls.ToString("N0") + " API calls, " + sw.Elapsed.TotalSeconds.ToString("0.00") + " s");
        Check("stress: every geometry back to its original", geometry.All(g => Math.Abs(Effective(g) - g.OriginalTransparency) < 1e-9));
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : _failures + " CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static void Step(Document doc, string name, Func<TransparencyEngine.Result> run, IEnumerable<FakeNode> changed, double value,
        Dictionary<FakeNode, double> expected, List<FakeNode> geometry)
    {
        var r = run();
        foreach (var g in changed) expected[g] = value;
        Console.WriteLine(name + ": geometry " + r.Geometry + ", newly remembered " + r.NewlyRemembered + ", calls " + r.Calls + (r.Note.Length > 0 ? ", note " + r.Note : ""));
        Compare(name, expected, geometry);
    }

    private static void Restore(Document doc, string name, Func<TransparencyEngine.Result> run, IEnumerable<FakeNode> restored,
        Dictionary<FakeNode, double> expected, List<FakeNode> geometry)
    {
        var r = run();
        foreach (var g in restored) expected[g] = g.OriginalTransparency;
        Console.WriteLine(name + ": restored " + r.Restored + " in " + r.Calls + " call(s), not remembered " + r.NotRemembered + ", unknown " + r.Unknown);
        Compare(name, expected, geometry);
    }

    private static void Compare(string name, Dictionary<FakeNode, double> expected, List<FakeNode> geometry)
    {
        int bad = geometry.Count(g => Math.Abs(Effective(g) - expected[g]) > 1e-9);
        foreach (var g in geometry.Where(g => Math.Abs(Effective(g) - expected[g]) > 1e-9).Take(3))
            Console.WriteLine("    wrong: element '" + g.Parent.Name + "' guid " + g.Parent.Guid + " id " + g.Id + ", parent kids " + g.Parent.Kids.Count +
                              ", type '" + g.Parent.Parent.Name + "' (" + g.Parent.Parent.Kids.Count + " elements), effective " + Effective(g) + ", expected " + expected[g] +
                              ", original " + g.OriginalTransparency);
        Check(name + ": every geometry item has the expected transparency (" + geometry.Count + " checked, " + bad + " wrong)", bad == 0);
    }

    private static double Effective(FakeNode g) { return g.OverrideTransparency ?? g.OriginalTransparency; }

    private static IEnumerable<FakeNode> Below(FakeNode n)
    {
        yield return n;
        foreach (var k in n.Kids) foreach (var d in Below(k)) yield return d;
    }

    private static void Check(string what, bool ok)
    {
        if (!ok) _failures++;
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what);
    }
}

// Usage: WalkBench <category fixture.tsv[.gz]> [--whole] [--weak-hash] [--extra-types N] [--cancel-after SECONDS] [--tree Standard|Compact]
// --no-guids: clear every element's instance GUID first (models without GUIDs).
// --ifc-walk <out.ifc> [...]: Export to IFC walk on fake COM geometry (options in IfcWalkTest.cs).
// --transparency: apply / restore script for TransparencyEngine (checks every geometry item against its original value).
// --pictures [folder]: Type Catalogue pictures and element boxes (PictureTest.cs).
// --demo <folder>: an invented office building, exported to Excel, IFC and DXF by the plugin code (DemoModel.cs).
// --sources <folder>: models that do not come from Revit, "Select All", wrappers, hidden items, lines (SourceTest.cs).
// --collect: ElementCollector (whole model / below the selection) and the category reader on the elements it finds.
// --tree: run SelectionTreeReader.Read for the Selection Tree export view instead (digest of name, level, parent per node).
// Builds a Navisworks-like tree from the fixture (file > Category > Family > Type > element > one geometry child),
// selects every element node (what clicking Element > Category in the Selection Tree's Properties tab does) plus,
// with --extra-types, N Type nodes above them, and runs the plugin's SelectionTreeReader.ReadProperties on it.
// Prints time, API calls, items read, roots, nested selections skipped, progress timing and a digest of the result.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class Program
{
    private static int Main(string[] args)
    {
        bool whole = args.Contains("--whole");
        Fake.WeakHash = args.Contains("--weak-hash");
        int extraTypes = Opt(args, "--extra-types", 0);
        double cancelAfter = Opt(args, "--cancel-after", 0);

        int demo = Array.IndexOf(args, "--demo");
        if (demo >= 0) return DemoModel.Run(args[demo + 1]);
        var doc = new Document();
        var elements = new List<FakeNode>();
        var types = new List<FakeNode>();
        Build(args[0], doc, elements, types);
        if (args.Contains("--no-guids")) foreach (var e in elements) e.Guid = Guid.Empty;     // DWG / IFC-like: no instance GUIDs at all
        if (args.Contains("--transparency")) return TransparencyTest.Run(doc, elements, types);
        int pic = Array.IndexOf(args, "--pictures");
        if (pic >= 0) return PictureTest.Run(doc, elements, pic + 1 < args.Length ? args[pic + 1] : null);
        if (args.Contains("--sources")) return SourceTest.Run(doc, elements, args[Array.IndexOf(args, "--sources") + 1]);
        if (args.Contains("--collect")) return CollectTest.Run(doc, elements, types);
        int ifcWalk = Array.IndexOf(args, "--ifc-walk");
        if (ifcWalk >= 0) return IfcWalkTest.Run(args, doc, elements, args[ifcWalk + 1]);
        var sel = new ModelItemCollection();
        foreach (var e in elements) sel.Add(new ModelItem(e));
        for (int i = 0; i < extraTypes && i < types.Count; i++) sel.Add(new ModelItem(types[(int)((long)i * types.Count / extraTypes)]));

        var index = new PropertyBrowserIndex();
        var kept = new List<ModelItem>();
        var watch = Stopwatch.StartNew();
        double firstProgress = -1, lastPrepProgress = -1, firstWalkProgress = -1;
        int prepCalls = 0;
        Fake.Calls = 0;
        Action<string, double> progress = (text, frac) =>
        {
            double t = watch.Elapsed.TotalSeconds;
            if (firstProgress < 0) firstProgress = t;
            if (text.StartsWith("Checking")) { prepCalls++; lastPrepProgress = frac; }
            else if (firstWalkProgress < 0) firstWalkProgress = t;
        };
        Func<bool> canceled = () => cancelAfter > 0 && watch.Elapsed.TotalSeconds >= cancelAfter;
        string outcome = "completed";
        TreeExportInput read = null;
        int treeArg = Array.IndexOf(args, "--tree");
        if (treeArg >= 0)
        {
            var view = (SelectionTreeView)Enum.Parse(typeof(SelectionTreeView), args[treeArg + 1], true);
            PropertyTreeIndex unused;
            var tr = SelectionTreeReader.Read(doc, sel, !whole, view, CompactTreeLevel.Objects, progress, canceled, out unused);
            var sb = new StringBuilder();
            foreach (var nd in tr.Nodes) sb.Append(nd.Name).Append('|').Append(nd.Level).Append('|').Append(nd.ParentIndex).Append('|').Append(nd.SourceFile).Append('\n');
            string dg;
            using (var sha = SHA256.Create()) dg = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "").Substring(0, 16);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "tree {0} scope={1} hash={2}: {3:N0} nodes in {4:0.00} s, API calls {5:N0}, nested skipped {6}, digest {7}",
                view, whole ? "whole" : "selected", Fake.WeakHash ? "weak" : "good", tr.Nodes.Count, watch.Elapsed.TotalSeconds, Fake.Calls, tr.NestedSelectionsSkipped, dg));
            return 0;
        }
        try { read = SelectionTreeReader.ReadProperties(doc, sel, !whole, index, kept.Add, progress, canceled); }
        catch (ExportCanceledException) { outcome = "canceled"; }
        watch.Stop();

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "scope={0} hash={1} selected={2:N0} | {3} in {4:0.00} s | API calls {5:N0} | items read {6:N0} | kept {7:N0} | nested skipped {8} | " +
            "first progress at {9:0.000} s, selection-check updates {10}, walk starts at {11:0.000} s",
            whole ? "whole" : "selected", Fake.WeakHash ? "weak" : "good", sel.Count, outcome, watch.Elapsed.TotalSeconds, Fake.Calls,
            index.Items, kept.Count, read == null ? -1 : read.NestedSelectionsSkipped, firstProgress, prepCalls, firstWalkProgress));
        if (outcome == "completed") Console.WriteLine("digest " + Digest(index) + " tabs=" + index.Tabs().Count + " properties=" + index.PropertyCount);
        return 0;
    }

    private static int Opt(string[] a, string name, int dflt) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? int.Parse(a[i + 1], CultureInfo.InvariantCulture) : dflt; }

    /// <summary>Every (tab, property, value, item count) in order - equal digests = equal browser contents.</summary>
    private static string Digest(PropertyBrowserIndex ix)
    {
        var sb = new StringBuilder();
        foreach (var t in ix.Tabs())
        {
            sb.Append("T|").Append(t).Append('|').Append(ix.TabItemCount(t)).Append('\n');
            foreach (var k in ix.Properties(t))
                foreach (var v in ix.Values(k)) sb.Append(k.Name).Append('|').Append(v.Key).Append('|').Append(v.Value).Append('\n');
        }
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "").Substring(0, 16);
    }

    private static void Build(string path, Document doc, List<FakeNode> elements, List<FakeNode> types)
    {
        int id = 0;
        var root = new FakeNode { Id = id++, Name = "Fixture.nwc", ClassName = "File", Guid = Guid.Empty };
        var model = new Model { Root = root, File = "Fixture.nwc" };
        root.Model = model;
        root.Tabs.Add(Tab("Item", "Name", root.Name, "Type", "File"));
        doc.Models.List.Add(model);
        var groups = new Dictionary<string, FakeNode>(StringComparer.Ordinal);
        Func<FakeNode, string, string, FakeNode> group = (parent, name, cls) =>
        {
            string key = parent.Id + "|" + name;
            FakeNode g;
            if (!groups.TryGetValue(key, out g))
            {
                g = new FakeNode { Id = id++, Parent = parent, Name = name, ClassName = cls };
                g.Tabs.Add(Tab("Item", "Name", name, "Type", cls));
                parent.Kids.Add(g);
                groups[key] = g;
                if (cls == "Type") types.Add(g);
            }
            return g;
        };
        FakeNode cur = null;
        List<KeyValuePair<string, string>> props = null;
        int n = 0;
        Action finish = () =>
        {
            if (cur == null) return;
            Func<string, string> el = name => { var t = cur.Tabs.FirstOrDefault(x => x.Key == "Element"); var p = t.Value == null ? null : (KeyValuePair<string, string>?)t.Value.FirstOrDefault(x => x.Key == name); return p.HasValue && p.Value.Key != null && p.Value.Value.Length > 0 ? p.Value.Value : "(none)"; };
            FakeNode type = group(group(group(root, el("Category"), "Category"), el("Family"), "Family"), el("Type"), "Type");
            cur.Parent = type;
            cur.Name = el("Family");
            type.Kids.Add(cur);
            elements.Add(cur);
            var geo = new FakeNode { Id = id++, Parent = cur, Name = "Solid", ClassName = "Geometry" };
            geo.Tabs.Add(Tab("Item", "Name", "Solid", "Type", "Geometry"));
            cur.Kids.Add(geo);
        };
        foreach (var raw in ReadLines(path))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            switch (f[0])
            {
                case "E":
                    finish();
                    cur = new FakeNode { Id = id++, ClassName = "Element", Guid = new Guid(n++, 0, 0, new byte[8]) };
                    props = null;
                    break;
                case "S":
                    props = new List<KeyValuePair<string, string>>();
                    cur.Tabs.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(f[1], props));
                    break;
                case "P": props.Add(new KeyValuePair<string, string>(f[1], f[2])); break;
            }
        }
        finish();
    }

    private static KeyValuePair<string, List<KeyValuePair<string, string>>> Tab(string tab, params string[] kv)
    {
        var l = new List<KeyValuePair<string, string>>();
        for (int i = 0; i + 1 < kv.Length; i += 2) l.Add(new KeyValuePair<string, string>(kv[i], kv[i + 1]));
        return new KeyValuePair<string, List<KeyValuePair<string, string>>>(tab, l);
    }

    private static IEnumerable<string> ReadLines(string path)
    {
        using (var fs = File.OpenRead(path))
        using (Stream s = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? (Stream)new GZipStream(fs, CompressionMode.Decompress) : fs)
        using (var r = new StreamReader(s, Encoding.UTF8))
        {
            string line;
            while ((line = r.ReadLine()) != null) yield return line;
        }
    }
}

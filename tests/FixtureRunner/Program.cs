// Usage: FixtureRunner <fixture.tsv[.gz]> <output.xlsx> [--element-only] [--fast] [--one-sheet] [--select "Tab|Name;Tab|Name"]
//          [--catalogue] [--counts] [--quality] [--position]   the extra sheets (pictures of made-up shapes, see SampleShapes.cs)
//        FixtureRunner --shapes <folder>   renders the sample shapes as PNG files
// Fixture lines (tab-separated, \t and \n inside values escaped as \\t and \\n):
//   M  <projectName>  <sourceFile>  <selectionSize>
//   E  <sourceRow>  <unitSource>
//   S  <tabName>
//   P  <propName>  <text>  <kind 0-4>  <rawSi or empty>
//   F  <failed-read line>
using System;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AvaTools.CategoryParameterExport.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--tree")
        {
            int c = Array.IndexOf(args, "--compact");
            return RunTree(args[1], args[2], Array.IndexOf(args, "--branches") >= 0, c > 0 && c + 1 < args.Length ? args[c + 1] : null);
        }
        if (args.Length >= 3 && args[0] == "--link")
        {
            // DataTools link table from a category fixture (all tabs loaded; the builder reads Item > GUID and the BOQ properties).
            var sw0 = Stopwatch.StartNew();
            var inp = LoadCategoryFixture(args[1]);
            var r = new LinkTableBuilder(new ExportOptions(), (m, p) => { }, () => false).Build(inp, args[2]);
            Console.WriteLine("Wrote " + r.Path + ": elements=" + r.ElementsRead + " rows=" + r.RowsWritten + " noKey=" + r.WithoutKey +
                              " dupKeys=" + r.DuplicateKeys + " boqLines=" + r.BoqRows + " elapsed=" + sw0.Elapsed);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--props")
        {
            int c = Array.IndexOf(args, "--select");
            return RunProps(args[1], args[2], c > 0 && c + 1 < args.Length ? args[c + 1] : null);
        }
        if (args.Length >= 1 && args[0] == "--simplify")
        {
            // MeshSimplifier on analytic shapes: triangles after, worst distance of a vertex from the true surface, box change.
            Func<int, int, double, List<double>> sphere = (nu, nv, rad) =>
            {
                var t = new List<double>();
                Func<int, int, double[]> P = (a, b) => { double th = Math.PI * a / nu, ph = 2 * Math.PI * b / nv; return new[] { rad * Math.Sin(th) * Math.Cos(ph), rad * Math.Sin(th) * Math.Sin(ph), rad * Math.Cos(th) }; };
                for (int a = 0; a < nu; a++) for (int b = 0; b < nv; b++)
                { var p00 = P(a, b); var p10 = P(a + 1, b); var p11 = P(a + 1, b + 1); var p01 = P(a, b + 1); t.AddRange(p00); t.AddRange(p10); t.AddRange(p11); t.AddRange(p00); t.AddRange(p11); t.AddRange(p01); }
                return t;
            };
            Func<int, int, double, double, List<double>> pipe = (seg, rings, rad, len) =>
            {
                var t = new List<double>();
                Func<int, int, double[]> P = (k, j) => new[] { len * j / rings, rad * Math.Cos(2 * Math.PI * k / seg), rad * Math.Sin(2 * Math.PI * k / seg) };
                for (int j = 0; j < rings; j++) for (int k = 0; k < seg; k++)
                { var a = P(k, j); var b = P(k + 1, j); var c = P(k + 1, j + 1); var d = P(k, j + 1); t.AddRange(a); t.AddRange(b); t.AddRange(c); t.AddRange(a); t.AddRange(c); t.AddRange(d); }
                return t;
            };
            var cases = new[]
            {
                Tuple.Create("sphere r=0.5 m", sphere(400, 400, 0.5), 20000, 0),
                Tuple.Create("pipe r=50 mm, 6 m", pipe(64, 200, 0.05, 6.0), 5000, 1),
                Tuple.Create("small dense part r=10 mm", sphere(200, 200, 0.01), 1000, 0),
            };
            foreach (var c in cases)
            {
                var sw0 = Stopwatch.StartNew();
                var res = MeshSimplifier.Simplify(c.Item2, c.Item3);
                double worst = 0;
                for (int k = 0; k + 2 < res.Triangles.Count; k += 3)
                {
                    double x = res.Triangles[k], y = res.Triangles[k + 1], z = res.Triangles[k + 2];
                    double err = c.Item4 == 0 ? Math.Abs(Math.Sqrt(x * x + y * y + z * z) - (c.Item1.Contains("10 mm") ? 0.01 : 0.5))
                                              : Math.Abs(Math.Sqrt(y * y + z * z) - 0.05);
                    worst = Math.Max(worst, err);
                }
                var b0 = MeshSimplifier.Bounds(c.Item2); var b1 = MeshSimplifier.Bounds(res.Triangles);
                double boxDiff = 0; for (int k = 0; k < 6; k++) boxDiff = Math.Max(boxDiff, Math.Abs(b0[k] - b1[k]));
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1:N0} -> {2:N0} triangles (limit {3:N0}), {4}, worst vertex off the true surface {5:0.0} mm, box change {6:0.0} mm, {7:0.00} s",
                    c.Item1, c.Item2.Count / 9, res.Triangles.Count / 9, c.Item3, res.AsBox ? "BOUNDING BOX" : "grid " + (res.Grid * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm",
                    worst * 1000, boxDiff * 1000, sw0.Elapsed.TotalSeconds));
            }
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--real-format")
        {
            // fast STEP REAL formatter vs the reference one, on 20 million values incl. site-scale, negative and boundary values
            var rnd = new Random(7);
            var specials = new[] { 0.0, -0.0, 0.00004, -0.00004, 0.00005, -0.00005, 0.00015, 1.0, -1.0, 0.5, 650000.12345, -4623000.98765, 1e-12, 123.45675, 0.1 + 0.2 };
            long n = 0, bad = 0;
            var sw1 = Stopwatch.StartNew();
            for (int i = 0; i < 20000000; i++)
            {
                double v = i < specials.Length ? specials[i] : (rnd.NextDouble() - 0.5) * Math.Pow(10, rnd.Next(-5, 8));
                string fast = IfcWriter.RealText(v), refText = IfcWriter.RealTextReference(v);
                n++;
                if (fast != refText) { if (bad < 5) Console.WriteLine("differs: " + v.ToString("R", CultureInfo.InvariantCulture) + " fast " + fast + " ref " + refText); bad++; }
            }
            Console.WriteLine("real format: " + n.ToString("N0") + " values, " + bad + " different, " + sw1.Elapsed);
            return bad == 0 ? 0 : 1;
        }
        if (args.Length >= 3 && args[0] == "--ifc")
        {
            int mi = Array.IndexOf(args, "--map");
            int rc = RunIfc(args[1], args[2], Array.IndexOf(args, "--no-origin") < 0, mi > 0 && mi + 1 < args.Length ? args[mi + 1] : null,
                            Array.IndexOf(args, "--1mm") > 0 ? 1e-3 : 1e-4, Array.IndexOf(args, "--ifc43") > 0 ? IfcSchema.Ifc4x3 : IfcSchema.Ifc4,
                            Array.IndexOf(args, "--epsg") > 0 ? int.Parse(args[Array.IndexOf(args, "--epsg") + 1], CultureInfo.InvariantCulture) : 0);
            if (Array.IndexOf(args, "--zip") > 0) { IfcZip.Write(args[2], Path.ChangeExtension(args[2], ".ifczip")); Console.WriteLine("zip: " + new FileInfo(Path.ChangeExtension(args[2], ".ifczip")).Length.ToString("N0") + " bytes"); }
            return rc;
        }
        if (args.Length >= 3 && args[0] == "--dwg-convert")
        {
            // DwgConverter against stand-in converters (tests/FixtureRunner/fake-converters): Find order, arguments, script,
            // output pick-up, timeout and cancel. Args: <dxf> <dwg> <AutoCad|Oda> [timeout s] [cancel after s]
            var found = DwgConverter.Find(null);
            foreach (var f in found) Console.WriteLine("found: " + f.Kind + " | " + f.Label + " | " + f.Exe);
            var kind = (DwgConverterKind)Enum.Parse(typeof(DwgConverterKind), args[3], true);
            var conv = found.First(f => f.Kind == kind);
            double timeoutS = args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : 60, cancelS = args.Length > 5 ? double.Parse(args[5], CultureInfo.InvariantCulture) : 0;
            var clock = Stopwatch.StartNew();
            try
            {
                var res = DwgConverter.Convert(conv, args[1], args[2], DwgConverter.Versions[0], () => cancelS > 0 && clock.Elapsed.TotalSeconds >= cancelS, TimeSpan.FromSeconds(timeoutS));
                Console.WriteLine("ok=" + res.Ok + " | " + res.Message + " | " + res.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s | output: " + res.Output.Replace("\n", " / ").Trim());
                Console.WriteLine("dwg exists=" + File.Exists(args[2]) + (File.Exists(args[2]) ? " content=" + File.ReadAllText(args[2]).Trim() : ""));
                return res.Ok ? 0 : 3;
            }
            catch (ExportCanceledException) { Console.WriteLine("canceled after " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s; dwg exists=" + File.Exists(args[2])); return 4; }
        }
        if (args.Length >= 3 && args[0] == "--dxf")
        {
            int li = Array.IndexOf(args, "--layers"), mm = Array.IndexOf(args, "--max-mesh");
            return RunDxf(args[1], args[2], Array.IndexOf(args, "--no-origin") < 0, Array.IndexOf(args, "--metres") > 0, Array.IndexOf(args, "--01mm") > 0 ? 1e-4 : 1e-3,
                          li > 0 ? (DxfLayerScheme)Enum.Parse(typeof(DxfLayerScheme), args[li + 1], true) : DxfLayerScheme.Category,
                          mm > 0 ? int.Parse(args[mm + 1], CultureInfo.InvariantCulture) : 32767, Array.IndexOf(args, "--all-tabs") > 0, Array.IndexOf(args, "--no-sphere") < 0,
                          Array.IndexOf(args, "--polyface") > 0, Array.IndexOf(args, "--no-blocks") < 0);
        }
        if (args.Length >= 3 && args[0] == "--browser")
        {
            int c = Array.IndexOf(args, "--find");
            return RunBrowser(args[1], args[2], c > 0 && c + 1 < args.Length ? args[c + 1] : null);
        }
        if (args.Length >= 2 && args[0] == "--shapes") return SampleShapes.Render(args[1]);
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: FixtureRunner <fixture.tsv> <output.xlsx>");
            return 2;
        }
        var sw = Stopwatch.StartNew();
        var input = new ExportInput { PluginVersion = "fixture", DisplayUnitsNote = "fixture (Meters, 3 decimals)", DocumentUnits = "Feet" };
        ElementRecord cur = null;
        PropertySet set = null;
        foreach (var raw in ReadLines(args[0]))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            for (int i = 0; i < f.Length; i++) f[i] = f[i].Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
            switch (f[0])
            {
                case "M":
                    input.ProjectName = f[1];
                    input.SourceFile = f[2];
                    input.SelectionSize = int.Parse(f[3], CultureInfo.InvariantCulture);
                    break;
                case "E":
                    cur = new ElementRecord(int.Parse(f[1], CultureInfo.InvariantCulture)) { UnitSource = f.Length > 2 ? f[2] : "" };
                    input.Elements.Add(cur);
                    set = null;
                    break;
                case "S":
                    set = new PropertySet(f[1]);
                    cur.Sets.Add(set);
                    break;
                case "P":
                    double? si = null;
                    if (f.Length > 4 && f[4].Length > 0) si = double.Parse(f[4], CultureInfo.InvariantCulture);
                    set.Props.Add(new PropValue(f[1], f[2], (QuantityKind)int.Parse(f[3], CultureInfo.InvariantCulture), si));
                    break;
                case "F":
                    input.FailedReads.Add(f[1]);
                    break;
            }
        }
        if (Array.IndexOf(args, "--fast") >= 0) input.FastMode = true; // parallel sheet preparation + timing table
        if (Array.IndexOf(args, "--one-sheet") >= 0) input.Layout = ExportLayout.SingleSheet;   // every element on one sheet + grouped BOQ
        if (Array.IndexOf(args, "--element-only") >= 0)
        {
            // Emulate the reader's Element-tab-only scope: other tabs keep only the rule/BOQ
            // lookup properties and are marked not-exported.
            input.Scope = ParameterScope.ElementTabOnly;
            foreach (var e in input.Elements)
            {
                foreach (var st in e.Sets)
                {
                    if (string.Equals(st.TabName.Trim(), "Element", StringComparison.OrdinalIgnoreCase)) continue;
                    st.Exported = false;
                    st.Props.RemoveAll(p => !BoqBuilder.RuleLookupNames.Contains(p.Name.Trim()));
                }
                e.Sets.RemoveAll(st => !st.Exported && st.Props.Count == 0);
            }
        }
        int selArg = Array.IndexOf(args, "--select");
        if (selArg >= 0 && selArg + 1 < args.Length)
        {
            // Emulate the reader's Selected-parameters scope. Argument: "Tab|Name;Tab|Name;..."
            var sel = new HashSet<ParameterKey>();
            var ordered = new List<ParameterKey>();
            foreach (var part in args[selArg + 1].Split(';'))
            {
                int bar = part.IndexOf('|');
                if (bar < 0) continue;
                var k = new ParameterKey(part.Substring(0, bar), part.Substring(bar + 1));
                if (sel.Add(k)) ordered.Add(k);
            }
            input.Scope = ParameterScope.SelectedParameters;
            input.SelectedParameters = ordered;
            foreach (var e in input.Elements)
            {
                var newSets = new List<PropertySet>();
                foreach (var st in e.Sets)
                {
                    var keep = new PropertySet(st.TabName);
                    var hidden = new PropertySet(st.TabName) { Exported = false };
                    foreach (var p in st.Props)
                    {
                        if (sel.Contains(new ParameterKey(st.TabName, p.Name))) keep.Props.Add(p);
                        else if (BoqBuilder.RuleLookupNames.Contains(p.Name.Trim())) hidden.Props.Add(p);
                    }
                    if (keep.Props.Count > 0) newSets.Add(keep);
                    if (hidden.Props.Count > 0) newSets.Add(hidden);
                }
                e.Sets.Clear();
                e.Sets.AddRange(newSets);
            }
        }
        SampleShapes.Extras(args, input);
        Console.WriteLine("Loaded " + input.Elements.Count + " elements in " + sw.Elapsed);
        var result = new WorkbookBuilder(new ExportOptions(), (m, p) => { }, () => false).Build(input, args[1]);
        foreach (var t in input.Timings) Console.WriteLine("  timing " + t.Key + " = " + t.Value.ToString("0.00") + " s");
        Console.WriteLine("Wrote " + result.Path + ": categories=" + result.Categories + " rows=" + result.RowsWritten +
                          " boq=" + result.BoqRows + " unitCompared=" + result.UnitChecksCompared +
                          " unitMismatch=" + result.UnitCheckMismatches + " elapsed=" + sw.Elapsed);
        return 0;
    }

    /// <summary>
    /// Selection Tree fixture (Standard tree in preorder, as the reader walks it):
    ///   M  <projectName>  <sourceFile>
    ///   T  <level>  <name>  <itemType>  <kind>  <hidden>  <required>  <hasGeometry>  <sourceFile>  <guid>
    /// Every node goes through the plugin's own TreeProjector (Standard keeps all; --compact Models|Layers|Objects applies
    /// the Compact rules and skips the subtrees the reader would not walk). --branches: reported levels start at 3.
    /// </summary>
    private static int RunTree(string fixture, string output, bool branches, string compact)
    {
        var sw = Stopwatch.StartNew();
        var view = compact == null ? SelectionTreeView.Standard : SelectionTreeView.Compact;
        var level = compact == null ? CompactTreeLevel.Objects : (CompactTreeLevel)Enum.Parse(typeof(CompactTreeLevel), compact, true);
        var input = new TreeExportInput { PluginVersion = "fixture", View = view, CompactLevel = level, SelectedBranches = branches };
        var projector = new TreeProjector(view, level, input.Nodes);
        var openIds = new List<int>();   // offer id of the open Standard node at each depth
        int skipBelow = int.MaxValue;    // depth of a node whose subtree the reader would not walk
        foreach (var raw in ReadLines(fixture))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            if (f[0] == "M") { input.ProjectName = f[1]; input.SourceFile = f[2]; continue; }
            if (f[0] != "T") continue;
            int depth = int.Parse(f[1], CultureInfo.InvariantCulture);
            if (depth > skipBelow) continue;
            skipBelow = int.MaxValue;
            while (openIds.Count >= depth) openIds.RemoveAt(openIds.Count - 1);
            int parentId = openIds.Count > 0 ? openIds[openIds.Count - 1] : -1;
            var n = new SelectionTreeNode
            {
                Name = f[2], ItemType = f[3], Kind = f[4], Hidden = f[5], Required = f[6],
                HasGeometry = f[7], SourceFile = f[8], InstanceGuid = f.Length > 9 ? f[9] : ""
            };
            openIds.Add(projector.Offer(n, parentId, branches ? 3 : 1));
            if (!projector.Descends(n.Kind)) skipBelow = depth;
        }
        if (branches) input.SelectionSize = input.Nodes.Count(x => x.ParentIndex < 0);
        input.FlagNote = "fixture";
        return Write(input, output, sw);
    }

    /// <summary>
    /// Properties view from a category fixture (E/S/P lines): every element is one item, every P line one
    /// (tab, property, value). --select "Tab|Name;..." chooses the pairs (default: all).
    /// </summary>
    private static int RunProps(string fixture, string output, string select)
    {
        var sw = Stopwatch.StartNew();
        var input = new TreeExportInput { PluginVersion = "fixture", View = SelectionTreeView.Properties };
        var index = new PropertyTreeIndex();
        string tab = null;
        bool open = false;
        foreach (var raw in ReadLines(fixture))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            for (int i = 0; i < f.Length; i++) f[i] = f[i].Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
            switch (f[0])
            {
                case "M": input.ProjectName = f[1]; input.SourceFile = f[2]; break;
                case "E": if (open) index.EndItem(); index.BeginItem(); open = true; break;
                case "S": tab = f[1]; break;
                case "P": index.Add(tab, f[1], f[2]); break;
            }
        }
        if (open) index.EndItem();
        var found = index.Parameters();
        var chosen = new List<ParameterKey>();
        if (select == null) chosen.AddRange(found.Select(p => p.Key));
        else
            foreach (var part in select.Split(';'))
            {
                int bar = part.IndexOf('|');
                if (bar > 0) chosen.Add(new ParameterKey(part.Substring(0, bar), part.Substring(bar + 1)));
            }
        input.ItemsRead = index.Items;
        input.ParametersFound = found.Count;
        input.ChosenParameters = chosen;
        input.Nodes.AddRange(index.BuildNodes(chosen));
        input.FlagNote = "fixture";
        return Write(input, output, sw);
    }

    /// <summary>
    /// AVA Properties Browser index from a category fixture (every element = one item, id = element order) dumped as TSV:
    ///   I  items  itemsWithProperties  propertyCount
    ///   T  tab  itemCount  itemIds        (tabs in the panel's A-Z order)
    ///   P  tab  property  itemCount  valueCount  itemIds
    ///   V  tab  property  value  itemCount  itemIds
    ///   F  tab  property  value  itemCount     (--find TEXT: the filter hits, max 2000, then "FT truncated")
    /// itemIds are comma-separated, so an independent recount can compare the exact item sets.
    /// </summary>
    private static int RunBrowser(string fixture, string output, string find)
    {
        var sw = Stopwatch.StartNew();
        var index = new PropertyBrowserIndex();
        string tab = null;
        bool open = false;
        foreach (var raw in ReadLines(fixture))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            for (int i = 0; i < f.Length; i++) f[i] = f[i].Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
            switch (f[0])
            {
                case "E": if (open) index.EndItem(); index.BeginItem(); open = true; break;
                case "S": tab = f[1]; break;
                case "P": index.Add(tab, f[1], f[2]); break;
            }
        }
        if (open) index.EndItem();
        double built = sw.Elapsed.TotalSeconds;
        Func<string, string> esc = x => x.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n");
        Func<IList<int>, string> ids = l => string.Join(",", l.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        using (var w = new StreamWriter(output, false, new UTF8Encoding(false)))
        {
            w.WriteLine("I\t" + index.Items + "\t" + index.ItemsWithProperties + "\t" + index.PropertyCount);
            foreach (var t in index.Tabs())
            {
                w.WriteLine("T\t" + esc(t) + "\t" + index.TabItemCount(t) + "\t" + ids(index.ItemsOfTab(t)));
                foreach (var k in index.Properties(t))
                {
                    w.WriteLine("P\t" + esc(t) + "\t" + esc(k.Name) + "\t" + index.PropertyItemCount(k) + "\t" + index.ValueCount(k) + "\t" + ids(index.ItemsOfProperty(k)));
                    foreach (var v in index.Values(k))
                        w.WriteLine("V\t" + esc(t) + "\t" + esc(k.Name) + "\t" + esc(v.Key) + "\t" + v.Value + "\t" + ids(index.ItemsOfValue(k, v.Key)));
                }
            }
            if (find != null)
            {
                bool truncated;
                foreach (var h in index.Find(find, 2000, out truncated))
                    w.WriteLine("F\t" + esc(h.Item1.Tab) + "\t" + esc(h.Item1.Name) + "\t" + esc(h.Item2) + "\t" + h.Item3);
                if (truncated) w.WriteLine("FT\ttruncated");
            }
        }
        Console.WriteLine("Wrote " + output + ": items=" + index.Items + " withProps=" + index.ItemsWithProperties + " properties=" + index.PropertyCount +
                          " index built in " + built.ToString("0.00", CultureInfo.InvariantCulture) + " s, total " + sw.Elapsed);
        return 0;
    }

    /// <summary>
    /// IFC export from a category fixture through the plugin's own IfcWriter / IfcClassMap / MeshTransform: every element
    /// becomes a box (2.0 x 1.5 x (1 + i mod 5) m, every 9th turned 30 degrees) at site-scale coordinates, carried through a
    /// 16-number local-to-world matrix in the TranslationLast layout - the layout check must pick it. Writes
    /// &lt;output&gt;.expected.tsv (one line per element: GUID, name, category, class, storey, world box, sets, properties)
    /// for an independent reader to compare with the IFC.
    /// </summary>
    private static int RunIfc(string fixture, string output, bool localOrigin, string mapFile, double tolerance, IfcSchema schema, int epsg)
    {
        var sw = Stopwatch.StartNew();
        var input = LoadCategoryFixture(fixture);
        var map = mapFile == null ? new IfcClassMap() : IfcClassMap.Load(mapFile);
        foreach (var warn in map.Warnings) Console.WriteLine("map: " + warn);
        var opts = new IfcExportOptions { ProjectName = input.ProjectName ?? "Fixture", SourceFile = input.SourceFile ?? "fixture", PluginVersion = "fixture", Tolerance = tolerance, Schema = schema, Epsg = epsg };
        if (localOrigin) opts.Origin = new double[] { 650000, 4623000, 400 };
        int layoutVotes = 0, layoutTotal = 0, boxMismatch = 0, oldCheckFails = 0, wrongLayoutPasses = 0, unassignedCount = 0;
        // ground truth: without any level in the whole export, every element is "Unassigned" (no height to derive from)
        bool anyLevel = input.Elements.Any(el => IfcClassMap.StoreyOf(el.Sets.Select(st => new KeyValuePair<string, List<KeyValuePair<string, string>>>(
            st.TabName, st.Props.Select(p => new KeyValuePair<string, string>(p.Name, p.Text)).ToList()))).Length > 0);
        using (var expected = new StreamWriter(output + ".expected.tsv", false, new UTF8Encoding(false)))
        using (var w = new IfcWriter(output, opts, map))
        {
            expected.WriteLine("origin\t" + string.Join("\t", opts.Origin.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
            for (int i = 0; i < input.Elements.Count; i++)
            {
                var el = input.Elements[i];
                var e = new IfcElementInput { StableKey = "fixture/" + i };
                foreach (var set in el.Sets)
                    e.PropertySets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(set.TabName,
                        set.Props.Select(p => new KeyValuePair<string, string>(p.Name, p.Text)).ToList()));
                Func<string, string, string> prop = (tab, name) =>
                {
                    var st = el.Sets.FirstOrDefault(x => x.TabName == tab);
                    var pv = st == null ? null : st.Props.FirstOrDefault(x => x.Name == name);
                    return pv == null ? "" : pv.Text;
                };
                e.Name = prop("Item", "Name");
                e.Category = prop("Element", "Category");
                Guid g;
                if (Guid.TryParse(prop("Item", "GUID"), out g)) e.SourceGuid = g;
                e.Storey = IfcClassMap.StoreyOf(e.PropertySets);
                e.Colour = new[] { (i % 7) / 6.0, (i % 5) / 4.0, (i % 3) / 2.0 };
                e.Transparency = i % 11 == 0 ? 0.5 : 0.0;

                // Ground truth for storeys, heights from the REAL Revit elevations in the fixture (model Z = 470 + elevation):
                //  - elements with a level stand on it (+0..2.4 m) - except 20 % of the 1F ones, hung 6 m below 1F (MEP that
                //    references the level above), which pull "height from elements" down;
                //  - the second "RF" level (10.5 m, another model) stays where its elevation says;
                //  - elements without a level: at GF / 1F / RF height, every 5th at GF + 7 m (below 1F - a rule using only
                //    "height from elements" would put it on 1F), every 997th below every level.
                var lv = IfcClassMap.LevelOf(e.PropertySets);
                e.LevelElevation = lv.Elevation;
                e.LevelGuid = lv.IfcGuid;
                string[] order = { "GF", "1F", "RF" };
                double[] real = { 0.0, 10.4, 22.45 };
                string truthStorey, truthSource;
                double baseZ;
                if (!anyLevel) { truthStorey = "Unassigned"; truthSource = "No level in the export"; baseZ = 470.0; }
                else if (e.Storey.Length > 0)
                {
                    truthStorey = e.Storey; truthSource = "Level property";
                    baseZ = 470.0 + (lv.Elevation ?? 0.0);
                    if (e.Storey == "1F" && i % 5 == 1) baseZ -= 6.0;
                }
                else
                {
                    int u = unassignedCount++;
                    if (u % 997 == 0) { truthStorey = "FGL"; truthSource = "Below the lowest level (lowest level used)"; baseZ = 455.0; }
                    else if (u % 5 == 0) { truthStorey = "GF"; truthSource = "Elevation (derived)"; baseZ = 477.0; }
                    else { int k = i % 3; truthStorey = order[k]; truthSource = "Elevation (derived)"; baseZ = 470.0 + real[k]; }
                }
                double tz = baseZ + (truthSource == "Level property" ? (i % 5) * 0.6 : (i % 5) * 0.4);
                // local mesh: a box, or every 9th element an octagonal prism turned 30 degrees
                bool turned = i % 9 == 0;
                double ang = turned ? Math.PI / 6 : 0, c = Math.Cos(ang), s = Math.Sin(ang);
                double tx = 650000 + (i % 250) * 4.0, ty = 4623000 + (i / 250) * 4.0;
                var m = new double[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, tx, ty, tz, 1 };   // TranslationLast layout
                var local = turned ? OctagonTriangles(1.2, 1 + i % 5) : BoxTriangles(2.0, 1.5, 1 + i % 5);
                double[] truth = MeshTransform.Box(local, m, MeshTransform.Layout.TranslationLast);
                double[] navis = NavisStyleBox(local, m);                                  // box of the turned local box
                var a = MeshTransform.Box(local, m, MeshTransform.Layout.TranslationLast);
                var b = MeshTransform.Box(local, m, MeshTransform.Layout.TranslationColumn);
                bool insideA = MeshTransform.Inside(a, navis, 1.0), insideB = MeshTransform.Inside(b, navis, 1.0);
                layoutTotal++;
                if (insideA && !insideB) layoutVotes++;
                if (!MeshTransform.Matches(a, navis, 1.0)) oldCheckFails++;
                if (!insideA) boxMismatch++;
                if (insideB) wrongLayoutPasses++;
                for (int k = 0; k < local.Count; k += 3)
                {
                    double x, y, z;
                    MeshTransform.Apply(m, MeshTransform.Layout.TranslationLast, local[k], local[k + 1], local[k + 2], out x, out y, out z);
                    e.Triangles.Add(x); e.Triangles.Add(y); e.Triangles.Add(z);
                }
                if (turned) e.Axes = PlacedMesh.AxesOf(m, MeshTransform.Layout.TranslationLast);
                w.Add(e);
                var cls = map.Resolve(e.Category, ElementModelData.Read(e.PropertySets), e.Name);
                expected.WriteLine(string.Join("\t", new[]
                {
                    e.SourceGuid == Guid.Empty ? "" : e.SourceGuid.ToString("D"), Clean(e.Name), Clean(e.Category), cls.Class, Clean(truthStorey),
                    string.Join(",", truth.Select(v => v.ToString("R", CultureInfo.InvariantCulture))),
                    e.PropertySets.Count(ps => ps.Value.Count > 0).ToString(CultureInfo.InvariantCulture),
                    e.PropertySets.Sum(ps => ps.Value.Count).ToString(CultureInfo.InvariantCulture), truthSource, cls.Predefined
                }));
            }
            var r = w.Finish();
            Console.WriteLine("Wrote " + output + ": elements=" + r.Elements + " triangles=" + r.Triangles + " vertices=" + r.Vertices + " psets=" + r.PropertySets +
                              " properties=" + r.Properties + " storeys=" + r.Storeys + " styles=" + r.Styles + " withoutGuid=" + r.WithoutGuid +
                              " duplicateGuids=" + r.DuplicateGuids + " truncatedLabels=" + r.TruncatedLabels + " degenerate=" + r.DegenerateTriangles + " bytes=" + r.Bytes.ToString("N0", CultureInfo.InvariantCulture) +
                              " | layout check (inside test) picked TranslationLast " + layoutVotes + "/" + layoutTotal + ", right layout outside " + boxMismatch +
                              ", wrong layout inside " + wrongLayoutPasses + ", old equality check would flag " + oldCheckFails + " | " + sw.Elapsed);
            Console.WriteLine("storeys: from Level " + r.StoreyFromProperty + ", derived from elevation " + r.StoreyFromElevation + ", below lowest " + r.StoreyBelowLowest +
                              ", no levels " + r.StoreyNoLevels + " | " + string.Join(", ", r.StoreyElevations.Select(kv => kv.Key + " " + kv.Value.ToString("0.00", CultureInfo.InvariantCulture))) +
                              " | unmapped: " + string.Join(", ", r.UnmappedCategories.Select(kv => kv.Key + " " + kv.Value)));
            Console.WriteLine("stored once: shapes=" + r.Shapes + " (placed again " + r.PlacedCopies + "), triangles=" + r.StoredTriangles + ", psets=" + r.StoredPropertySets + ", properties=" + r.StoredProperties +
                              " | types=" + r.Types + " quantity sets=" + r.QuantitySets + " materials=" + r.Materials + " systems=" + r.Systems + " codes=" + r.ClassificationCodes +
                              " | class from model " + r.ClassFromModel + ", word " + r.ClassFromWord + ", category " + r.ClassFromCategory);
            Console.WriteLine("level offset: " + (r.LevelOffset.HasValue ? r.LevelOffset.Value.ToString("0.000", CultureInfo.InvariantCulture) : "none"));
            foreach (var d in r.StoreyDetails) Console.WriteLine("  storey " + d);
            Console.WriteLine("classes: " + string.Join(", ", r.Classes.Select(kv => kv.Key + "=" + kv.Value)));
        }
        return 0;
    }

    /// <summary>
    /// DXF export from a category fixture through the plugin's DxfWriter and ElementRegister, with the same boxes / turned
    /// octagon prisms as --ifc (world coordinates around 650000, 4623000, 470 m) plus synthetic edge cases: a sphere over
    /// the polyface limit (split), names and categories with non-ASCII and layer-forbidden characters, a 300-character
    /// name; one family type turned nine ways (block inserts). Writes &lt;output&gt;.expected.tsv: GUID, name, category, level,
    /// world box (m), triangles, colour, transparency, mesh kind, property count, type, systems, material, volume (m3).
    /// </summary>
    private static int RunDxf(string fixture, string output, bool localOrigin, bool metres, double tolerance, DxfLayerScheme layers, int maxMesh, bool allTabs, bool withSphere, bool polyface, bool blocks)
    {
        var sw = Stopwatch.StartNew();
        var input = LoadCategoryFixture(fixture);
        var opts = new DxfExportOptions { SourceFile = input.SourceFile ?? "fixture", PluginVersion = "fixture", Tolerance = tolerance, Millimetres = !metres,
                                          Layers = layers, MaxMeshVertices = maxMesh, Objects = polyface ? DxfObjectType.Polyface : DxfObjectType.Mesh, Blocks = blocks };
        if (localOrigin) opts.Origin = new double[] { 650000, 4623000, 400 };
        string xlsx = Path.ChangeExtension(output, null) + "-Elements.xlsx";
        int n = 0;
        using (var expected = new StreamWriter(output + ".expected.tsv", false, new UTF8Encoding(false)))
        using (var register = new ElementRegister(xlsx + ".rows", true))
        using (var w = new DxfWriter(output, opts))
        {
            w.Written = (e, handle, layer, meshes, faces) => register.Add(e, handle, layer, meshes, faces);
            expected.WriteLine("origin\t" + string.Join("\t", opts.Origin.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "\t" + (metres ? "m" : "mm") + "\t" +
                               tolerance.ToString("R", CultureInfo.InvariantCulture) + "\t" + layers + "\t" + maxMesh + "\t" + (polyface ? "polyface" : "mesh") + "\t" + (blocks ? "blocks" : "plain"));
            Action<IfcElementInput, string> add = (e, kind) =>
            {
                double[] box = MeshSimplifier.Bounds(e.Triangles);
                w.Add(e);
                int rgb = e.Colour == null ? -1 : ((int)Math.Round(e.Colour[0] * 255) << 16) | ((int)Math.Round(e.Colour[1] * 255) << 8) | (int)Math.Round(e.Colour[2] * 255);
                expected.WriteLine(string.Join("\t", new[]
                {
                    e.SourceGuid == Guid.Empty ? "" : e.SourceGuid.ToString("D"), Clean(e.Name), Clean(e.Category), Clean(e.Storey),
                    string.Join(",", box.Select(v => v.ToString("R", CultureInfo.InvariantCulture))), (e.Triangles.Count / 9).ToString(CultureInfo.InvariantCulture),
                    rgb.ToString(CultureInfo.InvariantCulture), e.Transparency.ToString("R", CultureInfo.InvariantCulture), kind,
                    e.PropertySets.Sum(ps => ps.Value.Count).ToString(CultureInfo.InvariantCulture),
                    e.Data == null ? "" : Clean(e.Data.TypeName), e.Data == null ? "" : Clean(string.Join(", ", e.Data.Systems.Select(x => x[0]))), e.Data == null ? "" : Clean(e.Data.Material),
                    SignedVolume(e.Triangles).ToString("R", CultureInfo.InvariantCulture)
                }));
                n++;
            };
            for (int i = 0; i < input.Elements.Count; i++)
            {
                var el = input.Elements[i];
                var e = new IfcElementInput();
                foreach (var set in el.Sets)
                    if (allTabs || set.TabName == "Element")
                        e.PropertySets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(set.TabName,
                            set.Props.Select(p => new KeyValuePair<string, string>(p.Name, p.Text)).ToList()));
                Func<string, string, string> prop = (tab, name) =>
                {
                    var st = el.Sets.FirstOrDefault(x => x.TabName == tab);
                    var pv = st == null ? null : st.Props.FirstOrDefault(x => x.Name == name);
                    return pv == null ? "" : pv.Text;
                };
                e.Name = prop("Item", "Name");
                e.Category = prop("Element", "Category");
                Guid g;
                if (Guid.TryParse(prop("Item", "GUID"), out g)) e.SourceGuid = g;
                var allSets = el.Sets.Select(st => new KeyValuePair<string, List<KeyValuePair<string, string>>>(
                    st.TabName, st.Props.Select(p => new KeyValuePair<string, string>(p.Name, p.Text)).ToList())).ToList();
                e.Storey = IfcClassMap.LevelOf(allSets).Name;
                e.Data = ElementModelData.Read(allSets);
                e.Colour = new[] { (i % 7) / 6.0, (i % 5) / 4.0, (i % 3) / 2.0 };
                e.Transparency = i % 11 == 0 ? 0.5 : 0.0;
                bool turned = i % 9 == 0;
                double ang = turned ? Math.PI / 6 : 0, c = Math.Cos(ang), s = Math.Sin(ang);
                double tx = 650000 + (i % 250) * 4.0, ty = 4623000 + (i / 250) * 4.0, tz = 470 + (i % 5) * 0.6;
                var m = new double[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, tx, ty, tz, 1 };
                e.Axes = PlacedMesh.AxesOf(m, MeshTransform.Layout.TranslationLast);
                var local = turned ? OctagonTriangles(1.2, 1 + i % 5) : BoxTriangles(2.0, 1.5, 1 + i % 5);
                for (int k = 0; k < local.Count; k += 3)
                {
                    double x, y, z;
                    MeshTransform.Apply(m, MeshTransform.Layout.TranslationLast, local[k], local[k + 1], local[k + 2], out x, out y, out z);
                    e.Triangles.Add(x); e.Triangles.Add(y); e.Triangles.Add(z);
                }
                add(e, turned ? "octagon" : "box");
            }
            // one family type turned every way: upright, about each axis, both, upside down, nearly upright (the DXF arbitrary axis limit), mirrored
            foreach (double[] a in new[] { new double[] { 0, 0, 0 }, new[] { 0, 0, 0.7 }, new[] { 0.5, 0, 0 }, new[] { 0, -0.9, 0.3 }, new[] { 1.2, 0.4, 2.1 }, new[] { Math.PI, 0, 0.2 },
                                           new[] { 0.01, 0.004, 1.0 }, new[] { Math.PI / 2, 0, 0 }, new double[] { 0, 0, 0, -1 } })
            {
                double ca = Math.Cos(a[0]), sa = Math.Sin(a[0]), cb = Math.Cos(a[1]), sb = Math.Sin(a[1]), cg = Math.Cos(a[2]), sg = Math.Sin(a[2]), mx = a.Length > 3 ? -1 : 1;
                var m = new[] { mx * cb * cg, mx * cb * sg, -mx * sb, 0, sa * sb * cg - ca * sg, sa * sb * sg + ca * cg, sa * cb, 0, ca * sb * cg + sa * sg, ca * sb * sg - sa * cg, ca * cb, 0,
                                650300.1234 + n % 9 * 5, 4622950.5678, 471.0912, 1 };
                var e = new IfcElementInput { Name = "Turned box", Category = "Tilted", Storey = "1F", Colour = new[] { 0.5, 0.25, 0.75 }, SourceGuid = new Guid(n, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10) };
                e.Data = new ElementModelData { Family = "Eimer \u00d8", Type = "A/B" };
                e.Axes = PlacedMesh.AxesOf(m, MeshTransform.Layout.TranslationLast);
                var local = BoxTriangles(2.0, 1.5, 3);
                for (int k = 0; k < local.Count; k += 3)
                {
                    double x, y, z;
                    MeshTransform.Apply(m, MeshTransform.Layout.TranslationLast, local[k], local[k + 1], local[k + 2], out x, out y, out z);
                    e.Triangles.Add(x); e.Triangles.Add(y); e.Triangles.Add(z);
                }
                add(e, "tilted");
            }
            // edge cases
            var sphere = new IfcElementInput { Name = "Sphere over the polyface limit", Category = "Mechanical Equipment", Storey = "1F",
                                               SourceGuid = new Guid("5f3e0000-0000-0000-0000-00000000aaaa"), Colour = new[] { 0.2, 0.4, 0.6 } };
            sphere.Triangles = SphereTriangles(650500, 4622950, 480, 3.0, 220, 220);
            sphere.PropertySets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>("AVA Export", new List<KeyValuePair<string, string>>
                { new KeyValuePair<string, string>("Geometry", "Simplified from 1 to 1 triangles (test note)") }));
            if (withSphere) add(sphere, "sphere");
            var odd = new IfcElementInput { Name = "Kap\u0131 \u2013 \u00c7ift kanatl\u0131 \u011f\u00fc\u015f\u0130\u00f6\u00e7 \u00d8 50 / \"A\"", Category = "Doors/Windows: Ext*",
                                            Storey = "Zemin Kat \u015eaft", SourceGuid = new Guid("5f3e0000-0000-0000-0000-00000000bbbb"), Colour = new[] { 1.0, 1.0, 1.0 } };
            odd.Triangles = Shift(BoxTriangles(1, 1, 2), 650600, 4622950, 470);
            add(odd, "box");
            var longName = new IfcElementInput { Name = new string('N', 150) + "\u00e7" + new string('M', 150), Category = "", Storey = "",
                                                 SourceGuid = Guid.Empty, Colour = null };
            longName.Triangles = Shift(BoxTriangles(1, 1, 1), 650610, 4622950, 470);
            add(longName, "box");
            var r = w.Finish();
            var reg = register.Build(xlsx, new ElementRegisterInfo { Drawing = Path.GetFileName(output), SourceFile = "fixture", PluginVersion = "fixture", Units = metres ? "Metres" : "Millimetres",
                                                                     Layers = layers.ToString(), Properties = allTabs ? "All property tabs" : "Element tab",
                                                                     ExpectedElements = r.Elements, ExpectedMeshes = r.Meshes, ExpectedLayerCounts = r.LayerCounts }, null, null);
            Console.WriteLine("Wrote " + output + ": elements=" + r.Elements + " meshes=" + r.Meshes + " split=" + r.SplitElements + " vertices=" + r.Vertices + " faces=" + r.Faces +
                              " hiddenEdges=" + r.HiddenEdges + " layers=" + r.Layers + " coloured=" + r.ColouredEntities + " truncated=" + r.TruncatedTexts + " degenerate=" + r.DegenerateTriangles +
                              " blocks=" + r.Blocks + " inserts=" + r.Inserts + " storedTriangles=" + r.StoredTriangles + " storedFaces=" + r.StoredFaces +
                              " bytes=" + r.Bytes.ToString("N0", CultureInfo.InvariantCulture) + " | register rows=" + reg.Rows + " propColumns=" + reg.PropertyColumns +
                              " allPass=" + reg.AllPass + " | expected rows " + n + " | " + sw.Elapsed);
        }
        return 0;
    }

    private static double SignedVolume(List<double> t)
    {
        double v = 0, ox = t[0], oy = t[1], oz = t[2];
        for (int i = 0; i + 8 < t.Count; i += 9)
        {
            double ax = t[i] - ox, ay = t[i + 1] - oy, az = t[i + 2] - oz, bx = t[i + 3] - ox, by = t[i + 4] - oy, bz = t[i + 5] - oz, cx = t[i + 6] - ox, cy = t[i + 7] - oy, cz = t[i + 8] - oz;
            v += ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
        }
        return v / 6;
    }

    private static List<double> Shift(List<double> t, double dx, double dy, double dz)
    {
        for (int i = 0; i < t.Count; i += 3) { t[i] += dx; t[i + 1] += dy; t[i + 2] += dz; }
        return t;
    }

    /// <summary>UV sphere (rings x segments quads, 2 triangles each; pole triangles collapse and are dropped by the writer).</summary>
    private static List<double> SphereTriangles(double cx, double cy, double cz, double r, int rings, int segs)
    {
        var t = new List<double>();
        Func<int, int, double[]> p = (a, b) =>
        {
            double th = Math.PI * a / rings, ph = 2 * Math.PI * b / segs;
            return new[] { cx + r * Math.Sin(th) * Math.Cos(ph), cy + r * Math.Sin(th) * Math.Sin(ph), cz + r * Math.Cos(th) };
        };
        for (int a = 0; a < rings; a++)
            for (int b = 0; b < segs; b++)
            {
                double[] p00 = p(a, b), p01 = p(a, b + 1), p10 = p(a + 1, b), p11 = p(a + 1, b + 1);
                t.AddRange(p00); t.AddRange(p10); t.AddRange(p11);
                t.AddRange(p00); t.AddRange(p11); t.AddRange(p01);
            }
        return t;
    }

    private static string Clean(string s) { return (s ?? "").Replace("\t", " ").Replace("\n", " ").Replace("\r", " "); }

    /// <summary>Navisworks-style box: the axis-aligned box of the 8 turned corners of the local box (larger than the mesh when turned).</summary>
    private static double[] NavisStyleBox(List<double> local, double[] m)
    {
        double[] lb = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
        for (int i = 0; i + 2 < local.Count; i += 3)
            for (int k = 0; k < 3; k++) { lb[k] = Math.Min(lb[k], local[i + k]); lb[k + 3] = Math.Max(lb[k + 3], local[i + k]); }
        var corners = new List<double>();
        for (int cx = 0; cx < 2; cx++) for (int cy = 0; cy < 2; cy++) for (int cz = 0; cz < 2; cz++)
            { corners.Add(cx == 0 ? lb[0] : lb[3]); corners.Add(cy == 0 ? lb[1] : lb[4]); corners.Add(cz == 0 ? lb[2] : lb[5]); }
        return MeshTransform.Box(corners, m, MeshTransform.Layout.TranslationLast);
    }

    /// <summary>Octagonal prism (radius r, height h) as triangles: 8 side quads + 2 caps.</summary>
    private static List<double> OctagonTriangles(double r, double h)
    {
        var t = new List<double>();
        Func<int, double[]> p = k => new[] { r + r * Math.Cos(k * Math.PI / 4), r + r * Math.Sin(k * Math.PI / 4) };
        for (int k = 0; k < 8; k++)
        {
            var a = p(k); var b = p(k + 1);
            t.AddRange(new[] { a[0], a[1], 0, b[0], b[1], 0, b[0], b[1], h });
            t.AddRange(new[] { a[0], a[1], 0, b[0], b[1], h, a[0], a[1], h });
            t.AddRange(new[] { r, r, 0, b[0], b[1], 0, a[0], a[1], 0 });
            t.AddRange(new[] { r, r, h, a[0], a[1], h, b[0], b[1], h });
        }
        return t;
    }

    /// <summary>12 triangles of an axis-aligned box from the origin to (sx, sy, sz), 9 numbers per triangle.</summary>
    private static List<double> BoxTriangles(double sx, double sy, double sz)
    {
        var p = new[] { new[] { 0.0, 0, 0 }, new[] { sx, 0, 0 }, new[] { sx, sy, 0 }, new[] { 0, sy, 0 },
                        new[] { 0.0, 0, sz }, new[] { sx, 0, sz }, new[] { sx, sy, sz }, new[] { 0, sy, sz } };
        int[] f = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };
        var t = new List<double>();
        foreach (int i in f) t.AddRange(p[i]);
        return t;
    }

    private static int Write(TreeExportInput input, string output, Stopwatch sw)
    {
        var r = new TreeWorkbookBuilder((m, p) => { }, () => false).Build(input, output);
        Console.WriteLine("Wrote " + r.Path + ": view=" + input.View + (input.View == SelectionTreeView.Compact ? "(" + input.CompactLevel + ")" : "") +
                          " nodes=" + r.NodesRead + " rows=" + r.RowsWritten + " maxDepth=" + r.MaxDepth +
                          " rowLimitHit=" + r.RowLimitHit + " elapsed=" + sw.Elapsed);
        return 0;
    }

    /// <summary>Category fixture (M/E/S/P/F lines) as an ExportInput, all tabs exported.</summary>
    private static ExportInput LoadCategoryFixture(string path)
    {
        var input = new ExportInput { PluginVersion = "fixture", DisplayUnitsNote = "fixture", DocumentUnits = "Feet" };
        ElementRecord cur = null;
        PropertySet set = null;
        foreach (var raw in ReadLines(path))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            for (int i = 0; i < f.Length; i++) f[i] = f[i].Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
            switch (f[0])
            {
                case "M": input.ProjectName = f[1]; input.SourceFile = f[2]; input.SelectionSize = int.Parse(f[3], CultureInfo.InvariantCulture); break;
                case "E": cur = new ElementRecord(int.Parse(f[1], CultureInfo.InvariantCulture)) { UnitSource = f.Length > 2 ? f[2] : "" }; input.Elements.Add(cur); set = null; break;
                case "S": set = new PropertySet(f[1]); cur.Sets.Add(set); break;
                case "P":
                    double? si = null;
                    if (f.Length > 4 && f[4].Length > 0) si = double.Parse(f[4], CultureInfo.InvariantCulture);
                    set.Props.Add(new PropValue(f[1], f[2], (QuantityKind)int.Parse(f[3], CultureInfo.InvariantCulture), si));
                    break;
                case "F": input.FailedReads.Add(f[1]); break;
            }
        }
        return input;
    }

    /// <summary>Plain or .gz fixture.</summary>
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

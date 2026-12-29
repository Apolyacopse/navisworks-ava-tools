// Models that do not come from Revit, on the fake API: IFC with and without class names on the nodes, DWG with layers and blocks,
// a wrapper with the model's name, a wrapper without a name, an assembly with parts, hidden items, a cable drawn as lines; and
// "Select All" (the file node selected) on the Revit fixture. The expected elements are written out by hand per model.
// Also writes <folder>/sources.ifc and sources.dxf through the export walk, with <file>.expected.tsv (name, category, storey, kind).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class SourceTest
{
    private static int _fails, _id = 70000000;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what);
        if (!ok) _fails++;
    }

    private static FakeNode Add(FakeNode parent, string cls, string name, params string[] tabs)
    {
        // tabs: "Tab|Property|Value"
        var n = new FakeNode { Id = _id++, Parent = parent, ClassName = cls, Name = name };
        n.Tabs.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>("Item", new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Name", name), new KeyValuePair<string, string>("Type", cls) }));
        foreach (var g in tabs.Select(t => t.Split('|')).GroupBy(t => t[0]))
            n.Tabs.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(g.Key, g.Select(t => new KeyValuePair<string, string>(t[1], t[2])).ToList()));
        if (parent != null) parent.Kids.Add(n);
        return n;
    }

    private static FakeNode Solid(FakeNode parent, params string[] tabs) { return Add(parent, "Geometry", "Solid", tabs); }

    private static FakeNode File(Document doc, string name, FakeNode parent = null)
    {
        var f = Add(parent, "File", name);
        f.Model = new Model { Root = f, File = @"C:\Models\" + name };
        if (parent == null) doc.Models.List.Add(f.Model);
        return f;
    }

    private static string Names(ElementCollector.Result r) { return string.Join(", ", r.Items.Select(i => i.N.Name)); }

    private static ElementCollector.Result Collect(Document doc, ElementDetail d = ElementDetail.Automatic, bool visible = false, params FakeNode[] selection)
    {
        ModelItemCollection sel = null;
        if (selection.Length > 0) { sel = new ModelItemCollection(); foreach (var s in selection) sel.Add(new ModelItem(s)); }
        return ElementCollector.Collect(doc, sel, (t, f) => { }, () => false, d, visible);
    }

    private static ElementRecord Row(Document doc, FakeNode n, ParameterScope scope = ParameterScope.AllTabs)
    {
        var e = NavisworksElementReader.Read(doc, new List<ModelItem> { new ModelItem(n) }, new RunOptions { Scope = scope, FastMode = true,
            SelectedParameters = new HashSet<ParameterKey> { new ParameterKey("Item", "Name") } }, (t, f) => { }, () => false).Elements[0];
        CategoryResolver.Resolve(e, new ExportOptions());
        return e;
    }

    private static string Value(ElementRecord e, string name) { var p = e.Find(name, SourceRules.Tab, true); return p == null ? "" : p.Text; }

    public static int Run(Document revit, List<FakeNode> elements, string folder)
    {
        Directory.CreateDirectory(folder);
        // ---- 1. "Select All" on a Revit model: the selection is the file node
        FakeNode root = revit.Models[0].Root;
        var all = new ModelItemCollection(); all.Add(new ModelItem(root));
        Check(ElementCollector.CountContainers(all) == 1, "Select All: the file node is recognised as a container, not an element");
        var below = Collect(revit, ElementDetail.Automatic, false, root);
        Check(below.Items.Count == elements.Count && below.Items.All(i => i.N.ClassName == "Element"), "Select All: every Revit element is found (" + below.Items.Count.ToString("N0") + ")");
        var one = new ModelItemCollection(); one.Add(new ModelItem(elements[0]));
        Check(ElementCollector.CountContainers(one) == 0, "one Revit element selected: not a container");
        Check(!Row(revit, elements[0]).Sets.Any(s => s.TabName == SourceRules.Tab), "a Revit element gets no 'AVA Source' tab");

        // ---- 2. IFC, class names on the nodes, no Navisworks flag anywhere
        var ifc = new Document();
        var f = File(ifc, "arch.ifc");
        var bld = Add(Add(Add(f, "IfcProject", "Project"), "IfcSite", "Site", "Pset_Site|Area|10"), "IfcBuilding", "B1");
        FakeNode s1 = Add(bld, "IfcBuildingStorey", "Level 1", "IFC|Elevation|0"), s2 = Add(bld, "IfcBuildingStorey", "Level 2");
        var w1 = Add(s1, "IFCWALLSTANDARDCASE", "Wall:200mm:345678", "Pset_WallCommon|IsExternal|Yes"); Solid(w1); Solid(w1);
        var d1 = Add(s1, "IfcDoor", "Door 1", "Pset_DoorCommon|FireRating|EI30", "IFC|ObjectType|Single 900"); Solid(d1);
        var stair = Add(s2, "IfcStair", "Stair", "Pset_StairCommon|NumberOfRiser|18"); Solid(Add(stair, "IfcStairFlight", "Flight 1", "Pset_Flight|Width|1.2")); Solid(Add(stair, "IfcStairFlight", "Flight 2"));
        var r = Collect(ifc);
        Check(Names(r) == "Wall:200mm:345678, Door 1, Stair, Flight 1, Flight 2", "IFC: project, site, building and storeys opened; stair and its flights both: " + Names(r));
        var e = Row(ifc, w1);
        Check(e.Category == "IfcWallStandardCase" && e.CategorySource == CategoryResolver.RuleIfcClass, "IFC: the category is the IFC class (" + e.Category + ")");
        Check(Value(e, "Storey") == "Level 1" && Value(e, "Model File") == "arch.ifc" && Value(e, "Path") == "arch.ifc > Project > Site > B1 > Level 1" && Value(e, "Type") == "Wall:200mm" && Value(e, "Type Source") == SourceRules.FromName,
              "IFC: storey, file, path and type (instance number left out): " + string.Join(" | ", e.Sets.Last().Props.Select(p => p.Name + "=" + p.Text)));
        e = Row(ifc, d1);
        Check(e.Category == "IfcDoor" && Value(e, "Type") == "Single 900" && Value(e, "Type Source") == "IFC > ObjectType", "IFC: the type named in the file is used");
        Check(BoqBuilder.Description(Row(ifc, d1), "IfcDoor", new ExportOptions()) == "Single 900" && BoqBuilder.Description(Row(ifc, w1), "IfcWall", new ExportOptions()) == "Wall:200mm",
              "IFC: the BOQ groups by type, not by the name of the single element");
        e = Row(ifc, d1, ParameterScope.ElementTabOnly);
        Check(e.Sets.Any(s => s.TabName == "Pset_DoorCommon" && s.Exported), "'Element tab only' on an element without that tab exports its tabs instead of an empty row");
        e = Row(ifc, d1, ParameterScope.SelectedParameters);
        Check(e.Category == "IfcDoor" && e.Sets.Where(s => s.Exported).SelectMany(s => s.Props).Select(p => p.Name).SequenceEqual(new[] { "Name" }), "picked parameters: only the picked one is exported, the category is still found");
        Check(ElementCollector.CountContainers(Sel(s1)) == 1 && ElementCollector.CountContainers(Sel(w1)) == 0, "IFC: a selected storey is a container, a selected wall is not");
        Check(Names(Collect(ifc, ElementDetail.FirstObject)) == "Project", "First object: the behaviour before 1.22 (the whole IFC file is one row) stays available");
        Check(Names(Collect(ifc, ElementDetail.Automatic, false, s2)) == "Stair, Flight 1, Flight 2", "IFC: a selected storey gives its elements");

        // ---- 3. IFC, the class only in a property
        var ifc2 = new Document();
        f = File(ifc2, "mep.nwc");
        var st = Add(Add(f, "Node", "Site", "IFC|IfcClass|IfcSite"), "Node", "GF", "IFC|IfcClass|IfcBuildingStorey", "IFC|Elevation|0");
        var p1 = Add(st, "Node", "Pipe 1", "IFC|IfcClass|IfcPipeSegment", "Pset_Pipe|DN|50"); Solid(p1, "IFC|IfcClass|IfcPipeSegment", "Pset_Pipe|DN|50");   // the solid repeats its parent's data
        var p2 = Add(st, "Node", "Pipe 2", "IFC|IfcClass|IfcPipeSegment"); Solid(p2);
        r = Collect(ifc2);
        Check(Names(r) == "Pipe 1, Pipe 2", "IFC class in a property: site and storey opened, a solid repeating its parent's data is not an element: " + Names(r));
        e = Row(ifc2, p1);
        Check(e.Category == "IfcPipeSegment" && Value(e, "Storey") == "GF", "IFC class in a property: category and storey");

        // ---- 4. the whole model in one unflagged node: with the model's name, and without
        var wrap = new Document();
        f = File(wrap, "plant.nwd");
        var w = Add(f, "Composite", "PLANT", "SmartPlant|Project|X");
        for (int i = 1; i <= 3; i++) { var o = Add(w, "Composite", "Pump " + i, "SP3D|Tag|P-10" + i); Solid(o); Solid(o); }
        r = Collect(wrap);
        Check(Names(r) == "Pump 1, Pump 2, Pump 3", "one node with the model's name over everything: opened (it used to be the only row): " + Names(r));
        var wrap2 = new Document();
        w = Add(Add(File(wrap2, "a.nwc"), "Layer", "0"), "Insert", "Block1");
        for (int i = 1; i <= 3; i++) Solid(Add(w, "Insert", "Valve " + i));
        r = Collect(wrap2);
        Check(Names(r) == "Valve 1, Valve 2, Valve 3", "one block over everything, no data anywhere: opened because it is the only branch: " + Names(r));

        // ---- 5. DWG: layers, blocks, loose solids, a cable drawn as lines, an assembly, a hidden layer
        var dwg = new Document();
        f = File(dwg, "site.dwg");
        FakeNode l1 = Add(f, "Layer", "E-CABLE-TRAY"), l2 = Add(f, "Layer", "E-LIGHT"), l3 = Add(f, "Layer", "E-OLD");
        Solid(l1).Name = "3D Solid";
        var block = Add(l2, "Insert", "Lamp A", "Entity Handle|Value|1F"); Solid(block); Solid(Add(block, "Insert", "Tube"));
        var cable = Solid(l2); cable.Name = "Cable"; cable.LinesOnly = true;
        var skid = Add(l2, "Composite", "Skid", "Tag|No|S-1"); Solid(Add(skid, "Composite", "Pump", "Tag|No|P-1")); Solid(Add(skid, "Composite", "Motor", "Tag|No|M-1"));
        l3.Hidden = true; Solid(l3).Name = "Old solid";
        r = Collect(dwg);
        Check(Names(r) == "3D Solid, Lamp A, Cable, Skid, Pump, Motor, Old solid" && r.Assemblies == 1, "DWG: a block is one element, an assembly with tagged parts gives both: " + Names(r));
        Check(string.Join(", ", r.Parts.Select(i => i.N.Name)) == "3D Solid, Lamp A, Cable, Pump, Motor, Old solid", "DWG: without assemblies no element lies inside another");
        Check(Names(Collect(dwg, ElementDetail.Automatic, true)) == "3D Solid, Lamp A, Cable, Skid, Pump, Motor", "Skip hidden items leaves out the hidden layer");
        r = Collect(dwg, ElementDetail.EveryPart);
        Check(r.Items.Count(i => i.N.HasGeometry) == 7, "Every part: every solid and line of the DWG (" + r.Items.Count(i => i.N.HasGeometry) + ")");
        e = Row(dwg, block);
        Check(e.Category == "E-LIGHT" && e.CategorySource == CategoryResolver.RuleLayer && Value(e, "Type") == "Lamp A", "DWG: the category is the layer, the type the block name");
        Check(SourceReader.CategoryOf(new ModelItem(block)) == "E-LIGHT" && SourceReader.CategoryOf(new ModelItem(elements[0])).Length > 0, "the category picker and the exports use the same category");

        // ---- 6. a federated file: Revit and IFC side by side
        var fed = new Document();
        f = File(fed, "all.nwd");
        var rv = File(fed, "mep.rvt", f);
        var el = Add(Add(Add(rv, "Layer", "L1"), "Category", "Pipes"), "Element", "Pipe", "Element|Category|Pipes", "Element|Level|L1"); Solid(el);
        var nested = Add(el, "Element", "Insulation", "Element|Category|Pipe Insulations"); Solid(nested);
        var fi = File(fed, "str.ifc", f); var beam = Add(Add(fi, "IfcBuildingStorey", "L2"), "IfcBeam", "Beam"); Solid(beam);
        Check(Names(Collect(fed)) == "Pipe, Beam", "federated file: Revit and IFC elements together");
        Check(Names(Collect(fed, ElementDetail.EveryPart)) == "Pipe, Insulation, Beam, Solid".Replace(", Solid", "") || Names(Collect(fed, ElementDetail.EveryPart)) == "Pipe, Insulation, Solid",
              "Every part: a Revit element stays whole, its nested element is listed: " + Names(Collect(fed, ElementDetail.EveryPart)));

        // ---- 6b. a Revit model written by a converter: no node is flagged, every node above the elements shows data of its own,
        // and the type parameters stand only on the type node (the layout of an NWC that gave 1 row in 1.21, 112 false rows in 1.22.0)
        var conv = new Document();
        var proj = Add(File(conv, "hvac.nwc"), "HVAC2027", "HVAC2027", "Project Information|Category|Project Information", "Conversion|Program|X");
        foreach (string lv in new[] { "L1", "L2" })
        {
            var level = Add(proj, lv, lv, "Element ID|Element ID|1");
            var type = Add(Add(Add(level, "Mechanical Equipment", "Mechanical Equipment"), "HRU", "HRU"), "HRU 1", "HRU 1", "Element ID|Element ID|2", "Element Type|Category|Mechanical Equipment", "Element Type|Family|HRU",
                           "Element Type|Voltage|220 V", "Element Type|Description|Heat Recovery Unit (HRV)");
            for (int i = 1; i <= 2; i++) Solid(type, "Element|Category|Mechanical Equipment", "Element|Family|HRU", "Element|Type|HRU 1", "Element|Level|" + lv, "Element ID|Element ID|" + lv + i).Name = lv + "-" + i;
        }
        var spool = Add(Add(Add(Add(proj, "L3", "L3", "Element ID|Element ID|1"), "Pipes", "Pipes"), "P", "P"), "T", "T", "Element Type|Voltage|400 V");
        Solid(spool, "Element|Category|Pipes", "Revit Type|Voltage|own").Name = "L3-1";
        foreach (var d in new[] { ElementDetail.Automatic, ElementDetail.EveryPart })
        {
            r = Collect(conv, d);
            Check(Names(r) == "L1-1, L1-2, L2-1, L2-2, L3-1" && r.Assemblies == 0, "converted Revit model, " + d + ": only the elements, no project, level or type row: " + Names(r));
        }
        Check(ElementCollector.CountContainers(Sel(proj)) == 1, "converted Revit model: the selected project node is a container");
        var some = Collect(conv).Items;
        var rows = NavisworksElementReader.Read(conv, some, new RunOptions { Scope = ParameterScope.AllTabs, FastMode = true }, (t, x) => { }, () => false);
        Func<int, string> volt = k => string.Join("/", rows.Elements[k].Sets.SelectMany(s => s.Props).Where(p => p.Name == "Voltage").Select(p => p.Text));
        Check(volt(0) == "220 V" && volt(3) == "220 V" && volt(4) == "own" && rows.TypeFromNode == 4 && rows.OtherSources == 0,
              "type parameters come from the type node, never over a type tab of the element's own: " + volt(0) + ", " + volt(3) + ", " + volt(4));
        Check(BoqBuilder.Detail(rows.Elements[0], new ExportOptions()) == "Heat Recovery Unit (HRV)", "the BOQ detail uses the type's description");
        rows = NavisworksElementReader.Read(conv, some, new RunOptions { Scope = ParameterScope.ElementTabOnly, FastMode = true }, (t, x) => { }, () => false);
        Check(!rows.Elements[0].Sets.Any(s => s.Exported && s.TabName == "Element Type") && BoqBuilder.Detail(rows.Elements[0], new ExportOptions()) == "Heat Recovery Unit (HRV)",
              "'Element tab only' does not export the type parameters, and the BOQ stays the same");
        var pick = NavisworksElementReader.ScanParameters(some, x => { }, () => false);
        Check(pick.Where(p => p.Key.Tab == "Element Type" && p.Key.Name == "Voltage").Select(p => p.Elements).SequenceEqual(new[] { 4 }), "the parameter picker lists them with their count");
        Check(SourceReader.SetsOf(some[0], null).Any(s => s.Key == "Element Type"), "IFC and DXF exports get them too");

        // ---- 6c. storey heights without level elevations: from what the elements say about themselves, not from the lowest element
        {
            string path = Path.Combine(folder, "levels.ifczip.partial");
            Func<string, string, string, IfcClassMap.LevelInfo> level = (name, prop, text) => IfcClassMap.LevelOf(new[] { new KeyValuePair<string, List<KeyValuePair<string, string>>>("Element",
                new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Reference Level", name), new KeyValuePair<string, string>(prop, text) }) });
            using (var iw = new IfcWriter(path, new IfcExportOptions { ProjectName = "L" }, new IfcClassMap()))
            {
                Action<double, IfcClassMap.LevelInfo> put = (z, l) => iw.Add(new IfcElementInput { Name = "D", Category = "Ducts", Storey = l == null ? "" : l.Name, SourceGuid = Guid.NewGuid(),
                    BottomAboveLevel = l == null ? null : l.Bottom, OriginAboveLevel = l == null ? null : l.Above, Triangles = MeshSimplifier.BoxTriangles(new[] { 0, 0, z, 1, 1, z + 0.2 }) });
                for (int i = 0; i < 5; i++) put(12.7 + i * 0.1, level("L2", "Bottom Elevation", (2700 + i * 100).ToString() + " mm"));       // level at 10.0
                put(3, level("L2", "Bottom Elevation", "2700 mm"));                                                                         // one element that disagrees
                for (int i = 0; i < 4; i++) put(9.0 + i * 0.1, level("L1", "Elevation from Level", (3.1 + i * 0.1).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m"));   // middle 9.1 - 3.1 = 6.0
                put(20, level("Roof", "Mark", "1"));                                                                                        // nothing stated: from the element
                put(10.05, null);                                                                                                          // no level: L2 (10.0), not L1
                var ir = iw.Finish();
                string got = string.Join("; ", ir.StoreyElevations.Select(k => k.Key + " " + k.Value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " " + ir.StoreyCounts[k.Key]));
                Check(got == "L1 6.000 4; L2 10.000 7; Roof 20.000 1", "storey heights from the elements' own elevations: " + got);
            }
            Check(System.IO.File.ReadAllLines(path)[3].StartsWith("FILE_NAME('levels.ifc',"), "the IFC header names the finished file");
            var hr = new IfcClassMap().Resolve("Mechanical Equipment", new ElementModelData { Family = "HeatRecoveryUnit", Type = "Heat Recovery Unit (HRU)" }, "HeatRecoveryUnit");
            var gr = new IfcClassMap().Resolve("Air Terminals", new ElementModelData { Family = "Return Grille - Perforated" }, "");
            Check(hr.Class == "IfcAirToAirHeatRecovery" && gr.Class == "IfcAirTerminal" && gr.Predefined == "GRILLE", "heat recovery units and grilles get their own IFC class / predefined type");
        }

        // ---- 7. a whole export of all of them: IFC and DXF through the shared walk
        var mix = new Document();
        foreach (var d in new[] { ifc, ifc2, wrap, wrap2, dwg, fed }) foreach (var m in d.Models) mix.Models.List.Add(m);
        foreach (string ext in new[] { ".ifc", ".dxf" })
        {
            string path = Path.Combine(folder, "sources" + ext);
            var map = new IfcClassMap();
            var walker = new IfcElementWalker(mix, new IfcWalkOptions { Properties = IfcPropertyScope.AllTabs, SkipHidden = true }, map.IsSkipped, origin => ext == ".dxf"
                ? (IElementSink)new DxfWriter(path, new DxfExportOptions { Origin = origin, SourceFile = "mix.nwf", Blocks = false })
                : new IfcWriter(path, new IfcExportOptions { ProjectName = "Mix", SourceFile = "mix.nwf", Origin = origin }, map), t => { });
            int skipped;
            walker.Run(SelectionTreeReader.TopLevelItems(mix, null, (t, x) => { }, () => false, out skipped), x => { }, () => false, null);
            if (ext == ".dxf") ((DxfWriter)walker.Sink).Finish(); else ((IfcWriter)walker.Sink).Finish();
            Check(walker.Failed == 0 && walker.Sink.Elements == 19 && walker.LineElements == 1 && walker.Matched == walker.Checked, ext + ": " + walker.Sink.Elements + " elements (19 expected), " +
                  walker.LineElements + " as lines, " + walker.OtherSources + " not from Revit, " + walker.Assemblies + " assemblies as parts; failures: " + string.Join("; ", walker.Failures));
        }
        Console.WriteLine(_fails == 0 ? "ALL CHECKS PASSED" : "FAILED: " + _fails);
        return _fails == 0 ? 0 : 1;
    }

    private static ModelItemCollection Sel(FakeNode n) { var c = new ModelItemCollection(); c.Add(new ModelItem(n)); return c; }
}

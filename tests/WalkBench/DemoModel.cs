// An invented three-storey office building for pictures and videos: a Revit-like MEP file and an IFC plant room on the roof, on the
// fake API. The plugin's own code finds the elements, reads them, draws the type pictures and writes the workbook, the IFC and the DXF.
// Nothing here comes from a real project. A few findings are planted on purpose: a repeated mark, a doubled sprinkler, a pipe of zero length.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal static class DemoModel
{
    private const string Version = "1.22.3";
    private static int _id = 1, _elementId = 310001;
    private static readonly double[] White = { 0.93, 0.93, 0.92 }, Steel = { 0.70, 0.73, 0.76 }, Dark = { 0.28, 0.31, 0.35 }, Red = { 0.78, 0.13, 0.13 }, Duct = { 0.45, 0.65, 0.80 },
        Tray = { 0.87, 0.66, 0.25 }, Glow = { 1.00, 0.93, 0.62 }, Concrete = { 0.80, 0.79, 0.77 }, Green = { 0.18, 0.55, 0.34 }, Blue = { 0.16, 0.38, 0.62 }, Brass = { 0.76, 0.60, 0.28 }, Teal = { 0.25, 0.58, 0.58 };

    // ---------------------------------------------------------------- shapes (metres, local)
    private sealed class Body { public List<double> Mesh; public double[] Rgb; }

    private static Body Of(double[] rgb, params List<double>[] parts) { return new Body { Rgb = rgb, Mesh = parts.SelectMany(p => p).ToList() }; }

    private static List<double> Box(double x0, double y0, double z0, double x1, double y1, double z1) { return MeshSimplifier.BoxTriangles(new[] { x0, y0, z0, x1, y1, z1 }); }

    /// <summary>A surface of revolution about an axis (0 x, 1 y, 2 z) through c: (position along the axis, radius) pairs, closed at both ends.</summary>
    private static List<double> Turned(int axis, double[] c, int sides, params double[] profile)
    {
        var t = new List<double>();
        int n = profile.Length / 2;
        Func<int, int, double[]> at = (i, k) =>
        {
            double a = 2 * Math.PI * k / sides, r = profile[i * 2 + 1], h = profile[i * 2], u = r * Math.Cos(a), v = r * Math.Sin(a);
            return axis == 0 ? new[] { c[0] + h, c[1] + u, c[2] + v } : axis == 1 ? new[] { c[0] + v, c[1] + h, c[2] + u } : new[] { c[0] + u, c[1] + v, c[2] + h };
        };
        Action<double[], double[], double[]> tri = (a, b, d) => { t.AddRange(a); t.AddRange(b); t.AddRange(d); };
        for (int k = 0; k < sides; k++)
        {
            for (int i = 0; i + 1 < n; i++) { tri(at(i, k), at(i, k + 1), at(i + 1, k + 1)); tri(at(i, k), at(i + 1, k + 1), at(i + 1, k)); }
            if (k > 0 && k + 1 < sides) { tri(at(0, 0), at(0, k + 1), at(0, k)); tri(at(n - 1, 0), at(n - 1, k), at(n - 1, k + 1)); }
        }
        return t;
    }

    private static List<double> Pipe(int axis, double length, double r, double x = 0, double y = 0, double z = 0) { return Turned(axis, new[] { x, y, z }, 24, 0, r, length, r); }

    private static List<double> TrayRun(double length, double width) { return Box(0, -width / 2, 0, length, width / 2, 0.004).Concat(Box(0, -width / 2, 0, length, -width / 2 + 0.004, 0.06)).Concat(Box(0, width / 2 - 0.004, 0, length, width / 2, 0.06)).ToList(); }

    // ---------------------------------------------------------------- tree
    private static FakeNode Node(FakeNode parent, string cls, string name)
    {
        var n = new FakeNode { Id = _id++, Parent = parent, ClassName = cls, Name = name };
        if (parent != null) parent.Kids.Add(n);
        n.Tabs.Add(Tab("Item", "Name", name, "Type", cls));
        return n;
    }

    private static KeyValuePair<string, List<KeyValuePair<string, string>>> Tab(string tab, params string[] kv)
    {
        var l = new List<KeyValuePair<string, string>>();
        for (int i = 0; i + 1 < kv.Length; i += 2) if (kv[i + 1] != null) l.Add(new KeyValuePair<string, string>(kv[i], kv[i + 1]));
        return new KeyValuePair<string, List<KeyValuePair<string, string>>>(tab, l);
    }

    private static FakeNode Group(FakeNode parent, string cls, string name) { return parent.Kids.FirstOrDefault(k => k.Name == name && k.ClassName == cls) ?? Node(parent, cls, name); }

    private static double[] At(double x, double y, double z, double degrees)
    {
        double a = degrees * Math.PI / 180, c = Math.Round(Math.Cos(a), 12), s = Math.Round(Math.Sin(a), 12);
        return new[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, x, y, z, 1 };
    }

    private static void Shape(FakeNode element, double[] place, params Body[] bodies)
    {
        foreach (var b in bodies)
        {
            var g = Node(element, "Geometry", "Solid");
            g.Mesh = b.Mesh; g.Rgb = b.Rgb; g.Place = place;
        }
    }

    private static string F(double v, string f = "0.000") { return v.ToString(f, CultureInfo.InvariantCulture); }

    private static FakeNode _mep;
    private static readonly double[] Levels = { 0, 4, 8, 12 };
    private static readonly string[] LevelNames = { "Level 00", "Level 01", "Level 02", "Roof" };

    /// <summary>One Revit-like element: file > level > category > family > type > element > solids.</summary>
    private static void Add(int level, string category, string family, string type, double[] place, string[] element, string[] typeProps, params Body[] bodies)
    {
        var n = Node(Group(Group(Group(Group(_mep, "Layer", LevelNames[level]), "Category", category), "Family", family), "Type", type), "Element", family);
        int id = _elementId++;
        n.Guid = new Guid(id, 0x4d0, 0x4e2, new byte[] { 0x8a, 0x10, 0, 0, 0, 0, 0, 1 });
        n.Tabs[0].Value.Add(new KeyValuePair<string, string>("GUID", n.Guid.ToString("D")));
        n.Tabs.Add(Tab("Element", new[] { "Category", category, "Family", family, "Type", type, "Id", id.ToString(CultureInfo.InvariantCulture), "Level", LevelNames[level] }.Concat(element).ToArray()));
        n.Tabs.Add(Tab("Revit Type", new[] { "Name", type, "Family", family }.Concat(typeProps).ToArray()));
        n.Tabs.Add(Tab("Level", "Name", LevelNames[level], "Category", "Levels", "Elevation", F(Levels[level]) + " m"));
        Shape(n, place, bodies);
    }

    private static Document Build()
    {
        var doc = new Document();
        var root = Node(null, "File", "Demo Office Building.nwd");
        root.Model = new Model { Root = root, File = "Demo Office Building.nwd" };
        doc.Models.List.Add(root.Model);
        _mep = Node(root, "File", "Demo Office MEP.rvt");
        _mep.Model = new Model { Root = _mep, File = "Demo Office MEP.rvt" };
        int light = 0, sprinkler = 0;
        string[] none = new string[0];
        for (int l = 0; l < 4; l++)
        {
            double z = Levels[l];
            Add(l, "Floors", "Floor", "Concrete 250 mm", At(0, 0, z, 0), new[] { "Area", "540.000 m²", "Volume", "135.000 m³" }, new[] { "Structural Material", "Concrete C30/37" }, Of(Concrete, Box(0, 0, -0.25, 36, 15, 0)));
            if (l == 3) break;
            string lv = "0" + l;
            Add(l, "Walls", "Basic Wall", "Exterior 300 mm", At(0, 14.7, z, 0), new[] { "Length", "36.000 m", "Area", "135.000 m²", "Volume", "40.500 m³" }, new[] { "Function", "Exterior" }, Of(White, Box(0, 0, 0, 36, 0.3, 3.75)));
            Add(l, "Walls", "Basic Wall", "Exterior 300 mm", At(0.3, 0, z, 90), new[] { "Length", "14.700 m", "Area", "55.125 m²", "Volume", "16.538 m³" }, new[] { "Function", "Exterior" }, Of(White, Box(0, 0, 0, 14.7, 0.3, 3.75)));
            for (int i = 0; i < 6; i++)
                foreach (double y in new[] { 0.4, 7.0, 14.2 })
                    Add(l, "Structural Columns", "Concrete Rectangular Column", "400 x 400 mm", At(6 + i * 6 - 0.4, y, z, 0), new[] { "Length", "3.750 m", "Volume", "0.600 m³" }, new[] { "Structural Material", "Concrete C30/37" },
                        Of(Concrete, Box(-0.2, -0.2, 0, 0.2, 0.2, 3.75)));
            for (int i = 0; i < 12; i++)
            {
                double x = i * 3;
                Add(l, "Cable Trays", "Ladder Cable Tray", "Galvanised 300 mm", At(x, 6.2, z + 3.05, 0),
                    new[] { "Length", "3.000 m", "Size", "300 mm x 60 mm", "Bottom Elevation", "3.050 m", "Service Type", "Power", "Mark", "CT-" + lv + "-" + (i + 1).ToString("00") },
                    new[] { "Description", "Perforated tray, hot-dip galvanised" }, Of(Tray, TrayRun(3, 0.3)));
                Add(l, "Ducts", "Rectangular Duct", "Mitred Elbows / Taps", At(x, 8.0, z + 3.0, 0),
                    new[] { "Length", "3.000 m", "Size", "800 mm x 400 mm", "Area", "7.200 m²", "System Classification", "Supply Air", "System Name", "SA-01", "Bottom Elevation", "3.000 m" }, none, Of(Duct, Box(0, -0.4, 0, 3, 0.4, 0.4)));
                Add(l, "Pipes", "Pipe Types", "Steel - Welded", At(x, 9.2, z + 2.9, 0), new[] { "Length", "3.000 m", "Size", "DN 65", "System Classification", "Fire Protection Wet", "System Name", "SPR-01" },
                    new[] { "Material", "Carbon Steel" }, Of(Red, Pipe(0, 3, 0.038)));
                foreach (double y in new[] { 2.0, 4.4, 11.0, 13.2 })
                {
                    light++;
                    // planted: L1-020 carries the mark of L1-019
                    int no = l == 1 && light % 48 == 20 ? light % 48 - 1 : (light - 1) % 48 + 1;
                    Add(l, "Lighting Fixtures", "Recessed Panel", "600x600 LED", At(x + 1.5, y, z + 2.75, 0),
                        new[] { "Mark", "L" + l + "-" + no.ToString("000"), "Circuit Number", "DB-" + lv + (y < 7 ? "A" : "B") + "/" + (1 + i / 3).ToString(), "Wattage", "36 W", "Elevation from Level", "2.750 m" },
                        new[] { "Description", "LED panel 4000 K, UGR < 19", "Wattage", "36 W", "Manufacturer", "Example Lighting" }, Of(White, Box(-0.3, -0.3, 0.02, 0.3, 0.3, 0.07)), Of(Glow, Box(-0.27, -0.27, 0, 0.27, 0.27, 0.02)));
                }
            }
            for (int i = 0; i < 6; i++)
            {
                double x = i * 6;
                Add(l, "Cable Tray Fittings", "Ladder Cable Tray Cross", "Galvanised 300 mm", At(x + 3, 6.2, z + 3.111, 0), new[] { "Size", "300 mm - 300 mm - 100 mm - 100 mm", "Service Type", "Power" }, none, Of(Tray, Box(-0.25, -0.22, 0, 0.25, 0.22, 0.004)));
                foreach (int side in new[] { -1, 1 })
                    for (int k = 0; k < 2; k++)
                        Add(l, "Cable Trays", "Ladder Cable Tray", "Galvanised 100 mm", At(x + 3, side < 0 ? 6.05 - 2.4 * k : 8.5 + 2.4 * k, z + 3.12, side * 90),
                            new[] { "Length", "2.400 m", "Size", "100 mm x 60 mm", "Bottom Elevation", "3.120 m", "Service Type", "Lighting" }, new[] { "Description", "Perforated tray, hot-dip galvanised" }, Of(Tray, TrayRun(2.4, 0.1)));
                foreach (int side in new[] { -1, 1 })
                {
                    Add(l, "Ducts", "Rectangular Duct", "Mitred Elbows / Taps", At(x + 1.2, side < 0 ? 7.6 : 8.4, z + 3.1, side * 90),
                        new[] { "Length", "4.200 m", "Size", "400 mm x 200 mm", "Area", "5.040 m²", "System Classification", "Supply Air", "System Name", "SA-01", "Bottom Elevation", "3.100 m" }, none, Of(Duct, Box(0, -0.2, 0, 4.2, 0.2, 0.2)));
                    for (int k = 0; k < 2; k++)
                        Add(l, "Air Terminals", "Supply Diffuser - Square", "600 x 600 mm", At(x + 1.2, side < 0 ? 6.3 - 2.4 * k : 9.9 + 2.2 * k, z + 2.78, 0),
                            new[] { "Size", "600 mm x 600 mm", "Air Flow", "120 L/s", "System Classification", "Supply Air", "System Name", "SA-01", "Elevation from Level", "2.780 m" }, new[] { "Description", "Four-way diffuser, plenum box" },
                            Of(White, Turned(2, new double[] { 0, 0, 0 }, 4, 0, 0.42, 0.03, 0.42, 0.10, 0.22, 0.32, 0.22)));
                }
                for (int k = 0; k < 4; k++)
                {
                    double y = new[] { 1.4, 5.0, 10.4, 13.8 }[k];
                    Add(l, "Pipes", "Pipe Types", "Steel - Welded", At(x + 4.5, k == 0 ? 1.4 : k == 1 ? 5.0 : k == 2 ? 9.2 : 10.4, z + 2.96, 90),
                        new[] { "Length", k == 0 ? "3.600 m" : k == 1 ? "4.200 m" : k == 2 ? (l == 1 && i == 4 ? "0.000 m" : "1.200 m") : "3.400 m", "Size", "DN 25", "System Classification", "Fire Protection Wet", "System Name", "SPR-01" }, new[] { "Material", "Carbon Steel" },
                        Of(Red, Pipe(0, k == 0 ? 3.6 : k == 1 ? 4.2 : k == 2 ? 1.2 : 3.4, 0.017)));
                    for (int twice = 0; twice < (l == 2 && i == 3 && k == 2 ? 2 : 1); twice++)          // planted: one sprinkler is modelled twice
                    {
                        sprinkler++;
                        Add(l, "Sprinklers", "Pendent Sprinkler", "K80 - 68 C", At(x + 4.5, y, z + 2.72, 0), new[] { "Mark", "SP-" + sprinkler.ToString("000"), "Size", "DN 15", "System Name", "SPR-01" },
                            new[] { "Description", "Quick response, chrome" }, Of(Brass, Turned(2, new double[] { 0, 0, 0 }, 16, 0, 0.035, 0.006, 0.035, 0.007, 0.008, 0.07, 0.008, 0.071, 0.02, 0.10, 0.02)), Of(Red, Turned(2, new double[] { 0, 0, 0 }, 16, 0.10, 0.014, 0.24, 0.014)));
                    }
                }
                Add(l, "Lighting Fixtures", "Emergency Luminaire", "3 h Self-contained", At(x + 2.4, 7.2, z + 2.55, 0), new[] { "Mark", "EM" + l + "-" + (i + 1).ToString("00"), "Circuit Number", "DB-" + lv + "A/E1", "Wattage", "4 W" },
                    new[] { "Description", "Exit sign, 3 h battery" }, Of(Green, Box(-0.18, -0.012, 0, 0.18, 0.012, 0.18)), Of(White, Box(-0.19, -0.03, 0.18, 0.19, 0.03, 0.24)));
            }
            foreach (string b in new[] { "B", "A" })
                Add(l, "Electrical Equipment", "Distribution Board", "IP54 - 72 modules", At(b == "A" ? 0.42 : 34.6, b == "A" ? 5.2 : 14.55, z + 0.6, b == "A" ? 90 : 180),
                    new[] { "Mark", "DB-" + lv + b, "Panel Name", "DB-" + lv + b, "Supply From", "MSB", "Rated Current", "125 A" }, new[] { "Description", "Wall mounted, IP54, 72 modules" },
                    Of(White, Box(0, -0.12, 0, 0.6, 0.06, 1.2)), Of(Steel, Box(0.04, 0.06, 0.04, 0.56, 0.08, 1.16)), Of(Dark, Box(0.10, 0.08, 0.85, 0.50, 0.085, 0.98), Box(0.10, 0.08, 0.60, 0.50, 0.085, 0.73), Box(0.10, 0.08, 0.35, 0.50, 0.085, 0.48)));
        }

        // ------------------------------------------------------------ an IFC plant room on the roof: no Navisworks flag, IFC classes on the nodes
        var ifc = Node(root, "File", "Demo Plant Room.ifc");
        ifc.Model = new Model { Root = ifc, File = "Demo Plant Room.ifc" };
        var storey = Node(Node(Node(Node(ifc, "IfcProject", "Demo Project"), "IfcSite", "Site"), "IfcBuilding", "Office"), "IfcBuildingStorey", "Plant Room");
        int tag = 1;
        Action<string, string, string, string[], double[], Body[]> plant = (cls, name, type, pset, place, bodies) =>
        {
            var n = Node(storey, cls, name);
            n.Guid = new Guid(900000 + tag++, 0x4d0, 0x4e2, new byte[] { 0x8a, 0x10, 0, 0, 0, 0, 0, 2 });
            n.Tabs.Add(Tab("IFC", "ObjectType", type, "Tag", "PR-" + tag.ToString("000")));
            n.Tabs.Add(Tab("Pset_" + cls.Substring(3) + "TypeCommon", pset));
            Shape(n, place, bodies);
        };
        double r = Levels[3];
        for (int i = 0; i < 2; i++)
            plant("IfcUnitaryEquipment", "AHU-0" + (i + 1), "Air Handling Unit 6 m³/s", new[] { "Reference", "AHU-6", "Status", "New" }, At(3 + i * 9, 10.2, r, 0),
                new[] { Of(Steel, Box(0, 0, 0.15, 6.5, 2.2, 2.1)), Of(Dark, Box(0, 0, 0, 6.5, 2.2, 0.15), Box(2.1, -0.01, 0.3, 2.14, 0, 2.0), Box(4.3, -0.01, 0.3, 4.34, 0, 2.0), Box(0.9, -0.02, 1.0, 1.0, 0, 1.2), Box(3.0, -0.02, 1.0, 3.1, 0, 1.2)),
                        Of(Duct, Box(6.5, 0.5, 0.5, 7.3, 1.7, 1.7)) });
        for (int i = 0; i < 2; i++)
            plant("IfcChiller", "CH-0" + (i + 1), "Air Cooled Chiller 450 kW", new[] { "Reference", "CH-450", "Status", "New" }, At(22.5, 2.6 + i * 5.6, r, 0),
                new[] { Of(Teal, Box(0, 0, 0.2, 9, 2.2, 1.9)), Of(Dark, Box(0, 0, 0, 9, 2.2, 0.2)), Of(Dark, Enumerable.Range(0, 6).Select(k => Turned(2, new[] { 0.8 + k * 1.48, 1.1, 1.9 }, 24, 0, 0.62, 0.22, 0.62)).ToArray()) });
        for (int i = 0; i < 4; i++)
        {
            double x = 5 + i * 2.6;
            plant("IfcPump", "P-0" + (i + 1), "End Suction Pump 15 kW", new[] { "Reference", "ESP-15", "Status", "New" }, At(x, 4.2, r, 90),
                new[] { Of(Dark, Box(-0.75, -0.3, 0, 0.75, 0.3, 0.12)), Of(Blue, Turned(0, new[] { -0.1, 0, 0.5 }, 24, 0, 0.12, 0.05, 0.26, 0.28, 0.26, 0.33, 0.12), Turned(2, new[] { 0.09, 0, 0.7 }, 20, 0, 0.09, 0.28, 0.09)), Of(Steel, Turned(0, new[] { -0.75, 0, 0.5 }, 20, 0, 0.18, 0.6, 0.18)) });
            plant("IfcPipeSegment", "CHW pipe " + (i + 1), "DN 150", new[] { "Reference", "CHW", "NominalDiameter", "150 mm" }, At(x, 4.29, r + 0.98, 0), new[] { Of(Blue, Pipe(2, 1.32, 0.084)) });
            plant("IfcValve", "V-0" + (i + 1), "Butterfly Valve DN 150", new[] { "Reference", "BFV-150", "ValveMechanism", "Butterfly" }, At(x, 4.29, r + 1.5, 0),
                new[] { Of(Red, Turned(2, new double[] { 0, 0, 0 }, 24, 0, 0.13, 0.08, 0.13), Turned(1, new[] { 0, -0.36, 0.04 }, 16, 0, 0.02, 0.25, 0.02), Turned(1, new[] { 0, -0.40, 0.04 }, 24, 0, 0.11, 0.03, 0.11)) });
        }
        for (int i = 0; i < 6; i++)
            plant("IfcPipeSegment", "CHW header " + (i + 1), "DN 200", new[] { "Reference", "CHW", "NominalDiameter", "200 mm" }, At(3.5 + i * 3.1, 4.29, r + 2.3, 0), new[] { Of(Blue, Pipe(0, 3.1, 0.11)) });
        for (int i = 0; i < 2; i++)
            plant("IfcTank", "T-0" + (i + 1), "Buffer Vessel 2000 L", new[] { "Reference", "BV-2000", "NominalCapacity", "2000 L" }, At(17.6 + i * 1.9, 1.7, r, 0), new[] { Of(Steel, Turned(2, new double[] { 0, 0, 0.15 }, 32, 0, 0.55, 0.1, 0.65, 1.8, 0.65, 1.95, 0.4, 2.0, 0.1)) });
        return doc;
    }

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Document doc = Build();
        var found = ElementCollector.Collect(doc, null, (t, f) => { }, () => false);
        Console.WriteLine("demo model: " + found.Note());
        string name = Path.Combine(folder, "Demo Office Building");

        // Export Category Parameters: all tabs, every extra sheet
        foreach (var layout in new[] { ExportLayout.PerCategory, ExportLayout.SingleSheet })
        {
            var input = NavisworksElementReader.Read(doc, found.Items, new RunOptions { FastMode = true, Scope = ParameterScope.AllTabs, Items = ItemScope.WholeModel }, (t, f) => { }, () => false);
            input.Items = ItemScope.WholeModel; input.Layout = layout; input.ItemsNote = found.Note(); input.ProjectName = "Demo Office Building";
            input.SourceFile = "Demo Office Building.nwd"; input.PluginVersion = Version; input.ValueCounts = input.DataQuality = input.Position = true;
            TypePictures.ReadBoxes(doc, input, found.Items, (t, f) => { }, () => false);
            foreach (var e in input.Elements) ElementPosition.Add(e);
            input.Catalogue = TypeCatalogue.Group(input, new ExportOptions());
            var pictures = new TypePictures(doc);
            pictures.Take(input.Catalogue, found.Items, (t, f) => { }, () => false);
            input.PictureNote = pictures.Note;
            var r = new WorkbookBuilder(new ExportOptions(), (t, f) => { }, () => false).Build(input, name + (layout == ExportLayout.SingleSheet ? " - One Sheet.xlsx" : ".xlsx"));
            Console.WriteLine(r.Path + ": rows " + r.RowsWritten + ", categories " + r.Categories + ", BOQ lines " + r.BoqRows + ", types " + r.Types + ", pictures " + r.Pictures + ", findings " + r.QualityFindings + ", checks " + r.Overall);
        }

        // Colour by Category: the fixed colour of every category
        var counts = found.Items.GroupBy(i => SourceReader.CategoryOf(i)).ToDictionary(g => g.Key, g => g.Count());
        var colours = CategoryPalette.Assign(counts.Keys, true, 0);
        System.IO.File.WriteAllLines(name + ".colours.tsv", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + "\t" + c.Value + "\t" + colours[c.Key].Hex));

        // Export to IFC, Export to DWG / DXF with its register
        foreach (string ext in new[] { ".ifc", ".dxf" })
        {
            var map = new IfcClassMap();
            ElementRegister register = ext == ".dxf" ? new ElementRegister(name + ".rows", true) : null;
            var walker = new IfcElementWalker(doc, new IfcWalkOptions { Properties = IfcPropertyScope.AllTabs, LocalOrigin = false }, map.IsSkipped, origin =>
            {
                if (ext == ".ifc") return new IfcWriter(name + ext, new IfcExportOptions { ProjectName = "Demo Office Building", SourceFile = "Demo Office Building.nwd", PluginVersion = Version, Origin = origin, Tolerance = 1e-4 }, map);
                var w = new DxfWriter(name + ext, new DxfExportOptions { SourceFile = "Demo Office Building.nwd", PluginVersion = Version, Origin = origin });
                w.Written = (e, handle, layer, meshes, faces) => register.Add(e, handle, layer, meshes, faces);
                return w;
            }, t => { });
            int nested;
            walker.Run(SelectionTreeReader.TopLevelItems(doc, null, (t, f) => { }, () => false, out nested), f => { }, () => false, null);
            if (ext == ".ifc")
            {
                var r = ((IfcWriter)walker.Sink).Finish();
                Console.WriteLine("IFC: elements " + r.Elements + ", shapes " + r.Shapes + " (placed again " + r.PlacedCopies + "), types " + r.Types + ", systems " + r.Systems + ", quantity sets " + r.QuantitySets +
                                  ", storeys " + string.Join("; ", r.StoreyElevations.Select(k => k.Key + " " + F(k.Value))) + ", classes " + string.Join(", ", r.Classes.Select(k => k.Key + " " + k.Value)) + ", bytes " + r.Bytes);
            }
            else
            {
                var r = ((DxfWriter)walker.Sink).Finish();
                var reg = register.Build(name + "-Elements.xlsx", new ElementRegisterInfo { Drawing = "Demo Office Building.dxf", SourceFile = "Demo Office Building.nwd", PluginVersion = Version, Units = "Millimetres", Layers = "By category",
                    Properties = "All property tabs", ExpectedElements = r.Elements, ExpectedMeshes = r.Meshes, ExpectedLayerCounts = r.LayerCounts }, null, null);
                register.Dispose();
                Console.WriteLine("DXF: elements " + r.Elements + ", layers " + r.Layers + ", blocks " + r.Blocks + ", inserts " + r.Inserts + ", bytes " + r.Bytes + ", register checks " + (reg.AllPass ? "PASS" : "FAIL"));
            }
            if (walker.Failed > 0) { Console.WriteLine("FAILED " + string.Join("; ", walker.Failures)); return 1; }
        }
        return 0;
    }
}

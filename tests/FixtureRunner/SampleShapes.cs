// Made-up shapes for the Type Catalogue: a box, a two-coloured panel, a long pipe (straight and diagonal), a bend, a sphere,
// a thin plate, glass, black, a flat line of no size - at site-scale coordinates, as a Navisworks model has them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvaTools.CategoryParameterExport.Core;

internal static class SampleShapes
{
    public static readonly string[] Names = { "box", "panel", "pipe-long", "pipe-diagonal", "bend", "sphere", "plate", "glass", "black", "stair", "empty", "tiny-far" };

    public static List<MeshPart> Shape(string name)
    {
        double ox = 650000, oy = 4623000, oz = 470;
        var l = new List<MeshPart>();
        Func<double[], double, MeshPart> part = (c, t) => { var p = new MeshPart { Colour = c, Transparency = t }; l.Add(p); return p; };
        switch (name)
        {
            case "box": Box(part(new[] { 0.78, 0.05, 0.10 }, 0), ox, oy, oz, 1, 2, 1.5); break;
            case "panel":
                Box(part(new[] { 0.80, 0.80, 0.80 }, 0), ox, oy, oz, 0.8, 0.4, 2.0);
                Box(part(new[] { 0.10, 0.35, 0.70 }, 0), ox + 0.1, oy - 0.03, oz + 0.9, 0.6, 0.03, 0.8);
                Box(part(new[] { 0.95, 0.75, 0.10 }, 0), ox + 0.35, oy - 0.05, oz + 1.8, 0.1, 0.05, 0.1);
                break;
            case "pipe-long": Tube(part(new[] { 0.20, 0.60, 0.25 }, 0), new[] { ox, oy, oz }, new[] { ox + 6, oy, oz }, 0.025, 16); break;
            case "pipe-diagonal": Tube(part(new[] { 0.20, 0.60, 0.25 }, 0), new[] { ox, oy, oz }, new[] { ox + 6, oy + 5, oz + 2 }, 0.05, 12); break;
            case "bend":
                Tube(part(new[] { 0.6, 0.6, 0.65 }, 0), new[] { ox, oy, oz }, new[] { ox + 0.5, oy, oz }, 0.05, 16);
                Tube(l[0], new[] { ox + 0.5, oy, oz }, new[] { ox + 0.5, oy, oz + 0.5 }, 0.05, 16);
                break;
            case "sphere": Sphere(part(new[] { 0.9, 0.5, 0.1 }, 0), ox, oy, oz, 0.3, 24); break;
            case "plate": Box(part(null, 0), ox, oy, oz, 3, 2, 0.01); break;
            case "glass": Box(part(new[] { 0.3, 0.6, 0.9 }, 0.8), ox, oy, oz, 1.2, 0.05, 1.8); break;
            case "black": Box(part(new double[] { 0, 0, 0 }, 0), ox, oy, oz, 1, 1, 1); break;
            case "stair": for (int i = 0; i < 6; i++) Box(l.Count == 0 ? part(new[] { 0.75, 0.70, 0.60 }, 0) : l[0], ox + 0.28 * i, oy, oz + 0.17 * i, 0.28, 1.2, 0.17); break;
            case "tiny-far": Box(part(new[] { 0.5, 0.1, 0.6 }, 0), ox, oy, oz, 0.02, 0.02, 0.01); break;
        }
        return l;
    }

    public static int Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var r = new MeshRenderer(TypeCatalogue.PictureWidth, TypeCatalogue.PictureHeight);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var n in Names)
        {
            double t0 = sw.Elapsed.TotalMilliseconds;
            var p = r.Render(Shape(n), null);
            Console.WriteLine(n + "\t" + (p.Png == null ? "none" : p.Png.Length + " bytes") + "\tcovered " + p.Covered + "\tshown " + p.LengthShown.ToString("0.000") + "\taxis " + p.AxisLength.ToString("0.000") +
                              "\t" + (sw.Elapsed.TotalMilliseconds - t0).ToString("0") + " ms");
            if (p.Png != null) File.WriteAllBytes(Path.Combine(folder, n + ".png"), p.Png);
        }
        var y = r.Render(Shape("panel").Select(m => { var q = new MeshPart { Colour = m.Colour }; for (int i = 0; i < m.Triangles.Count; i += 3) q.Triangles.AddRange(new[] { m.Triangles[i], m.Triangles[i + 2], -m.Triangles[i + 1] }); return q; }).ToList(), new double[] { 0, 1, 0 });
        File.WriteAllBytes(Path.Combine(folder, "panel-y-up.png"), y.Png);
        return 0;
    }

    /// <summary>What the plugin adds after reading: boxes (every 50th element at the place of the one before it) and the catalogue.</summary>
    public static void Extras(string[] args, ExportInput input)
    {
        Func<string, bool> on = a => Array.IndexOf(args, a) >= 0;
        input.ValueCounts = on("--counts");
        input.DataQuality = on("--quality");
        input.Position = on("--position");
        var o = new ExportOptions();
        if (input.DataQuality || input.Position)
            for (int i = 0; i < input.Elements.Count; i++)
            {
                int k = i % 50 == 49 ? i - 1 : i;
                double x = 650000 + k % 300 * 3.0, y = 4623000 + k / 300 * 3.0;
                input.Elements[i].Box = new[] { x, y, 470, x + 0.5, y + 0.4, 470.3 };
                if (input.Position) ElementPosition.Add(input.Elements[i]);
            }
        if (!on("--catalogue")) return;
        input.Catalogue = TypeCatalogue.Group(input, o);
        var r = new MeshRenderer(TypeCatalogue.PictureWidth, TypeCatalogue.PictureHeight);
        for (int i = 0; i < input.Catalogue.Count; i++)
        {
            var t = input.Catalogue[i];
            var p = r.Render(Shape(Names[i % Names.Length]), null);
            t.Png = p.Png;
            if (p.Png == null) { t.Note = "No 3D geometry"; continue; }
            t.PicturedRow = t.Rows[0];
            t.BoxSize = new[] { 0.5, 0.4, 0.3 };
            if (p.LengthShown < 1) t.Note = "Picture shows " + (p.LengthShown * p.AxisLength).ToString("0.00") + " m of " + p.AxisLength.ToString("0.00") + " m";
        }
    }

    private static void Quad(MeshPart p, double[] a, double[] b, double[] c, double[] d)
    {
        foreach (var v in new[] { a, b, c, a, c, d }) p.Triangles.AddRange(v);
    }

    private static void Box(MeshPart p, double x, double y, double z, double sx, double sy, double sz)
    {
        Func<int, int, int, double[]> v = (i, j, k) => new[] { x + i * sx, y + j * sy, z + k * sz };
        Quad(p, v(0, 0, 0), v(0, 1, 0), v(1, 1, 0), v(1, 0, 0)); Quad(p, v(0, 0, 1), v(1, 0, 1), v(1, 1, 1), v(0, 1, 1));
        Quad(p, v(0, 0, 0), v(1, 0, 0), v(1, 0, 1), v(0, 0, 1)); Quad(p, v(0, 1, 0), v(0, 1, 1), v(1, 1, 1), v(1, 1, 0));
        Quad(p, v(0, 0, 0), v(0, 0, 1), v(0, 1, 1), v(0, 1, 0)); Quad(p, v(1, 0, 0), v(1, 1, 0), v(1, 1, 1), v(1, 0, 1));
    }

    private static void Tube(MeshPart p, double[] a, double[] b, double r, int n)
    {
        double[] d = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
        double l = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        for (int i = 0; i < 3; i++) d[i] /= l;
        double[] h = Math.Abs(d[2]) < 0.9 ? new double[] { 0, 0, 1 } : new double[] { 1, 0, 0 };
        double[] u = { d[1] * h[2] - d[2] * h[1], d[2] * h[0] - d[0] * h[2], d[0] * h[1] - d[1] * h[0] };
        double ul = Math.Sqrt(u[0] * u[0] + u[1] * u[1] + u[2] * u[2]);
        for (int i = 0; i < 3; i++) u[i] /= ul;
        double[] w = { d[1] * u[2] - d[2] * u[1], d[2] * u[0] - d[0] * u[2], d[0] * u[1] - d[1] * u[0] };
        Func<double[], double, double[]> at = (c, t) => new[] { c[0] + r * (Math.Cos(t) * u[0] + Math.Sin(t) * w[0]), c[1] + r * (Math.Cos(t) * u[1] + Math.Sin(t) * w[1]), c[2] + r * (Math.Cos(t) * u[2] + Math.Sin(t) * w[2]) };
        for (int i = 0; i < n; i++)
        {
            double t0 = 2 * Math.PI * i / n, t1 = 2 * Math.PI * (i + 1) / n;
            Quad(p, at(a, t0), at(b, t0), at(b, t1), at(a, t1));
            foreach (var v in new[] { a, at(a, t1), at(a, t0), b, at(b, t0), at(b, t1) }) p.Triangles.AddRange(v);
        }
    }

    private static void Sphere(MeshPart p, double x, double y, double z, double r, int n)
    {
        Func<int, int, double[]> v = (i, j) =>
        {
            double a = Math.PI * i / n, b = 2 * Math.PI * j / n;
            return new[] { x + r * Math.Sin(a) * Math.Cos(b), y + r * Math.Sin(a) * Math.Sin(b), z + r * Math.Cos(a) };
        };
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) Quad(p, v(i, j), v(i + 1, j), v(i + 1, j + 1), v(i, j + 1));
    }
}

// Working fake of the Navisworks COM geometry API used by Export to IFC: every geometry node is one fragment with a
// local box (12 triangles) and a local-to-world matrix (translation in elements 12-14), paths are child-index chains,
// InwOaPath.Fragments() lists every fragment at or below the path (like Navisworks). FakeCom.TriangleCalls counts callbacks.
using System;
using System.Collections;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop.ComApi;

namespace Autodesk.Navisworks.Api
{
    public class FakeBox { public Point3D Min, Max; }

    public static class FakeCom
    {
        public static long TriangleCalls, FragmentsListed;
        public static readonly double[] Size = { 0.5, 0.4, 0.3 };
        private static readonly Dictionary<FakeNode, int[]> Paths = new Dictionary<FakeNode, int[]>();

        public static int[] PathOf(FakeNode n)
        {
            int[] p;
            if (Paths.TryGetValue(n, out p)) return p;
            if (n.Parent == null) p = new[] { 1 };
            else
            {
                var up = PathOf(n.Parent);
                p = new int[up.Length + 1];
                Array.Copy(up, p, up.Length);
                p[up.Length] = n.Parent.Kids.IndexOf(n);
            }
            Paths[n] = p;
            return p;
        }

        /// <summary>World position of a geometry node (deterministic, site-scale coordinates).</summary>
        public static double[] Position(FakeNode g)
        {
            return new[] { 650000 + (g.Id % 300) * 3.0, 4623000 + (g.Id / 300 % 300) * 3.0, 470 + (g.Id % 7) * 3.5 };
        }

        /// <summary>Turned elements (--turned): half of the geometry nodes stand at an angle, half of those also tilted.</summary>
        public static bool Turned;

        /// <summary>Local-to-world matrix of a geometry node (translation in elements 12-14).</summary>
        public static double[] MatrixOf(FakeNode g)
        {
            if (g.Place != null) return g.Place;
            var p = Position(g);
            int of = g.Parent == null ? g.Id : g.Parent.Id;
            if (!Turned || of % 4 < 2) return new[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, p[0], p[1], p[2], 1 };
            double a = (of % 24) * Math.PI / 12 + 0.1, t = of % 4 == 3 ? 0.4 : 0, c = Math.Cos(a), s = Math.Sin(a), ct = Math.Cos(t), st = Math.Sin(t);
            return new[] { c, s, 0, 0, -s * ct, c * ct, st, 0, s * st, -c * st, ct, 0, p[0], p[1], p[2], 1 };
        }

        /// <summary>World box of a geometry node (min x,y,z, max x,y,z): the eight corners through the matrix.</summary>
        public static double[] WorldBox(FakeNode g)
        {
            var m = MatrixOf(g);
            double[] b = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            if (g.Mesh != null)
            {
                for (int k = 0; k < g.Mesh.Count; k += 3)
                    for (int i = 0; i < 3; i++)
                    {
                        double v = m[i] * g.Mesh[k] + m[4 + i] * g.Mesh[k + 1] + m[8 + i] * g.Mesh[k + 2] + m[12 + i];
                        b[i] = Math.Min(b[i], v); b[i + 3] = Math.Max(b[i + 3], v);
                    }
                return b;
            }
            for (int k = 0; k < 8; k++)
                for (int i = 0; i < 3; i++)
                {
                    double v = m[i] * ((k & 1) * Size[0]) + m[4 + i] * ((k >> 1 & 1) * Size[1]) + m[8 + i] * ((k >> 2) * Size[2]) + m[12 + i];
                    b[i] = Math.Min(b[i], v); b[i + 3] = Math.Max(b[i + 3], v);
                }
            return b;
        }

        public static IEnumerable<FakeNode> GeometryUnder(FakeNode n)
        {
            var stack = new Stack<FakeNode>();
            stack.Push(n);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (x.HasGeometry) yield return x;
                for (int i = x.Kids.Count - 1; i >= 0; i--) stack.Push(x.Kids[i]);
            }
        }

        public static FakeBox BoxOf(FakeNode n)
        {
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
            bool any = false;
            foreach (var g in GeometryUnder(n))
            {
                any = true;
                var p = WorldBox(g);
                for (int i = 0; i < 3; i++) { lo[i] = Math.Min(lo[i], p[i]); hi[i] = Math.Max(hi[i], p[i + 3]); }
            }
            if (!any) return null;
            return new FakeBox { Min = new Point3D { X = lo[0], Y = lo[1], Z = lo[2] }, Max = new Point3D { X = hi[0], Y = hi[1], Z = hi[2] } };
        }
    }

    public sealed class FakeComPath : InwOaPath
    {
        internal FakeNode Node;
        public object ArrayData { get { return FakeCom.PathOf(Node).Clone(); } }
        public InwFragmentsColl Fragments() { return new FakeFragments { Node = Node }; }
    }

    public sealed class FakeFragments : InwFragmentsColl
    {
        internal FakeNode Node;
        public int Count { get { int n = 0; foreach (var g in FakeCom.GeometryUnder(Node)) n++; return n; } }
        public IEnumerator GetEnumerator()
        {
            foreach (var g in FakeCom.GeometryUnder(Node)) { FakeCom.FragmentsListed++; yield return new FakeFragment { Node = g }; }
        }
    }

    public sealed class FakeTransform : InwLTransform3f3 { internal double[] M; public object Matrix { get { return M.Clone(); } } }

    public sealed class FakeVertex : InwSimpleVertex
    {
        internal float[] C;
        public object coord { get { return C; } }
        public object normal { get { return null; } }
    }

    public sealed class FakeFragment : InwOaFragment3
    {
        internal FakeNode Node;
        public InwOaPath path { get { return new FakeComPath { Node = Node }; } }
        public object GetLocalToWorldMatrix()
        {
            return new FakeTransform { M = FakeCom.MatrixOf(Node) };
        }
        public void GenerateSimplePrimitives(nwEVertexProperty vertexProperties, InwSimplePrimitivesCB callback)
        {
            if (Node.Mesh != null)
            {
                Func<int, FakeVertex> at = i => new FakeVertex { C = new[] { (float)Node.Mesh[i], (float)Node.Mesh[i + 1], (float)Node.Mesh[i + 2] } };
                for (int i = 0; i + 8 < Node.Mesh.Count; i += 9) { FakeCom.TriangleCalls++; callback.Triangle(at(i), at(i + 3), at(i + 6)); }
                return;
            }
            double sx = FakeCom.Size[0], sy = FakeCom.Size[1], sz = FakeCom.Size[2];
            var v = new[] { new[] { 0.0, 0, 0 }, new[] { sx, 0, 0 }, new[] { sx, sy, 0 }, new[] { 0, sy, 0 },
                            new[] { 0.0, 0, sz }, new[] { sx, 0, sz }, new[] { sx, sy, sz }, new[] { 0, sy, sz } };
            int[] f = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };
            Func<int, FakeVertex> vx = i => new FakeVertex { C = new[] { (float)v[i][0], (float)v[i][1], (float)v[i][2] } };
            if (Node.LinesOnly)                                   // a cable drawn as lines: an open path and one loose segment
            {
                callback.Line(vx(0), vx(1)); callback.Line(vx(1), vx(2)); callback.Line(vx(2), vx(6)); callback.Line(vx(4), vx(5));
                return;
            }
            for (int t = 0; t < f.Length; t += 3) { FakeCom.TriangleCalls++; callback.Triangle(vx(f[t]), vx(f[t + 1]), vx(f[t + 2])); }
        }
    }
}

namespace Autodesk.Navisworks.Api.ComApi
{
    public static class ComApiBridge
    {
        public static InwOpState10 State => null;
        public static InwOaPath ToInwOaPath(ModelItem item) { return item == null ? null : new FakeComPath { Node = item.N }; }
    }
}

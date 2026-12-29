using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Reduces a heavy mesh while keeping its shape: vertex clustering - every vertex moves to the average of the vertices
    /// in its grid cell, triangles that collapse or repeat are dropped. The grid starts at 5 mm and doubles (to 80 mm at
    /// most, and never beyond 1/8 of the element's size) until the mesh has at most the allowed number of triangles;
    /// otherwise the element is written as its bounding box. Every vertex moves by less than one grid diagonal.
    /// </summary>
    public static class MeshSimplifier
    {
        /// <summary>Coarsest grid (m) still called "shape kept".</summary>
        public const double MaxGrid = 0.08;

        public sealed class Result
        {
            public List<double> Triangles;
            public double Grid;          // metres; 0 when replaced by the bounding box
            public bool AsBox;
        }

        public static Result Simplify(List<double> tris, int maxTriangles)
        {
            double[] b = Bounds(tris);
            double size = Math.Max(Math.Max(b[3] - b[0], b[4] - b[1]), b[5] - b[2]);
            // 5, 10, 20, 40, 80 mm - never coarser than 1/8 of the element: beyond that it is no longer "the shape"
            for (double grid = 0.005; grid <= Math.Min(size / 8, MaxGrid) + 1e-9; grid *= 2)
            {
                var r = Cluster(tris, grid);
                if (r.Count / 9 <= maxTriangles && r.Count > 0) return new Result { Triangles = r, Grid = grid };
            }
            return new Result { Triangles = BoxTriangles(b), AsBox = true };
        }

        /// <summary>
        /// Reduces an element in its own frame (axes: the element's axes in the world, null = the world axes) and counted from
        /// its own low corner, so every copy of one shape is reduced to the same shape; a box follows the element's direction.
        /// </summary>
        public static Result Reduce(List<double> tris, double[] axes, int maxTriangles, bool asBox)
        {
            double[] at = { tris[0], tris[1], tris[2] };
            List<double> t = Shift(tris, at, -1);
            if (axes != null) t = PlacedMesh.Turn(t, axes, false);
            double[] b = Bounds(t), low = { b[0] - 0.00137, b[1] - 0.00137, b[2] - 0.00137 };      // no vertex on a cell's border
            t = Shift(t, low, -1);
            Result r = asBox ? new Result { Triangles = BoxTriangles(Bounds(t)), AsBox = true } : Simplify(t, maxTriangles);
            t = Shift(r.Triangles, low, 1);
            if (axes != null) t = PlacedMesh.Turn(t, axes, true);
            r.Triangles = Shift(t, at, 1);
            return r;
        }

        private static List<double> Shift(List<double> pts, double[] by, int sign)
        {
            var r = new List<double>(pts.Count);
            for (int i = 0; i < pts.Count; i++) r.Add(pts[i] + sign * by[i % 3]);
            return r;
        }

        private struct Cell : IEquatable<Cell>
        {
            public long X, Y, Z;
            public bool Equals(Cell o) { return X == o.X && Y == o.Y && Z == o.Z; }
            public override bool Equals(object o) { return o is Cell && Equals((Cell)o); }
            public override int GetHashCode() { unchecked { return (int)(X * 73856093L ^ Y * 19349663L ^ Z * 83492791L); } }
        }

        /// <summary>One clustering pass at the given grid (metres).</summary>
        public static List<double> Cluster(List<double> tris, double grid)
        {
            var index = new Dictionary<Cell, int>();
            var sums = new List<double>();
            var counts = new List<int>();
            var corner = new int[tris.Count / 3];
            for (int v = 0; v < corner.Length; v++)
            {
                double x = tris[v * 3], y = tris[v * 3 + 1], z = tris[v * 3 + 2];
                var c = new Cell { X = (long)Math.Floor(x / grid), Y = (long)Math.Floor(y / grid), Z = (long)Math.Floor(z / grid) };
                int i;
                if (!index.TryGetValue(c, out i)) { i = counts.Count; index[c] = i; sums.Add(0); sums.Add(0); sums.Add(0); counts.Add(0); }
                sums[i * 3] += x; sums[i * 3 + 1] += y; sums[i * 3 + 2] += z; counts[i]++;
                corner[v] = i;
            }
            var seen = new HashSet<long>();
            var result = new List<double>();
            for (int t = 0; t + 2 < corner.Length; t += 3)
            {
                int a = corner[t], b = corner[t + 1], c = corner[t + 2];
                if (a == b || b == c || a == c) continue;                      // collapsed
                int lo = Math.Min(a, Math.Min(b, c)), hi = Math.Max(a, Math.Max(b, c)), mid = a + b + c - lo - hi;
                long key = ((long)lo * 2097152L + mid) * 2097152L + hi;         // same three cells = same triangle (either side)
                if (lo < 2097152 && hi < 2097152 && !seen.Add(key)) continue;
                foreach (int k in new[] { a, b, c })
                {
                    result.Add(sums[k * 3] / counts[k]); result.Add(sums[k * 3 + 1] / counts[k]); result.Add(sums[k * 3 + 2] / counts[k]);
                }
            }
            return result;
        }

        public static double[] Bounds(List<double> tris)
        {
            var b = new[] { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            for (int k = 0; k + 2 < tris.Count; k += 3)
                for (int d = 0; d < 3; d++) { b[d] = Math.Min(b[d], tris[k + d]); b[d + 3] = Math.Max(b[d + 3], tris[k + d]); }
            return b;
        }

        /// <summary>12 triangles of a box (min x,y,z, max x,y,z).</summary>
        public static List<double> BoxTriangles(double[] b)
        {
            var p = new[] { new[] { b[0], b[1], b[2] }, new[] { b[3], b[1], b[2] }, new[] { b[3], b[4], b[2] }, new[] { b[0], b[4], b[2] },
                            new[] { b[0], b[1], b[5] }, new[] { b[3], b[1], b[5] }, new[] { b[3], b[4], b[5] }, new[] { b[0], b[4], b[5] } };
            int[] f = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
            var t = new List<double>(108);
            foreach (int i in f) t.AddRange(p[i]);
            return t;
        }
    }
}

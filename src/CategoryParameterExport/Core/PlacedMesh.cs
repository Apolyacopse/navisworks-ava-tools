using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>A 128-bit content key (two independent 64-bit hashes): equal content = equal key.</summary>
    public struct ContentKey : IEquatable<ContentKey>
    {
        public ulong A, B;
        public static ContentKey Start { get { return new ContentKey { A = 14695981039346656037UL, B = 0x9E3779B97F4A7C15UL }; } }

        public ContentKey Add(long v)
        {
            unchecked
            {
                ulong x = (ulong)v;
                ulong a = (A ^ x) * 0xFF51AFD7ED558CCDUL; a ^= a >> 32;
                ulong b = (B + x) * 0xC4CEB9FE1A85EC53UL; b ^= b >> 29;
                return new ContentKey { A = a, B = b };
            }
        }

        public ContentKey Add(string s)
        {
            s = s ?? "";
            ContentKey k = Add(s.Length);
            for (int i = 0; i < s.Length; i++) k = k.Add(s[i]);
            return k;
        }

        public bool Equals(ContentKey o) { return A == o.A && B == o.B; }
        public override bool Equals(object o) { return o is ContentKey && Equals((ContentKey)o); }
        public override int GetHashCode() { return unchecked((int)(A ^ (A >> 32))); }
    }

    /// <summary>
    /// An element's mesh in its own frame: vertices as whole grid steps from the mesh's low corner, plus the placement
    /// (rotation + low corner) that puts it back into the world. Two copies of one family at different places and angles
    /// give the same <see cref="Key"/>, so a writer stores the shape once and places it many times.
    /// </summary>
    public sealed class PlacedMesh
    {
        /// <summary>x, y, z per vertex, in grid steps (metres = value x Tolerance).</summary>
        public List<long> Q = new List<long>();
        /// <summary>Three 0-based vertex indices per triangle.</summary>
        public List<int> Faces = new List<int>();
        /// <summary>The frame's axes in world coordinates (X axis, Y axis, Z axis: 9 numbers), or null = the world axes.</summary>
        public double[] Axes;
        /// <summary>World position (metres) of the frame's origin: the mesh's low corner in the frame.</summary>
        public double[] Position = new double[3];
        public double Tolerance;
        public int Degenerate;
        public ContentKey Key;

        // A value that falls exactly between two grid steps must round the same way in every copy although the copies'
        // world coordinates differ in the last digits: the limit is moved by a thousandth of a step.
        private const double HalfUp = 0.501;

        /// <summary>Null when no usable triangle is left.</summary>
        public static PlacedMesh Build(List<double> tris, double[] axes, double tol)
        {
            int n = tris.Count / 9 * 9;
            if (n == 0) return null;
            var m = new PlacedMesh { Axes = axes, Tolerance = tol };
            double ox = tris[0], oy = tris[1], oz = tris[2];          // near the mesh: no precision lost at 4,600,000 m
            var local = new double[n];
            double lx = double.MaxValue, ly = double.MaxValue, lz = double.MaxValue;
            for (int i = 0; i < n; i += 3)
            {
                double x = tris[i] - ox, y = tris[i + 1] - oy, z = tris[i + 2] - oz;
                if (axes != null)
                {
                    double u = axes[0] * x + axes[1] * y + axes[2] * z, v = axes[3] * x + axes[4] * y + axes[5] * z, w = axes[6] * x + axes[7] * y + axes[8] * z;
                    x = u; y = v; z = w;
                }
                local[i] = x; local[i + 1] = y; local[i + 2] = z;
                if (x < lx) lx = x;
                if (y < ly) ly = y;
                if (z < lz) lz = z;
            }
            m.Position[0] = ox + (axes == null ? lx : axes[0] * lx + axes[3] * ly + axes[6] * lz);
            m.Position[1] = oy + (axes == null ? ly : axes[1] * lx + axes[4] * ly + axes[7] * lz);
            m.Position[2] = oz + (axes == null ? lz : axes[2] * lx + axes[5] * ly + axes[8] * lz);

            var index = new Dictionary<long, int>();
            var c = new int[3];
            for (int t = 0; t < n; t += 9)
            {
                for (int k = 0; k < 3; k++)
                    c[k] = Vertex(m.Q, index, (long)Math.Floor((local[t + k * 3] - lx) / tol + HalfUp), (long)Math.Floor((local[t + k * 3 + 1] - ly) / tol + HalfUp),
                                  (long)Math.Floor((local[t + k * 3 + 2] - lz) / tol + HalfUp));
                if (c[0] == c[1] || c[1] == c[2] || c[0] == c[2]) { m.Degenerate++; continue; }
                m.Faces.Add(c[0]); m.Faces.Add(c[1]); m.Faces.Add(c[2]);
            }
            if (m.Faces.Count == 0) return null;
            ContentKey key = ContentKey.Start.Add(m.Q.Count).Add(m.Faces.Count);
            foreach (long q in m.Q) key = key.Add(q);
            foreach (int f in m.Faces) key = key.Add(f);
            m.Key = key;
            return m;
        }

        private static int Vertex(List<long> q, Dictionary<long, int> index, long x, long y, long z)
        {
            long key = unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));
            int i;
            while (index.TryGetValue(key, out i))
            {
                if (q[i * 3] == x && q[i * 3 + 1] == y && q[i * 3 + 2] == z) return i;
                key++;
            }
            i = q.Count / 3;
            q.Add(x); q.Add(y); q.Add(z);
            index[key] = i;
            return i;
        }

        /// <summary>True when the triangles bound a solid: every edge is used exactly twice, once in each direction.</summary>
        public bool IsClosed()
        {
            var edges = new HashSet<long>();
            for (int i = 0; i < Faces.Count; i++)
                if (!edges.Add(Edge(Faces[i], Faces[i % 3 == 2 ? i - 2 : i + 1]))) return false;
            for (int i = 0; i < Faces.Count; i++)
                if (!edges.Contains(Edge(Faces[i % 3 == 2 ? i - 2 : i + 1], Faces[i]))) return false;
            return true;
        }

        /// <summary>A key for the edge from vertex a to vertex b, spread over 64 bits (neighbouring numbers must not collide in a hash table).</summary>
        public static long Edge(int a, int b) { return unchecked((long)((((ulong)(uint)a << 32) | (uint)b) * 0x9E3779B97F4A7C15UL)); }

        /// <summary>
        /// The rotation of a local-to-world matrix as exact unit axes (X, Y, Z axis: 9 numbers); null when the matrix only
        /// moves and scales, and also when it mirrors, skews or scales unevenly - such a mesh is written in world axes.
        /// </summary>
        public static double[] AxesOf(double[] m, MeshTransform.Layout layout)
        {
            double ox, oy, oz;
            MeshTransform.Apply(m, layout, 0, 0, 0, out ox, out oy, out oz);
            var a = new double[9];
            var len = new double[3];
            for (int k = 0; k < 3; k++)
            {
                double x, y, z;
                MeshTransform.Apply(m, layout, k == 0 ? 1 : 0, k == 1 ? 1 : 0, k == 2 ? 1 : 0, out x, out y, out z);
                x -= ox; y -= oy; z -= oz;
                len[k] = Math.Sqrt(x * x + y * y + z * z);
                if (!(len[k] > 1e-9)) return null;
                a[k * 3] = x / len[k]; a[k * 3 + 1] = y / len[k]; a[k * 3 + 2] = z / len[k];
            }
            if (Math.Abs(len[1] / len[0] - 1) > 1e-4 || Math.Abs(len[2] / len[0] - 1) > 1e-4) return null;
            if (Math.Abs(Dot(a, 0, a, 3)) > 1e-4 || Math.Abs(Dot(a, 0, a, 6)) > 1e-4 || Math.Abs(Dot(a, 3, a, 6)) > 1e-4) return null;
            // exact right-handed axes (Gram-Schmidt): the matrix may carry single-precision numbers
            double[] z1 = { a[6], a[7], a[8] };
            Unit(z1);
            double d = a[0] * z1[0] + a[1] * z1[1] + a[2] * z1[2];
            double[] x1 = { a[0] - d * z1[0], a[1] - d * z1[1], a[2] - d * z1[2] };
            Unit(x1);
            double[] y1 = { z1[1] * x1[2] - z1[2] * x1[1], z1[2] * x1[0] - z1[0] * x1[2], z1[0] * x1[1] - z1[1] * x1[0] };
            if (y1[0] * a[3] + y1[1] * a[4] + y1[2] * a[5] < 0) return null;                    // mirrored
            if (x1[0] > 1 - 1e-12 && y1[1] > 1 - 1e-12) return null;                             // no rotation
            return new[] { x1[0], x1[1], x1[2], y1[0], y1[1], y1[2], z1[0], z1[1], z1[2] };
        }

        private static double Dot(double[] a, int i, double[] b, int j) { return a[i] * b[j] + a[i + 1] * b[j + 1] + a[i + 2] * b[j + 2]; }

        private static void Unit(double[] v)
        {
            double l = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            for (int i = 0; i < 3; i++) v[i] /= l;
        }

        /// <summary>World points (x, y, z one after another) turned into the frame (inverse = false) or back (true), about the world origin.</summary>
        public static List<double> Turn(List<double> pts, double[] axes, bool inverse)
        {
            var r = new List<double>(pts.Count);
            for (int i = 0; i + 2 < pts.Count; i += 3)
            {
                double x = pts[i], y = pts[i + 1], z = pts[i + 2];
                if (!inverse) { r.Add(axes[0] * x + axes[1] * y + axes[2] * z); r.Add(axes[3] * x + axes[4] * y + axes[5] * z); r.Add(axes[6] * x + axes[7] * y + axes[8] * z); }
                else { r.Add(axes[0] * x + axes[3] * y + axes[6] * z); r.Add(axes[1] * x + axes[4] * y + axes[7] * z); r.Add(axes[2] * x + axes[5] * y + axes[8] * z); }
            }
            return r;
        }
    }
}

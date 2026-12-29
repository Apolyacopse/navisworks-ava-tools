using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Autodesk.Navisworks.Api;
using AvaTools.CategoryParameterExport.Core;
using ComApi = Autodesk.Navisworks.Api.Interop.ComApi;
using ComBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Triangles of a model item through the Navisworks COM API (the .NET API has no geometry access): every fragment
    /// whose path lies at or below the item - minus the subtrees of its child elements, which are exported on their
    /// own - with its triangles in fragment-local coordinates and its local-to-world matrix. Must run on the UI thread.
    /// </summary>
    internal static class IfcGeometryReader
    {
        internal sealed class Fragment
        {
            public readonly List<double> Local = new List<double>();   // 9 numbers per triangle
            public readonly List<double> Lines = new List<double>();   // 6 numbers per segment
            /// <summary>The points that place the fragment: its triangles, or its lines when it has none.</summary>
            public List<double> Points { get { return Local.Count > 0 ? Local : Lines; } }
            public double[] Matrix;                                    // 16 numbers, layout decided by the caller
        }

        internal sealed class ReadResult
        {
            public readonly List<Fragment> Fragments = new List<Fragment>();
            public int OtherInstances;      // fragments of other paths (shared geometry) skipped
            public int Excluded;            // fragments under child elements, left to those elements
            public bool TooMany;            // more than the limit: the caller treats the item as a container
            public int Triangles;
        }

        /// <summary>Path of an item in the COM API (its index chain), or null.</summary>
        public static int[] PathOf(ModelItem item)
        {
            ComApi.InwOaPath path = null;
            try
            {
                path = ComBridge.ToInwOaPath(item);
                return path == null ? null : Ints(path.ArrayData);
            }
            catch
            {
                return null;
            }
            finally
            {
                Release(path);
            }
        }

        /// <summary>
        /// Reads the item's own geometry. Fragments are listed first (cheap) and counted: above
        /// <paramref name="maxFragments"/> nothing is generated and <see cref="ReadResult.TooMany"/> is set, so a container
        /// that carries a GUID (a file or assembly node) is never read as one giant element. Cancel is checked between fragments.
        /// </summary>
        public static ReadResult Read(ModelItem item, IList<int[]> exclude, int maxFragments, Func<bool> canceled)
        {
            var r = new ReadResult();
            ComApi.InwOaPath path = ComBridge.ToInwOaPath(item);
            if (path == null) return r;
            var own = new List<ComApi.InwOaFragment3>();
            try
            {
                int[] mine = Ints(path.ArrayData);
                int listed = 0;
                foreach (ComApi.InwOaFragment3 frag in path.Fragments())
                {
                    if ((++listed & 255) == 0 && canceled()) throw new ExportCanceledException();
                    int[] fp = null;
                    ComApi.InwOaPath fpath = null;
                    try { fpath = frag.path; fp = fpath == null ? null : Ints(fpath.ArrayData); } finally { Release(fpath); }
                    // Shared (instanced) geometry lists the fragments of every instance: keep only those under this item.
                    if (mine != null && fp != null && !StartsWith(fp, mine)) { r.OtherInstances++; Release(frag); continue; }
                    if (fp != null && exclude != null && Under(fp, exclude)) { r.Excluded++; Release(frag); continue; }
                    own.Add(frag);
                    if (own.Count > maxFragments) { r.TooMany = true; return r; }
                }
                for (int i = 0; i < own.Count; i++)
                {
                    if (canceled()) throw new ExportCanceledException();
                    var frag = own[i];
                    var f = new Fragment();
                    object ltwObj = frag.GetLocalToWorldMatrix();
                    var ltw = (ComApi.InwLTransform3f3)ltwObj;
                    f.Matrix = Doubles(ltw.Matrix, 16);
                    Release(ltw);
                    frag.GenerateSimplePrimitives(ComApi.nwEVertexProperty.eNORMAL, new Collector(f.Local, f.Lines));
                    if (f.Matrix != null && f.Points.Count > 0) { r.Fragments.Add(f); r.Triangles += f.Local.Count / 9; }
                }
                // lines beside a surface are its edges or axis; lines alone are the element
                if (r.Triangles > 0) r.Fragments.RemoveAll(f => f.Local.Count == 0);
                return r;
            }
            finally
            {
                foreach (var f in own) Release(f);
                Release(path);
            }
        }

        private sealed class Collector : ComApi.InwSimplePrimitivesCB
        {
            private readonly List<double> _t;
            private readonly List<double> _l;
            public Collector(List<double> t, List<double> l) { _t = t; _l = l; }
            public void Line(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2)
            {
                try
                {
                    if (_t.Count > 0) return;
                    double[] a = Doubles(v1.coord, 3), b = Doubles(v2.coord, 3);
                    if (a == null || b == null) return;
                    _l.AddRange(a); _l.AddRange(b);
                }
                finally { Release(v1); Release(v2); }
            }
            public void Point(ComApi.InwSimpleVertex v1) { Release(v1); }
            public void SnapPoint(ComApi.InwSimpleVertex v1) { Release(v1); }
            public void Triangle(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2, ComApi.InwSimpleVertex v3)
            {
                try
                {
                    double[] a = Doubles(v1.coord, 3), b = Doubles(v2.coord, 3), c = Doubles(v3.coord, 3);
                    if (a == null || b == null || c == null) return;
                    _t.AddRange(a); _t.AddRange(b); _t.AddRange(c);
                }
                finally
                {
                    // One COM wrapper per vertex: release now, or millions wait for the finalizer (slows everything).
                    Release(v1); Release(v2); Release(v3);
                }
            }
        }

        private static bool Under(int[] path, IList<int[]> prefixes)
        {
            foreach (var p in prefixes) if (p != null && StartsWith(path, p)) return true;
            return false;
        }

        /// <summary>A COM SAFEARRAY (any lower bound) of numbers as doubles; null when shorter than <paramref name="n"/>.</summary>
        private static double[] Doubles(object o, int n)
        {
            var a = o as Array;
            if (a == null || a.Length < n) return null;
            int lb = a.GetLowerBound(0);
            var r = new double[n];
            for (int i = 0; i < n; i++) r[i] = Convert.ToDouble(a.GetValue(lb + i));
            return r;
        }

        private static int[] Ints(object o)
        {
            var a = o as Array;
            if (a == null) return null;
            int lb = a.GetLowerBound(0);
            var r = new int[a.Length];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToInt32(a.GetValue(lb + i));
            return r;
        }

        private static bool StartsWith(int[] a, int[] prefix)
        {
            if (a.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++) if (a[i] != prefix[i]) return false;
            return true;
        }

        private static void Release(object com)
        {
            try { if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); } catch { }
        }
    }
}

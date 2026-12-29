using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Local-to-world matrices from the Navisworks COM API come as 16 numbers whose layout (translation in elements
    /// 12-14, or in 3 / 7 / 11) is not documented in the .NET help. Both layouts are tried on the first elements and the
    /// one whose triangles fit the element's own Navisworks bounding box is used; every element is checked again.
    /// </summary>
    public static class MeshTransform
    {
        public enum Layout { TranslationLast, TranslationColumn }

        /// <summary>Applies the 16-number matrix (layout as given) to x, y, z.</summary>
        public static void Apply(double[] m, Layout layout, double x, double y, double z, out double ox, out double oy, out double oz)
        {
            if (layout == Layout.TranslationLast)
            {
                // column vectors stored one after another: x' = m0 x + m4 y + m8 z + m12
                ox = m[0] * x + m[4] * y + m[8] * z + m[12];
                oy = m[1] * x + m[5] * y + m[9] * z + m[13];
                oz = m[2] * x + m[6] * y + m[10] * z + m[14];
            }
            else
            {
                // rows stored one after another: x' = m0 x + m1 y + m2 z + m3
                ox = m[0] * x + m[1] * y + m[2] * z + m[3];
                oy = m[4] * x + m[5] * y + m[6] * z + m[7];
                oz = m[8] * x + m[9] * y + m[10] * z + m[11];
            }
        }

        /// <summary>Bounding box (min x,y,z, max x,y,z) of local points after the matrix.</summary>
        public static double[] Box(IList<double> local, double[] m, Layout layout)
        {
            var b = new[] { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            for (int i = 0; i + 2 < local.Count; i += 3)
            {
                double x, y, z;
                Apply(m, layout, local[i], local[i + 1], local[i + 2], out x, out y, out z);
                b[0] = Math.Min(b[0], x); b[1] = Math.Min(b[1], y); b[2] = Math.Min(b[2], z);
                b[3] = Math.Max(b[3], x); b[4] = Math.Max(b[4], y); b[5] = Math.Max(b[5], z);
            }
            return b;
        }

        /// <summary>Largest corner distance between two boxes (same units).</summary>
        public static double Distance(double[] a, double[] b)
        {
            double d = 0;
            for (int i = 0; i < 6; i++) d = Math.Max(d, Math.Abs(a[i] - b[i]));
            return d;
        }

        /// <summary>
        /// The mesh box lies inside the Navisworks box (grown by 1 % of its size + 1 mm) and is at least half its size.
        /// For a rotated element Navisworks' box can be larger than the mesh (the box of a rotated box), so equality is
        /// too strict - 1.14.1 flagged 890 of 80,272 elements with a median size ratio of exactly 1, consistent with that.
        /// A wrong matrix layout still fails: the mesh lands elsewhere.
        /// </summary>
        public static bool Inside(double[] mesh, double[] expected, double unitToMetre)
        {
            double size = Math.Max(Math.Max(expected[3] - expected[0], expected[4] - expected[1]), expected[5] - expected[2]);
            double tol = 0.01 * size + 0.001 / Math.Max(unitToMetre, 1e-12);
            for (int i = 0; i < 3; i++)
                if (mesh[i] < expected[i] - tol || mesh[i + 3] > expected[i + 3] + tol) return false;
            double meshSize = Math.Max(Math.Max(mesh[3] - mesh[0], mesh[4] - mesh[1]), mesh[5] - mesh[2]);
            return meshSize >= 0.5 * size - tol;
        }

        /// <summary>A mesh box matches the expected box when every corner is within 1 % of the box size + 1 mm (in metres).</summary>
        public static bool Matches(double[] mesh, double[] expected, double unitToMetre)
        {
            double size = Math.Max(Math.Max(expected[3] - expected[0], expected[4] - expected[1]), expected[5] - expected[2]);
            return Distance(mesh, expected) <= 0.01 * size + 0.001 / Math.Max(unitToMetre, 1e-12);
        }
    }
}

using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// The lines of an element that has no surface (a cable, symbol or axis drawn as lines in a DWG): segments that follow
    /// each other are joined into polylines, points on the export grid counted from the element's low corner.
    /// </summary>
    public sealed class LineSet
    {
        /// <summary>World position (metres) of the low corner.</summary>
        public readonly double[] Position = { double.MaxValue, double.MaxValue, double.MaxValue };
        /// <summary>Polylines: x, y, z per point in grid steps from <see cref="Position"/>, two points or more.</summary>
        public readonly List<List<long>> Chains = new List<List<long>>();
        public double Tolerance;

        /// <param name="segments">x, y, z of start and end per segment (metres).</param>
        /// <returns>Null when every segment is shorter than the grid.</returns>
        public static LineSet Build(List<double> segments, double tol)
        {
            var s = new LineSet { Tolerance = tol };
            int n = segments.Count / 6 * 6;
            for (int i = 0; i < n; i++) s.Position[i % 3] = Math.Min(s.Position[i % 3], segments[i]);
            List<long> chain = null;
            var p = new long[6];
            for (int i = 0; i < n; i += 6)
            {
                for (int k = 0; k < 6; k++) p[k] = (long)Math.Round((segments[i + k] - s.Position[k % 3]) / tol);
                if (p[0] == p[3] && p[1] == p[4] && p[2] == p[5]) continue;
                int c = chain == null ? 0 : chain.Count;
                if (chain == null || chain[c - 3] != p[0] || chain[c - 2] != p[1] || chain[c - 1] != p[2])
                {
                    chain = new List<long> { p[0], p[1], p[2] };
                    s.Chains.Add(chain);
                }
                chain.Add(p[3]); chain.Add(p[4]); chain.Add(p[5]);
            }
            return s.Chains.Count == 0 ? null : s;
        }
    }
}

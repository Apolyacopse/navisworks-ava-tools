using System;
using System.Collections.Generic;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>One category's override colour (0-255 per channel).</summary>
    public struct PaletteColor
    {
        public byte R, G, B;
        public string Hex { get { return "#" + R.ToString("X2") + G.ToString("X2") + B.ToString("X2"); } }
    }

    /// <summary>
    /// Override colours for categories, as different from each other as possible: a pool of mid-to-bright colours
    /// (72 hues x 3 saturations x 3 brightnesses - never grey, never near-black) and farthest-point selection in the
    /// CIE Lab colour space, so each new colour is the one farthest from every colour already used.
    /// </summary>
    public static class CategoryPalette
    {
        private static readonly double[] Sat = { 0.95, 0.75, 0.60 };
        private static readonly double[] Val = { 0.95, 0.80, 0.65 };
        private static List<PaletteColor> _pool;
        private static List<double[]> _poolLab;

        /// <summary>
        /// Random: the first colour is picked at random (<paramref name="seed"/>), so every run gives a new set.
        /// Fixed: always the same start, so the same set of categories gets the same colours in every run.
        /// Categories are coloured in A-Z order.
        /// </summary>
        public static Dictionary<string, PaletteColor> Assign(IEnumerable<string> categories, bool fixedColours, int seed)
        {
            var list = categories.Distinct(StringComparer.Ordinal)
                                 .OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ThenBy(c => c, StringComparer.Ordinal).ToList();
            BuildPool();
            int n = _pool.Count;
            var minDist = new double[n];
            for (int k = 0; k < n; k++) minDist[k] = double.MaxValue;
            var used = new bool[n];
            var map = new Dictionary<string, PaletteColor>(StringComparer.Ordinal);
            int pick = fixedColours ? 0 : new Random(seed).Next(n);
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    pick = -1;
                    double best = -1;
                    for (int k = 0; k < n; k++)
                        if (!used[k] && minDist[k] > best) { best = minDist[k]; pick = k; }
                    if (pick < 0) { for (int k = 0; k < n; k++) used[k] = false; pick = i % n; }   // more categories than pool colours
                }
                used[pick] = true;
                map[list[i]] = _pool[pick];
                double[] a = _poolLab[pick];
                for (int k = 0; k < n; k++)
                {
                    double[] b = _poolLab[k];
                    double d = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));
                    if (d < minDist[k]) minDist[k] = d;
                }
            }
            return map;
        }

        private static void BuildPool()
        {
            if (_pool != null) return;
            var pool = new List<PaletteColor>();
            var lab = new List<double[]>();
            for (int h = 0; h < 72; h++)
                for (int s = 0; s < Sat.Length; s++)
                    for (int v = 0; v < Val.Length; v++)
                    {
                        var c = FromHsv(h / 72.0, Sat[s], Val[v]);
                        pool.Add(c);
                        lab.Add(Lab(c));
                    }
            _poolLab = lab;
            _pool = pool;
        }

        /// <summary>sRGB (D65) to CIE L*a*b*.</summary>
        public static double[] Lab(PaletteColor c)
        {
            Func<double, double> lin = x => { x /= 255.0; return x > 0.04045 ? Math.Pow((x + 0.055) / 1.055, 2.4) : x / 12.92; };
            double r = lin(c.R), g = lin(c.G), b = lin(c.B);
            double x1 = (r * 0.4124 + g * 0.3576 + b * 0.1805) / 0.95047, y1 = r * 0.2126 + g * 0.7152 + b * 0.0722, z1 = (r * 0.0193 + g * 0.1192 + b * 0.9505) / 1.08883;
            Func<double, double> f = t => t > 0.008856 ? Math.Pow(t, 1.0 / 3.0) : 7.787 * t + 16.0 / 116.0;
            return new[] { 116 * f(y1) - 16, 500 * (f(x1) - f(y1)), 200 * (f(y1) - f(z1)) };
        }

        public static PaletteColor FromHsv(double h, double s, double v)
        {
            double r, g, b;
            double hh = (h % 1.0) * 6.0;
            int i = (int)Math.Floor(hh);
            double f = hh - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            switch (i % 6)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return new PaletteColor { R = (byte)Math.Round(r * 255), G = (byte)Math.Round(g * 255), B = (byte)Math.Round(b * 255) };
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>One coloured body of an element: triangles (9 numbers each, one coordinate system for all parts) and its colour.</summary>
    public sealed class MeshPart
    {
        public List<double> Triangles = new List<double>();
        /// <summary>Red, green, blue 0..1; null = neutral grey.</summary>
        public double[] Colour;
        /// <summary>0 = opaque .. 1 = invisible (drawn paler, never see-through).</summary>
        public double Transparency;
    }

    public sealed class RenderedPicture
    {
        /// <summary>The PNG file, or null when there was nothing to draw.</summary>
        public byte[] Png;
        /// <summary>A long, thin element is pictured by its first piece: share of its length that is shown (1 = all of it).</summary>
        public double LengthShown = 1;
        /// <summary>Length along the element's own axis, in the unit of the triangles.</summary>
        public double AxisLength;
        /// <summary>Pixels of the final picture the element covers.</summary>
        public int Covered;
    }

    /// <summary>
    /// Draws the triangles of ONE element as a small isometric picture on white: shaded in its own colours, with dark lines
    /// at its outline and sharp edges, filling the frame. No graphics library, no view and no camera of Navisworks: the
    /// model is not touched, and nothing else can be in the picture. Direction: from the south-east, 35 degrees above.
    /// Not thread-safe; one instance reuses its buffers for every picture.
    /// </summary>
    public sealed class MeshRenderer
    {
        /// <summary>An element longer than this many times its thickness is pictured by a piece of it.</summary>
        public const double LongRatio = 14;
        /// <summary>Length of that piece, in thicknesses.</summary>
        public const double PieceRatio = 8;

        private const int SuperSample = 2;
        private const double Margin = 0.05;
        private const double SharpEdge = 0.64;           // cosine of 50 degrees: facets of a pipe stay smooth, box corners get a line

        private readonly int _w, _h, _sw, _sh;
        private readonly float[] _z;
        private readonly int[] _id;
        private readonly bool[] _edge;

        public MeshRenderer(int width, int height)
        {
            _w = width; _h = height; _sw = width * SuperSample; _sh = height * SuperSample;
            _z = new float[_sw * _sh];
            _id = new int[_sw * _sh];
            _edge = new bool[_sw * _sh];
        }

        private struct Tri
        {
            public float X0, Y0, Z0, X1, Y1, Z1, X2, Y2, Z2;    // supersampled pixels; Z grows away from the viewer
            public float Nx, Ny, Nz;                             // towards the viewer
            public float Dx, Dy;                                 // change of Z per pixel
            public byte R, G, B;
        }

        /// <param name="up">The model's up direction; null = Z.</param>
        public RenderedPicture Render(IList<MeshPart> parts, double[] up)
        {
            var result = new RenderedPicture();
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
            foreach (var p in parts)
                for (int i = 0; i + 2 < p.Triangles.Count; i += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        double v = p.Triangles[i + k];
                        if (double.IsNaN(v) || double.IsInfinity(v)) return result;
                        if (v < lo[k]) lo[k] = v;
                        if (v > hi[k]) hi[k] = v;
                    }
            if (lo[0] > hi[0]) return result;
            double[] c = { (lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, (lo[2] + hi[2]) / 2 };
            double size = Math.Max(hi[0] - lo[0], Math.Max(hi[1] - lo[1], hi[2] - lo[2]));
            if (size <= 0) return result;

            // ---- relative to the centre (site coordinates are large) and, for a long thin element, cut to its first piece
            var local = new List<double[]>(parts.Count);
            foreach (var p in parts)
            {
                var t = new double[p.Triangles.Count - p.Triangles.Count % 9];
                for (int i = 0; i < t.Length; i++) t[i] = p.Triangles[i] - c[i % 3];
                local.Add(t);
            }
            double[] axis = LongAxis(local);
            double aMin = double.MaxValue, aMax = double.MinValue, thick = 0;
            Extent(local, axis, ref aMin, ref aMax, ref thick);
            result.AxisLength = aMax - aMin;
            if (thick > 0 && aMax - aMin > LongRatio * thick)
            {
                double keep = PieceRatio * thick, cut = aMin + keep;
                for (int i = 0; i < local.Count; i++) local[i] = Clip(local[i], axis, cut);
                result.LengthShown = keep / (aMax - aMin);
            }

            // ---- camera: orthographic, looking north-west and down
            double[] u = Unit(up ?? new double[] { 0, 0, 1 });
            double[] ax, ay;                                      // the two ground directions for this up direction
            if (Math.Abs(u[2]) > 0.9) { ax = new double[] { 1, 0, 0 }; ay = Cross(u, ax); }
            else if (Math.Abs(u[1]) > 0.9) { ax = new double[] { 1, 0, 0 }; ay = Cross(u, ax); }
            else { ax = new double[] { 0, 1, 0 }; ay = Cross(u, ax); }
            double[] fwd = Unit(new[] { -ax[0] + ay[0] - u[0], -ax[1] + ay[1] - u[1], -ax[2] + ay[2] - u[2] });
            double[] right = Unit(Cross(fwd, u));
            double[] top = Cross(right, fwd);
            double[] light = Unit(new[] { 0.35 * ax[0] - 0.55 * ay[0] + 0.85 * u[0], 0.35 * ax[1] - 0.55 * ay[1] + 0.85 * u[1], 0.35 * ax[2] - 0.55 * ay[2] + 0.85 * u[2] });

            double sx0 = double.MaxValue, sx1 = double.MinValue, sy0 = double.MaxValue, sy1 = double.MinValue;
            foreach (var t in local)
                for (int i = 0; i < t.Length; i += 3)
                {
                    double x = t[i] * right[0] + t[i + 1] * right[1] + t[i + 2] * right[2], y = t[i] * top[0] + t[i + 1] * top[1] + t[i + 2] * top[2];
                    if (x < sx0) sx0 = x; if (x > sx1) sx1 = x;
                    if (y < sy0) sy0 = y; if (y > sy1) sy1 = y;
                }
            if (sx0 > sx1) return result;
            double scale = Math.Min(_sw * (1 - 2 * Margin) / Math.Max(sx1 - sx0, 1e-9 * size), _sh * (1 - 2 * Margin) / Math.Max(sy1 - sy0, 1e-9 * size));
            double ox = _sw / 2.0 - scale * (sx0 + sx1) / 2, oy = _sh / 2.0 + scale * (sy0 + sy1) / 2;

            var tris = new List<Tri>();
            for (int pi = 0; pi < local.Count; pi++)
            {
                var t = local[pi];
                double[] col = parts[pi].Colour ?? new[] { 0.72, 0.72, 0.74 };
                double fade = 0.6 * Math.Max(0, Math.Min(1, double.IsNaN(parts[pi].Transparency) ? 0 : parts[pi].Transparency));
                for (int i = 0; i + 8 < t.Length; i += 9)
                {
                    double[] e1 = { t[i + 3] - t[i], t[i + 4] - t[i + 1], t[i + 5] - t[i + 2] }, e2 = { t[i + 6] - t[i], t[i + 7] - t[i + 1], t[i + 8] - t[i + 2] };
                    double[] n = Cross(e1, e2);
                    double len = Math.Sqrt(Dot(n, n));
                    if (!(len > 0)) continue;
                    n[0] /= len; n[1] /= len; n[2] /= len;
                    if (Dot(n, fwd) > 0) { n[0] = -n[0]; n[1] = -n[1]; n[2] = -n[2]; }     // both sides of a surface are drawn
                    double shade = 0.52 + 0.48 * Math.Max(0, Dot(n, light));
                    var q = new Tri { Nx = (float)n[0], Ny = (float)n[1], Nz = (float)n[2] };
                    q.X0 = (float)(ox + scale * Dot3(t, i, right)); q.Y0 = (float)(oy - scale * Dot3(t, i, top)); q.Z0 = (float)(scale * Dot3(t, i, fwd));
                    q.X1 = (float)(ox + scale * Dot3(t, i + 3, right)); q.Y1 = (float)(oy - scale * Dot3(t, i + 3, top)); q.Z1 = (float)(scale * Dot3(t, i + 3, fwd));
                    q.X2 = (float)(ox + scale * Dot3(t, i + 6, right)); q.Y2 = (float)(oy - scale * Dot3(t, i + 6, top)); q.Z2 = (float)(scale * Dot3(t, i + 6, fwd));
                    q.R = Shade(col[0], shade, fade); q.G = Shade(col[1], shade, fade); q.B = Shade(col[2], shade, fade);
                    tris.Add(q);
                }
            }
            if (tris.Count == 0) return result;

            // ---- depth buffer
            for (int i = 0; i < _z.Length; i++) { _z[i] = float.MaxValue; _id[i] = -1; _edge[i] = false; }
            var arr = tris.ToArray();
            for (int i = 0; i < arr.Length; i++) Fill(ref arr[i], i);

            // ---- lines: outline, sharp edges, one part in front of another
            float jump = (float)(0.006 * Math.Max(_sw, _sh));
            for (int y = 0; y < _sh; y++)
                for (int x = 0; x < _sw; x++)
                {
                    int p = y * _sw + x;
                    if (x + 1 < _sw && Line(arr, p, p + 1, jump, true)) Mark(p, p + 1);
                    if (y + 1 < _sh && Line(arr, p, p + _sw, jump, false)) Mark(p, p + _sw);
                }

            var rgb = new byte[_w * _h * 3];
            for (int y = 0; y < _h; y++)
                for (int x = 0; x < _w; x++)
                {
                    int r = 0, g = 0, b = 0, hit = 0;
                    for (int dy = 0; dy < SuperSample; dy++)
                        for (int dx = 0; dx < SuperSample; dx++)
                        {
                            int p = (y * SuperSample + dy) * _sw + x * SuperSample + dx, id = _id[p];
                            if (id < 0) { r += 255; g += 255; b += 255; continue; }
                            hit++;
                            var q = arr[id];
                            if (_edge[p]) { r += q.R * 3 / 10; g += q.G * 3 / 10; b += q.B * 3 / 10; }
                            else { r += q.R; g += q.G; b += q.B; }
                        }
                    if (hit > 0) result.Covered++;
                    const int n = SuperSample * SuperSample;
                    int o = (y * _w + x) * 3;
                    rgb[o] = (byte)(r / n); rgb[o + 1] = (byte)(g / n); rgb[o + 2] = (byte)(b / n);
                }
            if (result.Covered > 0) result.Png = PngWriter.Encode(rgb, _w, _h);
            return result;
        }

        private void Mark(int a, int b) { if (_id[a] >= 0) _edge[a] = true; if (_id[b] >= 0) _edge[b] = true; }

        private bool Line(Tri[] t, int a, int b, float jump, bool horizontal)
        {
            int ia = _id[a], ib = _id[b];
            if (ia == ib) return false;
            if (ia < 0 || ib < 0) return true;
            if (t[ia].Nx * t[ib].Nx + t[ia].Ny * t[ib].Ny + t[ia].Nz * t[ib].Nz < SharpEdge) return true;
            // the depth this surface would have at the neighbour, from either side
            float d = _z[b] - _z[a];
            return Math.Abs(d - (horizontal ? t[ia].Dx : t[ia].Dy)) > jump && Math.Abs(d - (horizontal ? t[ib].Dx : t[ib].Dy)) > jump;
        }

        private void Fill(ref Tri t, int id)
        {
            double area = ((double)t.X1 - t.X0) * ((double)t.Y2 - t.Y0) - ((double)t.X2 - t.X0) * ((double)t.Y1 - t.Y0);
            if (Math.Abs(area) < 1e-9) return;                                   // seen edge-on
            double dzdx = (((double)t.Z1 - t.Z0) * ((double)t.Y2 - t.Y0) - ((double)t.Z2 - t.Z0) * ((double)t.Y1 - t.Y0)) / area;
            double dzdy = (((double)t.X1 - t.X0) * ((double)t.Z2 - t.Z0) - ((double)t.X2 - t.X0) * ((double)t.Z1 - t.Z0)) / area;
            t.Dx = (float)dzdx; t.Dy = (float)dzdy;
            int y0 = Math.Max(0, (int)Math.Ceiling(Math.Min(t.Y0, Math.Min(t.Y1, t.Y2)) - 0.5)), y1 = Math.Min(_sh - 1, (int)Math.Floor(Math.Max(t.Y0, Math.Max(t.Y1, t.Y2)) - 0.5));
            float zMin = Math.Min(t.Z0, Math.Min(t.Z1, t.Z2)), zMax = Math.Max(t.Z0, Math.Max(t.Z1, t.Z2));
            for (int y = y0; y <= y1; y++)
            {
                double yc = y + 0.5, xa = double.MaxValue, xb = double.MinValue;
                Cross(t.X0, t.Y0, t.X1, t.Y1, yc, ref xa, ref xb);
                Cross(t.X1, t.Y1, t.X2, t.Y2, yc, ref xa, ref xb);
                Cross(t.X2, t.Y2, t.X0, t.Y0, yc, ref xa, ref xb);
                if (xa > xb) continue;
                int x0 = Math.Max(0, (int)Math.Ceiling(xa - 0.5)), x1 = Math.Min(_sw - 1, (int)Math.Floor(xb - 0.5));
                for (int x = x0; x <= x1; x++)
                {
                    float z = (float)(t.Z0 + dzdx * (x + 0.5 - t.X0) + dzdy * (yc - t.Y0));
                    if (z < zMin) z = zMin; else if (z > zMax) z = zMax;         // a sliver's slope must not throw it to the front
                    int p = y * _sw + x;
                    if (z < _z[p]) { _z[p] = z; _id[p] = id; }
                }
            }
        }

        /// <summary>Where the edge a-b passes the row y.</summary>
        private static void Cross(double ax, double ay, double bx, double by, double y, ref double lo, ref double hi)
        {
            if ((ay > y && by > y) || (ay < y && by < y)) return;
            if (ay == by) { lo = Math.Min(lo, Math.Min(ax, bx)); hi = Math.Max(hi, Math.Max(ax, bx)); return; }
            double x = ax + (bx - ax) * (y - ay) / (by - ay);
            if (x < lo) lo = x;
            if (x > hi) hi = x;
        }

        /// <summary>Longest direction of the mesh (power iteration on the scatter of its corners).</summary>
        private static double[] LongAxis(List<double[]> parts)
        {
            double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0, mx = 0, my = 0, mz = 0;
            long n = 0;
            foreach (var t in parts) for (int i = 0; i < t.Length; i += 3) { mx += t[i]; my += t[i + 1]; mz += t[i + 2]; n++; }
            if (n == 0) return new double[] { 1, 0, 0 };
            mx /= n; my /= n; mz /= n;
            foreach (var t in parts)
                for (int i = 0; i < t.Length; i += 3)
                {
                    double x = t[i] - mx, y = t[i + 1] - my, z = t[i + 2] - mz;
                    xx += x * x; xy += x * y; xz += x * z; yy += y * y; yz += y * z; zz += z * z;
                }
            double[] v = xx >= yy && xx >= zz ? new[] { 1, 0.01, 0.01 } : yy >= zz ? new[] { 0.01, 1, 0.01 } : new[] { 0.01, 0.01, 1 };
            for (int k = 0; k < 60; k++)
            {
                double[] w = { xx * v[0] + xy * v[1] + xz * v[2], xy * v[0] + yy * v[1] + yz * v[2], xz * v[0] + yz * v[1] + zz * v[2] };
                double l = Math.Sqrt(Dot(w, w));
                if (!(l > 0)) break;
                v = new[] { w[0] / l, w[1] / l, w[2] / l };
            }
            return Unit(v);
        }

        /// <summary>Range along the axis and the full thickness across it.</summary>
        private static void Extent(List<double[]> parts, double[] a, ref double min, ref double max, ref double thick)
        {
            double[] p = Unit(Math.Abs(a[2]) < 0.9 ? Cross(a, new double[] { 0, 0, 1 }) : Cross(a, new double[] { 1, 0, 0 })), q = Cross(a, p);
            double p0 = double.MaxValue, p1 = double.MinValue, q0 = double.MaxValue, q1 = double.MinValue;
            foreach (var t in parts)
                for (int i = 0; i < t.Length; i += 3)
                {
                    double d = Dot3(t, i, a), dp = Dot3(t, i, p), dq = Dot3(t, i, q);
                    if (d < min) min = d; if (d > max) max = d;
                    if (dp < p0) p0 = dp; if (dp > p1) p1 = dp;
                    if (dq < q0) q0 = dq; if (dq > q1) q1 = dq;
                }
            thick = Math.Max(p1 - p0, q1 - q0);
        }

        /// <summary>Triangles on the near side of the plane (axis · x = at), cut at it.</summary>
        private static double[] Clip(double[] t, double[] a, double at)
        {
            var o = new List<double>(t.Length / 2);
            var poly = new double[4][];
            for (int i = 0; i + 8 < t.Length; i += 9)
            {
                int n = 0;
                for (int k = 0; k < 3; k++)
                {
                    int m = i + 3 * k, nx = i + 3 * ((k + 1) % 3);
                    double d0 = Dot3(t, m, a) - at, d1 = Dot3(t, nx, a) - at;
                    if (d0 <= 0) poly[n++] = new[] { t[m], t[m + 1], t[m + 2] };
                    if ((d0 < 0 && d1 > 0) || (d0 > 0 && d1 < 0))
                    {
                        double s = d0 / (d0 - d1);
                        poly[n++] = new[] { t[m] + s * (t[nx] - t[m]), t[m + 1] + s * (t[nx + 1] - t[m + 1]), t[m + 2] + s * (t[nx + 2] - t[m + 2]) };
                    }
                }
                for (int k = 1; k + 1 < n; k++) { o.AddRange(poly[0]); o.AddRange(poly[k]); o.AddRange(poly[k + 1]); }
            }
            return o.ToArray();
        }

        private static byte Shade(double c, double shade, double fade)
        {
            c = double.IsNaN(c) ? 0.7 : Math.Max(0, Math.Min(1, c));
            // a little ambient light, so a black element still shows its faces
            double v = (0.10 + 0.90 * c) * shade;
            v += (1 - v) * fade;
            return (byte)Math.Round(255 * Math.Max(0, Math.Min(1, v)));
        }

        private static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
        private static double Dot3(double[] t, int i, double[] b) { return t[i] * b[0] + t[i + 1] * b[1] + t[i + 2] * b[2]; }
        private static double[] Cross(double[] a, double[] b) { return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] }; }
        private static double[] Unit(double[] a)
        {
            double l = Math.Sqrt(Dot(a, a));
            return l > 0 ? new[] { a[0] / l, a[1] / l, a[2] / l } : new double[] { 0, 0, 1 };
        }
    }

    /// <summary>Minimal PNG encoder (24-bit RGB), so the Core needs no graphics library.</summary>
    public static class PngWriter
    {
        private static readonly uint[] Crc = Table();

        public static byte[] Encode(byte[] rgb, int width, int height)
        {
            var raw = new byte[(width * 3 + 1) * height];
            int stride = width * 3, o = 0;
            for (int y = 0; y < height; y++)
            {
                raw[o++] = 2;                                                     // filter 'Up': flat areas become zeros
                for (int x = 0; x < stride; x++) raw[o++] = (byte)(rgb[y * stride + x] - (y == 0 ? 0 : rgb[(y - 1) * stride + x]));
            }
            using (var ms = new MemoryStream())
            {
                ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
                var head = new byte[13];
                Put(head, 0, (uint)width); Put(head, 4, (uint)height);
                head[8] = 8; head[9] = 2;                                         // 8 bits, RGB
                Chunk(ms, "IHDR", head);
                using (var z = new MemoryStream())
                {
                    z.WriteByte(0x78); z.WriteByte(0x01);
                    using (var d = new DeflateStream(z, CompressionLevel.Optimal, true)) d.Write(raw, 0, raw.Length);
                    uint a = 1, b = 0;
                    foreach (byte v in raw) { a = (a + v) % 65521; b = (b + a) % 65521; }
                    var tail = new byte[4];
                    Put(tail, 0, (b << 16) | a);
                    z.Write(tail, 0, 4);
                    Chunk(ms, "IDAT", z.ToArray());
                }
                Chunk(ms, "IEND", new byte[0]);
                return ms.ToArray();
            }
        }

        private static void Chunk(Stream s, string type, byte[] data)
        {
            var b = new byte[4];
            Put(b, 0, (uint)data.Length);
            s.Write(b, 0, 4);
            var body = new byte[4 + data.Length];
            for (int i = 0; i < 4; i++) body[i] = (byte)type[i];
            Buffer.BlockCopy(data, 0, body, 4, data.Length);
            s.Write(body, 0, body.Length);
            uint c = 0xFFFFFFFF;
            foreach (byte v in body) c = Crc[(c ^ v) & 0xFF] ^ (c >> 8);
            Put(b, 0, c ^ 0xFFFFFFFF);
            s.Write(b, 0, 4);
        }

        private static void Put(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

        private static uint[] Table()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }
    }
}

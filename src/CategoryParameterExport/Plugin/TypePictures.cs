using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Pictures and boxes for Export Category Parameters. Read-only: the triangles, colours and boxes are read from the
    /// model and drawn by <see cref="MeshRenderer"/> - no view, camera, visibility, selection or section of Navisworks is
    /// changed. Runs on the UI thread (COM geometry).
    /// </summary>
    internal sealed class TypePictures
    {
        private const int Samples = 3;                 // elements tried per type
        private const int MaxFragments = 5000;         // of one element; more = too detailed for a small picture
        private const int MaxBodies = 400;             // separately coloured bodies; more = drawn in one colour

        private readonly Document _doc;
        private readonly double _toMetre;
        private readonly double[] _up;
        private int _votesLast, _votesColumn;
        private readonly MeshRenderer _renderer = new MeshRenderer(TypeCatalogue.PictureWidth, TypeCatalogue.PictureHeight);

        public int Taken, NoGeometry, Failed, NotTaken;
        public double Seconds;
        public readonly List<string> Log = new List<string>();
        private readonly List<KeyValuePair<double, string>> _slow = new List<KeyValuePair<double, string>>();

        public TypePictures(Document doc)
        {
            _doc = doc;
            try { _toMetre = NavisworksElementReader.ToMeters(doc.Units); } catch { _toMetre = 1.0; }
            _up = UpOf(doc);
        }

        /// <param name="items">The exported items; Source Row # n = items[n - 1].</param>
        public void Take(List<TypeEntry> types, IList<ModelItem> items, Action<string, double> progress, Func<bool> canceled)
        {
            var all = Stopwatch.StartNew();
            int n = 0;
            foreach (var t in types)
            {
                if (canceled()) throw new ExportCanceledException();
                progress("Picture " + (n + 1).ToString("N0", CultureInfo.InvariantCulture) + " of " + types.Count.ToString("N0", CultureInfo.InvariantCulture), (double)n / Math.Max(1, types.Count));
                n++;
                if (Taken >= TypeCatalogue.MaxPictures)
                {
                    NotTaken++;
                    t.Note = "Not pictured: limit of " + TypeCatalogue.MaxPictures.ToString("N0", CultureInfo.InvariantCulture) + " pictures per workbook";
                    continue;
                }
                double t0 = all.Elapsed.TotalSeconds;
                TakeOne(t, items, canceled);
                double s = all.Elapsed.TotalSeconds - t0;
                _slow.Add(new KeyValuePair<double, string>(s, t.Category + " > " + t.Family + " > " + t.Type));
            }
            Seconds = all.Elapsed.TotalSeconds;
            Log.Add("pictures: " + Taken + " of " + types.Count + " types in " + Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s; no geometry " + NoGeometry +
                    ", failed " + Failed + ", over the limit " + NotTaken + "; matrix layout votes " + _votesLast + " / " + _votesColumn);
            foreach (var kv in _slow.OrderByDescending(x => x.Key).Take(5).Where(x => x.Key >= 1))
                Log.Add("slow picture: " + kv.Key.ToString("0.0", CultureInfo.InvariantCulture) + " s - " + kv.Value);
        }

        public string Note
        {
            get
            {
                return Taken.ToString("N0", CultureInfo.InvariantCulture) + " picture(s) in " + Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s; " +
                       NoGeometry.ToString("N0", CultureInfo.InvariantCulture) + " type(s) without 3D geometry; " + Failed.ToString("N0", CultureInfo.InvariantCulture) + " could not be drawn.";
            }
        }

        private void TakeOne(TypeEntry t, IList<ModelItem> items, Func<bool> canceled)
        {
            string why = null;
            bool error = false;
            foreach (int row in t.Rows.Take(Samples))
            {
                if (row < 1 || row > items.Count) continue;
                ModelItem item = items[row - 1];
                try
                {
                    bool tooMany;
                    List<MeshPart> parts = PartsOf(item, canceled, out tooMany);
                    if (tooMany) { why = why ?? "Not pictured: more than " + MaxFragments.ToString("N0", CultureInfo.InvariantCulture) + " geometry pieces"; error = true; continue; }
                    if (parts.Count == 0) { why = why ?? "No 3D geometry"; continue; }
                    RenderedPicture p = _renderer.Render(parts, _up);
                    if (p.Png == null) { why = why ?? "No 3D geometry"; continue; }
                    t.Png = p.Png;
                    t.PicturedRow = row;
                    double[] box = BoxOf(item);
                    if (box != null) t.BoxSize = new[] { (box[3] - box[0]) * _toMetre, (box[4] - box[1]) * _toMetre, (box[5] - box[2]) * _toMetre };
                    t.Note = p.LengthShown < 1
                        ? "Picture shows " + (p.LengthShown * p.AxisLength * _toMetre).ToString("0.00", CultureInfo.InvariantCulture) + " m of its " +
                          (p.AxisLength * _toMetre).ToString("0.00", CultureInfo.InvariantCulture) + " m length"
                        : "";
                    Taken++;
                    return;
                }
                catch (ExportCanceledException) { throw; }
                catch (Exception ex)
                {
                    error = true;
                    why = why ?? "Could not be drawn: " + ex.Message;
                    if (Log.Count < 100) Log.Add("picture failed: Source Row # " + row + " - " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            t.Note = why ?? "No 3D geometry";
            if (error) Failed++; else NoGeometry++;
        }

        /// <summary>The bodies at and below an item, each in its own colour, in document coordinates.</summary>
        private List<MeshPart> PartsOf(ModelItem item, Func<bool> canceled, out bool tooMany)
        {
            tooMany = false;
            var parts = new List<MeshPart>();
            var bodies = new List<ModelItem>();
            var made = new List<ModelItem>();              // wrappers created here, released at the end
            try
            {
                var stack = new Stack<ModelItem>();
                stack.Push(item);
                while (stack.Count > 0 && bodies.Count <= MaxBodies)
                {
                    var it = stack.Pop();
                    if (IfcElementWalker.Flag(it, "HasGeometry") == true) bodies.Add(it);
                    var children = it.Children;
                    foreach (ModelItem c in children) { made.Add(c); stack.Push(c); }
                    (children as IDisposable)?.Dispose();
                }
                if (bodies.Count > MaxBodies) { bodies.Clear(); bodies.Add(item); }      // too many bodies: the whole element at once
                int fragments = 0;
                foreach (var b in bodies)
                {
                    var geo = IfcGeometryReader.Read(b, null, MaxFragments - fragments, canceled);
                    if (geo.TooMany) { tooMany = true; return parts; }
                    fragments += geo.Fragments.Count;
                    if (geo.Triangles == 0) continue;
                    var layout = Choose(geo.Fragments, BoxOf(b));
                    var part = new MeshPart();
                    foreach (var f in geo.Fragments)
                        for (int k = 0; k + 2 < f.Local.Count; k += 3)
                        {
                            double x, y, z;
                            MeshTransform.Apply(f.Matrix, layout, f.Local[k], f.Local[k + 1], f.Local[k + 2], out x, out y, out z);
                            part.Triangles.Add(x); part.Triangles.Add(y); part.Triangles.Add(z);
                        }
                    var look = new IfcElementInput();
                    IfcElementWalker.ColourOf(b, look);
                    part.Colour = look.Colour;
                    part.Transparency = look.Transparency;
                    parts.Add(part);
                }
                return parts;
            }
            finally
            {
                foreach (var m in made) { try { m.Dispose(); } catch { } }
            }
        }

        /// <summary>The matrix layout that puts the triangles into the item's own box (see <see cref="MeshTransform"/>).</summary>
        private MeshTransform.Layout Choose(List<IfcGeometryReader.Fragment> frags, double[] expected)
        {
            var majority = _votesColumn > _votesLast ? MeshTransform.Layout.TranslationColumn : MeshTransform.Layout.TranslationLast;
            if (expected == null) return majority;
            bool a = MeshTransform.Inside(IfcElementWalker.Union(frags, MeshTransform.Layout.TranslationLast), expected, _toMetre);
            bool b = MeshTransform.Inside(IfcElementWalker.Union(frags, MeshTransform.Layout.TranslationColumn), expected, _toMetre);
            if (a == b) return majority;
            if (a) { _votesLast++; return MeshTransform.Layout.TranslationLast; }
            _votesColumn++;
            return MeshTransform.Layout.TranslationColumn;
        }

        // ------------------------------------------------------------------ boxes

        /// <summary>Reads the Navisworks box of every element (metres) into <see cref="ElementRecord.Box"/>; returns how many have one.</summary>
        public static int ReadBoxes(Document doc, ExportInput input, IList<ModelItem> items, Action<string, double> progress, Func<bool> canceled)
        {
            double f;
            try { f = NavisworksElementReader.ToMeters(doc.Units); } catch { f = 1.0; }
            int n = 0, i = 0;
            foreach (var e in input.Elements)
            {
                if ((++i & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress("Reading positions", (double)i / input.Elements.Count);
                }
                double[] b = BoxOf(items[e.SourceRow - 1]);
                if (b == null) continue;
                for (int k = 0; k < 6; k++) b[k] *= f;
                e.Box = b;
                n++;
            }
            return n;
        }

        // ModelItem.BoundingBox() and the members of its result, looked up once: called for every element
        private static readonly MethodInfo BoxMethod =
            typeof(ModelItem).GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "BoundingBox" && m.GetParameters().Length == 0);
        private static Func<object, double[]> _readBox;

        /// <summary>Box in document units, or null (no geometry, or this Navisworks version has no such member).</summary>
        internal static double[] BoxOf(ModelItem item)
        {
            if (BoxMethod == null) return null;
            try
            {
                object box = BoxMethod.Invoke(item, null);
                if (box == null) return null;
                if (_readBox == null) _readBox = Reader(box.GetType());
                double[] r = _readBox(box);
                (box as IDisposable)?.Dispose();
                for (int i = 0; i < 6; i++) if (double.IsNaN(r[i]) || double.IsInfinity(r[i]) || Math.Abs(r[i]) > 1e30) return null;
                return r[3] < r[0] ? null : r;
            }
            catch
            {
                return null;
            }
        }

        private static Func<object, double[]> Reader(Type t)
        {
            Func<Type, string, Func<object, object>> member = (type, name) =>
            {
                PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p != null) return o => p.GetValue(o, null);
                FieldInfo f = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (f != null) return o => f.GetValue(o);
                throw new MissingMemberException(type.Name, name);
            };
            Func<object, object> min = member(t, "Min"), max = member(t, "Max");
            Type pt = t.GetProperty("Min") != null ? t.GetProperty("Min").PropertyType : t.GetField("Min").FieldType;
            var xyz = new[] { member(pt, "X"), member(pt, "Y"), member(pt, "Z") };
            return o =>
            {
                object a = min(o), b = max(o);
                var r = new double[6];
                for (int i = 0; i < 3; i++) { r[i] = Convert.ToDouble(xyz[i](a), CultureInfo.InvariantCulture); r[i + 3] = Convert.ToDouble(xyz[i](b), CultureInfo.InvariantCulture); }
                return r;
            };
        }

        /// <summary>The document's up direction; null (= Z) when it is not available.</summary>
        private static double[] UpOf(Document doc)
        {
            try
            {
                PropertyInfo p = doc.GetType().GetProperty("UpVector", BindingFlags.Public | BindingFlags.Instance);
                object v = p == null ? null : p.GetValue(doc, null);
                if (v == null) return null;
                Func<string, double> n = k => Convert.ToDouble(v.GetType().GetProperty(k).GetValue(v, null), CultureInfo.InvariantCulture);
                var u = new[] { n("X"), n("Y"), n("Z") };
                double l = Math.Sqrt(u[0] * u[0] + u[1] * u[1] + u[2] * u[2]);
                return l > 0.5 && l < 2 ? u : null;
            }
            catch
            {
                return null;
            }
        }
    }
}

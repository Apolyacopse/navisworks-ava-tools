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
    internal sealed class IfcWalkOptions
    {
        public bool SkipHidden = true;
        public IfcPropertyScope Properties = IfcPropertyScope.AllTabs;
        public bool Colours = true;
        public bool LocalOrigin = true;
        /// <summary>An "element" with more fragments than this is a container (file, assembly) and is walked into instead.</summary>
        public int MaxFragmentsPerElement = 20000;
        /// <summary>Elements with more triangles than this are reduced (0 = never): simplified (shape kept) or as their bounding box.</summary>
        public int HeavyElementLimit = 0;
        public bool HeavyAsBox = false;
        public ElementDetail Detail = ElementDetail.Automatic;
    }

    /// <summary>
    /// The shared export walk behind Export to IFC and Export to DWG / DXF (no UI, testable on the fake API): which items
    /// are elements, their properties, level, colour, their geometry with the per-element position check, and the file
    /// writer (<see cref="IElementSink"/>). Rules:
    ///   - what is opened (files, layers, groups, wrappers) and what is one element: <see cref="ObjectRules"/>, as in the Excel export;
    ///   - an element's geometry is everything below it, except - for a Revit element - the subtrees of its children that
    ///     carry their own GUID (exported as elements themselves);
    ///   - an assembly whose parts are elements has no geometry of its own: its parts are written;
    ///   - an element with more than MaxFragmentsPerElement fragments is treated as a container and walked into.
    /// </summary>
    internal sealed class IfcElementWalker
    {
        private readonly Document _doc;
        private readonly IfcWalkOptions _o;
        private readonly Func<string, bool> _skip;
        private readonly Func<double[], IElementSink> _createSink;
        private readonly Action<string> _log;
        private readonly double _toMetre;
        private int _votesLast, _votesColumn, _exportIndex;
        private readonly List<double> _scaleRatios = new List<double>();
        private string _current = "";

        /// <summary>The file writer (IFC, DXF), created at the first element (when the local origin is known); null until then.</summary>
        public IElementSink Sink { get; private set; }
        public double[] Origin { get; private set; }
        public int Checked, Matched, NotChecked, NoGeometry, OnlyDegenerate, OtherInstances, ExcludedFragments, HiddenSkipped, Failed,
                   Containers, Visited, Assemblies, Wrappers, OtherSources, LineElements, Triangles, LargestElementTriangles;
        public string LargestElement = "";
        public readonly List<string> Failures = new List<string>();
        /// <summary>Elements whose triangles do not lie inside their Navisworks box (first 50, with both boxes in metres).</summary>
        public readonly List<string> PositionMisfits = new List<string>();
        /// <summary>The 20 elements with the most triangles: name, category, triangles.</summary>
        public readonly List<Tuple<string, string, int>> Heaviest = new List<Tuple<string, string, int>>();
        /// <summary>Elements reduced (over HeavyElementLimit): name, category, original triangles, written triangles, how.</summary>
        public readonly List<Tuple<string, string, int, int, string>> Reduced = new List<Tuple<string, string, int, int, string>>();
        public int ReducedAsBox;
        /// <summary>Category -> count of elements left out because the mapping says Skip.</summary>
        public readonly SortedDictionary<string, int> SkippedCategories = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Category -> count of elements that had no triangles (not written).</summary>
        public readonly SortedDictionary<string, int> NoGeometryCategories = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <param name="skipCategory">Element > Category values left out entirely (the IFC mapping's Skip lines, DXF's rooms and spaces).</param>
        /// <param name="createSink">Opens the file writer for the given origin (metres; zeros without a local origin).</param>
        public IfcElementWalker(Document doc, IfcWalkOptions options, Func<string, bool> skipCategory, Func<double[], IElementSink> createSink, Action<string> log)
        {
            _doc = doc;
            _o = options;
            _skip = skipCategory ?? (c => false);
            _createSink = createSink;
            _log = log ?? (s => { });
            try { _toMetre = NavisworksElementReader.ToMeters(doc.Units); } catch { _toMetre = 1.0; }
        }

        public double ToMetre { get { return _toMetre; } }

        /// <summary>One line on the walk so far (for the progress heartbeat and a log while it runs).</summary>
        public string Status
        {
            get
            {
                return "visited " + Visited + " item(s); elements written " + (Sink == null ? 0 : Sink.Elements) + "; triangles " + Triangles +
                       "; containers walked into " + Containers + "; now at: " + _current;
            }
        }

        private sealed class Frame
        {
            public ModelItem Item;
            public double Lo, Hi;
            public bool Keep, Alone;
            public string File = "";
        }

        public void Run(List<ModelItem> roots, Action<double> progress, Func<bool> canceled, Action heartbeat)
        {
            if (_o.LocalOrigin) Origin = OriginOf(roots);
            var stack = new Stack<Frame>();
            for (int i = roots.Count - 1; i >= 0; i--)
            {
                var f0 = new Frame { Item = roots[i], Lo = (double)i / roots.Count, Hi = (double)(i + 1) / roots.Count, Keep = true };
                if (roots.Count <= 20) ElementCollector.StartOf(roots[i], out f0.Alone, out f0.File);
                stack.Push(f0);
            }
            SourceReader.Reset();
            var rules = new ObjectRules(_o.Detail);
            var clock = Stopwatch.StartNew();
            long lastProgress = -1000, lastBeat = 0;
            while (stack.Count > 0)
            {
                var f = stack.Pop();
                Visited++;
                // Time-based: progress 4x a second and a heartbeat every 5 s, however long one item takes.
                if (clock.ElapsedMilliseconds - lastProgress >= 250)
                {
                    lastProgress = clock.ElapsedMilliseconds;
                    if (canceled()) throw new ExportCanceledException();
                    progress(f.Lo);
                }
                if (heartbeat != null && clock.ElapsedMilliseconds - lastBeat >= 5000) { lastBeat = clock.ElapsedMilliseconds; heartbeat(); }
                ModelItem it = f.Item;
                var keepKids = new List<Frame>();
                try
                {
                    _current = SafeName(it);
                    if (_o.SkipHidden && Flag(it, "IsHidden") == true) { HiddenSkipped++; continue; }
                    Guid g = Guid.Empty;
                    try { g = it.InstanceGuid; } catch { }
                    List<ModelItem> kids = ObjectRules.KidsOf(it);
                    bool file = ObjectRules.IsFile(it), revit;
                    string name = file ? SourceReader.FileOf(it) : f.File;
                    NodeKind kind = rules.Decide(it, kids, f.Alone || file, name, out revit);
                    Wrappers = rules.WrappersOpened;

                    var walkInto = kids;
                    if (kind == NodeKind.ElementAndOpen && !revit && Flag(it, "HasGeometry") != true) Assemblies++;     // its parts carry the geometry
                    else if (kind != NodeKind.Open)
                    {
                        // child elements are exported on their own; their subtrees are not part of this element
                        var childElements = kind == NodeKind.ElementAndOpen && !revit ? new List<ModelItem>(kids) : new List<ModelItem>();
                        if (revit)
                            foreach (var c in kids)
                            {
                                Guid cg = Guid.Empty;
                                try { cg = c.InstanceGuid; } catch { }
                                if (cg != Guid.Empty) childElements.Add(c);
                            }
                        bool exported = ExportElement(it, g, childElements, canceled);
                        if (exported)
                        {
                            walkInto = childElements;
                            foreach (var c in kids) if (!childElements.Contains(c)) { try { c.Dispose(); } catch { } }
                        }
                        else Containers++;
                    }
                    double step = walkInto.Count == 0 ? 0 : (f.Hi - f.Lo) / walkInto.Count;
                    for (int k = walkInto.Count - 1; k >= 0; k--)
                        keepKids.Add(new Frame { Item = walkInto[k], Lo = f.Lo + step * k, Hi = f.Lo + step * (k + 1), File = name, Alone = (f.Alone || file) && kids.Count == 1 });
                }
                catch (ExportCanceledException) { throw; }
                catch (Exception ex)
                {
                    Failed++;
                    if (Failures.Count < 200) Failures.Add(_current + ": " + ex.GetType().Name + " - " + ex.Message);
                }
                finally
                {
                    foreach (var k in keepKids) stack.Push(k);
                    if (!f.Keep) { try { it.Dispose(); } catch { } }
                }
            }
            progress(1.0);
        }

        /// <summary>False when the item turned out to be a container (too many fragments) - nothing written then.</summary>
        private bool ExportElement(ModelItem item, Guid guid, List<ModelItem> childElements, Func<bool> canceled)
        {
            // the panel's tabs are read first only where the category needs them (an element that does not come from Revit)
            string category0 = SourceReader.RevitCategory(item);
            List<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets = null;
            if (category0.Length == 0)
            {
                sets = SourceReader.SetsOf(item, NavisworksElementReader.UnitsOf(item, _doc));
                category0 = SourceRules.CategoryOf(sets);
                if (category0.Length == 0) category0 = "(no category)";
            }
            if (_skip(category0))
            {
                int sk;
                SkippedCategories[category0] = SkippedCategories.TryGetValue(category0, out sk) ? sk + 1 : 1;
                return true;                                  // left out by the mapping; child elements are still walked
            }
            var exclude = childElements.Select(IfcGeometryReader.PathOf).Where(p => p != null).ToList();
            IfcGeometryReader.ReadResult geo = IfcGeometryReader.Read(item, exclude, _o.MaxFragmentsPerElement, canceled);
            if (geo.TooMany)
            {
                _log("container: '" + SafeName(item) + "' has more than " + _o.MaxFragmentsPerElement + " fragments - walked into instead of exported as one element");
                return false;
            }
            OtherInstances += geo.OtherInstances;
            ExcludedFragments += geo.Excluded;
            if (geo.Fragments.Count == 0)
            {
                NoGeometry++;
                string c = category0;
                int n;
                NoGeometryCategories[c] = NoGeometryCategories.TryGetValue(c, out n) ? n + 1 : 1;
                return true;
            }

            _exportIndex++;
            var e = new IfcElementInput { SourceGuid = guid, Name = SafeName(item) };
            e.StableKey = _exportIndex.ToString(CultureInfo.InvariantCulture) + "|" + e.Name;

            // properties (always read: category and storey come from the Element tab, or from 'AVA Source' without one)
            e.PropertySets = sets ?? SourceReader.SetsOf(item, NavisworksElementReader.UnitsOf(item, _doc));
            var element = e.PropertySets.FirstOrDefault(t => string.Equals(t.Key, "Element", StringComparison.OrdinalIgnoreCase)).Value;
            var cat = element == null ? default(KeyValuePair<string, string>) : element.FirstOrDefault(p => string.Equals(p.Key, "Category", StringComparison.OrdinalIgnoreCase));
            bool otherSource = string.IsNullOrWhiteSpace(cat.Value);
            e.Category = !otherSource ? cat.Value : category0 == "(no category)" ? "" : category0;
            if (otherSource) OtherSources++;
            IfcClassMap.LevelInfo level = IfcClassMap.LevelOf(e.PropertySets);
            e.Storey = level.Name;
            e.LevelElevation = level.Elevation;
            e.LevelGuid = level.IfcGuid;
            e.BottomAboveLevel = level.Bottom;
            e.OriginAboveLevel = level.Above;
            e.Data = ElementModelData.Read(e.PropertySets);          // before tabs are dropped: type, system, material, own IFC class
            if (_o.Properties == IfcPropertyScope.ElementTab && element != null)      // without an Element tab every tab stays, or nothing would
                e.PropertySets.RemoveAll(t => !string.Equals(t.Key, "Element", StringComparison.OrdinalIgnoreCase));

            // Navisworks' box of a host includes its child elements, which this mesh leaves out: no fair comparison then.
            MeshTransform.Layout layout = Choose(geo.Fragments, geo.Excluded > 0 ? null : BoxOf(item), e.Name);
            e.Axes = PlacedMesh.AxesOf(geo.Fragments[0].Matrix, layout);
            foreach (var fr in geo.Fragments)
            {
                List<double> from = fr.Points, to = fr.Local.Count > 0 ? e.Triangles : e.Lines;
                for (int k = 0; k + 2 < from.Count; k += 3)
                {
                    double x, y, z;
                    MeshTransform.Apply(fr.Matrix, layout, from[k], from[k + 1], from[k + 2], out x, out y, out z);
                    to.Add(x * _toMetre); to.Add(y * _toMetre); to.Add(z * _toMetre);
                }
            }
            if (geo.Triangles == 0) LineElements++;
            if (_o.Colours) ColourOf(item, e);
            Triangles += geo.Triangles;
            if (geo.Triangles > LargestElementTriangles) { LargestElementTriangles = geo.Triangles; LargestElement = e.Name; }
            if (geo.Triangles > 0) Remember(Heaviest, Tuple.Create(e.Name, e.Category, geo.Triangles), 20);
            if (_o.HeavyElementLimit > 0 && geo.Triangles > _o.HeavyElementLimit)
            {
                // Simplified (shape kept, coarser mesh) or bounding box; the element says so in "AVA Export".
                MeshSimplifier.Result red = MeshSimplifier.Reduce(e.Triangles, e.Axes, _o.HeavyElementLimit, _o.HeavyAsBox);
                e.Triangles = red.Triangles;
                int written = e.Triangles.Count / 9;
                string how = red.AsBox
                    ? "Bounding box - the original has " + geo.Triangles.ToString("N0", CultureInfo.InvariantCulture) + " triangles"
                    : "Simplified from " + geo.Triangles.ToString("N0", CultureInfo.InvariantCulture) + " to " + written.ToString("N0", CultureInfo.InvariantCulture) +
                      " triangles (vertices merged on a " + (red.Grid * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm grid)";
                e.PropertySets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>("AVA Export", new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("Geometry", how + " - limit " + _o.HeavyElementLimit.ToString("N0", CultureInfo.InvariantCulture))
                }));
                Reduced.Add(Tuple.Create(e.Name, e.Category, geo.Triangles, written, red.AsBox ? "box" : (red.Grid * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm"));
                if (red.AsBox) ReducedAsBox++;
            }
            if (Sink == null)
            {
                if (_o.LocalOrigin && Origin == null)
                {
                    var first = e.Triangles.Count > 0 ? e.Triangles : e.Lines;
                    Origin = new[] { Math.Floor(first[0]), Math.Floor(first[1]), Math.Floor(first[2]) };
                }
                double[] origin = Origin ?? new double[] { 0, 0, 0 };
                _log("local origin (m): " + string.Join(", ", origin.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
                Sink = _createSink(origin);
            }
            if (!Sink.Add(e)) OnlyDegenerate++;
            return true;
        }

        /// <summary>
        /// Matrix layout for this element: the one whose triangles fit the element's Navisworks bounding box; when both
        /// or neither fit, the layout that has fitted most often so far (TranslationLast before any vote).
        /// </summary>
        private MeshTransform.Layout Choose(List<IfcGeometryReader.Fragment> frags, double[] expected, string name)
        {
            MeshTransform.Layout majority = _votesColumn > _votesLast ? MeshTransform.Layout.TranslationColumn : MeshTransform.Layout.TranslationLast;
            if (expected == null) { NotChecked++; return majority; }
            double[] a = Union(frags, MeshTransform.Layout.TranslationLast), b = Union(frags, MeshTransform.Layout.TranslationColumn);
            bool fitA = MeshTransform.Inside(a, expected, _toMetre), fitB = MeshTransform.Inside(b, expected, _toMetre);
            Checked++;
            if (fitA && !fitB) { _votesLast++; Matched++; return MeshTransform.Layout.TranslationLast; }
            if (fitB && !fitA) { _votesColumn++; Matched++; return MeshTransform.Layout.TranslationColumn; }
            if (fitA && fitB) { Matched++; return majority; }
            double[] m = majority == MeshTransform.Layout.TranslationLast ? a : b;
            if (PositionMisfits.Count < 50)
                PositionMisfits.Add("'" + name + "': triangles " + BoxText(m) + " m, Navisworks box " + BoxText(expected) + " m");
            double se = Math.Max(expected[3] - expected[0], Math.Max(expected[4] - expected[1], expected[5] - expected[2]));
            double sm = Math.Max(m[3] - m[0], Math.Max(m[4] - m[1], m[5] - m[2]));
            if (se > 0 && _scaleRatios.Count < 500) _scaleRatios.Add(sm / se);
            return majority;
        }

        internal static double[] Union(List<IfcGeometryReader.Fragment> frags, MeshTransform.Layout layout)
        {
            double[] u = null;
            foreach (var f in frags)
            {
                var b = MeshTransform.Box(f.Points, f.Matrix, layout);
                if (u == null) u = b;
                else for (int i = 0; i < 3; i++) { u[i] = Math.Min(u[i], b[i]); u[i + 3] = Math.Max(u[i + 3], b[i + 3]); }
            }
            return u;
        }

        public const string CheckInfo = "Every element's written geometry is compared with the bounding box Navisworks reports for it. REVIEW = some elements lie outside their box or could not be read; the log names them.";

        /// <summary>PASS / REVIEW for the result window.</summary>
        public string CheckWord { get { return Failed > 0 || Matched < Checked || Checked == 0 ? "REVIEW" : "PASS"; } }

        public string CheckText
        {
            get
            {
                Func<int, string> n = v => v.ToString("N0", CultureInfo.InvariantCulture);
                if (Checked == 0) return "Navisworks gave no bounding boxes to check the position against. Compare the position in a viewer.";
                string s = Matched == Checked ? "All " + n(Checked) + " elements checked lie inside their Navisworks bounding box."
                                              : n(Checked - Matched) + " of " + n(Checked) + " elements lie outside their Navisworks bounding box. The log names them.";
                return Failed > 0 ? s + " " + n(Failed) + " elements could not be read." : s;
            }
        }

        /// <summary>What the walk left out or reduced, one sentence each, for the result window.</summary>
        public void AddNotes(List<string> notes, string skippedLabel)
        {
            Func<long, string> n = v => v.ToString("N0", CultureInfo.InvariantCulture);
            if (Reduced.Count > 0)
                notes.Add(n(Reduced.Count) + " heavy elements reduced: " + n(Reduced.Sum(x => (long)x.Item3)) + " to " + n(Reduced.Sum(x => (long)x.Item4)) + " triangles" +
                          (ReducedAsBox > 0 ? "; " + n(ReducedAsBox) + " of them are bounding boxes" : "") + ".");
            if (SkippedCategories.Count > 0) notes.Add(skippedLabel + string.Join(", ", SkippedCategories.Select(kv => kv.Key + " " + n(kv.Value))) + ".");
            var rest = new List<string>();
            if (OtherSources > 0) rest.Add(n(OtherSources) + " elements do not come from Revit; their category is the IFC class, layer or kind of object");
            if (LineElements > 0) rest.Add(n(LineElements) + " elements without a surface were written as lines");
            if (NoGeometry > 0) rest.Add(n(NoGeometry) + " elements without geometry of their own were not written");
            if (HiddenSkipped > 0) rest.Add(n(HiddenSkipped) + " hidden items were skipped");
            if (Assemblies > 0) rest.Add(n(Assemblies) + " assemblies were written as their parts");
            if (Containers > 0) rest.Add(n(Containers) + " large containers were walked into instead of exported as one element");
            if (rest.Count > 0) notes.Add(string.Join("; ", rest) + ".");
        }

        public string GeometryCheckLine()
        {
            if (Checked == 0) return "Geometry position check: not available (no Navisworks bounding boxes) - check the position in the IFC viewer.";
            string s = "Geometry position check: " + Matched.ToString("N0", CultureInfo.InvariantCulture) + " of " +
                       Checked.ToString("N0", CultureInfo.InvariantCulture) + " element(s) lie inside their Navisworks bounding box";
            if (Matched < Checked)
            {
                s += " - " + (Checked - Matched).ToString("N0", CultureInfo.InvariantCulture) + " DO NOT (see the log)";
                if (_scaleRatios.Count > 0)
                {
                    var r = _scaleRatios.OrderBy(v => v).ToList();
                    s += "; size ratio IFC/Navisworks median " + r[r.Count / 2].ToString("0.####", CultureInfo.InvariantCulture);
                }
            }
            return s + ". Matrix layout votes: TranslationLast " + _votesLast + ", TranslationColumn " + _votesColumn + ".";
        }

        private string BoxText(double[] b)
        {
            return "(" + string.Join(", ", b.Select(v => (v * _toMetre).ToString("0.000", CultureInfo.InvariantCulture))) + ")";
        }

        private static void Remember(List<Tuple<string, string, int>> top, Tuple<string, string, int> item, int keep)
        {
            if (top.Count >= keep && item.Item3 <= top[top.Count - 1].Item3) return;
            top.Add(item);
            top.Sort((x, y) => y.Item3.CompareTo(x.Item3));
            if (top.Count > keep) top.RemoveAt(top.Count - 1);
        }

        /// <summary>The category every export gives an item (<see cref="SourceReader.CategoryOf"/>); "(no category)" without one.</summary>
        internal static string CategoryOf(ModelItem item)
        {
            string c = SourceReader.CategoryOf(item);
            return c.Length == 0 ? "(no category)" : c;
        }

        // ------------------------------------------------------------------ Navisworks members by reflection

        /// <summary>ModelItem.BoundingBox() (document units) as min x,y,z, max x,y,z; null when unavailable.</summary>
        internal static double[] BoxOf(ModelItem item)
        {
            try
            {
                MethodInfo m = item.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(x => x.Name == "BoundingBox" && x.GetParameters().Length == 0);
                object box = m == null ? null : m.Invoke(item, null);
                if (box == null) return null;
                object min = Member(box, "Min"), max = Member(box, "Max");
                if (min == null || max == null) return null;
                var r = new[] { Num(min, "X"), Num(min, "Y"), Num(min, "Z"), Num(max, "X"), Num(max, "Y"), Num(max, "Z") };
                if (r.Any(v => double.IsNaN(v) || double.IsInfinity(v)) || r[3] < r[0]) return null;
                return r;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Whole-metre point at the low corner of everything in scope (the IfcSite position).</summary>
        private double[] OriginOf(List<ModelItem> roots)
        {
            double[] u = null;
            foreach (var r in roots)
            {
                var b = BoxOf(r);
                if (b == null) continue;
                if (u == null) u = b;
                else for (int i = 0; i < 3; i++) u[i] = Math.Min(u[i], b[i]);
            }
            if (u == null) return null;                                // decided at the first element instead
            return new[] { Math.Floor(u[0] * _toMetre), Math.Floor(u[1] * _toMetre), Math.Floor(u[2] * _toMetre) };
        }

        /// <summary>Navisworks colour (ModelGeometry.ActiveColor / ActiveTransparency) of the item or its first child with geometry.</summary>
        internal static void ColourOf(ModelItem item, IfcElementInput e)
        {
            object geo = Member(item, "Geometry");
            if (geo == null)
            {
                try
                {
                    var children = item.Children;
                    foreach (ModelItem c in children)
                    {
                        geo = Member(c, "Geometry");
                        try { c.Dispose(); } catch { }
                        if (geo != null) break;
                    }
                    (children as IDisposable)?.Dispose();
                }
                catch { }
            }
            if (geo == null) return;
            object col = Member(geo, "ActiveColor");
            if (col == null) return;
            double r = Num(col, "R"), g = Num(col, "G"), b = Num(col, "B");
            if (double.IsNaN(r) || double.IsNaN(g) || double.IsNaN(b)) return;
            e.Colour = new[] { r, g, b };
            double t = Num(geo, "ActiveTransparency");
            e.Transparency = double.IsNaN(t) ? 0 : t;
        }

        internal static bool? Flag(ModelItem item, string name)
        {
            object v = Member(item, name);
            return v is bool ? (bool?)(bool)v : null;
        }

        /// <summary>Public property (most-derived first) or field value; null when absent or failing.</summary>
        private static object Member(object o, string name)
        {
            if (o == null) return null;
            try
            {
                for (Type t = o.GetType(); t != null; t = t.BaseType)
                {
                    PropertyInfo p = t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                      .FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0);
                    if (p != null) return p.GetValue(o, null);
                    FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (f != null) return f.GetValue(o);
                }
            }
            catch { }
            return null;
        }

        private static double Num(object o, string name)
        {
            object v = Member(o, name);
            try { return v == null ? double.NaN : Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return double.NaN; }
        }

        internal static string SafeName(ModelItem item)
        {
            try { return item.DisplayName ?? ""; } catch { return ""; }
        }
    }
}

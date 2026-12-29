using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>One element to write: world triangles in metres (9 numbers per triangle) plus its data.</summary>
    public sealed class IfcElementInput
    {
        public string Name = "";
        public string Category = "";
        public string Storey = "";                      // level name; "" = none (decided from the element's height at the end)
        public double? LevelElevation;                  // the level's Revit elevation (m, Revit datum) when Navisworks shows it
        /// <summary>The element's "Bottom Elevation" and "Elevation from Level" (m above its level) when Navisworks shows them.</summary>
        public double? BottomAboveLevel, OriginAboveLevel;
        public string LevelGuid = "";                   // the level's IfcGUID when Navisworks shows it
        public Guid SourceGuid;                         // Navisworks instance GUID (Empty = none)
        public string StableKey = "";                   // used for the GlobalId when there is no GUID
        public List<double> Triangles = new List<double>();
        /// <summary>An element without a surface: x, y, z of start and end per segment (metres). Used only when there are no triangles.</summary>
        public List<double> Lines = new List<double>();
        public List<KeyValuePair<string, List<KeyValuePair<string, string>>>> PropertySets =
            new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
        public double[] Colour;                         // R, G, B 0-1, or null
        public double Transparency;                     // 0-1
        /// <summary>The axes the element was modelled in (9 numbers, <see cref="PlacedMesh.AxesOf"/>); null = the world axes.</summary>
        public double[] Axes;
        /// <summary>Family, type, material, systems... read before any tab is left out; null = read from <see cref="PropertySets"/>.</summary>
        public ElementModelData Data;
    }

    /// <summary>Which property tabs become IFC property sets.</summary>
    public enum IfcPropertyScope { AllTabs, ElementTab, None }

    /// <summary>IFC schema of the file: IFC4 (ISO 16739-1:2018) or IFC4.3 (ISO 16739-1:2024).</summary>
    public enum IfcSchema { Ifc4, Ifc4x3 }

    public sealed class IfcExportOptions
    {
        public string ProjectName = "Model";
        public string SourceFile = "";
        public string PluginVersion = "";
        public double[] Origin = { 0, 0, 0 };           // metres; subtracted from every vertex, IfcSite placed here
        public bool Properties = true;
        public bool Colours = true;
        public IfcSchema Schema = IfcSchema.Ifc4;
        public int Epsg;                                // projected coordinate system of the model coordinates (0 = not given)
        public double Tolerance = 1e-4;                 // vertices closer than this (m) are merged: 1e-4 = 0.1 mm grid, 1e-3 = 1 mm
    }

    public sealed class IfcExportResult
    {
        public int Elements, Triangles, Vertices, DegenerateTriangles, PropertySets, Properties, Storeys, Styles, DuplicateGuids, WithoutGuid, TruncatedLabels;
        /// <summary>What the file stores once although several elements use it.</summary>
        public int Shapes, PlacedCopies, StoredTriangles, StoredPropertySets, StoredProperties;
        public int Types, QuantitySets, Materials, Systems, ClassificationCodes;
        public int ClassFromModel, ClassFromWord, ClassFromCategory;
        /// <summary>Elements written as lines because they have no surface.</summary>
        public int LineElements;
        /// <summary>How each element got its storey: Level property / height (derived) / below the lowest level / no level in the scope.</summary>
        public int StoreyFromProperty, StoreyFromElevation, StoreyBelowLowest, StoreyNoLevels;
        /// <summary>Storey name -> height used (metres, model coordinates).</summary>
        public readonly List<KeyValuePair<string, double>> StoreyElevations = new List<KeyValuePair<string, double>>();
        /// <summary>One line per storey: Revit elevation, height from the elements, height used and why, GlobalId source.</summary>
        public readonly List<string> StoreyDetails = new List<string>();
        /// <summary>Revit datum -> model height offset (m) when storey heights come from Revit level elevations; null otherwise.</summary>
        public double? LevelOffset;
        /// <summary>Categories without a mapping line (written as the proxy) -> element count.</summary>
        public readonly SortedDictionary<string, int> UnmappedCategories = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public long Bytes;
        public readonly SortedDictionary<string, int> Classes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> StoreyCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Streams an IFC4 or IFC4.3 (Reference View style) STEP file: Project > Site > Building > Storey(s) > elements. Every
    /// element has its own placement on its storey and an IfcTriangulatedFaceSet body; a shape used by several elements is
    /// stored once (IfcRepresentationMap) and placed by IfcMappedItem. Property tabs are property sets, identical sets and
    /// properties are stored once and shared. Types, base quantities, materials, systems and classification codes come from
    /// the Revit parameters Navisworks shows. No owner history and no author fields (the schema allows both to be empty).
    /// Elements are written as they come; placements and relations at the end (STEP lines may refer forward).
    /// </summary>
    public sealed class IfcWriter : IElementSink
    {
        private readonly StreamWriter _w;
        private readonly IfcExportOptions _o;
        private readonly IfcClassMap _map;
        private int _next = 1;
        private readonly int _bodyContext, _modelContext, _origin, _buildingPlacement, _building, _project, _site;
        // Storeys are written at the end: an element without a level gets one from its height, which needs every level's height.
        private readonly List<Member> _members = new List<Member>();
        private struct Member { public int Id, Placement; public string Storey; public double MinZ, MidZ; public double? LevelElevation, Bottom, Above; public string LevelGuid; public double[] Position, Axes; }

        /// <summary>A stored shape: how many elements use it decides whether it becomes a representation map.</summary>
        private sealed class Shape { public int Representation, FirstShape, Map, Uses; public TypeInfo Type; public bool MixedTypes; }
        private readonly Dictionary<ContentKey, Shape> _shapes = new Dictionary<ContentKey, Shape>();

        private sealed class TypeInfo { public string Class, Predefined, Name, ElementType, Tag, Guid; public Shape Shape; public bool MixedShapes; public readonly List<int> Members = new List<int>(); }
        private readonly Dictionary<string, TypeInfo> _types = new Dictionary<string, TypeInfo>(StringComparer.Ordinal);

        private readonly Dictionary<ContentKey, int> _properties = new Dictionary<ContentKey, int>();
        private readonly Dictionary<ContentKey, int> _sets = new Dictionary<ContentKey, int>();
        /// <summary>Stored property or quantity set -> the elements it describes, in file order.</summary>
        private readonly Dictionary<int, List<int>> _setMembers = new Dictionary<int, List<int>>();
        private readonly List<int> _setOrder = new List<int>();
        private readonly Dictionary<string, List<int>> _materials = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        private sealed class SystemInfo { public string Name, Classification, Source; public readonly List<int> Members = new List<int>(); }
        private readonly Dictionary<string, SystemInfo> _systems = new Dictionary<string, SystemInfo>(StringComparer.Ordinal);
        private sealed class CodeInfo { public string System, Code, Title; public readonly List<int> Members = new List<int>(); }
        private readonly Dictionary<string, CodeInfo> _codes = new Dictionary<string, CodeInfo>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _styles = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _globalIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly IfcExportResult _r = new IfcExportResult();
        private readonly string _path;
        private bool _finished;

        public IfcWriter(string path, IfcExportOptions options, IfcClassMap map)
        {
            _path = path;
            _o = options;
            _map = map;
            _w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
            string now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            _w.WriteLine("ISO-10303-21;");
            _w.WriteLine("HEADER;");
            _w.WriteLine("FILE_DESCRIPTION(('ViewDefinition [" + (_o.Schema == IfcSchema.Ifc4 ? "ReferenceView_V1.2" : "ReferenceView") + "]'),'2;1');");
            _w.WriteLine("FILE_NAME(" + S(FileName(path)) + "," + S(now) + ",(''),(''),'AVA Tools - CategoryParameterExport " +
                         Esc(_o.PluginVersion) + "','Autodesk Navisworks','');");
            _w.WriteLine("FILE_SCHEMA(('" + (_o.Schema == IfcSchema.Ifc4 ? "IFC4" : "IFC4X3_ADD2") + "'));");
            _w.WriteLine("ENDSEC;");
            _w.WriteLine("DATA;");

            int dirZ = E("IFCDIRECTION((0.,0.,1.))"), dirX = E("IFCDIRECTION((1.,0.,0.))");
            _origin = E("IFCAXIS2PLACEMENT3D(" + Ref(E("IFCCARTESIANPOINT((0.,0.,0.))")) + ",$,$)");
            int context = E("IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05," +
                            Ref(E("IFCAXIS2PLACEMENT3D(" + Ref(E("IFCCARTESIANPOINT((0.,0.,0.))")) + "," + Ref(dirZ) + "," + Ref(dirX) + ")")) + ",$)");
            _modelContext = context;
            _bodyContext = E("IFCGEOMETRICREPRESENTATIONSUBCONTEXT('Body','Model',*,*,*,*," + Ref(context) + ",$,.MODEL_VIEW.,$)");
            int metre = E("IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)");
            int units = E("IFCUNITASSIGNMENT((" + Ref(metre) + "," + Ref(E("IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.)")) + "," +
                          Ref(E("IFCSIUNIT(*,.VOLUMEUNIT.,$,.CUBIC_METRE.)")) + "," + Ref(E("IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.)")) + "))");
            _project = E("IFCPROJECT(" + S(NewId("project")) + ",$," + S(_o.ProjectName) + ",$,$,$,$,(" + Ref(context) + ")," + Ref(units) + ")");

            // Model coordinates = local coordinates + origin. Without a coordinate system the site carries the origin; with
            // one, the IFC way: the map conversion carries it (easting, northing, height) and the site stays at zero.
            bool georeferenced = _o.Epsg > 0;
            if (georeferenced)
            {
                int crs = E("IFCPROJECTEDCRS('EPSG:" + _o.Epsg.ToString(CultureInfo.InvariantCulture) + "',$,$,$,$,$," + Ref(metre) + ")");
                E("IFCMAPCONVERSION(" + Ref(context) + "," + Ref(crs) + "," + R(_o.Origin[0]) + "," + R(_o.Origin[1]) + "," + R(_o.Origin[2]) + ",1.,0.,1.)");
            }
            int sitePt = georeferenced ? E("IFCCARTESIANPOINT((0.,0.,0.))") : E("IFCCARTESIANPOINT((" + R(_o.Origin[0]) + "," + R(_o.Origin[1]) + "," + R(_o.Origin[2]) + "))");
            int sitePlacement = E("IFCLOCALPLACEMENT($," + Ref(E("IFCAXIS2PLACEMENT3D(" + Ref(sitePt) + ",$,$)")) + ")");
            _site = E("IFCSITE(" + S(NewId("site")) + ",$,'Site',$,$," + Ref(sitePlacement) + ",$,$,.ELEMENT.,$,$,$,$,$)");
            _buildingPlacement = E("IFCLOCALPLACEMENT(" + Ref(sitePlacement) + "," + Ref(_origin) + ")");
            _building = E("IFCBUILDING(" + S(NewId("building")) + ",$," + S(_o.ProjectName) + ",$,$," + Ref(_buildingPlacement) + ",$,$,.ELEMENT.,$,$,$)");
            E("IFCRELAGGREGATES(" + S(NewId("rel-project-site")) + ",$,$,$," + Ref(_project) + ",(" + Ref(_site) + "))");
            E("IFCRELAGGREGATES(" + S(NewId("rel-site-building")) + ",$,$,$," + Ref(_site) + ",(" + Ref(_building) + "))");
        }

        /// <summary>The name the finished file has: the export writes to "x.ifc.partial" or "x.ifczip.partial" first.</summary>
        private static string FileName(string path)
        {
            string n = Path.GetFileName(path);
            if (n.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 8);
            return n.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 7) + ".ifc" : n;
        }

        public IfcExportResult Result { get { return _r; } }

        public int Elements { get { return _r.Elements; } }

        /// <summary>Writes one element. False when it has no usable triangles (nothing written).</summary>
        public bool Add(IfcElementInput e)
        {
            LineSet lines = e.Triangles.Count == 0 && e.Lines.Count > 0 ? LineSet.Build(e.Lines, _o.Tolerance) : null;
            PlacedMesh mesh = lines != null ? null : PlacedMesh.Build(e.Triangles, e.Axes, _o.Tolerance);
            if (mesh == null && lines == null) { _r.DegenerateTriangles += e.Triangles.Count / 9; return false; }
            if (mesh != null) _r.DegenerateTriangles += mesh.Degenerate;
            double[] position = lines != null ? lines.Position : mesh.Position;

            // ---- class, predefined type
            ElementModelData data = e.Data ?? ElementModelData.Read(e.PropertySets);
            IfcClassMap.ClassResult cls = _map.Resolve(e.Category, data, e.Name);
            if (cls.Source == IfcClassMap.ClassSource.Model) _r.ClassFromModel++;
            else if (cls.Source == IfcClassMap.ClassSource.Word) _r.ClassFromWord++;
            else if (cls.Source == IfcClassMap.ClassSource.Category) _r.ClassFromCategory++;
            else
            {
                string cat = string.IsNullOrWhiteSpace(e.Category) ? "(no category)" : e.Category.Trim();
                int u;
                _r.UnmappedCategories[cat] = _r.UnmappedCategories.TryGetValue(cat, out u) ? u + 1 : 1;
            }

            // ---- geometry: a shape seen before is placed again, not written again
            TypeInfo type = TypeOf(e, data, cls);
            int shape = lines != null ? LineShape(lines, _o.Colours ? e.Colour : null) : ShapeOf(mesh, _o.Colours ? e.Colour : null, e.Transparency, type);

            // ---- element (its storey, and with it its placement, is decided in Finish)
            string storeyName = string.IsNullOrWhiteSpace(e.Storey) ? "" : e.Storey.Trim();
            string gid = GlobalId(e);
            string tag = e.SourceGuid == Guid.Empty ? "$" : S(e.SourceGuid.ToString("D"));
            int placement = _next++;
            int element = E(cls.Class.ToUpperInvariant() + "(" + S(gid) + ",$," + S(Label(e.Name)) + ",$," + S(Label(e.Category)) + "," + Ref(placement) + "," + Ref(shape) + "," + tag + "," +
                            IfcClassMap.Tail(cls.Class, cls.Predefined) + ")");
            double highest = position[2], lowest = lines != null ? position[2] : HeightRange(mesh, out highest);
            _members.Add(new Member { Id = element, Placement = placement, Storey = storeyName, MinZ = lowest - _o.Origin[2], LevelElevation = e.LevelElevation,
                                      MidZ = (lowest + highest) / 2 - _o.Origin[2], Bottom = e.BottomAboveLevel, Above = e.OriginAboveLevel, LevelGuid = e.LevelGuid ?? "", Position = position, Axes = mesh == null ? null : mesh.Axes });
            if (type != null) type.Members.Add(element);

            // ---- property tabs -> property sets, identical ones stored once
            var setNames = new HashSet<string>(StringComparer.Ordinal);    // Navisworks can show two tabs with one name
            if (_o.Properties)
            {
                var props = new List<int>();
                foreach (var set in e.PropertySets)
                {
                    props.Clear();
                    var seen = new HashSet<string>(StringComparer.Ordinal);     // IFC: property names unique within a set
                    foreach (var p in set.Value)
                    {
                        string name = string.IsNullOrEmpty(p.Key) ? "(unnamed)" : p.Key;
                        for (int k = 2; !seen.Add(name); k++) name = p.Key + " (" + k + ")";
                        props.Add(Property(name, p.Value ?? ""));
                    }
                    if (props.Count == 0) continue;
                    string setName = string.IsNullOrEmpty(set.Key) ? "(unnamed)" : set.Key, unique = setName;
                    for (int k = 2; !setNames.Add(unique); k++) unique = setName + " (" + k + ")";
                    ContentKey key = ContentKey.Start.Add(unique);
                    foreach (int p in props) key = key.Add(p);
                    int pset;
                    if (!_sets.TryGetValue(key, out pset))
                    {
                        pset = E("IFCPROPERTYSET(" + S(NewId("pset")) + ",$," + S(unique) + ",$,(" + string.Join(",", props.Select(Ref)) + "))");
                        _sets[key] = pset;
                        _r.StoredPropertySets++;
                    }
                    Describe(pset, element);
                    _r.PropertySets++;
                    _r.Properties += props.Count;
                }
                Quantities(cls.Class, data, element);
                if (data.Material.Length > 0) Add(_materials, data.Material, element);
                foreach (var s in data.Systems)
                {
                    SystemInfo si;
                    if (!_systems.TryGetValue(s[2] + "|" + s[0], out si)) _systems[s[2] + "|" + s[0]] = si = new SystemInfo { Name = s[0], Classification = s[1], Source = s[2] };
                    else if (si.Classification != s[1]) si.Classification = "";                 // one name, several classifications: none is claimed
                    si.Members.Add(element);
                }
                foreach (var c in data.Codes)
                {
                    CodeInfo ci;
                    if (!_codes.TryGetValue(c[0] + "|" + c[1], out ci)) _codes[c[0] + "|" + c[1]] = ci = new CodeInfo { System = c[0], Code = c[1], Title = c[2] };
                    ci.Members.Add(element);
                }
            }

            _r.Elements++;
            if (lines != null) _r.LineElements++;
            else { _r.Triangles += mesh.Faces.Count / 3; _r.Vertices += mesh.Q.Count / 3; }
            int n;
            _r.Classes[cls.Class] = _r.Classes.TryGetValue(cls.Class, out n) ? n + 1 : 1;
            return true;
        }

        private int _axisContext;

        /// <summary>An element without a surface: its polylines as the 'Axis' representation, in its colour.</summary>
        private int LineShape(LineSet l, double[] colour)
        {
            if (_axisContext == 0) _axisContext = E("IFCGEOMETRICREPRESENTATIONSUBCONTEXT('Axis','Model',*,*,*,*," + Ref(_modelContext) + ",$,.GRAPH_VIEW.,$)");
            var curves = new List<int>();
            foreach (var c in l.Chains)
            {
                var pts = new List<string>();
                for (int i = 0; i < c.Count; i += 3)
                {
                    var sb = new StringBuilder("IFCCARTESIANPOINT((");
                    for (int d = 0; d < 3; d++) { if (d > 0) sb.Append(','); AppendReal(sb, c[i + d] * l.Tolerance); }
                    pts.Add(Ref(E(sb.Append("))").ToString())));
                }
                int curve = E("IFCPOLYLINE((" + string.Join(",", pts) + "))");
                if (colour != null) E("IFCSTYLEDITEM(" + Ref(curve) + ",(" + Ref(CurveStyle(colour)) + "),$)");
                curves.Add(curve);
            }
            int rep = E("IFCSHAPEREPRESENTATION(" + Ref(_axisContext) + ",'Axis','Curve3D'," + Refs(curves) + ")");
            return E("IFCPRODUCTDEFINITIONSHAPE($,$,(" + Ref(rep) + "))");
        }

        private int CurveStyle(double[] c)
        {
            string rgb = string.Join(",", c.Select(v => R(Math.Round(Math.Max(0, Math.Min(1, v)), 4)))), key = "curve|" + rgb;
            int id;
            if (!_styles.TryGetValue(key, out id)) _styles[key] = id = E("IFCCURVESTYLE($,$,$," + Ref(E("IFCCOLOURRGB($," + rgb + ")")) + ",$)");
            return id;
        }

        /// <summary>Lowest (returned) and highest world Z of a mesh.</summary>
        private static double HeightRange(PlacedMesh m, out double highest)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = 0; i < m.Q.Count; i += 3)
            {
                double z = m.Axes == null ? m.Q[i + 2] : m.Axes[2] * m.Q[i] + m.Axes[5] * m.Q[i + 1] + m.Axes[8] * m.Q[i + 2];
                lo = Math.Min(lo, z);
                hi = Math.Max(hi, z);
            }
            highest = m.Position[2] + hi * m.Tolerance;
            return m.Position[2] + lo * m.Tolerance;
        }

        /// <summary>The element's IfcProductDefinitionShape. The first user of a shape gets its line in Finish, when it is known whether others followed.</summary>
        private int ShapeOf(PlacedMesh m, double[] colour, double transparency, TypeInfo type)
        {
            ContentKey key = m.Key;
            if (colour != null) key = key.Add(Style(colour, transparency));       // the colour belongs to the shape: a second colour is a second shape
            Shape s;
            if (!_shapes.TryGetValue(key, out s))
            {
                var sb = new StringBuilder(64 + m.Q.Count * 8);
                sb.Append("IFCCARTESIANPOINTLIST3D((");
                for (int i = 0; i < m.Q.Count; i += 3)
                {
                    sb.Append(i > 0 ? ",(" : "(");
                    AppendReal(sb, m.Q[i] * m.Tolerance); sb.Append(',');
                    AppendReal(sb, m.Q[i + 1] * m.Tolerance); sb.Append(',');
                    AppendReal(sb, m.Q[i + 2] * m.Tolerance); sb.Append(')');
                }
                sb.Append(_o.Schema == IfcSchema.Ifc4 ? "))" : "),$)");
                int points = E(sb.ToString());
                sb.Clear();
                sb.Append("IFCTRIANGULATEDFACESET(").Append(Ref(points)).Append(",$,").Append(m.IsClosed() ? ".T." : "$").Append(",(");
                for (int i = 0; i < m.Faces.Count; i += 3)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('(').Append(m.Faces[i] + 1).Append(',').Append(m.Faces[i + 1] + 1).Append(',').Append(m.Faces[i + 2] + 1).Append(')');
                }
                sb.Append("),$)");
                int faceSet = E(sb.ToString());
                if (colour != null) E("IFCSTYLEDITEM(" + Ref(faceSet) + ",(" + Ref(Style(colour, transparency)) + "),$)");
                s = new Shape { Representation = E("IFCSHAPEREPRESENTATION(" + Ref(_bodyContext) + ",'Body','Tessellation',(" + Ref(faceSet) + "))"), FirstShape = _next++, Uses = 1, Type = type };
                _shapes[key] = s;
                _r.Shapes++;
                _r.StoredTriangles += m.Faces.Count / 3;
                Note(type, s);
                return s.FirstShape;
            }
            if (s.Type != type) s.MixedTypes = true;
            Note(type, s);
            s.Uses++;
            _r.PlacedCopies++;
            if (s.Map == 0) s.Map = E("IFCREPRESENTATIONMAP(" + Ref(_origin) + "," + Ref(s.Representation) + ")");
            return MappedShape(s, _next++);
        }

        private int MappedShape(Shape s, int id)
        {
            if (_unitOperator == 0) _unitOperator = E("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$," + Ref(E("IFCCARTESIANPOINT((0.,0.,0.))")) + ",1.,$)");
            int item = E("IFCMAPPEDITEM(" + Ref(s.Map) + "," + Ref(_unitOperator) + ")");
            int rep = E("IFCSHAPEREPRESENTATION(" + Ref(_bodyContext) + ",'Body','MappedRepresentation',(" + Ref(item) + "))");
            Line(id, "IFCPRODUCTDEFINITIONSHAPE($,$,(" + Ref(rep) + "))");
            return id;
        }

        private int _unitOperator;

        private static void Note(TypeInfo type, Shape s)
        {
            if (type == null) return;
            if (type.Shape == null) type.Shape = s;
            else if (type.Shape != s) type.MixedShapes = true;
        }

        /// <summary>The element's type object (written in Finish): one per IFC class, category, family and type; null without family and type.</summary>
        private TypeInfo TypeOf(IfcElementInput e, ElementModelData d, IfcClassMap.ClassResult cls)
        {
            if (d.TypeName.Length == 0) return null;
            string key = string.Join("\u0001", new[] { cls.Class, cls.Predefined, e.Category ?? "", d.Family, d.Type });
            TypeInfo t;
            if (!_types.TryGetValue(key, out t))
                _types[key] = t = new TypeInfo { Class = cls.Class, Predefined = cls.Predefined, Name = d.TypeName, ElementType = d.Type, Tag = d.TypeId, Guid = d.TypeGuid };
            else
            {
                // the same family and type in two linked Revit files: neither file's own id is claimed for both
                if (t.Tag != d.TypeId) t.Tag = "";
                if (t.Guid != d.TypeGuid) t.Guid = "";
            }
            return t;
        }

        private int Property(string name, string value)
        {
            ContentKey key = ContentKey.Start.Add(name).Add(value);
            int id;
            if (_properties.TryGetValue(key, out id)) return id;
            id = E("IFCPROPERTYSINGLEVALUE(" + S(name) + ",$," + (value.Length <= 255 ? "IFCLABEL(" : "IFCTEXT(") + S(value) + "),$)");
            _properties[key] = id;
            _r.StoredProperties++;
            return id;
        }

        /// <summary>Notes that a stored property or quantity set describes the element (the relation is written in Finish).</summary>
        private void Describe(int set, int element)
        {
            List<int> l;
            if (!_setMembers.TryGetValue(set, out l)) { _setMembers[set] = l = new List<int>(1); _setOrder.Add(set); }
            l.Add(element);
        }

        /// <summary>
        /// The class's buildingSMART base quantity set from the Revit parameters Length, Area, Volume and Perimeter: the shown
        /// value in metres / m2 / m3, with the shown text as the description. Nothing is measured from the mesh.
        /// </summary>
        private void Quantities(string cls, ElementModelData d, int element)
        {
            string table;
            if (d.Quantities.Count == 0 || !IfcClassMap.BaseQuantities.TryGetValue(cls, out table)) return;
            string[] parts = table.Split(';');
            var lines = new List<string>();
            foreach (var q in d.Quantities)
                for (int i = 1; i < parts.Length; i++)
                {
                    int eq = parts[i].IndexOf('=');
                    if (parts[i].Substring(0, eq) != q.Item1) continue;
                    string kind = q.Item1 == "Area" ? "AREA" : q.Item1 == "Volume" ? "VOLUME" : "LENGTH";
                    lines.Add("IFCQUANTITY" + kind + "(" + S(parts[i].Substring(eq + 1)) + "," + S("Revit parameter " + q.Item1 + " = " + q.Item3) + ",$," + R9(q.Item2) + ",$)");
                }
            if (lines.Count == 0) return;
            ContentKey key = ContentKey.Start.Add(parts[0]);
            foreach (string l in lines) key = key.Add(l);
            int set;
            if (!_sets.TryGetValue(key, out set))
            {
                var ids = lines.Select(E).ToList();
                set = E("IFCELEMENTQUANTITY(" + S(NewId("qto")) + ",$," + S(parts[0]) + ",$,'Revit parameter values as shown by Navisworks',(" + string.Join(",", ids.Select(Ref)) + "))");
                _sets[key] = set;
            }
            Describe(set, element);
            _r.QuantitySets++;
        }

        /// <summary>IfcDistributionSystem type for the Revit system classifications with one clear counterpart; the others stay NOTDEFINED.</summary>
        private static string SystemType(string classification)
        {
            switch ((classification ?? "").Trim().ToLowerInvariant())
            {
                case "supply air": case "return air": return "VENTILATION";
                case "exhaust air": return "EXHAUST";
                case "domestic cold water": return "DOMESTICCOLDWATER";
                case "domestic hot water": return "DOMESTICHOTWATER";
                case "sanitary": return "SEWAGE";
                case "vent": return "VENT";
                case "fire protection wet": case "fire protection dry": case "fire protection pre-action": case "fire protection other": return "FIREPROTECTION";
                case "power": return "ELECTRICAL";
                case "data": return "DATA";
                case "telephone": return "TELEPHONE";
                case "security": return "SECURITY";
                case "communication": return "COMMUNICATION";
                case "controls": return "CONTROL";
                default: return "NOTDEFINED";
            }
        }

        /// <summary>Shapes, types, shared sets, materials, systems, classification: everything that waited for the last element.</summary>
        private void WriteShared()
        {
            foreach (var s in _shapes.Values)
                if (s.Uses == 1) Line(s.FirstShape, "IFCPRODUCTDEFINITIONSHAPE($,$,(" + Ref(s.Representation) + "))");
                else MappedShape(s, s.FirstShape);
            foreach (var kv in _types.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                TypeInfo t = kv.Value;
                string gid = t.Guid;
                if (!IsGlobalId(gid) || !_globalIds.Add(gid)) gid = NewId("type|" + kv.Key);
                // the type owns the shape only when it is the type's one shape and no other type uses it
                bool own = t.Shape != null && !t.MixedShapes && t.Shape.Map != 0 && !t.Shape.MixedTypes;
                int id = E(t.Class.ToUpperInvariant() + "TYPE(" + S(gid) + ",$," + S(Label(t.Name)) + ",$,$,$," + (own ? "(" + Ref(t.Shape.Map) + ")" : "$") + "," +
                           (string.IsNullOrEmpty(t.Tag) ? "$" : S(Label(t.Tag))) + "," + (t.ElementType.Length == 0 ? "$" : S(Label(t.ElementType))) + "," + IfcClassMap.TypeTail(t.Class, t.Predefined) + ")");
                E("IFCRELDEFINESBYTYPE(" + S(NewId("rel-type")) + ",$,$,$," + Refs(t.Members) + "," + Ref(id) + ")");
            }
            _r.Types = _types.Count;
            foreach (int set in _setOrder)
                E("IFCRELDEFINESBYPROPERTIES(" + S(NewId("rel-pset")) + ",$,$,$," + Refs(_setMembers[set]) + "," + Ref(set) + ")");
            foreach (var m in _materials.OrderBy(k => k.Key, StringComparer.Ordinal))
                E("IFCRELASSOCIATESMATERIAL(" + S(NewId("rel-material")) + ",$,$,$," + Refs(m.Value) + "," + Ref(E("IFCMATERIAL(" + S(Label(m.Key)) + ",$,$)")) + ")");
            _r.Materials = _materials.Count;
            foreach (var kv in _systems.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                SystemInfo s = kv.Value;
                int id = E("IFCDISTRIBUTIONSYSTEM(" + S(NewId("system|" + kv.Key)) + ",$," + S(Label(s.Name)) + ",$," + S(s.Classification.Length > 0 ? Label(s.Classification) : s.Source) + ",$,." + SystemType(s.Classification) + ".)");
                E("IFCRELASSIGNSTOGROUP(" + S(NewId("rel-system")) + ",$,$,$," + Refs(s.Members) + ",$," + Ref(id) + ")");
                if (_o.Schema == IfcSchema.Ifc4) E("IFCRELSERVICESBUILDINGS(" + S(NewId("rel-services")) + ",$,$,$," + Ref(id) + ",(" + Ref(_building) + "))");
            }
            _r.Systems = _systems.Count;
            foreach (var g in _codes.OrderBy(k => k.Key, StringComparer.Ordinal).GroupBy(k => k.Value.System))
            {
                int system = E("IFCCLASSIFICATION($,$,$," + S(g.Key) + ",$,$,$)");
                foreach (var kv in g)
                {
                    int code = E("IFCCLASSIFICATIONREFERENCE($," + S(Label(kv.Value.Code)) + "," + (kv.Value.Title.Length == 0 ? "$" : S(Label(kv.Value.Title))) + "," + Ref(system) + ",$,$)");
                    E("IFCRELASSOCIATESCLASSIFICATION(" + S(NewId("rel-class")) + ",$,$,$," + Refs(kv.Value.Members) + "," + Ref(code) + ")");
                }
            }
            _r.ClassificationCodes = _codes.Count;
        }

        private static string Refs(List<int> ids) { return "(" + string.Join(",", ids.Select(Ref)) + ")"; }

        /// <summary>A placement relative to <paramref name="parent"/> at x, y, z with the given axes (null = the parent's).</summary>
        private int Placement(int parent, double x, double y, double z, double[] axes, int id)
        {
            int p = E("IFCCARTESIANPOINT((" + R7(x) + "," + R7(y) + "," + R7(z) + "))");
            string dirs = axes == null ? ",$,$" : "," + Ref(Direction(axes, 6)) + "," + Ref(Direction(axes, 0));
            Line(id, "IFCLOCALPLACEMENT(" + Ref(parent) + "," + Ref(E("IFCAXIS2PLACEMENT3D(" + Ref(p) + dirs + ")")) + ")");
            return id;
        }

        private readonly Dictionary<string, int> _directions = new Dictionary<string, int>(StringComparer.Ordinal);

        private int Direction(double[] a, int i)
        {
            Func<double, string> f = v => { v = Math.Round(v, 15); return v == 0 ? "0." : v.ToString("0.0##############", CultureInfo.InvariantCulture); };
            string text = "IFCDIRECTION((" + f(a[i]) + "," + f(a[i + 1]) + "," + f(a[i + 2]) + "))";
            int id;
            if (!_directions.TryGetValue(text, out id)) _directions[text] = id = E(text);
            return id;
        }

        /// <summary>
        /// Decides the storeys, writes them and the spatial relations, and closes the file.
        /// Storey heights: the Revit level elevation; else from the elements' own "Bottom Elevation" / "Elevation from Level", when more
        /// than half agree; else, for every level name, the 5th percentile of the lowest point of the elements that name it.
        /// An element without a level goes to the highest storey whose height is at or below its lowest point (+0.1 m);
        /// below every storey it goes to the lowest one. Each element gets an "AVA Export - Storey" property set saying which.
        /// </summary>
        public IfcExportResult Finish()
        {
            if (_finished) return _r;
            // Storey heights. Preferred: the Revit level elevations Navisworks shows, moved into model coordinates by one offset
            // (median over the storeys of "height from elements - Revit elevation"; one biased storey cannot move it).
            // Fallback: the height from the elements (5th percentile of the lowest points of the elements naming the level).
            var named = _members.Where(m => m.Storey.Length > 0).GroupBy(m => m.Storey, StringComparer.Ordinal).ToList();
            var derived = named.ToDictionary(g => g.Key, g => Percentile(g.Select(m => m.MinZ).ToList(), 0.05), StringComparer.Ordinal);
            var revit = new Dictionary<string, double>(StringComparer.Ordinal);
            var guids = new Dictionary<string, string>(StringComparer.Ordinal);
            var conflicts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var g in named)
            {
                var evs = g.Where(m => m.LevelElevation.HasValue).GroupBy(m => Math.Round(m.LevelElevation.Value, 4)).OrderByDescending(x => x.Count()).ToList();
                if (evs.Count > 0) revit[g.Key] = evs[0].Key;
                // the same level name at different elevations (levels of different Revit models): the most frequent one is used
                if (evs.Count > 1) conflicts[g.Key] = string.Join(", ", evs.Select(x => x.Key.ToString("0.000", CultureInfo.InvariantCulture) + " m x" + x.Count()));
                var gid = g.Where(m => IsGlobalId(m.LevelGuid)).GroupBy(m => m.LevelGuid, StringComparer.Ordinal).OrderByDescending(x => x.Count()).FirstOrDefault();
                if (gid != null) guids[g.Key] = gid.Key;
            }
            if (revit.Count >= 2) _r.LevelOffset = Offset(revit.Select(kv => derived[kv.Key] - kv.Value).ToList());
            var height = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var g in named)
                height[g.Key] = _r.LevelOffset.HasValue && revit.ContainsKey(g.Key) ? revit[g.Key] + _r.LevelOffset.Value : derived[g.Key];
            // No level elevation in the file: the elements say how high they stand above their level, so level = height in the model - that value.
            var measured = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var g in named)
            {
                if (_r.LevelOffset.HasValue && revit.ContainsKey(g.Key)) continue;
                int agree, of;
                double? h = Agreed(g.Where(m => m.Bottom.HasValue).Select(m => m.MinZ - m.Bottom.Value).ToList(), 1, out agree, out of);
                string property = "Bottom Elevation";
                if (h == null) { h = Agreed(g.Where(m => m.Above.HasValue).Select(m => m.MidZ - m.Above.Value).ToList(), 3, out agree, out of); property = "Elevation from Level"; }
                if (h == null) continue;
                height[g.Key] = h.Value;
                measured[g.Key] = "Height in the model minus '" + property + "', " + agree + " of " + of + " element(s) agree";
            }
            var levels = height.Select(kv => new KeyValuePair<string, double>(kv.Key, kv.Value))
                               .OrderBy(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            var bySource = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var contained = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var storeyOf = new List<string>(_members.Count);
            foreach (var m in _members)
            {
                string storey, source;
                if (m.Storey.Length > 0) { storey = m.Storey; source = "Level property"; _r.StoreyFromProperty++; }
                else if (levels.Count == 0) { storey = "Unassigned"; source = "No level in the export"; _r.StoreyNoLevels++; }
                else
                {
                    int k = levels.FindLastIndex(l => l.Value <= m.MinZ + 0.1);
                    if (k >= 0) { storey = levels[k].Key; source = "Elevation (derived)"; _r.StoreyFromElevation++; }
                    else { storey = levels[0].Key; source = "Below the lowest level (lowest level used)"; _r.StoreyBelowLowest++; }
                }
                storeyOf.Add(storey);
                Add(contained, storey, m.Id);
                Add(bySource, source, m.Id);
            }

            // storeys in height order (the "Unassigned" one, if any, last and without height)
            var storeyIds = new List<KeyValuePair<string, int>>();
            var storeyBase = new Dictionary<string, KeyValuePair<int, double>>(StringComparer.Ordinal);      // name -> placement, height
            foreach (var l in levels)
            {
                // GlobalId = the Revit level's IfcGUID when shown (the same level identity as Revit's own IFC export)
                string gid;
                bool fromRevit = guids.TryGetValue(l.Key, out gid) && _globalIds.Add(gid);
                if (!fromRevit) gid = NewId("storey|" + l.Key);
                int storeyPlacement = Placement(_buildingPlacement, 0, 0, Math.Round(l.Value, 4), null, _next++);
                storeyBase[l.Key] = new KeyValuePair<int, double>(storeyPlacement, Math.Round(l.Value, 4));
                int storey = E("IFCBUILDINGSTOREY(" + S(gid) + ",$," + S(Label(l.Key)) + ",$,$," + Ref(storeyPlacement) + ",$,$,.ELEMENT.," + R(l.Value) + ")");
                storeyIds.Add(new KeyValuePair<string, int>(l.Key, storey));
                _r.StoreyElevations.Add(new KeyValuePair<string, double>(l.Key, l.Value + _o.Origin[2]));
                bool real = _r.LevelOffset.HasValue && revit.ContainsKey(l.Key);
                string source = real ? "Revit level elevation + model offset" : measured.ContainsKey(l.Key) ? measured[l.Key] : "Derived from the elements on this level";
                var props = new List<string>
                {
                    Ref(E("IFCPROPERTYSINGLEVALUE('Height source',$,IFCLABEL(" + S(source) + "),$)")),
                    Ref(E("IFCPROPERTYSINGLEVALUE('Height in model (m)',$,IFCLABEL(" + S((l.Value + _o.Origin[2]).ToString("0.000", CultureInfo.InvariantCulture)) + "),$)")),
                    Ref(E("IFCPROPERTYSINGLEVALUE('Height from elements (m)',$,IFCLABEL(" + S((derived[l.Key] + _o.Origin[2]).ToString("0.000", CultureInfo.InvariantCulture)) + "),$)"))
                };
                if (revit.ContainsKey(l.Key))
                    props.Add(Ref(E("IFCPROPERTYSINGLEVALUE('Revit elevation (m)',$,IFCLABEL(" + S(revit[l.Key].ToString("0.000", CultureInfo.InvariantCulture)) + "),$)")));
                int pset = E("IFCPROPERTYSET(" + S(NewId("pset-level|" + l.Key)) + ",$,'AVA Export - Level',$,(" + string.Join(",", props) + "))");
                E("IFCRELDEFINESBYPROPERTIES(" + S(NewId("rel-level|" + l.Key)) + ",$,$,$,(" + Ref(storey) + ")," + Ref(pset) + ")");
                _r.StoreyDetails.Add(l.Key + ": height used " + (l.Value + _o.Origin[2]).ToString("0.000", CultureInfo.InvariantCulture) + " m (" + source + "); from elements " +
                                     (derived[l.Key] + _o.Origin[2]).ToString("0.000", CultureInfo.InvariantCulture) + " m" +
                                     (revit.ContainsKey(l.Key) ? "; Revit elevation " + revit[l.Key].ToString("0.000", CultureInfo.InvariantCulture) + " m" : "") +
                                     "; GlobalId " + (fromRevit ? "= Revit level IfcGUID " + gid : "derived") +
                                     (conflicts.ContainsKey(l.Key) ? "; SAME NAME AT SEVERAL ELEVATIONS: " + conflicts[l.Key] : ""));
            }
            if (contained.ContainsKey("Unassigned") && !levels.Any(l => l.Key == "Unassigned"))
            {
                int placement = Placement(_buildingPlacement, 0, 0, 0, null, _next++);
                storeyBase["Unassigned"] = new KeyValuePair<int, double>(placement, 0);
                storeyIds.Add(new KeyValuePair<string, int>("Unassigned", E("IFCBUILDINGSTOREY(" + S(NewId("storey|Unassigned")) + ",$,'Unassigned',$,$," + Ref(placement) + ",$,$,.ELEMENT.,$)")));
            }
            for (int i = 0; i < _members.Count; i++)
            {
                Member m = _members[i];
                var at = storeyBase[storeyOf[i]];
                Placement(at.Key, m.Position[0] - _o.Origin[0], m.Position[1] - _o.Origin[1], m.Position[2] - _o.Origin[2] - at.Value, m.Axes, m.Placement);
            }
            if (storeyIds.Count > 0)
                E("IFCRELAGGREGATES(" + S(NewId("rel-building-storeys")) + ",$,$,$," + Ref(_building) + ",(" + string.Join(",", storeyIds.Select(s => Ref(s.Value))) + "))");
            foreach (var st in storeyIds)
            {
                List<int> ids;
                if (!contained.TryGetValue(st.Key, out ids) || ids.Count == 0) continue;
                E("IFCRELCONTAINEDINSPATIALSTRUCTURE(" + S(NewId("rel-contained")) + ",$,$,$,(" + string.Join(",", ids.Select(Ref)) + ")," + Ref(st.Value) + ")");
                _r.StoreyCounts[st.Key] = ids.Count;
            }
            // one shared property set per storey source
            foreach (var kv in bySource)
            {
                int prop = E("IFCPROPERTYSINGLEVALUE('Storey source',$,IFCLABEL(" + S(kv.Key) + "),$)");
                int pset = E("IFCPROPERTYSET(" + S(NewId("pset-storey|" + kv.Key)) + ",$,'AVA Export - Storey',$,(" + Ref(prop) + "))");
                E("IFCRELDEFINESBYPROPERTIES(" + S(NewId("rel-storey-source")) + ",$,$,$,(" + string.Join(",", kv.Value.Select(Ref)) + ")," + Ref(pset) + ")");
            }
            WriteShared();
            _w.WriteLine("ENDSEC;");
            _w.WriteLine("END-ISO-10303-21;");
            _w.Flush();
            _r.Bytes = _w.BaseStream.Length;
            _r.Storeys = storeyIds.Count;
            _r.Styles = _styles.Count;
            _w.Dispose();
            _finished = true;
            return _r;
        }

        private static void Add(Dictionary<string, List<int>> d, string key, int id)
        {
            List<int> l;
            if (!d.TryGetValue(key, out l)) { l = new List<int>(); d[key] = l; }
            l.Add(id);
        }

        /// <summary>
        /// Revit datum -> model offset from the per-storey estimates "height from elements - Revit elevation". Heights from
        /// elements are pulled down by elements hung below their level and by same-named levels of other models, so the
        /// most frequent value (0.1 m bins, neighbours included) is taken, not the mean; ties fall back to the median.
        /// </summary>
        private static double Offset(List<double> offsets)
        {
            var bins = offsets.GroupBy(o => (long)Math.Round(o / 0.1)).ToList();
            Func<long, int> support = b => offsets.Count(o => Math.Abs((long)Math.Round(o / 0.1) - b) <= 1);
            int best = bins.Max(b => support(b.Key));
            if (best <= 1) return Median(offsets);
            var top = bins.Where(b => support(b.Key) == best).Select(b => b.Key).ToList();
            double med = Median(new List<double>(offsets));
            long pick = top.OrderBy(b => Math.Abs(b * 0.1 - med)).First();
            return offsets.Where(o => Math.Abs((long)Math.Round(o / 0.1) - pick) <= 1).Average();
        }

        /// <summary>The value more than half of the estimates agree on within 2 cm (their median); null without such a value.</summary>
        private static double? Agreed(List<double> v, int atLeast, out int agree, out int of)
        {
            agree = 0;
            of = v.Count;
            if (v.Count == 0) return null;
            double middle = Median(v);                                       // more than half agreeing = the median is one of them
            var near = v.Where(x => Math.Abs(x - middle) <= 0.02).ToList();
            agree = near.Count;
            return near.Count >= atLeast && near.Count * 2 > v.Count ? Median(near) : (double?)null;
        }

        private static double Median(List<double> v)
        {
            v.Sort();
            int n = v.Count;
            return n % 2 == 1 ? v[n / 2] : (v[n / 2 - 1] + v[n / 2]) / 2.0;
        }

        /// <summary>An IFC GlobalId: 22 characters of the IFC base-64 alphabet, first one 0-3.</summary>
        private static bool IsGlobalId(string g)
        {
            if (g == null || g.Length != 22 || g[0] < '0' || g[0] > '3') return false;
            foreach (char c in g) if (Base64Chars.IndexOf(c) < 0) return false;
            return true;
        }

        private static double Percentile(List<double> v, double p)
        {
            v.Sort();
            return v[Math.Min(v.Count - 1, (int)Math.Floor(p * (v.Count - 1)))];
        }

        public void Dispose()
        {
            if (!_finished) { try { _w.Dispose(); } catch { } }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>IfcLabel is STRING(255) in IFC4: longer names are cut (the full text stays in the property sets).</summary>
        private string Label(string text)
        {
            text = text ?? "";
            if (text.Length <= 255) return text;
            _r.TruncatedLabels++;
            int n = char.IsHighSurrogate(text[254]) ? 254 : 255;
            return text.Substring(0, n);
        }

        private int Style(double[] rgb, double transparency)
        {
            string key = R3(rgb[0]) + "|" + R3(rgb[1]) + "|" + R3(rgb[2]) + "|" + R3(transparency);
            int id;
            if (_styles.TryGetValue(key, out id)) return id;
            int colour = E("IFCCOLOURRGB($," + R3(Clamp(rgb[0])) + "," + R3(Clamp(rgb[1])) + "," + R3(Clamp(rgb[2])) + ")");
            int shading = E("IFCSURFACESTYLESHADING(" + Ref(colour) + "," + R3(Clamp(transparency)) + ")");
            id = E("IFCSURFACESTYLE($,.BOTH.,(" + Ref(shading) + "))");
            _styles[key] = id;
            return id;
        }

        private static double Clamp(double v) { return Math.Max(0.0, Math.Min(1.0, v)); }

        private string GlobalId(IfcElementInput e)
        {
            Guid g = e.SourceGuid;
            if (g == Guid.Empty) { _r.WithoutGuid++; g = Derived("element|" + _o.SourceFile + "|" + e.StableKey); }
            string id = Compress(g);
            for (int k = 2; !_globalIds.Add(id); k++)          // the same GUID twice (e.g. a model appended twice)
            {
                if (k == 2) _r.DuplicateGuids++;
                id = Compress(Derived(g.ToString("N") + "|" + k));
            }
            return id;
        }

        private string NewId(string what)
        {
            string id = Compress(Derived("ava|" + _o.SourceFile + "|" + _o.ProjectName + "|" + what + "|" + _next));
            _globalIds.Add(id);
            return id;
        }

        /// <summary>Deterministic GUID from text (same input, same GlobalId in every export).</summary>
        private static Guid Derived(string text)
        {
            using (var md5 = MD5.Create()) return new Guid(md5.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        private const string Base64Chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

        /// <summary>IFC GlobalId: the 128-bit GUID (in its written hex order) as 22 characters of the IFC base-64 alphabet.</summary>
        public static string Compress(Guid g)
        {
            BigInteger v = BigInteger.Parse("0" + g.ToString("N"), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var c = new char[22];
            for (int i = 21; i >= 0; i--) { c[i] = Base64Chars[(int)(v % 64)]; v /= 64; }
            return new string(c);
        }

        private int E(string body)
        {
            int id = _next++;
            Line(id, body);
            return id;
        }

        /// <summary>The line of an id that was given out earlier.</summary>
        private void Line(int id, string body)
        {
            _w.Write('#');
            _w.Write(id.ToString(CultureInfo.InvariantCulture));
            _w.Write('=');
            _w.Write(body);
            _w.Write(";\n");
        }

        private static string Ref(int id) { return "#" + id.ToString(CultureInfo.InvariantCulture); }

        private static string R7(double v) { v = Math.Round(v, 7); return v == 0 ? "0." : v.ToString("0.0######", CultureInfo.InvariantCulture); }

        private static string R9(double v) { v = Math.Round(v, 9); return v == 0 ? "0." : v.ToString("0.0########", CultureInfo.InvariantCulture); }

        /// <summary>STEP REAL with 0.1 mm resolution (always with a decimal point).</summary>
        private static string R(double v)
        {
            v = Math.Round(v, 4);
            if (v == 0) return "0.";
            string s = v.ToString("0.0###", CultureInfo.InvariantCulture);
            return s;
        }

        /// <summary>
        /// Same text as <see cref="R"/> without creating a string per number (tens of millions per export): the value is
        /// rounded to 0.1 mm exactly as Math.Round(v, 4) does, then written as integer digits.
        /// </summary>
        private static void AppendReal(StringBuilder sb, double v)
        {
            double scaled = Math.Round(v * 10000.0);
            if (scaled == 0 || double.IsNaN(scaled) || Math.Abs(scaled) > 9e15) { if (scaled == 0) { sb.Append("0."); return; } sb.Append(R(v)); return; }
            long q = (long)scaled;
            if (q < 0) { sb.Append('-'); q = -q; }
            long whole = q / 10000, frac = q % 10000;
            sb.Append(whole.ToString(CultureInfo.InvariantCulture)).Append('.');
            if (frac == 0) { sb.Append('0'); return; }
            int digits = 4;
            while (frac % 10 == 0) { frac /= 10; digits--; }
            string f = frac.ToString(CultureInfo.InvariantCulture);
            for (int i = f.Length; i < digits; i++) sb.Append('0');
            sb.Append(f);
        }

        /// <summary>For tests: the fast formatter's text.</summary>
        public static string RealText(double v) { var sb = new StringBuilder(); AppendReal(sb, v); return sb.ToString(); }

        /// <summary>For tests: the reference formatter's text.</summary>
        public static string RealTextReference(double v) { return R(v); }

        private static string R3(double v) { return Math.Round(v, 3).ToString("0.0##", CultureInfo.InvariantCulture); }

        private static string S(string text) { return "'" + Esc(text ?? "") + "'"; }

        /// <summary>STEP string body: '' and \\ escaped, characters outside printable ASCII as \X2\ (UTF-16) / \X4\ (beyond BMP).</summary>
        public static string Esc(string text)
        {
            var sb = new StringBuilder(text.Length + 8);
            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (ch >= 32 && ch <= 126)
                {
                    if (ch == '\'') sb.Append("''");
                    else if (ch == '\\') sb.Append("\\\\");
                    else sb.Append(ch);
                    i++;
                    continue;
                }
                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append("\\X4\\");
                    while (i + 1 < text.Length && char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
                    {
                        sb.Append(char.ConvertToUtf32(text[i], text[i + 1]).ToString("X8", CultureInfo.InvariantCulture));
                        i += 2;
                    }
                    sb.Append("\\X0\\");
                    continue;
                }
                sb.Append("\\X2\\");
                while (i < text.Length && (text[i] < 32 || text[i] > 126) && !(char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])))
                {
                    char u = char.IsSurrogate(text[i]) ? '�' : text[i];      // a lone surrogate is not valid text
                    sb.Append(((int)u).ToString("X4", CultureInfo.InvariantCulture));
                    i++;
                }
                sb.Append("\\X0\\");
            }
            return sb.ToString();
        }
    }
}

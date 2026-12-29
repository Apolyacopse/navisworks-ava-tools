using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>How elements are put on DXF layers.</summary>
    public enum DxfLayerScheme { Category, CategoryAndLevel, Level, SingleLayer }

    /// <summary>The AutoCAD object an element's surface is written as.</summary>
    public enum DxfObjectType
    {
        /// <summary>MESH (AutoCAD 2010 and newer): whole faces, no size limit, can be turned into a solid.</summary>
        Mesh,
        /// <summary>Polyface mesh (every AutoCAD version, Revit): triangles with hidden edges, 32,767 vertices at most.</summary>
        Polyface
    }

    public sealed class DxfExportOptions
    {
        public string SourceFile = "";
        public string PluginVersion = "";
        public double[] Origin = { 0, 0, 0 };            // metres; subtracted from every vertex
        public double Tolerance = 1e-3;                  // metres; vertices on this grid, closer ones merged
        public bool Millimetres = true;                  // drawing units: millimetres ($INSUNITS 4) or metres ($INSUNITS 6)
        public DxfLayerScheme Layers = DxfLayerScheme.Category;
        public bool EntityColours = true;                // Navisworks colour on the entity when it differs from its layer's colour
        public bool ElementData = true;                  // name, category, level, GUID as XDATA (application AVA_TOOLS)
        public bool HideCoplanarEdges = true;            // triangles in one plane become one face (mesh) / their edges are invisible (polyface)
        public DxfObjectType Objects = DxfObjectType.Mesh;
        public bool Blocks = true;                       // a shape that occurs more than once in a family type = one block, inserted many times
        public int MaxMeshVertices = 32767;              // polyface mesh limit (vertices and faces each); bigger elements are split
    }

    public sealed class DxfExportResult
    {
        /// <summary>Per element as placed in the drawing (a block's content counts for every insert).</summary>
        public int Elements, Meshes, SplitElements, Vertices, Faces;
        /// <summary>As stored in the file.</summary>
        public int DegenerateTriangles, HiddenEdges, Layers, TruncatedTexts, ColouredEntities, LineElements, Blocks, Inserts, StoredTriangles, StoredFaces;
        public long Bytes;
        /// <summary>min x,y,z, max x,y,z in drawing units (null when nothing was written).</summary>
        public double[] Extents;
        public readonly SortedDictionary<string, int> LayerCounts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Streams an ASCII DXF: every element is one mesh (MESH, AutoCAD 2010 format AC1024) or polyface mesh (AutoCAD 2004
    /// format AC1018; split over 32,767 vertices or faces) on a layer by category / level, with its Navisworks colour and
    /// transparency and its name, type, category, level, GUID, system and material as XDATA. A shape that occurs again in
    /// the same family type becomes one block named after the type; its elements are inserts of it, each with its own
    /// layer, colour and data. Entities and blocks go to side files while the walk runs; the header, tables and objects
    /// are written around them at the end (tables must come first in a DXF and are only known at the end). Text is
    /// UTF-8 in the 2010 format (its own encoding) and 7-bit ASCII with \U+XXXX escapes in the 2004 format, so the file reads
    /// the same on every code page. No author or user name anywhere.
    /// </summary>
    public sealed class DxfWriter : IElementSink
    {
        public const string AppId = "AVA_TOOLS";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private const string Nl = "\n";                 // LF: read by AutoCAD and every DXF reader, 1 byte per line less than CR LF

        // Fixed handles of the drawing skeleton (below FirstHandle); everything written later counts up from FirstHandle.
        private const int HLayerTable = 0x1, HLtypeTable = 0x2, HAppidTable = 0x3, HDimstyleTable = 0x4, HStyleTable = 0x5, HUcsTable = 0x6,
                          HViewTable = 0x7, HVportTable = 0x8, HBlockRecordTable = 0x9, HRootDict = 0xA, HColorDict = 0xB, HGroupDict = 0xC,
                          HLayoutDict = 0xD, HMaterialDict = 0xE, HMlineDict = 0x10, HPlotSettingsDict = 0x11, HPlotStyleDict = 0x12,
                          HPlotStyleNormal = 0x13, HModelRecord = 0x17, HModelBlock = 0x18, HModelEnd = 0x19, HModelLayout = 0x1A,
                          HPaperRecord = 0x1B, HPaperBlock = 0x1C, HPaperEnd = 0x1D, HPaperLayout = 0x1E, HMatByBlock = 0x1F,
                          HMatByLayer = 0x20, HMatGlobal = 0x21, HMlineStandard = 0x22, HVportActive = 0x23, HLtByBlock = 0x24,
                          HLtByLayer = 0x25, HLtContinuous = 0x26, HLayer0 = 0x27, HStyleStandard = 0x29, HAppAcad = 0x2A,
                          HDimStandard = 0x2B, HAppAva = 0x30;
        private const int FirstHandle = 0x100;

        private readonly DxfExportOptions _o;
        private readonly string _path, _bodyPath, _blockPath;
        private readonly Side _body, _blocks;
        private readonly double _scale;                 // metres -> drawing units
        private readonly int _decimals;                 // decimals of a coordinate in drawing units
        private readonly long _factor;                  // grid step in units of 10^-decimals
        private readonly double _unit;                  // metres -> units of 10^-(decimals + 2): placements keep a hundredth of the grid
        private long _next = FirstHandle;
        private readonly DxfExportResult _r = new DxfExportResult();
        private readonly double[] _ext = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
        private bool _finished;

        /// <summary>A side file and the position in it, in bytes.</summary>
        private sealed class Side
        {
            private readonly StreamWriter _w;
            public long Position;
            public Side(string path) { _w = new StreamWriter(path, false, Utf8, 1 << 20) { NewLine = Nl }; }
            public void Put(string s) { _w.Write(s); Position += Utf8.GetByteCount(s); }
            public void Close() { _w.Dispose(); }
        }

        /// <summary>A shape written so far: its first element (still a plain mesh) and, once it occurs again, its block.</summary>
        private sealed class Shape
        {
            public string Handle, LayerLine, Colour, Block;
            public long Start, End, DataStart, DataEnd;         // the first element's entities in the side file, its XDATA inside them
            public double[] Position, Axes;
        }

        private readonly Dictionary<ContentKey, Shape> _shapes = new Dictionary<ContentKey, Shape>();
        private readonly HashSet<string> _blockNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string[]> _blockRecords = new List<string[]>();         // name, record handle

        private sealed class LayerInfo { public string Name; public int Rgb = -1; }
        private readonly Dictionary<string, LayerInfo> _layers = new Dictionary<string, LayerInfo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Called after each element: the element, the handle of its first mesh, its layer, the number of meshes, the faces written.</summary>
        public Action<IfcElementInput, string, string, int, int> Written;

        public DxfWriter(string path, DxfExportOptions options)
        {
            _path = path;
            _o = options;
            _bodyPath = path + ".entities";
            _blockPath = path + ".blocks";
            _scale = _o.Millimetres ? 1000.0 : 1.0;
            double step = _o.Tolerance * _scale;                           // grid step in drawing units, e.g. 1 mm or 0.001 m
            _decimals = Math.Max(0, (int)Math.Round(-Math.Log10(step)));
            _factor = Math.Max(1, (long)Math.Round(step * Math.Pow(10, _decimals)));
            _unit = _scale * Pow10(_decimals + 2);
            _body = new Side(_bodyPath);
            _blocks = new Side(_blockPath);
            _layers["0"] = new LayerInfo { Name = "0", Rgb = 0xFFFFFF };
        }

        public DxfExportResult Result { get { return _r; } }

        public int Elements { get { return _r.Elements; } }

        /// <summary>Writes one element: a mesh, or an insert of its type's block. False when it has no usable triangles.</summary>
        public bool Add(IfcElementInput e)
        {
            LineSet lines = e.Triangles.Count == 0 && e.Lines.Count > 0 ? LineSet.Build(e.Lines, _o.Tolerance) : null;
            PlacedMesh m = lines != null ? null : PlacedMesh.Build(e.Triangles, e.Axes, _o.Tolerance);
            if (m == null && lines == null) { _r.DegenerateTriangles += e.Triangles.Count / 9; return false; }
            if (m != null)
            {
                _r.DegenerateTriangles += m.Degenerate;
                for (int d = 0; d < 3; d++) m.Position[d] -= _o.Origin[d];
                Extend(m);
            }

            // ---- layer and colour
            string layer = LayerOf(e);
            LayerInfo li;
            if (!_layers.TryGetValue(layer, out li)) { li = new LayerInfo { Name = layer }; _layers[layer] = li; }
            layer = li.Name;
            int rgb = e.Colour == null ? -1 : Rgb(e.Colour);
            if (li.Rgb < 0 && rgb >= 0) li.Rgb = rgb;                       // the layer takes its first element's colour
            bool own = _o.EntityColours && rgb >= 0 && rgb != li.Rgb;
            bool clear = _o.EntityColours && e.Transparency > 0.004;            // layers carry no transparency: always on the entity
            string colour = "";
            if (own) colour += " 62" + Nl + Aci(rgb).ToString(CultureInfo.InvariantCulture) + Nl + "420" + Nl + rgb.ToString(CultureInfo.InvariantCulture) + Nl;
            if (clear) colour += "440" + Nl + Transparency(e.Transparency).ToString(CultureInfo.InvariantCulture) + Nl;
            if (own || clear) _r.ColouredEntities++;
            string layerLine = "  8" + Nl + Text(layer, 255) + Nl;

            if (lines != null)
            {
                string h = WriteLines(e, lines, layerLine, colour);
                Count(layer);
                _r.LineElements++;
                _r.Meshes += lines.Chains.Count;
                if (Written != null) Written(e, h, layer, lines.Chains.Count, 0);
                return true;
            }

            // ---- the element itself: a mesh, or an insert once the shape occurs again
            int meshes = _o.Objects == DxfObjectType.Polyface ? Pieces(m) : 1;
            string baseName = BlockName(e);
            Shape shape = null;
            ContentKey key = _o.Blocks ? m.Key.Add(baseName) : default(ContentKey);
            string first;
            if (_o.Blocks && _shapes.TryGetValue(key, out shape))
            {
                if (shape.Block == null)
                {
                    shape.Block = WriteBlock(m, baseName);
                    _r.Inserts++;                                          // the first element turns into an insert in Finish
                }
                first = Handle();
                _body.Put(InsertText(first, layerLine, colour, shape.Block, m.Position, m.Axes));
                WriteXdata(e, 1, 1);
                _r.Inserts++;
            }
            else
            {
                shape = new Shape { Start = _body.Position, LayerLine = layerLine, Colour = colour, Position = m.Position, Axes = m.Axes };
                first = WriteShape(_body, Hex(HModelRecord), layerLine, colour, m, true, (piece, of) =>
                {
                    long at = _body.Position;
                    int withoutPart = WriteXdata(e, piece, of);
                    if (piece == 1) { shape.DataStart = at; shape.DataEnd = at + withoutPart; }
                });
                shape.Handle = first;
                shape.End = _body.Position;
                if (_o.Blocks) _shapes[key] = shape;
            }
            if (meshes > 1) _r.SplitElements++;
            Count(layer);
            _r.Meshes += meshes;
            _r.Vertices += m.Q.Count / 3;
            _r.Faces += m.Faces.Count / 3;
            if (Written != null) Written(e, first, layer, meshes, m.Faces.Count / 3);
            return true;
        }

        private void Count(string layer)
        {
            int n;
            _r.Elements++;
            _r.LayerCounts[layer] = _r.LayerCounts.TryGetValue(layer, out n) ? n + 1 : 1;
        }

        /// <summary>An element without a surface: a LINE per single segment, a 3D polyline per chain. Returns the first handle.</summary>
        private string WriteLines(IfcElementInput e, LineSet l, string layerLine, string colour)
        {
            string first = null, owner = Hex(HModelRecord);
            var at = new long[3];
            for (int d = 0; d < 3; d++) at[d] = (long)Math.Round((l.Position[d] - _o.Origin[d]) * _unit);
            double f = Pow10(_decimals + 2);
            for (int c = 0; c < l.Chains.Count; c++)
            {
                List<long> chain = l.Chains[c];
                bool line = chain.Count == 6;
                string h = Handle();
                if (first == null) first = h;
                var sb = new StringBuilder(256);
                Action<int, int> point = (i, code) =>
                {
                    for (int d = 0; d < 3; d++)
                    {
                        long u = at[d] + chain[i * 3 + d] * _factor * 100;
                        _ext[d] = Math.Min(_ext[d], u / f);
                        _ext[d + 3] = Math.Max(_ext[d + 3], u / f);
                        sb.Append(' ').Append((code + d * 10).ToString(CultureInfo.InvariantCulture)).Append(Nl);
                        AppendTrimmed(sb, u, _decimals + 2);
                        sb.Append(Nl);
                    }
                };
                Action<string, string, string> head = (type, handle, parent) =>
                    sb.Append("  0").Append(Nl).Append(type).Append(Nl).Append("  5").Append(Nl).Append(handle).Append(Nl).Append("330").Append(Nl).Append(parent).Append(Nl)
                      .Append("100").Append(Nl).Append("AcDbEntity").Append(Nl).Append(layerLine);
                head(line ? "LINE" : "POLYLINE", h, owner);
                sb.Append(colour);
                if (line) { sb.Append("100").Append(Nl).Append("AcDbLine").Append(Nl); point(0, 10); point(1, 11); }
                else
                    sb.Append("100").Append(Nl).Append("AcDb3dPolyline").Append(Nl).Append(" 66").Append(Nl).Append('1').Append(Nl).Append(" 10").Append(Nl).Append("0.0").Append(Nl)
                      .Append(" 20").Append(Nl).Append("0.0").Append(Nl).Append(" 30").Append(Nl).Append("0.0").Append(Nl).Append(" 70").Append(Nl).Append('8').Append(Nl);
                _body.Put(sb.ToString());
                WriteXdata(e, c + 1, l.Chains.Count);
                if (line) continue;
                sb.Clear();
                for (int i = 0; i < chain.Count / 3; i++)
                {
                    head("VERTEX", Handle(), h);
                    sb.Append(colour).Append("100").Append(Nl).Append("AcDbVertex").Append(Nl).Append("100").Append(Nl).Append("AcDb3dPolylineVertex").Append(Nl);
                    point(i, 10);
                    sb.Append(" 70").Append(Nl).Append("32").Append(Nl);
                }
                head("SEQEND", Handle(), h);
                _body.Put(sb.ToString());
            }
            return first;
        }

        // ------------------------------------------------------------------ shapes and blocks

        /// <summary>A drawing coordinate (d = 0 X, 1 Y, 2 Z) of vertex v in units of 10^-(decimals + 2).</summary>
        private long World(PlacedMesh m, int v, int d)
        {
            if (m.Axes == null) return (long)Math.Round(m.Position[d] * _unit) + m.Q[v * 3 + d] * _factor * 100;
            double along = m.Axes[d] * m.Q[v * 3] + m.Axes[3 + d] * m.Q[v * 3 + 1] + m.Axes[6 + d] * m.Q[v * 3 + 2];
            return (long)Math.Round((m.Position[d] + along * m.Tolerance) * _unit);
        }

        private void Extend(PlacedMesh m)
        {
            double f = Pow10(_decimals + 2);
            for (int v = 0; v < m.Q.Count / 3; v++)
                for (int d = 0; d < 3; d++)
                {
                    double u = World(m, v, d) / f;
                    if (u < _ext[d]) _ext[d] = u;
                    if (u > _ext[d + 3]) _ext[d + 3] = u;
                }
        }

        /// <summary>" 10 x 20 y 30 z" of a vertex: in the drawing, or in the block (whole grid steps).</summary>
        private void AppendPoint(StringBuilder sb, PlacedMesh m, int v, bool world)
        {
            for (int d = 0; d < 3; d++)
            {
                sb.Append(d == 0 ? " 10" : d == 1 ? " 20" : " 30").Append(Nl);
                if (world) AppendTrimmed(sb, World(m, v, d), _decimals + 2); else AppendTrimmed(sb, m.Q[v * 3 + d] * _factor, _decimals);
                sb.Append(Nl);
            }
        }

        private static void AppendTrimmed(StringBuilder sb, long units, int decimals)
        {
            while (decimals > 0 && units % 10 == 0) { units /= 10; decimals--; }
            AppendFixed(sb, units, decimals);
        }

        /// <summary>The element's surface as MESH or polyface mesh(es); data(piece, pieces) writes the XDATA. Returns the first handle.</summary>
        private string WriteShape(Side w, string owner, string layerLine, string colour, PlacedMesh m, bool world, Action<int, int> data)
        {
            _r.StoredTriangles += m.Faces.Count / 3;
            return _o.Objects == DxfObjectType.Mesh ? WriteMesh(w, owner, layerLine, colour, m, world, data) : WritePolyfaces(w, owner, layerLine, colour, m, world, data);
        }

        private string WriteMesh(Side w, string owner, string layerLine, string colour, PlacedMesh m, bool world, Action<int, int> data)
        {
            List<int[]> polygons;
            if (_o.HideCoplanarEdges)
            {
                int merged;
                polygons = MergeCoplanar(m.Q, m.Faces, out merged);
                _r.HiddenEdges += merged;
            }
            else
            {
                polygons = new List<int[]>(m.Faces.Count / 3);
                for (int i = 0; i < m.Faces.Count; i += 3) polygons.Add(new[] { m.Faces[i], m.Faces[i + 1], m.Faces[i + 2] });
            }
            _r.StoredFaces += polygons.Count;
            string h = Handle();
            var used = new int[m.Q.Count / 3];                                  // vertices inside a joined face are not written
            foreach (int[] p in polygons) foreach (int v in p) used[v] = 1;
            int nv = 0;
            for (int v = 0; v < used.Length; v++) used[v] = used[v] == 1 ? nv++ : -1;
            var sb = new StringBuilder(nv * 40 + polygons.Count * 40 + 256);
            sb.Append("  0").Append(Nl).Append("MESH").Append(Nl).Append("  5").Append(Nl).Append(h).Append(Nl).Append("330").Append(Nl).Append(owner).Append(Nl)
              .Append("100").Append(Nl).Append("AcDbEntity").Append(Nl).Append(layerLine).Append(colour)
              .Append("100").Append(Nl).Append("AcDbSubDMesh").Append(Nl).Append(" 71").Append(Nl).Append('2').Append(Nl).Append(" 72").Append(Nl).Append('0').Append(Nl)
              .Append(" 91").Append(Nl).Append('0').Append(Nl).Append(" 92").Append(Nl).Append(nv).Append(Nl);           // level 0: exactly the given faces, no smoothing
            for (int v = 0; v < used.Length; v++) if (used[v] >= 0) AppendPoint(sb, m, v, world);
            sb.Append(" 93").Append(Nl).Append(polygons.Sum(p => p.Length + 1)).Append(Nl);
            foreach (int[] p in polygons)
            {
                sb.Append(" 90").Append(Nl).Append(p.Length).Append(Nl);
                foreach (int v in p) sb.Append(" 90").Append(Nl).Append(used[v]).Append(Nl);
            }
            sb.Append(" 94").Append(Nl).Append('0').Append(Nl).Append(" 95").Append(Nl).Append('0').Append(Nl).Append(" 90").Append(Nl).Append('0').Append(Nl);
            w.Put(sb.ToString());
            if (data != null && _o.ElementData) data(1, 1);
            return h;
        }

        private int Pieces(PlacedMesh m)
        {
            return CountMeshes(m.Faces, Math.Max(3, _o.MaxMeshVertices), new int[m.Q.Count / 3], new int[m.Q.Count / 3]);
        }

        private string WritePolyfaces(Side w, string owner, string layerLine, string colour, PlacedMesh m, bool world, Action<int, int> data)
        {
            List<int> faces = m.Faces;
            bool[] hidden = _o.HideCoplanarEdges ? CoplanarEdges(m.Q, faces) : new bool[faces.Count];
            int max = Math.Max(3, _o.MaxMeshVertices);
            var local = new int[m.Q.Count / 3];
            var stamp = new int[m.Q.Count / 3];
            int piece = 0, start = 0, meshes = CountMeshes(faces, max, local, stamp);
            var pieceVerts = new List<int>();
            string first = null;
            while (start < faces.Count)
            {
                piece++;
                pieceVerts.Clear();
                int end = start;
                while (end < faces.Count)
                {
                    int need = 0;
                    for (int k = 0; k < 3; k++) if (stamp[faces[end + k]] != Stamp(piece)) need++;
                    if (pieceVerts.Count + need > max || (end - start) / 3 + 1 > max) break;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = faces[end + k];
                        if (stamp[v] != Stamp(piece)) { stamp[v] = Stamp(piece); local[v] = pieceVerts.Count; pieceVerts.Add(v); }
                    }
                    end += 3;
                }
                int part = piece;
                string h = WritePolyface(w, owner, layerLine, colour, m, world, hidden, start, end, pieceVerts, local, data == null || !_o.ElementData ? (Action)null : () => data(part, meshes));
                if (first == null) first = h;
                start = end;
            }
            _r.StoredFaces += faces.Count / 3;
            return first;
        }

        /// <summary>The block's name in the drawing: "Family - Type", else the category; valid characters, room for a counter.</summary>
        private string BlockName(IfcElementInput e)
        {
            string f = e.Data == null ? "" : e.Data.Family, t = e.Data == null ? "" : e.Data.Type;
            string name = LayerName(f.Length > 0 && t.Length > 0 ? f + " - " + t : f.Length + t.Length > 0 ? f + t : string.IsNullOrWhiteSpace(e.Category) ? "Element" : e.Category.Trim());
            while (Utf8.GetByteCount(Escape(name)) > 240) name = name.Substring(0, name.Length - 1);
            return name.TrimEnd();
        }

        /// <summary>Writes the block of a shape that occurs again: same type, other shape = "name (2)", "name (3)" ...</summary>
        private string WriteBlock(PlacedMesh m, string baseName)
        {
            string name = baseName;
            for (int n = 2; !_blockNames.Add(name); n++) name = baseName + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            string record = Handle(), text = Escape(name);
            _blockRecords.Add(new[] { name, record });
            string entity = "330" + Nl + record + Nl + "100" + Nl + "AcDbEntity" + Nl + "  8" + Nl + "0" + Nl;
            _blocks.Put("  0" + Nl + "BLOCK" + Nl + "  5" + Nl + Handle() + Nl + entity + "100" + Nl + "AcDbBlockBegin" + Nl + "  2" + Nl + text + Nl + " 70" + Nl + "0" + Nl +
                        " 10" + Nl + "0.0" + Nl + " 20" + Nl + "0.0" + Nl + " 30" + Nl + "0.0" + Nl + "  3" + Nl + text + Nl + "  1" + Nl + Nl);
            // layer 0, colour and transparency "by block": the content follows the insert
            WriteShape(_blocks, record, "  8" + Nl + "0" + Nl, " 62" + Nl + "0" + Nl + "440" + Nl + "16777216" + Nl, m, false, null);
            _blocks.Put("  0" + Nl + "ENDBLK" + Nl + "  5" + Nl + Handle() + Nl + entity + "100" + Nl + "AcDbBlockEnd" + Nl);
            _r.Blocks++;
            return name;
        }

        /// <summary>An INSERT at a placement: position and turn in the entity's own axes (DXF arbitrary axis algorithm).</summary>
        private string InsertText(string handle, string layerLine, string colour, string block, double[] position, double[] axes)
        {
            var sb = new StringBuilder(400);
            sb.Append("  0").Append(Nl).Append("INSERT").Append(Nl).Append("  5").Append(Nl).Append(handle).Append(Nl).Append("330").Append(Nl).Append(Hex(HModelRecord)).Append(Nl)
              .Append("100").Append(Nl).Append("AcDbEntity").Append(Nl).Append(layerLine).Append(colour)
              .Append("100").Append(Nl).Append("AcDbBlockReference").Append(Nl).Append("  2").Append(Nl).Append(Escape(block)).Append(Nl);
            double[] n = axes == null ? new double[] { 0, 0, 1 } : new[] { axes[6], axes[7], axes[8] };
            bool upright = Math.Abs(n[0]) < 1e-12 && Math.Abs(n[1]) < 1e-12 && n[2] > 0;
            if (upright) n = new double[] { 0, 0, 1 };
            double[] ax = Math.Abs(n[0]) < 1.0 / 64 && Math.Abs(n[1]) < 1.0 / 64 ? new[] { n[2], 0, -n[0] } : new[] { -n[1], n[0], 0 };
            double len = Math.Sqrt(ax[0] * ax[0] + ax[1] * ax[1] + ax[2] * ax[2]);
            for (int i = 0; i < 3; i++) ax[i] /= len;
            double[] ay = { n[1] * ax[2] - n[2] * ax[1], n[2] * ax[0] - n[0] * ax[2], n[0] * ax[1] - n[1] * ax[0] };
            Func<double[], double, double, double, double> along = (a, x, y, z) => a[0] * x + a[1] * y + a[2] * z;
            int k = 0;
            foreach (double[] a in new[] { ax, ay, n })
            {
                sb.Append(k == 0 ? " 10" : k == 1 ? " 20" : " 30").Append(Nl);
                AppendTrimmed(sb, (long)Math.Round(along(a, position[0], position[1], position[2]) * _unit), _decimals + 2);
                sb.Append(Nl);
                k++;
            }
            if (axes != null)
            {
                double turn = Math.Atan2(along(ay, axes[0], axes[1], axes[2]), along(ax, axes[0], axes[1], axes[2])) * 180 / Math.PI;
                sb.Append(" 50").Append(Nl).Append(D(turn)).Append(Nl);
            }
            if (!upright)
                for (int i = 0; i < 3; i++) sb.Append(i == 0 ? "210" : i == 1 ? "220" : "230").Append(Nl).Append(n[i].ToString("0.0################", CultureInfo.InvariantCulture)).Append(Nl);
            return sb.ToString();
        }

        /// <summary>Stamps for the per-mesh vertex numbering: distinct per mesh, never 0 (the initial array value).</summary>
        private static int Stamp(int piece) { return piece + 1000000; }

        /// <summary>The number of meshes the element will need (for "part n of m" in its data); same rule as the writing loop.</summary>
        private static int CountMeshes(List<int> faces, int max, int[] local, int[] stamp)
        {
            if (faces.Count / 3 <= max && local.Length <= max) return 1;
            int pieces = 0, start = 0, count = 0;
            while (start < faces.Count)
            {
                pieces++;
                count = 0;
                int end = start, s = -pieces;                                  // negative stamps: never equal to the writing loop's
                while (end < faces.Count)
                {
                    int need = 0;
                    for (int k = 0; k < 3; k++) if (stamp[faces[end + k]] != s) need++;
                    if (count + need > max || (end - start) / 3 + 1 > max) break;
                    for (int k = 0; k < 3; k++) if (stamp[faces[end + k]] != s) { stamp[faces[end + k]] = s; count++; }
                    end += 3;
                }
                start = end;
            }
            return pieces;
        }

        private string WritePolyface(Side w, string owner, string layerLine, string colour, PlacedMesh m, bool world, bool[] hidden,
                                     int start, int end, List<int> verts, int[] local, Action data)
        {
            List<int> faces = m.Faces;
            string pl = Handle();
            w.Put("  0" + Nl + "POLYLINE" + Nl + "  5" + Nl + pl + Nl + "330" + Nl + owner + Nl + "100" + Nl + "AcDbEntity" + Nl);
            w.Put(layerLine);
            w.Put(colour);
            w.Put("100" + Nl + "AcDbPolyFaceMesh" + Nl + " 66" + Nl + "1" + Nl + " 10" + Nl + "0.0" + Nl + " 20" + Nl + "0.0" + Nl + " 30" + Nl + "0.0" + Nl +
                    " 70" + Nl + "64" + Nl + " 71" + Nl);
            w.Put(verts.Count.ToString(CultureInfo.InvariantCulture));
            w.Put(Nl + " 72" + Nl);
            w.Put(((end - start) / 3).ToString(CultureInfo.InvariantCulture));
            w.Put(Nl);
            if (data != null) data();

            string sub = "330" + Nl + pl + Nl + "100" + Nl + "AcDbEntity" + Nl + layerLine + colour;
            var sb = new StringBuilder(256);
            foreach (int v in verts)
            {
                sb.Clear();
                sb.Append("  0").Append(Nl).Append("VERTEX").Append(Nl).Append("  5").Append(Nl).Append(Handle()).Append(Nl).Append(sub);
                sb.Append("100").Append(Nl).Append("AcDbVertex").Append(Nl).Append("100").Append(Nl).Append("AcDbPolyFaceMeshVertex").Append(Nl);
                AppendPoint(sb, m, v, world);
                sb.Append(" 70").Append(Nl).Append("192").Append(Nl);
                w.Put(sb.ToString());
            }
            for (int f = start; f < end; f += 3)
            {
                sb.Clear();
                sb.Append("  0").Append(Nl).Append("VERTEX").Append(Nl).Append("  5").Append(Nl).Append(Handle()).Append(Nl).Append(sub);
                sb.Append("100").Append(Nl).Append("AcDbFaceRecord").Append(Nl).Append(" 10").Append(Nl).Append("0.0").Append(Nl)
                  .Append(" 20").Append(Nl).Append("0.0").Append(Nl).Append(" 30").Append(Nl).Append("0.0").Append(Nl).Append(" 70").Append(Nl).Append("128").Append(Nl);
                for (int k = 0; k < 3; k++)
                {
                    // 1-based index into this mesh's vertices; negative = the edge starting at this vertex is invisible
                    int idx = local[faces[f + k]] + 1;
                    if (hidden[f + k]) { idx = -idx; _r.HiddenEdges++; }
                    sb.Append(k == 0 ? " 71" : k == 1 ? " 72" : " 73").Append(Nl).Append(idx.ToString(CultureInfo.InvariantCulture)).Append(Nl);
                }
                w.Put(sb.ToString());
            }
            w.Put("  0" + Nl + "SEQEND" + Nl + "  5" + Nl + Handle() + Nl + "330" + Nl + pl + Nl + "100" + Nl + "AcDbEntity" + Nl + layerLine);
            return pl;
        }

        /// <summary>The element's data on its entity. Returns its length without the "Part" line of a split mesh.</summary>
        private int WriteXdata(IfcElementInput e, int piece, int meshes)
        {
            if (!_o.ElementData) return 0;
            var sb = new StringBuilder(400);
            sb.Append("1001").Append(Nl).Append(AppId).Append(Nl);
            Action<string, string> line = (k, v) => { if (!string.IsNullOrEmpty(v)) sb.Append("1000").Append(Nl).Append(Text(k + ": " + v, 255)).Append(Nl); };
            line("Name", e.Name);
            line("Category", e.Category);
            if (e.Data != null) line("Type", e.Data.TypeName);
            line("Level", e.Storey);
            line("GUID", e.SourceGuid == Guid.Empty ? "" : e.SourceGuid.ToString("D"));
            if (e.Data != null)
            {
                line("System", string.Join(", ", e.Data.Systems.Select(x => x[0])));
                line("Material", e.Data.Material);
            }
            line("Source", _o.SourceFile);
            foreach (var set in e.PropertySets)
                if (set.Key == "AVA Export")
                    foreach (var p in set.Value) line(p.Key, p.Value);
            int length = Utf8.GetByteCount(sb.ToString());
            if (meshes > 1) line("Part", piece.ToString(CultureInfo.InvariantCulture) + " of " + meshes.ToString(CultureInfo.InvariantCulture));
            _body.Put(sb.ToString());
            return length;
        }

        /// <summary>
        /// Writes the final DXF: header (extents, units, handle seed), tables (layers, the AVA_TOOLS application), blocks,
        /// the entities (the first element of every block is now an insert too), objects. The side files are deleted.
        /// </summary>
        public DxfExportResult Finish()
        {
            if (_finished) return _r;
            _body.Close();
            _blocks.Close();
            _finished = true;
            bool any = _r.Meshes > 0;
            var ext = any ? (double[])_ext.Clone() : new double[] { 0, 0, 0, 0, 0, 0 };
            _r.Extents = any ? ext : null;

            var layers = _layers.Values.Where(l => l.Name != "0").OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var layerHandles = layers.Select(l => Handle()).ToList();
            _r.Layers = layers.Count;

            using (var fs = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                using (var w = new StreamWriter(fs, Utf8, 1 << 16, true) { NewLine = Nl })
                {
                    WriteHeader(w, ext);
                    WriteClasses(w);
                    WriteTables(w, ext, layers, layerHandles);
                    WriteBlocks(w, fs);
                    W(w, 0, "SECTION"); W(w, 2, "ENTITIES");
                    w.Flush();
                }
                using (var body = new FileStream(_bodyPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20)) CopyBody(body, fs);
                using (var w = new StreamWriter(fs, Utf8, 1 << 16, true) { NewLine = Nl })
                {
                    W(w, 0, "ENDSEC");
                    WriteObjects(w);
                    W(w, 0, "EOF");
                }
                _r.Bytes = fs.Length;
            }
            try { File.Delete(_bodyPath); File.Delete(_blockPath); } catch { }
            return _r;
        }

        /// <summary>The entities, with the first element of every block replaced by an insert (same handle, same data).</summary>
        private void CopyBody(FileStream body, FileStream to)
        {
            var buffer = new byte[1 << 20];
            foreach (Shape s in _shapes.Values.Where(x => x.Block != null).OrderBy(x => x.Start))
            {
                Copy(body, to, s.Start - body.Position, buffer);
                byte[] insert = Utf8.GetBytes(InsertText(s.Handle, s.LayerLine, s.Colour, s.Block, s.Position, s.Axes));
                to.Write(insert, 0, insert.Length);
                body.Position = s.DataStart;
                Copy(body, to, s.DataEnd - s.DataStart, buffer);
                body.Position = s.End;
            }
            Copy(body, to, body.Length - body.Position, buffer);
        }

        private static void Copy(FileStream from, FileStream to, long count, byte[] buffer)
        {
            while (count > 0)
            {
                int n = from.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
                if (n <= 0) throw new EndOfStreamException("The export's side file is shorter than expected.");
                to.Write(buffer, 0, n);
                count -= n;
            }
        }

        public void Dispose()
        {
            if (!_finished) { try { _body.Close(); } catch { } try { _blocks.Close(); } catch { } }
            foreach (string f in new[] { _bodyPath, _blockPath }) try { if (File.Exists(f)) File.Delete(f); } catch { }
        }

        // ------------------------------------------------------------------ skeleton

        private void WriteHeader(StreamWriter w, double[] ext)
        {
            W(w, 0, "SECTION"); W(w, 2, "HEADER");
            W(w, 9, "$ACADVER"); W(w, 1, _o.Objects == DxfObjectType.Mesh ? "AC1024" : "AC1018");
            W(w, 9, "$DWGCODEPAGE"); W(w, 3, "ANSI_1252");
            W(w, 9, "$INSBASE"); W(w, 10, "0.0"); W(w, 20, "0.0"); W(w, 30, "0.0");
            W(w, 9, "$EXTMIN"); W(w, 10, D(ext[0])); W(w, 20, D(ext[1])); W(w, 30, D(ext[2]));
            W(w, 9, "$EXTMAX"); W(w, 10, D(ext[3])); W(w, 20, D(ext[4])); W(w, 30, D(ext[5]));
            W(w, 9, "$LIMMIN"); W(w, 10, D(ext[0])); W(w, 20, D(ext[1]));
            W(w, 9, "$LIMMAX"); W(w, 10, D(ext[3])); W(w, 20, D(ext[4]));
            W(w, 9, "$LUNITS"); W(w, 70, "2");
            W(w, 9, "$LUPREC"); W(w, 70, _decimals.ToString(CultureInfo.InvariantCulture));
            W(w, 9, "$INSUNITS"); W(w, 70, _o.Millimetres ? "4" : "6");
            W(w, 9, "$MEASUREMENT"); W(w, 70, "1");
            W(w, 9, "$HANDSEED"); W(w, 5, Hex(_next + 1));
            W(w, 0, "ENDSEC");
        }

        /// <summary>The classes of the objects written in OBJECTS (as AutoCAD declares them; some readers refuse an empty section).</summary>
        private static void WriteClasses(StreamWriter w)
        {
            W(w, 0, "SECTION"); W(w, 2, "CLASSES");
            foreach (var c in new[]
            {
                new[] { "ACDBDICTIONARYWDFLT", "AcDbDictionaryWithDefault", "0" }, new[] { "MATERIAL", "AcDbMaterial", "1153" },
                new[] { "ACDBPLACEHOLDER", "AcDbPlaceHolder", "0" }, new[] { "LAYOUT", "AcDbLayout", "0" }
            })
            {
                W(w, 0, "CLASS"); W(w, 1, c[0]); W(w, 2, c[1]); W(w, 3, "ObjectDBX Classes"); W(w, 90, c[2]); W(w, 91, "0"); W(w, 280, "0"); W(w, 281, "0");
            }
            W(w, 0, "ENDSEC");
        }

        private void WriteTables(StreamWriter w, double[] ext, List<LayerInfo> layers, List<string> layerHandles)
        {
            W(w, 0, "SECTION"); W(w, 2, "TABLES");

            Table(w, "VPORT", HVportTable, 1);
            Record(w, "VPORT", HVportActive, HVportTable, "AcDbViewportTableRecord");
            double cx = (ext[0] + ext[3]) / 2, cy = (ext[1] + ext[4]) / 2;
            double height = Math.Max(ext[4] - ext[1], (ext[3] - ext[0]) / 1.6) * 1.1;
            if (height <= 0) height = _o.Millimetres ? 10000 : 10;
            W(w, 2, "*Active"); W(w, 70, "0");
            W(w, 10, "0.0"); W(w, 20, "0.0"); W(w, 11, "1.0"); W(w, 21, "1.0");
            W(w, 12, D(cx)); W(w, 22, D(cy)); W(w, 13, "0.0"); W(w, 23, "0.0"); W(w, 14, "0.5"); W(w, 24, "0.5"); W(w, 15, "0.5"); W(w, 25, "0.5");
            W(w, 16, "0.0"); W(w, 26, "0.0"); W(w, 36, "1.0"); W(w, 17, "0.0"); W(w, 27, "0.0"); W(w, 37, "0.0");
            W(w, 40, D(height)); W(w, 41, "1.6"); W(w, 42, "50.0"); W(w, 43, "0.0"); W(w, 44, "0.0"); W(w, 50, "0.0"); W(w, 51, "0.0");
            W(w, 71, "0"); W(w, 72, "1000"); W(w, 73, "1"); W(w, 74, "3"); W(w, 75, "0"); W(w, 76, "0"); W(w, 77, "0"); W(w, 78, "0");
            W(w, 281, "0"); W(w, 65, "0"); W(w, 146, "0.0");
            W(w, 0, "ENDTAB");

            Table(w, "LTYPE", HLtypeTable, 3);
            foreach (var lt in new[] { Tuple.Create("ByBlock", HLtByBlock), Tuple.Create("ByLayer", HLtByLayer), Tuple.Create("Continuous", HLtContinuous) })
            {
                Record(w, "LTYPE", lt.Item2, HLtypeTable, "AcDbLinetypeTableRecord");
                W(w, 2, lt.Item1); W(w, 70, "0"); W(w, 3, lt.Item1 == "Continuous" ? "Solid line" : ""); W(w, 72, "65"); W(w, 73, "0"); W(w, 40, "0.0");
            }
            W(w, 0, "ENDTAB");

            Table(w, "LAYER", HLayerTable, 1 + layers.Count);
            Layer(w, Hex(HLayer0), "0", 0xFFFFFF, false);
            for (int i = 0; i < layers.Count; i++) Layer(w, layerHandles[i], layers[i].Name, layers[i].Rgb, layers[i].Rgb >= 0);
            W(w, 0, "ENDTAB");

            Table(w, "STYLE", HStyleTable, 1);
            Record(w, "STYLE", HStyleStandard, HStyleTable, "AcDbTextStyleTableRecord");
            W(w, 2, "Standard"); W(w, 70, "0"); W(w, 40, "0.0"); W(w, 41, "1.0"); W(w, 50, "0.0"); W(w, 71, "0"); W(w, 42, "2.5"); W(w, 3, "txt"); W(w, 4, "");
            W(w, 0, "ENDTAB");

            Table(w, "VIEW", HViewTable, 0); W(w, 0, "ENDTAB");
            Table(w, "UCS", HUcsTable, 0); W(w, 0, "ENDTAB");

            Table(w, "APPID", HAppidTable, 2);
            Record(w, "APPID", HAppAcad, HAppidTable, "AcDbRegAppTableRecord"); W(w, 2, "ACAD"); W(w, 70, "0");
            Record(w, "APPID", HAppAva, HAppidTable, "AcDbRegAppTableRecord"); W(w, 2, AppId); W(w, 70, "0");
            W(w, 0, "ENDTAB");

            W(w, 0, "TABLE"); W(w, 2, "DIMSTYLE"); W(w, 5, Hex(HDimstyleTable)); W(w, 330, "0"); W(w, 100, "AcDbSymbolTable"); W(w, 70, "1"); W(w, 100, "AcDbDimStyleTable");
            W(w, 0, "DIMSTYLE"); W(w, 105, Hex(HDimStandard)); W(w, 330, Hex(HDimstyleTable)); W(w, 100, "AcDbSymbolTableRecord"); W(w, 100, "AcDbDimStyleTableRecord");
            W(w, 2, "Standard"); W(w, 70, "0"); W(w, 3, ""); W(w, 4, ""); W(w, 40, "1.0"); W(w, 41, "2.5"); W(w, 42, "0.625"); W(w, 43, "3.75"); W(w, 44, "1.25");
            W(w, 140, "2.5"); W(w, 141, "2.5"); W(w, 147, "0.625"); W(w, 77, "1"); W(w, 271, "2"); W(w, 272, "2");
            W(w, 0, "ENDTAB");

            Table(w, "BLOCK_RECORD", HBlockRecordTable, 2 + _blockRecords.Count);
            BlockRecord(w, Hex(HModelRecord), "*Model_Space", Hex(HModelLayout), 0);
            BlockRecord(w, Hex(HPaperRecord), "*Paper_Space", Hex(HPaperLayout), 0);
            foreach (var b in _blockRecords) BlockRecord(w, b[1], Escape(b[0]), "0", _o.Millimetres ? 4 : 6);
            W(w, 0, "ENDTAB");

            W(w, 0, "ENDSEC");
        }

        /// <summary>A block's table record; units (as $INSUNITS) let AutoCAD scale the block when it is inserted into another drawing.</summary>
        private void BlockRecord(StreamWriter w, string handle, string name, string layout, int units)
        {
            W(w, 0, "BLOCK_RECORD"); W(w, 5, handle); W(w, 330, Hex(HBlockRecordTable)); W(w, 100, "AcDbSymbolTableRecord"); W(w, 100, "AcDbBlockTableRecord");
            W(w, 2, name); W(w, 340, layout);
            if (_o.Objects == DxfObjectType.Polyface) return;                    // AC1018 has no more
            W(w, 70, units.ToString(CultureInfo.InvariantCulture)); W(w, 280, "1"); W(w, 281, "0");
        }

        private void Layer(StreamWriter w, string handle, string name, int rgb, bool trueColour)
        {
            W(w, 0, "LAYER"); W(w, 5, handle); W(w, 330, Hex(HLayerTable)); W(w, 100, "AcDbSymbolTableRecord"); W(w, 100, "AcDbLayerTableRecord");
            W(w, 2, Text(name, 255)); W(w, 70, "0");
            W(w, 62, (rgb < 0 ? 7 : Aci(rgb)).ToString(CultureInfo.InvariantCulture));
            if (trueColour) W(w, 420, rgb.ToString(CultureInfo.InvariantCulture));
            W(w, 6, "Continuous"); W(w, 370, "-3"); W(w, 390, Hex(HPlotStyleNormal));
        }

        private void WriteBlocks(StreamWriter w, FileStream fs)
        {
            W(w, 0, "SECTION"); W(w, 2, "BLOCKS");
            foreach (var b in new[] { Tuple.Create("*Model_Space", HModelRecord, HModelBlock, HModelEnd), Tuple.Create("*Paper_Space", HPaperRecord, HPaperBlock, HPaperEnd) })
            {
                W(w, 0, "BLOCK"); W(w, 5, Hex(b.Item3)); W(w, 330, Hex(b.Item2)); W(w, 100, "AcDbEntity"); W(w, 8, "0"); W(w, 100, "AcDbBlockBegin");
                W(w, 2, b.Item1); W(w, 70, "0"); W(w, 10, "0.0"); W(w, 20, "0.0"); W(w, 30, "0.0"); W(w, 3, b.Item1); W(w, 1, "");
                W(w, 0, "ENDBLK"); W(w, 5, Hex(b.Item4)); W(w, 330, Hex(b.Item2)); W(w, 100, "AcDbEntity"); W(w, 8, "0"); W(w, 100, "AcDbBlockEnd");
            }
            w.Flush();
            using (var blocks = new FileStream(_blockPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20)) blocks.CopyTo(fs);
            W(w, 0, "ENDSEC");
        }

        private void WriteObjects(StreamWriter w)
        {
            W(w, 0, "SECTION"); W(w, 2, "OBJECTS");
            Dict(w, HRootDict, 0, "ACAD_COLOR", HColorDict, "ACAD_GROUP", HGroupDict, "ACAD_LAYOUT", HLayoutDict, "ACAD_MATERIAL", HMaterialDict,
                 "ACAD_MLINESTYLE", HMlineDict, "ACAD_PLOTSETTINGS", HPlotSettingsDict, "ACAD_PLOTSTYLENAME", HPlotStyleDict);
            Dict(w, HColorDict, HRootDict);
            Dict(w, HGroupDict, HRootDict);
            Dict(w, HLayoutDict, HRootDict, "Model", HModelLayout, "Layout1", HPaperLayout);
            Dict(w, HMaterialDict, HRootDict, "ByBlock", HMatByBlock, "ByLayer", HMatByLayer, "Global", HMatGlobal);
            Dict(w, HMlineDict, HRootDict, "Standard", HMlineStandard);
            Dict(w, HPlotSettingsDict, HRootDict);
            W(w, 0, "ACDBDICTIONARYWDFLT"); W(w, 5, Hex(HPlotStyleDict)); W(w, 330, Hex(HRootDict)); W(w, 100, "AcDbDictionary"); W(w, 281, "1");
            W(w, 3, "Normal"); W(w, 350, Hex(HPlotStyleNormal)); W(w, 100, "AcDbDictionaryWithDefault"); W(w, 340, Hex(HPlotStyleNormal));
            W(w, 0, "ACDBPLACEHOLDER"); W(w, 5, Hex(HPlotStyleNormal)); W(w, 330, Hex(HPlotStyleDict));
            Layout(w, HModelLayout, "Model", 1024, 0, HModelRecord);
            Layout(w, HPaperLayout, "Layout1", 0, 1, HPaperRecord);
            foreach (var m in new[] { Tuple.Create("ByBlock", HMatByBlock), Tuple.Create("ByLayer", HMatByLayer), Tuple.Create("Global", HMatGlobal) })
            {
                W(w, 0, "MATERIAL"); W(w, 5, Hex(m.Item2)); W(w, 102, "{ACAD_REACTORS"); W(w, 330, Hex(HMaterialDict)); W(w, 102, "}");
                W(w, 330, Hex(HMaterialDict)); W(w, 100, "AcDbMaterial"); W(w, 1, m.Item1); W(w, 2, ""); W(w, 70, "0"); W(w, 40, "1.0"); W(w, 71, "1");
                W(w, 41, "1.0"); W(w, 91, "-1023410177"); W(w, 42, "1.0"); W(w, 72, "1"); W(w, 3, ""); W(w, 73, "1"); W(w, 74, "1"); W(w, 75, "1");
                W(w, 44, "0.5"); W(w, 73, "0"); W(w, 45, "1.0"); W(w, 46, "1.0"); W(w, 77, "1"); W(w, 4, ""); W(w, 78, "1"); W(w, 79, "1"); W(w, 170, "1");
                W(w, 48, "1.0"); W(w, 171, "1"); W(w, 6, ""); W(w, 172, "1"); W(w, 173, "1"); W(w, 174, "1"); W(w, 140, "1.0"); W(w, 141, "1.0");
                W(w, 175, "1"); W(w, 7, ""); W(w, 176, "1"); W(w, 177, "1"); W(w, 178, "1"); W(w, 143, "1.0"); W(w, 179, "1"); W(w, 8, "");
                W(w, 270, "1"); W(w, 271, "1"); W(w, 272, "1"); W(w, 145, "1.0"); W(w, 146, "1.0"); W(w, 273, "1"); W(w, 9, ""); W(w, 274, "1");
                W(w, 275, "1"); W(w, 276, "1"); W(w, 42, "1.0"); W(w, 72, "1"); W(w, 3, ""); W(w, 73, "1"); W(w, 74, "1"); W(w, 75, "1"); W(w, 94, "63");
            }
            W(w, 0, "MLINESTYLE"); W(w, 5, Hex(HMlineStandard)); W(w, 102, "{ACAD_REACTORS"); W(w, 330, Hex(HMlineDict)); W(w, 102, "}");
            W(w, 330, Hex(HMlineDict)); W(w, 100, "AcDbMlineStyle"); W(w, 2, "Standard"); W(w, 70, "0"); W(w, 3, ""); W(w, 62, "256"); W(w, 51, "90.0");
            W(w, 52, "90.0"); W(w, 71, "2"); W(w, 49, "0.5"); W(w, 62, "256"); W(w, 6, "BYLAYER"); W(w, 49, "-0.5"); W(w, 62, "256"); W(w, 6, "BYLAYER");
            W(w, 0, "ENDSEC");
        }

        private void Layout(StreamWriter w, int handle, string name, int plotFlags, int tabOrder, int blockRecord)
        {
            W(w, 0, "LAYOUT"); W(w, 5, Hex(handle)); W(w, 330, Hex(HLayoutDict)); W(w, 100, "AcDbPlotSettings"); W(w, 1, ""); W(w, 4, "A3"); W(w, 6, "");
            W(w, 40, "7.5"); W(w, 41, "20.0"); W(w, 42, "7.5"); W(w, 43, "20.0"); W(w, 44, "420.0"); W(w, 45, "297.0"); W(w, 46, "0.0"); W(w, 47, "0.0");
            W(w, 48, "0.0"); W(w, 49, "0.0"); W(w, 140, "0.0"); W(w, 141, "0.0"); W(w, 142, "1.0"); W(w, 143, "1.0");
            W(w, 70, plotFlags.ToString(CultureInfo.InvariantCulture)); W(w, 72, "1"); W(w, 73, "0"); W(w, 74, "5"); W(w, 7, ""); W(w, 75, "16");
            W(w, 76, "0"); W(w, 77, "2"); W(w, 78, "300"); W(w, 147, "1.0"); W(w, 148, "0.0"); W(w, 149, "0.0");
            W(w, 100, "AcDbLayout"); W(w, 1, name); W(w, 70, "1"); W(w, 71, tabOrder.ToString(CultureInfo.InvariantCulture));
            W(w, 10, "0.0"); W(w, 20, "0.0"); W(w, 11, "420.0"); W(w, 21, "297.0"); W(w, 12, "0.0"); W(w, 22, "0.0"); W(w, 32, "0.0");
            W(w, 14, "1e+20"); W(w, 24, "1e+20"); W(w, 34, "1e+20"); W(w, 15, "-1e+20"); W(w, 25, "-1e+20"); W(w, 35, "-1e+20");
            W(w, 146, "0.0"); W(w, 13, "0.0"); W(w, 23, "0.0"); W(w, 33, "0.0"); W(w, 16, "1.0"); W(w, 26, "0.0"); W(w, 36, "0.0");
            W(w, 17, "0.0"); W(w, 27, "1.0"); W(w, 37, "0.0"); W(w, 76, "1"); W(w, 330, Hex(blockRecord));
        }

        private static void Dict(StreamWriter w, int handle, int owner, params object[] entries)
        {
            W(w, 0, "DICTIONARY"); W(w, 5, Hex(handle)); W(w, 330, owner == 0 ? "0" : Hex(owner)); W(w, 100, "AcDbDictionary"); W(w, 281, "1");
            for (int i = 0; i + 1 < entries.Length; i += 2) { W(w, 3, (string)entries[i]); W(w, 350, Hex((int)entries[i + 1])); }
        }

        private static void Table(StreamWriter w, string name, int handle, int count)
        {
            W(w, 0, "TABLE"); W(w, 2, name); W(w, 5, Hex(handle)); W(w, 330, "0"); W(w, 100, "AcDbSymbolTable"); W(w, 70, count.ToString(CultureInfo.InvariantCulture));
        }

        private static void Record(StreamWriter w, string type, int handle, int table, string subclass)
        {
            W(w, 0, type); W(w, 5, Hex(handle)); W(w, 330, Hex(table)); W(w, 100, "AcDbSymbolTableRecord"); W(w, 100, subclass);
        }

        private static void W(StreamWriter w, int code, string value)
        {
            w.Write(code < 10 ? "  " : code < 100 ? " " : "");
            w.Write(code.ToString(CultureInfo.InvariantCulture));
            w.Write(Nl);
            w.Write(value);
            w.Write(Nl);
        }

        // ------------------------------------------------------------------ geometry helpers

        /// <summary>
        /// Joins triangles lying in one plane into convex faces (vertex indices in order), so a wall side is one rectangle
        /// instead of two triangles. Two faces are joined across an edge used by exactly those two, when their normals agree
        /// (about 1 degree), every vertex stays within one grid step of the bigger face's plane and the result is convex.
        /// A vertex disappears only from inside a face, so a closed mesh stays closed.
        /// </summary>
        public static List<int[]> MergeCoplanar(List<long> q, List<int> faces, out int merged)
        {
            int nc = faces.Count, nf = nc / 3;
            merged = 0;
            var next = new int[nc];
            var prev = new int[nc];
            for (int i = 0; i < nc; i++) { next[i] = i % 3 == 2 ? i - 2 : i + 1; prev[i] = i % 3 == 0 ? i + 2 : i - 1; }
            var gone = new bool[nc];
            var owner = new int[nf];                                          // union-find over faces; the root carries normal, seed point, size
            var size = new int[nf];
            var seedArea = new double[nf];
            var normal = new double[nc];
            for (int f = 0; f < nf; f++)
            {
                owner[f] = f;
                size[f] = 3;
                double[] u = Between(q, faces[f * 3], faces[f * 3 + 1]), v = Between(q, faces[f * 3], faces[f * 3 + 2]), n = Cross(u, v);
                double len = Math.Sqrt(Dot(n, n));
                seedArea[f] = len;
                for (int d = 0; d < 3; d++) normal[f * 3 + d] = len > 0 ? n[d] / len : 0;
            }
            var twin = new Dictionary<long, int>(nc);
            var pair = new int[nc];                                           // the corner whose edge runs back, -1 none, -2 shared by more
            for (int i = 0; i < nc; i++)
            {
                pair[i] = -1;
                long key = PlacedMesh.Edge(faces[i], faces[next[i]]);
                twin[key] = twin.ContainsKey(key) ? -2 : i;
            }
            for (int i = 0; i < nc; i++)
            {
                int j;
                if (twin[PlacedMesh.Edge(faces[i], faces[next[i]])] == i && twin.TryGetValue(PlacedMesh.Edge(faces[next[i]], faces[i]), out j)) pair[i] = j;
            }
            for (int i = 0; i < nc; i++)
            {
                int j = pair[i];
                if (j < i || gone[i]) continue;                               // each edge once
                int a = Root(owner, i / 3), b = Root(owner, j / 3);
                if (a == b) continue;
                if (seedArea[a] < seedArea[b]) { int t = a; a = b; b = t; }
                double[] n = { normal[a * 3], normal[a * 3 + 1], normal[a * 3 + 2] };
                if (n[0] * normal[b * 3] + n[1] * normal[b * 3 + 1] + n[2] * normal[b * 3 + 2] < 0.99985) continue;
                // the whole shared path (more than one edge when two halves meet around a middle vertex), then the corners at its ends
                int ends = 2, i0 = prev[i], j0 = next[j], j1 = prev[j], i1 = next[i];
                while (pair[i0] == j0 && pair[j0] == i0 && i0 != i && ends < size[a] + size[b]) { i0 = prev[i0]; j0 = next[j0]; ends += 2; }
                while (pair[i1] == j1 && pair[j1] == i1 && i1 != i && ends < size[a] + size[b]) { i1 = next[i1]; j1 = prev[j1]; ends += 2; }
                if (size[a] + size[b] - ends < 3 || !Corner(q, faces, n, i0, j0) || !Corner(q, faces, n, j1, i1)) continue;
                // the smaller face's vertices against the bigger face's plane
                int start = Root(owner, i / 3) == b ? i : j, c = start;
                bool flat = true;
                do
                {
                    if (Math.Abs(Dot(n, Between(q, faces[a * 3], faces[c]))) > 1.0) { flat = false; break; }
                    c = next[c];
                } while (c != start);
                if (!flat) continue;
                for (int c1 = next[i0]; c1 != i1; c1 = next[c1]) gone[c1] = true;
                for (int c1 = next[j1]; c1 != j0; c1 = next[c1]) gone[c1] = true;
                next[i0] = j0; prev[j0] = i0;
                next[j1] = i1; prev[i1] = j1;
                owner[b] = a;
                size[a] += size[b] - ends;
                merged += ends / 2;
            }
            var result = new List<int[]>();
            var done = new bool[nf];
            for (int i = 0; i < nc; i++)
            {
                if (gone[i]) continue;
                int r = Root(owner, i / 3);
                if (done[r]) continue;
                done[r] = true;
                var p = new int[size[r]];
                for (int k = 0, c = i; k < p.Length; k++, c = next[c]) p[k] = faces[c];
                result.Add(p);
            }
            return result;
        }

        private static int Root(int[] owner, int f)
        {
            while (owner[f] != f) { owner[f] = owner[owner[f]]; f = owner[f]; }
            return f;
        }

        /// <summary>True when the path edge i -> edge j (j starts where i ends) turns left or goes straight on - never right, never back.</summary>
        private static bool Corner(List<long> q, List<int> faces, double[] n, int i, int j)
        {
            double[] u = Between(q, From(faces, i), To(faces, i)), v = Between(q, From(faces, j), To(faces, j));
            double turn = Dot(n, Cross(u, v)), size = Math.Sqrt(Dot(u, u) * Dot(v, v));
            return turn > 1e-6 * size || (turn >= -1e-6 * size && Dot(u, v) > 0);
        }

        private static int From(List<int> faces, int corner) { return faces[corner]; }
        private static int To(List<int> faces, int corner) { return faces[corner % 3 == 2 ? corner - 2 : corner + 1]; }   // an edge keeps its own end point

        private static double[] Between(List<long> q, int a, int b)
        {
            return new double[] { q[b * 3] - q[a * 3], q[b * 3 + 1] - q[a * 3 + 1], q[b * 3 + 2] - q[a * 3 + 2] };
        }

        private static double[] Cross(double[] u, double[] v)
        {
            return new[] { u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0] };
        }

        private static double Dot(double[] u, double[] v) { return u[0] * v[0] + u[1] * v[1] + u[2] * v[2]; }

        /// <summary>
        /// Per face corner k (face f, corner 0-2): true when the edge from that corner to the next is shared by exactly two
        /// faces lying in one plane (normals within about 1 degree) - an edge of the tessellation, not of the shape.
        /// </summary>
        public static bool[] CoplanarEdges(List<long> q, List<int> faces)
        {
            int nf = faces.Count / 3;
            var normals = new double[nf * 3];
            for (int f = 0; f < nf; f++)
            {
                int a = faces[f * 3] * 3, b = faces[f * 3 + 1] * 3, c = faces[f * 3 + 2] * 3;
                double ux = q[b] - q[a], uy = q[b + 1] - q[a + 1], uz = q[b + 2] - q[a + 2];
                double vx = q[c] - q[a], vy = q[c + 1] - q[a + 1], vz = q[c + 2] - q[a + 2];
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len > 0) { normals[f * 3] = nx / len; normals[f * 3 + 1] = ny / len; normals[f * 3 + 2] = nz / len; }
            }
            // edge (lo, hi) -> slot; per slot the two corners using it (second = -1 while only one, -2 once a third face uses it)
            var slot = new Dictionary<long, int>(faces.Count);
            var c1 = new List<int>();
            var c2 = new List<int>();
            for (int i = 0; i < faces.Count; i++)
            {
                int u = faces[i], v = faces[i % 3 == 2 ? i - 2 : i + 1];
                long key = PlacedMesh.Edge(Math.Min(u, v), Math.Max(u, v));
                int s;
                if (!slot.TryGetValue(key, out s)) { slot[key] = c1.Count; c1.Add(i); c2.Add(-1); }
                else c2[s] = c2[s] == -1 ? i : -2;
            }
            var hidden = new bool[faces.Count];
            const double cosLimit = 0.99985;                                  // about 1 degree
            for (int s = 0; s < c1.Count; s++)
            {
                int i = c1[s], j = c2[s];
                if (j < 0) continue;
                int fi = i / 3, fj = j / 3;
                double dot = normals[fi * 3] * normals[fj * 3] + normals[fi * 3 + 1] * normals[fj * 3 + 1] + normals[fi * 3 + 2] * normals[fj * 3 + 2];
                if (dot >= cosLimit) { hidden[i] = true; hidden[j] = true; }
            }
            return hidden;
        }

        private static double Pow10(int d)
        {
            double p = 1;
            for (int i = 0; i < d; i++) p *= 10;
            return p;
        }

        /// <summary>An integer count of 10^-decimals units as decimal text: (12345, 1) -> "1234.5"; exact, no floating point.</summary>
        public static void AppendFixed(StringBuilder sb, long units, int decimals)
        {
            if (units < 0) { sb.Append('-'); units = -units; }
            if (decimals == 0) { sb.Append(units.ToString(CultureInfo.InvariantCulture)); return; }
            string s = units.ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
            sb.Append(s, 0, s.Length - decimals).Append('.').Append(s, s.Length - decimals, decimals);
        }

        private static string D(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
            string s = v.ToString("0.0###########", CultureInfo.InvariantCulture);
            return s == "-0.0" ? "0.0" : s;
        }

        private string Handle() { return Hex(_next++); }

        private static string Hex(long h) { return h.ToString("X", CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ layers, colours, text

        private string LayerOf(IfcElementInput e)
        {
            string cat = string.IsNullOrWhiteSpace(e.Category) ? "No category" : e.Category.Trim();
            string lvl = string.IsNullOrWhiteSpace(e.Storey) ? "No level" : e.Storey.Trim();
            string name;
            switch (_o.Layers)
            {
                case DxfLayerScheme.CategoryAndLevel: name = cat + " - " + lvl; break;
                case DxfLayerScheme.Level: name = lvl; break;
                case DxfLayerScheme.SingleLayer: name = "Navisworks"; break;
                default: name = cat; break;
            }
            return LayerName(name);
        }

        /// <summary>A valid layer name: no &lt; &gt; / \ " : ; ? * | = ` ' , characters, no line breaks, 255 characters at most.</summary>
        public static string LayerName(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append("<>/\\\":;?*|=`',".IndexOf(c) >= 0 || char.IsControl(c) ? '_' : c);
            string s = sb.ToString().Trim();
            if (s.Length > 200) s = s.Substring(0, char.IsHighSurrogate(s[199]) ? 199 : 200).TrimEnd();
            return s.Length == 0 ? "_" : s;
        }

        /// <summary>
        /// Text for a DXF value: line breaks become spaces; in the 2004 format characters outside 7-bit ASCII become \U+XXXX (the
        /// DXF escape AutoCAD reads in every code page); cut to at most <paramref name="max"/> bytes of output without breaking a character.
        /// </summary>
        private string Text(string s, int max)
        {
            string t = Escape(s);
            if (Utf8.GetByteCount(t) <= max) return t;
            _r.TruncatedTexts++;
            if (_o.Objects == DxfObjectType.Mesh)
            {
                int keep = Math.Min(t.Length, max);
                while (Utf8.GetByteCount(t.Substring(0, keep)) > max || char.IsHighSurrogate(t[keep - 1])) keep--;
                return t.Substring(0, keep);
            }
            int cut = max;
            int esc = t.LastIndexOf("\\U+", cut - 1, Math.Min(cut, 7), StringComparison.Ordinal);
            if (esc >= 0 && esc + 7 > cut) cut = esc;
            return t.Substring(0, cut);
        }

        private string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else if (c < 32) continue;
                else if (c < 127 || (c > 159 && _o.Objects == DxfObjectType.Mesh)) sb.Append(c);
                else if (_o.Objects == DxfObjectType.Mesh) continue;
                else sb.Append("\\U+").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static int Rgb(double[] c)
        {
            Func<double, int> b = v => Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
            return (b(c[0]) << 16) | (b(c[1]) << 8) | b(c[2]);
        }

        /// <summary>DXF transparency value: 0x02000000 + opacity 0-255.</summary>
        public static int Transparency(double t)
        {
            int alpha = (int)Math.Round((1 - Math.Max(0, Math.Min(1, t))) * 255);
            return 0x02000000 | alpha;
        }

        /// <summary>Nearest AutoCAD Color Index (1-255) to an RGB colour - shown by programs that do not read true colour.</summary>
        public static int Aci(int rgb)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            int best = 7;
            long bestD = long.MaxValue;
            for (int i = 1; i < 256; i++)
            {
                int p = AciPalette[i];
                long dr = r - ((p >> 16) & 255), dg = g - ((p >> 8) & 255), db = b - (p & 255);
                long d = dr * dr + dg * dg + db * db;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>The standard AutoCAD Color Index palette (index 0 = ByBlock, unused here).</summary>
        public static readonly int[] AciPalette =
        {
            0x000000, 0xFF0000, 0xFFFF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0xFF00FF, 0xFFFFFF, 0x808080, 0xC0C0C0, 0xFF0000, 0xFF7F7F, 0xA50000, 0xA55252, 0x7F0000,
            0x7F3F3F, 0x4C0000, 0x4C2626, 0x260000, 0x261313, 0xFF3F00, 0xFF9F7F, 0xA52900, 0xA56752, 0x7F1F00, 0x7F4F3F, 0x4C1300, 0x4C2F26, 0x260900, 0x261713,
            0xFF7F00, 0xFFBF7F, 0xA55200, 0xA57C52, 0x7F3F00, 0x7F5F3F, 0x4C2600, 0x4C3926, 0x261300, 0x261C13, 0xFFBF00, 0xFFDF7F, 0xA57C00, 0xA59152, 0x7F5F00,
            0x7F6F3F, 0x4C3900, 0x4C4226, 0x261C00, 0x262113, 0xFFFF00, 0xFFFF7F, 0xA5A500, 0xA5A552, 0x7F7F00, 0x7F7F3F, 0x4C4C00, 0x4C4C26, 0x262600, 0x262613,
            0xBFFF00, 0xDFFF7F, 0x7CA500, 0x91A552, 0x5F7F00, 0x6F7F3F, 0x394C00, 0x424C26, 0x1C2600, 0x212613, 0x7FFF00, 0xBFFF7F, 0x52A500, 0x7CA552, 0x3F7F00,
            0x5F7F3F, 0x264C00, 0x394C26, 0x132600, 0x1C2613, 0x3FFF00, 0x9FFF7F, 0x29A500, 0x67A552, 0x1F7F00, 0x4F7F3F, 0x134C00, 0x2F4C26, 0x092600, 0x172613,
            0x00FF00, 0x7FFF7F, 0x00A500, 0x52A552, 0x007F00, 0x3F7F3F, 0x004C00, 0x264C26, 0x002600, 0x132613, 0x00FF3F, 0x7FFF9F, 0x00A529, 0x52A567, 0x007F1F,
            0x3F7F4F, 0x004C13, 0x264C2F, 0x002609, 0x135817, 0x00FF7F, 0x7FFFBF, 0x00A552, 0x52A57C, 0x007F3F, 0x3F7F5F, 0x004C26, 0x264C39, 0x002613, 0x13581C,
            0x00FFBF, 0x7FFFDF, 0x00A57C, 0x52A591, 0x007F5F, 0x3F7F6F, 0x004C39, 0x264C42, 0x00261C, 0x135858, 0x00FFFF, 0x7FFFFF, 0x00A5A5, 0x52A5A5, 0x007F7F,
            0x3F7F7F, 0x004C4C, 0x264C4C, 0x002626, 0x135858, 0x00BFFF, 0x7FDFFF, 0x007CA5, 0x5291A5, 0x005F7F, 0x3F6F7F, 0x00394C, 0x26427E, 0x001C26, 0x135858,
            0x007FFF, 0x7FBFFF, 0x0052A5, 0x527CA5, 0x003F7F, 0x3F5F7F, 0x00264C, 0x26397E, 0x001326, 0x131C58, 0x003FFF, 0x7F9FFF, 0x0029A5, 0x5267A5, 0x001F7F,
            0x3F4F7F, 0x00134C, 0x262F7E, 0x000926, 0x131758, 0x0000FF, 0x7F7FFF, 0x0000A5, 0x5252A5, 0x00007F, 0x3F3F7F, 0x00004C, 0x26267E, 0x000026, 0x131358,
            0x3F00FF, 0x9F7FFF, 0x2900A5, 0x6752A5, 0x1F007F, 0x4F3F7F, 0x13004C, 0x2F267E, 0x090026, 0x171358, 0x7F00FF, 0xBF7FFF, 0x5200A5, 0x7C52A5, 0x3F007F,
            0x5F3F7F, 0x26004C, 0x39267E, 0x130026, 0x1C1358, 0xBF00FF, 0xDF7FFF, 0x7C00A5, 0x9152A5, 0x5F007F, 0x6F3F7F, 0x39004C, 0x42264C, 0x1C0026, 0x581358,
            0xFF00FF, 0xFF7FFF, 0xA500A5, 0xA552A5, 0x7F007F, 0x7F3F7F, 0x4C004C, 0x4C264C, 0x260026, 0x581358, 0xFF00BF, 0xFF7FDF, 0xA5007C, 0xA55291, 0x7F005F,
            0x7F3F6F, 0x4C0039, 0x4C2642, 0x26001C, 0x581358, 0xFF007F, 0xFF7FBF, 0xA50052, 0xA5527C, 0x7F003F, 0x7F3F5F, 0x4C0026, 0x4C2639, 0x260013, 0x58131C,
            0xFF003F, 0xFF7F9F, 0xA50029, 0xA55267, 0x7F001F, 0x7F3F4F, 0x4C0013, 0x4C262F, 0x260009, 0x581317, 0x000000, 0x656565, 0x666666, 0x999999, 0xCCCCCC,
            0xFFFFFF
        };
    }
}

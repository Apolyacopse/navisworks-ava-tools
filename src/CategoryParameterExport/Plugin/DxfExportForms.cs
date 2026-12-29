using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>Export to DWG / DXF options (card design, frame in <see cref="ExportDialogBase"/>).</summary>
    internal sealed class DxfExportDialog : ExportDialogBase
    {
        internal sealed class Choice
        {
            public bool SelectionOnly;
            public bool SkipHidden;
            public ElementDetail Detail;
            public bool Dwg;
            public DwgConverterInfo Converter;
            public string[] DwgVersion;
            public DxfLayerScheme Layers;
            public bool EntityColours;
            public bool ElementData;
            public bool SkipRooms;
            public bool Register;
            public IfcPropertyScope RegisterProperties;
            public bool Millimetres;
            public bool Precision1mm;
            public bool LocalOrigin;
            public bool HideEdges;
            public DxfObjectType Objects;
            public bool Blocks;
            public int HeavyLimit;          // 0 = keep every triangle
            public bool HeavyAsBox;
        }

        private static readonly string[] LayerLabels = { "By category", "By category and level", "By level", "One layer for everything" };
        private static readonly DxfLayerScheme[] LayerValues = { DxfLayerScheme.Category, DxfLayerScheme.CategoryAndLevel, DxfLayerScheme.Level, DxfLayerScheme.SingleLayer };

        private readonly OptionCardRow _format, _items;
        private readonly SegmentedControl _props, _detail, _objects, _precision, _heavyMode;
        private readonly ToggleSwitch _hidden, _colours, _data, _rooms, _register, _origin, _edges, _blocks, _heavy;
        private readonly ComboBox _converter, _version, _layers, _units;
        private readonly NumericUpDown _heavyLimit;

        private DxfExportDialog(int selCount, List<DwgConverterInfo> converters, string modelName)
            : base("Export to DWG / DXF", DsIcon.Dwg, "3D meshes by category, with an Excel element register", ContextLine(modelName, selCount),
                   "One 3D object per Navisworks element on a layer by category, in its Navisworks colour, with its GUID; repeated shapes are blocks named " +
                   "after their family type; the properties go " +
                   "to an Excel register keyed by the DXF handle. For AutoCAD, Revit (Link CAD) and other CAD tools.")
        {
            string n = selCount.ToString("N0", CultureInfo.CurrentCulture);
            bool any = selCount > 0, conv = converters.Count > 0;
            var left = AddColumn(420);
            var right = AddColumn(420);

            // 1 - format
            Section(left, 1, "Format", conv
                ? "The DXF is written first and kept next to the DWG (it is the result if the conversion fails)."
                : "DWG needs AutoCAD (not LT) or the free ODA File Converter - neither was found. AutoCAD opens the DXF; SAVEAS makes a DWG.");
            var dwg = new OptionCard("&DWG", conv ? "The DXF, converted to DWG" : "Needs AutoCAD or the ODA File Converter", DsIcon.Dwg) { Enabled = conv };
            var dxf = new OptionCard("DX&F only", "Opens in every CAD program", DsIcon.Dxf);
            _format = Cards(left, conv ? 0 : 1, dwg, dxf);
            _converter = Combo(conv ? converters.Select(c => c.Label).ToArray() : new[] { "no converter found" }, 0);
            _version = Combo(DwgConverter.Versions.Select(v => v[0]).ToArray(), 0);
            var convCaption = Caption("Con&verter");
            var verCaption = Caption("DWG version");
            int captionW = Math.Max(TextRenderer.MeasureText("Converter", Font).Width, TextRenderer.MeasureText("DWG version", Font).Width) + Px(DsStyle.Space2);
            convCaption.AutoSize = verCaption.AutoSize = false;
            convCaption.Size = verCaption.Size = new System.Drawing.Size(captionW, _converter.Height);
            convCaption.TextAlign = verCaption.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            _converter.DropDownWidth = _converter.Width;
            _converter.Width = Math.Min(_converter.Width, WidthOf(left) - captionW - Px(DsStyle.Space2));
            left.Controls.Add(Line(0, convCaption, _converter));
            left.Controls.Add(Line(0, verCaption, _version));
            _format.SelectionChanged += (s, e) => { _converter.Enabled = _version.Enabled = _format.SelectedIndex == 0 && conv; };
            _converter.Enabled = _version.Enabled = conv;
            _converter.SelectedIndexChanged += (s, e) => UpdateSummary();
            _version.SelectedIndexChanged += (s, e) => UpdateSummary();

            // 2 - items
            Section(left, 2, "What to export");
            var sel = new OptionCard("&Selection and below", any ? "Every element inside the " + n + " selected items" : SelectFirst, DsIcon.SelectionTree) { Enabled = any };
            var whole = new OptionCard("&Whole model", "Every element of the model", DsIcon.WholeModel);
            _items = Cards(left, any ? 0 : 1, sel, whole);
            _detail = AddDetail(left);
            _hidden = Toggle("Skip &hidden items", true);
            _rooms = Toggle("Leave ou&t rooms, spaces and areas", true);
            left.Controls.Add(Line(0, _hidden));
            left.Controls.Add(Line(0, _rooms));

            // 3 - layers and data
            Section(right, 3, "Layers and data");
            _layers = Combo(LayerLabels, 0);
            _layers.SelectedIndexChanged += (s, e) => UpdateSummary();
            right.Controls.Add(Line(0, Caption("&Layers"), _layers));
            _colours = Toggle("&Colours and transparency as shown in Navisworks", true);
            right.Controls.Add(Line(0, _colours, new InfoTip("A layer takes the colour of its first element; elements in another colour carry their own colour.")));
            _data = Toggle("Name, type, level, system and &GUID on every element", true);
            right.Controls.Add(Line(0, _data, new InfoTip("Written as XDATA of the application 'AVA_TOOLS' on every element.")));
            _register = Toggle("Element reg&ister workbook (.xlsx) next to the drawing", true);
            right.Controls.Add(Line(0, _register));
            _props = Segmented(0, "Register properties", "&Element tab only", "&All tabs", "&None");
            right.Controls.Add(Line(ToggleSwitch.TextIndent, Caption("Properties"), _props,
                                    new InfoTip("The register's property columns. None: handle, GUID, name, category, level and layer only.")));
            _register.CheckedChanged += (s, e) => { _props.Enabled = _register.Checked; };

            // 4 - geometry
            Section(right, 4, "Geometry");
            _units = Combo(new[] { "Millimetres", "Metres" }, 0);
            _units.SelectedIndexChanged += (s, e) => UpdateSummary();
            _precision = Segmented(0, "Precision", "&1 mm", "0.1 mm");
            right.Controls.Add(Line(0, Caption("&Units"), _units, Caption("Precision"), _precision));
            _objects = Segmented(0, "Objects", "&Mesh (AutoCAD 2010+)", "Polyface");
            right.Controls.Add(Line(0, Caption("Objects"), _objects, new InfoTip("Mesh: whole faces, one object however large, a file about half the size; CONVTOSOLID can turn a closed mesh into a solid. " +
                                                                                 "Polyface: for programs that do not read meshes, and when Revit leaves something out; over 32,767 vertices " +
                                                                                 "an element is split. DWG 2007 and 2004 have polyface only.")));
            _blocks = Toggle("Blocks for repeated objects", true);
            right.Controls.Add(Line(0, _blocks, new InfoTip("The same shape of the same family type is one block, inserted for every element: a much smaller file, and AutoCAD can count the types. " +
                                                            "Every insert keeps its own layer, colour and data. Off: every element is its own mesh.")));
            int picked = 0;
            EventHandler old = (s, e) =>
            {
                bool only = PolyfaceOnly;
                if (only && _objects.Enabled) { picked = _objects.SelectedIndex; _objects.SelectedIndex = 1; _objects.Enabled = false; }
                else if (!only && !_objects.Enabled) { _objects.Enabled = true; _objects.SelectedIndex = picked; }
            };
            _version.SelectedIndexChanged += old;
            _format.SelectionChanged += old;
            _origin = Toggle("Move to a local &origin", false);
            right.Controls.Add(Line(0, _origin, new InfoTip("Off: Navisworks coordinates (Revit: Link CAD, Origin to Origin). On: from a whole-metre point near " +
                                                            "the model (in the log).")));
            _edges = Toggle("Whole faces: no edges inside one &plane", true);
            right.Controls.Add(Line(0, _edges, new InfoTip("A clean wireframe: triangles in one plane (within about 1 degree) are joined into one face (mesh), or the edges between them are invisible (polyface).")));
            right.Controls.Add(HeavyBlock(true,
                "Every triangle makes the drawing larger and slower. 'Keep the shape' (a coarser mesh) merges nearby vertices (5 to 80 mm grid); every reduced element " +
                "says so in its data and in the log.",
                out _heavy, out _heavyLimit, out _heavyMode));

            Finish(null, "E&xport...", () => Summary(converters));
        }


        /// <summary>The chosen DWG version is older than the MESH object (AutoCAD 2010).</summary>
        private bool PolyfaceOnly
        {
            get { return _format.SelectedIndex == 0 && string.CompareOrdinal(DwgConverter.Versions[Math.Max(0, _version.SelectedIndex)][1], "2010") < 0; }
        }

        private string Summary(List<DwgConverterInfo> converters)
        {
            string ver = DwgConverter.Versions[Math.Max(0, _version.SelectedIndex)][0];
            int cut = ver.IndexOf(" (", StringComparison.Ordinal);
            string fmt = _format.SelectedIndex == 0 && converters.Count > 0 ? "DWG (" + (cut > 0 ? ver.Substring(0, cut) : ver) + ")" : "DXF";
            string items = _items.SelectedIndex == 0 ? "selection and below" : "whole model";
            string layers = "layers " + LayerLabels[Math.Max(0, _layers.SelectedIndex)].ToLowerInvariant();
            string units = (_units.SelectedIndex == 0 ? "mm" : "m") + ", " + (_precision.SelectedIndex == 0 ? "1 mm" : "0.1 mm");
            var parts = new List<string> { fmt, items, layers, _objects.SelectedIndex == 0 ? "mesh" : "polyface", units };
            if (_heavy.Checked) parts.Add("max " + ((int)_heavyLimit.Value).ToString("N0", CultureInfo.CurrentCulture) + " triangles");
            if (_register.Checked) parts.Add("register");
            return Join(parts.ToArray());
        }

        public static Choice Ask(int selCount, List<DwgConverterInfo> converters, string modelName = null)
        {
            using (var dlg = new DxfExportDialog(selCount, converters, modelName))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                bool dwg = dlg._format.SelectedIndex == 0 && converters.Count > 0;
                return new Choice
                {
                    SelectionOnly = dlg._items.SelectedIndex == 0, SkipHidden = dlg._hidden.Checked, Detail = (ElementDetail)dlg._detail.SelectedIndex,
                    Dwg = dwg, Converter = dwg ? converters[dlg._converter.SelectedIndex] : null, DwgVersion = DwgConverter.Versions[dlg._version.SelectedIndex],
                    Layers = LayerValues[dlg._layers.SelectedIndex], EntityColours = dlg._colours.Checked, ElementData = dlg._data.Checked,
                    SkipRooms = dlg._rooms.Checked, Register = dlg._register.Checked,
                    RegisterProperties = dlg._props.SelectedIndex == 1 ? IfcPropertyScope.AllTabs : dlg._props.SelectedIndex == 0 ? IfcPropertyScope.ElementTab : IfcPropertyScope.None,
                    Millimetres = dlg._units.SelectedIndex == 0, Precision1mm = dlg._precision.SelectedIndex == 0, LocalOrigin = dlg._origin.Checked,
                    HideEdges = dlg._edges.Checked, Blocks = dlg._blocks.Checked,
                    Objects = dlg._objects.SelectedIndex == 1 || dlg.PolyfaceOnly ? DxfObjectType.Polyface : DxfObjectType.Mesh,
                    HeavyLimit = dlg._heavy.Checked ? (int)dlg._heavyLimit.Value : 0, HeavyAsBox = dlg._heavyMode.SelectedIndex == 1
                };
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(int selCount, List<DwgConverterInfo> converters) { return new DxfExportDialog(selCount, converters, "Demo Office Building.nwd"); }
    }
}

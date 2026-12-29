using System;
using System.Globalization;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>Export to IFC options (card design, frame in <see cref="ExportDialogBase"/>).</summary>
    internal sealed class IfcExportDialog : ExportDialogBase
    {
        internal sealed class Choice
        {
            public bool SelectionOnly;
            public bool SkipHidden;
            public ElementDetail Detail;
            public IfcPropertyScope Properties;
            public bool Colours;
            public bool LocalOrigin;
            public bool Precision1mm;
            public int HeavyLimit;          // 0 = keep every triangle
            public bool HeavyAsBox;         // false = simplify (keep the shape)
            public bool Zip;
            public IfcSchema Schema;
            public int Epsg;                // 0 = not given
        }

        private readonly OptionCardRow _items;
        private readonly SegmentedControl _props, _detail, _schema, _precision, _heavyMode;
        private readonly ToggleSwitch _hidden, _colours, _origin, _heavy, _zip;
        private readonly NumericUpDown _heavyLimit, _epsg;

        private IfcExportDialog(int selCount, string mappingFile, string modelName)
            : base("Export to IFC", DsIcon.Cube, "One IFC element per Navisworks element", ContextLine(modelName, selCount),
                   "One IFC element per Navisworks element: its geometry, the element GUID as GlobalId, its type (family and type), " +
                   "material, system, classification codes, lengths and areas as base quantities, and the property tabs as property sets. " +
                   "The IFC class is the model's own (Export to IFC As) where there is one, else it comes from the class mapping. In Revit: Insert > Link IFC (reference geometry with " +
                   "parameters, not editable families).")
        {
            string n = selCount.ToString("N0", CultureInfo.CurrentCulture);
            bool any = selCount > 0;
            var left = AddColumn(420);
            var right = AddColumn(420);

            Section(left, 1, "What to export");
            var sel = new OptionCard("&Selection and below", any ? "Every element inside the " + n + " selected items" : SelectFirst, DsIcon.SelectionTree) { Enabled = any };
            var whole = new OptionCard("&Whole model", "Every element of the model", DsIcon.WholeModel);
            _items = Cards(left, any ? 0 : 1, sel, whole);
            _detail = AddDetail(left);
            _hidden = Toggle("Skip &hidden items", true);
            left.Controls.Add(Line(0, _hidden));

            Section(left, 2, "Properties", "All tabs: every property tab. A property set that is the same on many elements is stored once. " +
                                           "None: no property sets; types, materials, systems and base quantities stay.");
            _props = Segmented(1, null, "Element &tab only", "&All tabs", "&None");
            left.Controls.Add(Line(0, _props));

            Section(right, 3, "Geometry");
            _colours = Toggle("&Colours and transparency as shown in Navisworks", true);
            right.Controls.Add(Line(0, _colours));
            _origin = Toggle("Move to a &local origin (recommended for Revit)", true);
            right.Controls.Add(Line(0, _origin, new InfoTip("Coordinates relative to a whole-metre point near the model; the IfcSite is placed there, " +
                                                            "so the real position is kept. The point is in the log.")));
            _precision = Segmented(0, "Precision", "&1 mm (smaller file)", "0.1 mm");
            right.Controls.Add(Line(0, Caption("Precision"), _precision));
            right.Controls.Add(HeavyBlock(false,
                "Manufacturer equipment models can hold over a million triangles each. 'Keep the shape' (a coarser mesh) merges nearby vertices " +
                "(5 to 80 mm grid) until the element is under the limit; what cannot get under it that way becomes a box. " +
                "Every reduced element says so in an 'AVA Export' property set and is listed in the log.",
                out _heavy, out _heavyLimit, out _heavyMode));

            Section(right, 4, "Output");
            _schema = Segmented(0, "IFC version", "IFC&4", "IFC4.&3");
            right.Controls.Add(Line(0, Caption("Version"), _schema, new InfoTip("IFC4: opens everywhere, Revit included. IFC4.3: the newest ISO version (ISO 16739-1:2024) - " +
                                                                               "only when it is asked for; older viewers cannot open it.")));
            _epsg = new NumericUpDown { Minimum = 0, Maximum = 999999, Value = 0, TextAlign = HorizontalAlignment.Left, AccessibleName = "EPSG code of the map coordinate system, 0 for none" };
            _epsg.Width = TextRenderer.MeasureText("999999", _epsg.Font).Width + SystemInformation.VerticalScrollBarWidth + Px(16);
            _epsg.ValueChanged += (s, e) => UpdateSummary();
            right.Controls.Add(Line(0, Caption("Map coordinate system (&EPSG)"), _epsg, new InfoTip("0 = none. Enter the code only when Navisworks shows real map coordinates " +
                                                                               "(easting, northing in metres): GIS tools and IFC viewers then place the model on the map. The code is written as entered, not checked.")));
            _zip = Toggle("Compressed .ifc&zip (much smaller)", false);
            right.Controls.Add(Line(0, _zip, new InfoTip("The IFC file inside a zip: the same content, a much smaller file.")));

            var editMap = SecondaryButton("Edit IFC class &mapping...");
            editMap.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + mappingFile + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, "The mapping file could not be opened:\n\n" + ex.Message + "\n\n" + mappingFile, Text); }
            };
            new ToolTip().SetToolTip(editMap, "Category = IFC class (or Skip), one per line: " + mappingFile);
            Finish(editMap, "E&xport...", Summary);
        }


        private string Summary()
        {
            string items = _items.SelectedIndex == 0 ? "Selection and below" : "Whole model";
            string props = _props.SelectedIndex == 1 ? "all tabs" : _props.SelectedIndex == 0 ? "Element tab only" : "no properties";
            string prec = _precision.SelectedIndex == 0 ? "1 mm" : "0.1 mm";
            string ext = _zip.Checked ? ".ifczip" : ".ifc";
            string ver = (_schema.SelectedIndex == 1 ? "IFC4.3" : "IFC4") + (_epsg.Value > 0 ? " EPSG:" + ((int)_epsg.Value).ToString(CultureInfo.InvariantCulture) : "");
            return _heavy.Checked ? Join(items, ver, props, prec, "max " + ((int)_heavyLimit.Value).ToString("N0", CultureInfo.CurrentCulture) + " triangles", ext)
                                  : Join(items, ver, props, prec, ext);
        }

        public static Choice Ask(int selCount, string mappingFile, string modelName = null)
        {
            using (var dlg = new IfcExportDialog(selCount, mappingFile, modelName))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                return new Choice
                {
                    SelectionOnly = dlg._items.SelectedIndex == 0, SkipHidden = dlg._hidden.Checked, Detail = (ElementDetail)dlg._detail.SelectedIndex,
                    Properties = dlg._props.SelectedIndex == 1 ? IfcPropertyScope.AllTabs : dlg._props.SelectedIndex == 0 ? IfcPropertyScope.ElementTab : IfcPropertyScope.None,
                    Colours = dlg._colours.Checked, LocalOrigin = dlg._origin.Checked,
                    Precision1mm = dlg._precision.SelectedIndex == 0, HeavyLimit = dlg._heavy.Checked ? (int)dlg._heavyLimit.Value : 0,
                    HeavyAsBox = dlg._heavyMode.SelectedIndex == 1,
                    Zip = dlg._zip.Checked, Schema = dlg._schema.SelectedIndex == 1 ? IfcSchema.Ifc4x3 : IfcSchema.Ifc4, Epsg = (int)dlg._epsg.Value
                };
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(int selCount, string mappingFile) { return new IfcExportDialog(selCount, mappingFile, "Demo Office Building.nwd"); }
    }
}

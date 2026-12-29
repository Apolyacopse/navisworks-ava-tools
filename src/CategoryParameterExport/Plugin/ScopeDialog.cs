using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Asked at the start of every export (card design, frame in <see cref="ExportDialogBase"/>): 1 what to export (the
    /// selection exactly, everything below it, or the whole model), 2 the layout (a sheet per category, or every element on
    /// one sheet with a grouped BOQ; remembered between runs), 3 the parameters (Element tab, all tabs, or picked from a
    /// list) and Fast mode (on by default), 4 the extra sheets (remembered). Returns null when the user cancels.
    /// </summary>
    internal sealed class ScopeDialog : ExportDialogBase
    {
        private readonly OptionCardRow _items, _layout;
        private readonly SegmentedControl _params, _categories, _detail;
        private readonly ToggleSwitch _hidden, _fast, _verifyAll, _catalogue, _counts, _quality, _position;

        private ScopeDialog(int selectedCount, ExportLayout layoutChoice, string modelName, HashSet<string> extras, int containers = 0)
            : base("Export Category Parameters", DsIcon.Spreadsheet, "Every parameter of every element, to one Excel workbook",
                   ContextLine(modelName, selectedCount), null)
        {
            string n = selectedCount.ToString("N0", CultureInfo.CurrentCulture);
            bool any = selectedCount > 0;
            var col = AddColumn(640);

            // 1 - the items (same titles and captions as Export to IFC / DWG where the choice is the same)
            Section(col, 1, "What to export",
                    "Selection and below: every element inside the selected items. 'Select All' in Navisworks selects the file, not the elements: use this or Whole model for it.");
            var exact = new OptionCard("&Selection only", !any ? SelectFirst : containers > 0 ? "Holds files, layers or groups: these are opened" : n + " items, exactly as selected", DsIcon.Selection) { Enabled = any };
            var below = new OptionCard("Selection and &below", any ? "Every element inside the " + n + " selected items" : SelectFirst, DsIcon.SelectionTree) { Enabled = any };
            var whole = new OptionCard("&Whole model", "Every element of the model", DsIcon.WholeModel);
            _items = Cards(col, !any ? 2 : containers > 0 ? 1 : 0, exact, below, whole);
            _detail = AddDetail(col);
            _hidden = Toggle("Skip &hidden items (only what the view shows)", false);
            col.Controls.Add(Line(0, _hidden));
            _categories = Segmented(0, "Categories", "All categories", "Pick &categories...");
            col.Controls.Add(Line(0, _categories, new InfoTip("Pick categories: a list of the categories found opens after Export. Unticked ones are not read, so the export is faster.")));

            // 2 - the layout (remembered)
            Section(col, 2, "Layout");
            var perCat = new OptionCard("One sheet &per category", "Each category on its own sheet with its own parameter columns, and the BOQ", DsIcon.SheetsPerCategory);
            var oneSheet = new OptionCard("All on &one sheet", "Family, Type, Length, Area, Volume first, and a BOQ with totals", DsIcon.OneSheetBoq);
            _layout = Cards(col, layoutChoice == ExportLayout.SingleSheet ? 1 : 0, perCat, oneSheet);

            // 3 - the parameters and how they are read
            Section(col, 3, "Parameters", "Whichever parameters you choose, the BOQ is the same. All tabs: everything the Navisworks Properties " +
                                          "panel shows. Pick from a list: a list of every parameter found opens after Export; the choice is remembered.");
            _params = Segmented(1, null, "&Element tab only", "&All tabs", "Pick from a &list...");
            col.Controls.Add(Line(0, _params));
            _fast = Toggle("&Fast mode (recommended)", true);
            _verifyAll = Toggle("&Verify every fast value (slower)", false);
            _fast.CheckedChanged += (s, e) => { _verifyAll.Enabled = _fast.Checked; if (!_fast.Checked) _verifyAll.Checked = false; };
            col.Controls.Add(TwoColumns(col, _fast, new InfoTip(
                "Reads text, integer and yes/no values directly (checked against Navisworks on a sample), releases Navisworks objects at once " +
                "and builds the sheets on all processor cores. Measured on the 60,370-element test model: 0:50 instead of 3:06, every value identical. " +
                "Switch off to send every value through the Navisworks formatter."),
                _verifyAll, new InfoTip("Reads every value a second time through the Navisworks formatter and compares: a one-off proof run.")));

            // 4 - the extra sheets (remembered)
            Section(col, 4, "Extra sheets");
            _catalogue = Toggle("&Type catalogue with 3D pictures", extras.Contains("catalogue"));
            _counts = Toggle("Value cou&nts", extras.Contains("counts"));
            _quality = Toggle("Data &quality findings", extras.Contains("quality"));
            _position = Toggle("Position an&d size columns", extras.Contains("position"));
            col.Controls.Add(TwoColumns(col,
                _catalogue, new InfoTip("A sheet with one line per Category + Family + Type and a 3D picture of one of its elements, alone, in its Navisworks colours - with the number of " +
                                        "elements, the size and a link to the type's first row. Drawn from the geometry: your view, selection and model stay as they are."),
                _quality, new InfoTip("A sheet of findings about the model: possible duplicates (same IfcGUID, or same type at the same place), repeated marks, missing or zero " +
                                      "quantities, elements without a type or category, demolished elements. Nothing is removed from the export."),
                _counts, new InfoTip("A sheet with the number of elements per value, for parameters with up to 50 different values: misspelled and missing values show at a glance."),
                _position, new InfoTip("Adds an 'AVA Position' group to the element sheets: centre, size and lowest level of each element's Navisworks box, in metres.")));

            Finish(null, "E&xport...", Summary);
        }


        private string Summary()
        {
            string items = ItemsChoice == ItemScope.WholeModel ? "Whole model" : ItemsChoice == ItemScope.BelowSelection ? "Selection and below" : "Selection only";
            string layout = LayoutChoice == ExportLayout.SingleSheet ? "one sheet + BOQ" : "a sheet per category";
            string pars = _params.SelectedIndex == 0 ? "Element tab only" : _params.SelectedIndex == 1 ? "all tabs" : "picked parameters";
            string mode = _fast.Checked ? (_verifyAll.Checked ? "fast mode, every value verified" : "fast mode") : "fast mode off";
            int extra = Extras().Count;
            if (_detail.SelectedIndex > 0) items += _detail.SelectedIndex == 1 ? ", first object" : ", every part";
            if (_hidden.Checked) items += ", visible only";
            if (_categories.SelectedIndex == 1) items += ", picked categories";
            return extra == 0 ? Join(items, layout, pars, mode) : Join(items, layout, pars, mode, extra + (extra == 1 ? " extra" : " extras"));
        }

        private List<string> Extras()
        {
            var l = new List<string>();
            if (_catalogue.Checked) l.Add("catalogue");
            if (_counts.Checked) l.Add("counts");
            if (_quality.Checked) l.Add("quality");
            if (_position.Checked) l.Add("position");
            return l;
        }

        private ParameterScope Choice
        {
            get { return _params.SelectedIndex == 0 ? ParameterScope.ElementTabOnly : _params.SelectedIndex == 2 ? ParameterScope.SelectedParameters : ParameterScope.AllTabs; }
        }

        private ItemScope ItemsChoice
        {
            get { return _items.SelectedIndex == 2 ? ItemScope.WholeModel : _items.SelectedIndex == 1 ? ItemScope.BelowSelection : ItemScope.Selection; }
        }

        private ExportLayout LayoutChoice { get { return _layout.SelectedIndex == 1 ? ExportLayout.SingleSheet : ExportLayout.PerCategory; } }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(int selectedCount) { return new ScopeDialog(selectedCount, ExportLayout.PerCategory, "Demo Office Building.nwd", new HashSet<string>(DefaultExtras)); }

        /// <summary>For the preview harness: a long model file name (the header shortens it in the middle).</summary>
        internal static Form Preview(int selectedCount, string modelName) { return new ScopeDialog(selectedCount, ExportLayout.PerCategory, modelName, new HashSet<string>(DefaultExtras)); }

        /// <summary>For the preview harness: the dialog with the one-sheet layout remembered.</summary>
        internal static Form Preview(int selectedCount, ExportLayout layoutChoice) { return new ScopeDialog(selectedCount, layoutChoice, "Demo Office Building.nwd", new HashSet<string>()); }

        /// <summary>For the preview harness: 'Select All' - the selection is the file node.</summary>
        internal static Form PreviewContainers(int selectedCount, int containers)
        { return new ScopeDialog(selectedCount, ExportLayout.PerCategory, "Demo Office Building.nwd", new HashSet<string>(DefaultExtras), containers); }

        /// <summary>Returns the choices, or null when the user cancels.</summary>
        public static RunOptions Ask(int selectedCount, int containers, string modelName = null)
        {
            using (var dlg = new ScopeDialog(selectedCount, LoadLayout(), modelName, LoadExtras(), containers))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                bool fast = dlg._fast.Checked;
                SaveLayout(dlg.LayoutChoice);
                SaveExtras(dlg.Extras());
                return new RunOptions
                {
                    Scope = dlg.Choice,
                    Items = dlg.ItemsChoice,
                    Layout = dlg.LayoutChoice,
                    Detail = (ElementDetail)dlg._detail.SelectedIndex,
                    SkipHidden = dlg._hidden.Checked,
                    FastMode = fast,
                    PickCategories = dlg._categories.SelectedIndex == 1,
                    Catalogue = dlg._catalogue.Checked, ValueCounts = dlg._counts.Checked, DataQuality = dlg._quality.Checked, Position = dlg._position.Checked,
                    VerifyAll = fast && dlg._verifyAll.Checked
                };
            }
        }

        // ---- the remembered extra sheets: one word per line in %APPDATA%\AVA Tools\CategoryParameterExport\export-extras.txt
        private static readonly string[] DefaultExtras = { "catalogue", "quality" };

        private static string ExtrasPath { get { return Path.Combine(Path.GetDirectoryName(LayoutPath), "export-extras.txt"); } }

        private static HashSet<string> LoadExtras()
        {
            try { if (File.Exists(ExtrasPath)) return new HashSet<string>(File.ReadAllLines(ExtrasPath, Encoding.UTF8)); }
            catch
            {
                // A missing or unreadable file just means the defaults.
            }
            return new HashSet<string>(DefaultExtras);
        }

        private static void SaveExtras(List<string> extras)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ExtrasPath));
                File.WriteAllLines(ExtrasPath, extras, new UTF8Encoding(false));
            }
            catch
            {
                // Remembering is a convenience only; never block the export.
            }
        }

        // ---- the remembered layout: one word in %APPDATA%\AVA Tools\CategoryParameterExport\export-layout.txt
        private static string LayoutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA Tools", "CategoryParameterExport", "export-layout.txt"); }
        }

        private static ExportLayout LoadLayout()
        {
            try
            {
                if (File.Exists(LayoutPath) && File.ReadAllText(LayoutPath, Encoding.UTF8).Trim() == ExportLayout.SingleSheet.ToString())
                    return ExportLayout.SingleSheet;
            }
            catch
            {
                // A missing or unreadable file just means the default layout (one sheet per category).
            }
            return ExportLayout.PerCategory;
        }

        private static void SaveLayout(ExportLayout layout)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath));
                File.WriteAllText(LayoutPath, layout.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // Remembering is a convenience only; never block the export.
            }
        }
    }
}

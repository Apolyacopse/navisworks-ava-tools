using System;
using System.Globalization;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Start dialog of 'Export Selection Tree' (card design, frame in <see cref="ExportDialogBase"/>): 1 the tree view
    /// (Standard / Compact with its level of detail / Properties), 2 what to export (the selected branches or the whole
    /// model). Returns null when the user cancels.
    /// </summary>
    internal sealed class TreeExportDialog : ExportDialogBase
    {
        private static readonly string[] LevelLabels = { "&Models", "&Layers", "&Objects" };

        private readonly OptionCardRow _view, _items;
        private readonly SegmentedControl _compactLevel;

        /// <summary>The choices made in the dialog.</summary>
        internal sealed class Choice
        {
            public SelectionTreeView View;
            public CompactTreeLevel CompactLevel;
            public bool SelectedBranches;
        }

        private TreeExportDialog(int selectedCount, string modelName)
            : base("Export Selection Tree", DsIcon.SelectionTree, "The Navisworks Selection Tree, to an Excel workbook", ContextLine(modelName, selectedCount),
                   "Excel groups the rows by tree level: the level buttons 1-8 at the top left open the tree level by level. " +
                   "Excel has 8 levels at most; deeper levels open with button 8.")
        {
            string n = selectedCount.ToString("N0", CultureInfo.CurrentCulture);
            bool any = selectedCount > 0;
            var col = AddColumn(640);

            // 1 - the tree view
            Section(col, 1, "Tree view");
            var standard = new OptionCard("&Standard", "The full hierarchy, including every level of instancing", DsIcon.SelectionTree);
            var compact = new OptionCard("&Compact", "The Compact tree, down to the level of detail chosen below", DsIcon.TreeCompact);
            var props = new OptionCard("&Properties", "Property tab > property > value, with item counts", DsIcon.PropertyList);
            _view = Cards(col, 0, standard, compact, props);
            _compactLevel = Segmented(2, "Compact level of detail", LevelLabels);
            col.Controls.Add(Line(0, Caption("Compact level of detail"), _compactLevel,
                                  new InfoTip("Use the same level as Navisworks: Options > Interface > Selection > Compact Tree.")));
            _compactLevel.Enabled = false;
            _view.SelectionChanged += (s, e) => { _compactLevel.Enabled = _view.SelectedIndex == 1; };

            // 2 - the items (same titles as the other export dialogs; "item", not "element": the tree lists every node)
            Section(col, 2, "What to export");
            var below = new OptionCard("Selection and &below", any ? "Every item inside the " + n + " selected items" : SelectFirst, DsIcon.SelectionTree) { Enabled = any };
            var whole = new OptionCard("&Whole model", "Every item of the model", DsIcon.WholeModel);
            _items = Cards(col, 1, below, whole);     // the whole model first, as before

            Finish(null, "E&xport...", Summary);
        }

        private SelectionTreeView ViewChoice
        {
            get { return _view.SelectedIndex == 1 ? SelectionTreeView.Compact : _view.SelectedIndex == 2 ? SelectionTreeView.Properties : SelectionTreeView.Standard; }
        }

        private string Summary()
        {
            string view = ViewChoice == SelectionTreeView.Compact ? "Compact tree (" + _compactLevel.SelectedText.ToLowerInvariant() + ")"
                        : ViewChoice == SelectionTreeView.Properties ? "Properties tree" : "Standard tree";
            return Join(view, _items.SelectedIndex == 0 ? "selection and below" : "whole model");
        }

        /// <summary>Returns the choices, or null when the user cancels.</summary>
        public static Choice Ask(int selectedCount, string modelName = null)
        {
            using (var dlg = new TreeExportDialog(selectedCount, modelName))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                return new Choice
                {
                    View = dlg.ViewChoice,
                    CompactLevel = (CompactTreeLevel)Math.Max(0, dlg._compactLevel.SelectedIndex),
                    SelectedBranches = dlg._items.SelectedIndex == 0
                };
            }
        }

        /// <summary>For the preview harness.</summary>
        internal static Form Preview(int selectedCount) { return new TreeExportDialog(selectedCount, "Demo Office Building.nwd"); }
    }
}

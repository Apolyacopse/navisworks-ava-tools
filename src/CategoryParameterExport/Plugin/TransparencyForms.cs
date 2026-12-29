using System;
using System.Globalization;
using System.Windows.Forms;

// No Navisworks 'using' in this file: the Navisworks API also defines View, Graphics, Color... (CS0104, see 1.11.1).
namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Transparency (card design, frame in <see cref="ExportDialogBase"/>): 1 the value for the selected items (slider,
    /// number, presets), 2 restore what was there before (the selected items, or everything changed in this session).
    /// </summary>
    internal sealed class TransparencyDialog : ExportDialogBase
    {
        internal enum Mode { Apply, RestoreSelected, RestoreAll }

        internal sealed class Choice
        {
            public Mode Mode;
            public double Transparency;   // 0-1
        }

        private static readonly int[] PresetValues = { 0, 25, 50, 75, 90 };
        private static int _lastPercent = 50;   // the dialog opens with the value used last (this session)

        private readonly DsSlider _slider = new DsSlider();
        private readonly NumericUpDown _value = new NumericUpDown();
        private readonly SegmentedControl _presets;
        private readonly int _selCount;
        private Mode _mode = Mode.Apply;

        private TransparencyDialog(int selCount, int remembered, bool canRemember, string modelName)
            : base("Transparency", DsIcon.Transparency, "Transparency of the selected items", ContextLine(modelName, selCount),
                   "Sets the transparency of the selected items and everything below them as a permanent override (saved with the file, " +
                   "like Override Transparency). Colour overrides stay as they are.")
        {
            _selCount = selCount;
            var col = AddColumn(460);

            // 1 - the value
            Section(col, 1, "Transparency", "0 % = opaque, 100 % = invisible.");
            _slider.Minimum = 0;
            _slider.Maximum = 100;
            _slider.SmallChange = 5;
            _slider.LargeChange = 10;
            _slider.Value = _lastPercent;
            _slider.Width = Px(300);
            _slider.AccessibleName = "Transparency in percent";
            _value.Minimum = 0;
            _value.Maximum = 100;
            _value.Value = _lastPercent;
            _value.Width = TextRenderer.MeasureText("100", _value.Font).Width + SystemInformation.VerticalScrollBarWidth + Px(16);
            _value.AccessibleName = "Transparency in percent";
            _presets = Segmented(0, "Presets", "0 %", "25 %", "50 %", "75 %", "90 %");
            _presets.AllowNone = true;
            _slider.ValueChanged += (s, e) => { if (_value.Value != _slider.Value) _value.Value = _slider.Value; };
            _value.ValueChanged += (s, e) =>
            {
                if (_slider.Value != (int)_value.Value) _slider.Value = (int)_value.Value;
                _presets.SelectedIndex = Array.IndexOf(PresetValues, (int)_value.Value);   // a preset lights up while the value is one
                UpdateSummary();
            };
            _presets.SelectionChanged += (s, e) => { if (_presets.SelectedIndex >= 0) _value.Value = PresetValues[_presets.SelectedIndex]; };
            _presets.SelectedIndex = Array.IndexOf(PresetValues, _lastPercent);
            col.Controls.Add(Line(0, _slider, _value, Caption("%")));
            col.Controls.Add(Line(0, Caption("Presets"), _presets));

            // 2 - restore
            Section(col, 2, "Restore", !canRemember
                ? "This Navisworks version does not report an item's current transparency, so nothing can be remembered. " +
                  "Restore offers 'Reset appearance' instead (this also removes colour overrides)."
                : remembered > 0
                    ? "Restore puts back the transparency the items had before the first change - exactly, whatever was applied in between."
                    : "Each change remembers the previous transparency, so Restore can put it back (until Navisworks is closed; after that " +
                      "Restore offers 'Reset appearance').");
            string state = !canRemember ? "Nothing can be remembered in this Navisworks version"
                         : remembered > 0 ? remembered.ToString("N0", CultureInfo.CurrentCulture) + " geometry items remembered in this session"
                         : "Nothing changed in this session yet";
            col.Controls.Add(Line(0, Note(state)));
            var restoreSel = SecondaryButton("&Restore selected");
            restoreSel.Enabled = selCount > 0;
            restoreSel.Click += (s, e) => { _mode = Mode.RestoreSelected; DialogResult = DialogResult.OK; Close(); };
            var restoreAll = SecondaryButton("Restore a&ll");
            restoreAll.Enabled = remembered > 0;
            restoreAll.Click += (s, e) => { _mode = Mode.RestoreAll; DialogResult = DialogResult.OK; Close(); };
            var tip = new ToolTip();
            tip.SetToolTip(restoreSel, "Put back the transparency of the selected items (and everything below them) as it was before this tool changed it.");
            tip.SetToolTip(restoreAll, "Put back every item this tool changed in this session.");
            var restoreLine = Line(0, restoreSel, restoreAll);
            restoreLine.Margin = new Padding(0, Px(DsStyle.Space1), 0, 0);
            col.Controls.Add(restoreLine);

            Finish(null, "&Apply", Summary);
            OkButton.Enabled = selCount > 0;
        }

        private string Summary()
        {
            if (_selCount == 0) return "Select items to apply or restore";
            return ((int)_value.Value).ToString(CultureInfo.CurrentCulture) + " % on the " + _selCount.ToString("N0", CultureInfo.CurrentCulture) + " selected items";
        }

        public static Choice Ask(int selCount, int remembered, bool canRemember, string modelName = null)
        {
            using (var dlg = new TransparencyDialog(selCount, remembered, canRemember, modelName))
            {
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                if (dlg._mode == Mode.Apply) _lastPercent = (int)dlg._value.Value;
                return new Choice { Mode = dlg._mode, Transparency = (double)dlg._value.Value / 100.0 };
            }
        }

        /// <summary>For the preview harness: the dialog without showing it modally.</summary>
        internal static Form Preview(int selCount, int remembered, bool canRemember)
        {
            return new TransparencyDialog(selCount, remembered, canRemember, "Demo Office Building.nwd");
        }
    }
}

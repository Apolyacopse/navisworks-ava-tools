// Usage: PanelPreview <fixture.tsv[.gz]> <outDir> [--fixed-host] | PanelPreview --transparency-dialog <outDir>
// --fixed-host: after adding the control the host sets Dock = None and pins it at 150 x 150 (what Navisworks did with a
// fixed-size pane in 1.12.1) - the panel must still fill the host once it is shown / resized.
// Hosts PropertiesBrowserControl like the Navisworks dock pane (a grey host panel; the control is added as-is) and
// writes one PNG per state: not scanned, scanned + expanded, filtered, model changed - at narrow / normal / wide sizes.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;
using AvaTools.CategoryParameterExport.Plugin;

internal sealed class FakeHost : IPropertiesBrowserHost
{
    public PropertyBrowserIndex Next;
    public PropertyBrowserIndex Index { get; private set; }
    public string ScanInfo { get { return Index == null ? "" : Index.Items.ToString("N0") + " item(s), " + Index.PropertyCount.ToString("N0") + " propert(ies) - whole model, scanned 14:32 in 38.2 s"; } }
    public bool StaleNow;
    public int SelectionCount() { return 0; }
    public bool Scan(bool selectionOnly) { Index = Next; return true; }
    public string Stale() { return StaleNow ? "Another model is open, or files were appended or removed since the scan." : null; }
    public int Select(IList<int> ids, bool add, out string error) { error = null; return ids.Count; }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        if (args[0] == "--ifc-dialog")
        {
            Directory.CreateDirectory(args[1]);
            foreach (int sel in new[] { 5187, 0 })
            {
                var dlg = IfcExportDialog.Preview(sel, @"C:\Users\user\AppData\Roaming\AVA Tools\CategoryParameterExport\ifc-class-mapping.txt");
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                Shot(dlg, Path.Combine(args[1], "ifc-dialog-" + (sel > 0 ? "selection" : "no-selection") + ".png"), true);
                Console.WriteLine("ifc dialog (" + sel + " selected): " + dlg.Size);
                dlg.Close(); dlg.Dispose();
            }
            return 0;
        }
        if (args[0] == "--dialog-behaviour")
        {
            // Card dialogs without a screenshot: access keys unique and working, arrow keys skip disabled cards, the
            // switches enable what depends on them, and the choices map to the options the commands receive.
            int fails = 0;
            Action<bool, string> check = (ok, what) => { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; };
            Func<object, string, object> get = (o, name) =>
            {
                for (var t = o.GetType(); t != null; t = t.BaseType)
                {
                    var f = t.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    if (f != null) return f.GetValue(o);
                    var p = t.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    if (p != null) return p.GetValue(o, null);
                }
                throw new MissingMemberException(o.GetType().Name, name);
            };
            Func<Form, char, bool> press = (f, ch) => (bool)typeof(Control).GetMethod("ProcessDialogChar", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(f, new object[] { ch });
            Action<Control, Keys> key = (c, k) => typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(c, new object[] { new KeyEventArgs(k) });
            Func<Form, List<string>> mnemonics = f =>
            {
                var list = new List<string>();
                var stack = new Stack<Control>(); stack.Push(f);
                while (stack.Count > 0)
                {
                    var c = stack.Pop();
                    foreach (Control ch in c.Controls) stack.Push(ch);
                    var texts = new List<string>();
                    if (c is SegmentedControl) texts.AddRange((string[])get(c, "_items"));
                    else if (c is OptionCard || c is ButtonBase || c is ToggleSwitch || c is DsSearchBox || (c is Label && ((Label)c).UseMnemonic)) texts.Add(c.Text);
                    foreach (var t in texts)
                    {
                        string x = (t ?? "").Replace("&&", "");
                        int i = x.IndexOf('&');
                        if (i >= 0 && i + 1 < x.Length) list.Add(char.ToLowerInvariant(x[i + 1]) + " (" + DsDraw.StripMnemonic(t) + ")");
                    }
                }
                return list;
            };
            Action<string, Form> unique = (name, f) =>
            {
                var m = mnemonics(f);
                var dup = m.GroupBy(x => x[0]).Where(g => g.Count() > 1).Select(g => string.Join(" / ", g)).ToList();
                check(dup.Count == 0, name + ": " + m.Count + " access keys, all different" + (dup.Count > 0 ? " - clashes: " + string.Join("; ", dup) : ""));
            };

            // ---- Export Category Parameters
            var sd = ScopeDialog.Preview(5187);
            sd.Show(); Pump();
            unique("Export Category Parameters", sd);
            var items = (OptionCardRow)get(sd, "_items"); var layout = (OptionCardRow)get(sd, "_layout"); var pars = (SegmentedControl)get(sd, "_params");
            check(items.SelectedIndex == 0 && layout.SelectedIndex == 0 && pars.SelectedIndex == 1, "defaults: Selection only, a sheet per category, All tabs");
            press(sd, 'w'); check(items.SelectedIndex == 2 && (ItemScope)get(sd, "ItemsChoice") == ItemScope.WholeModel, "Alt+W picks Whole model");
            press(sd, 'b'); check((ItemScope)get(sd, "ItemsChoice") == ItemScope.BelowSelection, "Alt+B picks Selection and below");
            press(sd, 'o'); check((ExportLayout)get(sd, "LayoutChoice") == ExportLayout.SingleSheet, "Alt+O picks All on one sheet");
            press(sd, 'p'); check((ExportLayout)get(sd, "LayoutChoice") == ExportLayout.PerCategory, "Alt+P picks One sheet per category");
            press(sd, 'e'); check((ParameterScope)get(sd, "Choice") == ParameterScope.ElementTabOnly, "Alt+E picks Element tab only");
            press(sd, 'l'); check((ParameterScope)get(sd, "Choice") == ParameterScope.SelectedParameters, "Alt+L picks Pick from a list");
            key(pars, Keys.Left); check((ParameterScope)get(sd, "Choice") == ParameterScope.AllTabs, "Left arrow on the bar: All tabs");
            key(items.Cards[1], Keys.Right); check(items.SelectedIndex == 2, "Right arrow on a card moves the choice");
            var fast = (ToggleSwitch)get(sd, "_fast"); var verify = (ToggleSwitch)get(sd, "_verifyAll");
            verify.Checked = true; fast.Checked = false;
            check(!verify.Enabled && !verify.Checked, "Fast mode off: Verify every value off and unavailable");
            fast.Checked = true; check(verify.Enabled, "Fast mode on: Verify available again");
            string sum = (string)((Control)get(sd, "_summary")).Text;
            check(sum.StartsWith("Whole model") && sum.Contains("a sheet per category") && sum.Contains("all tabs") && sum.Contains("fast"), "summary follows the choices: " + sum);
            sd.Close(); sd.Dispose();
            var sd0 = ScopeDialog.Preview(0); sd0.Show(); Pump();
            var items0 = (OptionCardRow)get(sd0, "_items");
            check(items0.SelectedIndex == 2 && !items0.Cards[0].Enabled && !items0.Cards[1].Enabled, "nothing selected: Whole model, the selection cards unavailable");
            key(items0.Cards[2], Keys.Left); check(items0.SelectedIndex == 2, "arrow keys skip unavailable cards");
            press(sd0, 's'); check(items0.SelectedIndex == 2, "Alt+S does nothing while Selection only is unavailable");
            sd0.Close(); sd0.Dispose();
            var sd1 = ScopeDialog.Preview(10, ExportLayout.SingleSheet); sd1.Show(); Pump();
            check((ExportLayout)get(sd1, "LayoutChoice") == ExportLayout.SingleSheet, "remembered layout preselected");
            sd1.Close(); sd1.Dispose();

            // ---- 'Select All': one selected item, and it is the file
            var sc = ScopeDialog.PreviewContainers(1, 1); sc.Show(); Pump();
            var itc = (OptionCardRow)get(sc, "_items"); var det = (SegmentedControl)get(sc, "_detail"); var hid = (ToggleSwitch)get(sc, "_hidden");
            check(itc.SelectedIndex == 1, "a selected file: 'Selection and below' is preselected");
            check(det.SelectedIndex == 0 && !hid.Checked, "element level Automatic, hidden items included by default");
            press(sc, 'y'); press(sc, 'h'); string ssum = ((Control)get(sc, "_summary")).Text;
            check(det.SelectedIndex == 2 && hid.Checked && ssum.Contains("every part") && ssum.Contains("visible only"), "Alt+Y picks Every part, Alt+H skips hidden items; the summary says so: " + ssum);
            sc.Close(); sc.Dispose();

            // ---- extra sheets, category choice
            {
                var se = ScopeDialog.Preview(5187); se.Show(); Pump();
                Func<string, bool> on = f => ((ToggleSwitch)get(se, f)).Checked;
                check(on("_catalogue") && on("_quality") && !on("_counts") && !on("_position"), "extras: Type catalogue and Data quality on by default, the others off");
                press(se, 't'); press(se, 'q'); press(se, 'n'); press(se, 'd');
                check(!on("_catalogue") && !on("_quality") && on("_counts") && on("_position"), "Alt+T, Q, N, D switch the four extras");
                var cats = (SegmentedControl)get(se, "_categories");
                check(cats.SelectedIndex == 0, "All categories by default");
                press(se, 'c'); check(cats.SelectedIndex == 1 && ((Control)get(se, "_summary")).Text.Contains("picked categories"), "Alt+C picks Pick categories; the summary says so");
                se.Close(); se.Dispose();
                var cp = CategoryPickerDialog.Preview(SampleCategories(), new[] { "Rooms", "Not in this model" }); cp.Show(); Pump();
                unique("Categories", cp);
                var cl = (ListView)get(cp, "_list"); var off = (HashSet<string>)get(cp, "_off"); var ok = (Button)get(cp, "_ok");
                check(cl.Items.Count == 9 && cl.Items.Cast<ListViewItem>().Count(i => !i.Checked) == 1, "Categories: every one listed, the remembered one unticked, new ones ticked");
                ((TextBox)get(cp, "_search")).Text = "e"; Pump(); int shown = cl.Items.Count;
                press(cp, 'u'); check(off.Count == 2 + shown - (cl.Items.Cast<ListViewItem>().Any(i => i.Text == "Rooms") ? 1 : 0), "Alt+U unticks only the " + shown + " shown");
                ((TextBox)get(cp, "_search")).Text = ""; Pump(); press(cp, 'u'); check(!ok.Enabled, "nothing ticked: Export unavailable");
                press(cp, 't'); check(ok.Enabled && off.SetEquals(new[] { "Not in this model" }), "Alt+T ticks all; a category of another model stays remembered");
                cp.Close(); cp.Dispose();
                var rd = ResultDialog.Preview(@"C:\x\y.xlsx", "REVIEW", SampleFacts(), new string[0]); rd.Show(); Pump();
                unique("Result", rd);
                check(((Button)rd.AcceptButton).DialogResult == DialogResult.OK && ((Button)rd.CancelButton).Text == "Close", "Result: Enter opens the workbook, Esc closes");
                rd.Close(); rd.Dispose();
                var rm = SampleModelResult(true); rm.Show(); Pump();
                unique("Result of a model export", rm);
                rm.Close(); rm.Dispose();
            }

            // ---- shared pieces: an (i) keeps Enter (it must not press Export); groups carry their section name
            var tip = new InfoTip("x");
            bool enterIsInput = (bool)typeof(Control).GetMethod("IsInputKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(tip, new object[] { Keys.Enter });
            check(enterIsInput, "an (i) takes Enter itself (opens the explanation, does not export)");
            var sd2 = ScopeDialog.Preview(5); sd2.Show(); Pump();
            check(((OptionCardRow)get(sd2, "_items")).AccessibleName == "What to export" && ((SegmentedControl)get(sd2, "_params")).AccessibleName == "Parameters",
                  "groups named by their section for screen readers (cards: '" + ((OptionCardRow)get(sd2, "_items")).AccessibleName + "', bar: '" + ((SegmentedControl)get(sd2, "_params")).AccessibleName + "')");
            sd2.Close(); sd2.Dispose();

            // ---- Export to IFC
            var ifc = IfcExportDialog.Preview(5187, "mapping.txt"); ifc.Show(); Pump();
            unique("Export to IFC", ifc);
            var heavy = (ToggleSwitch)get(ifc, "_heavy"); var hl = (NumericUpDown)get(ifc, "_heavyLimit"); var hm = (SegmentedControl)get(ifc, "_heavyMode");
            check(!heavy.Checked && !hl.Enabled && !hm.Enabled, "IFC: Reduce off by default, limit and mode unavailable");
            press(ifc, 'r'); heavy.Checked = true; check(hl.Enabled && hm.Enabled, "IFC: Reduce on makes limit and mode available");
            press(ifc, 'b'); check(hm.SelectedIndex == 1, "IFC: Alt+B picks Bounding box only");
            check(((SegmentedControl)get(ifc, "_props")).SelectedText == "All tabs", "IFC: All tabs by default (as before)");
            press(ifc, 'n'); check(((SegmentedControl)get(ifc, "_props")).SelectedIndex == 2, "IFC: Alt+N picks no properties");
            press(ifc, 'w'); check(((OptionCardRow)get(ifc, "_items")).SelectedIndex == 1, "IFC: Alt+W picks Whole model");
            var schema = (SegmentedControl)get(ifc, "_schema"); var epsg = (NumericUpDown)get(ifc, "_epsg");
            check(schema.SelectedIndex == 0 && epsg.Value == 0, "IFC: IFC4 and no map coordinate system by default");
            press(ifc, '3'); epsg.Value = 32637; string isum = ((Control)get(ifc, "_summary")).Text;
            check(schema.SelectedIndex == 1 && isum.Contains("IFC4.3 EPSG:32637"), "IFC: Alt+3 picks IFC4.3; the summary shows it and the EPSG code: " + isum);
            ifc.Close(); ifc.Dispose();

            // ---- Export to DWG / DXF
            var conv = new List<DwgConverterInfo> { new DwgConverterInfo { Kind = DwgConverterKind.AutoCad, Exe = "accoreconsole.exe", Label = "AutoCAD 2026 (accoreconsole)" } };
            var dxf = DxfExportDialog.Preview(5187, conv); dxf.Show(); Pump();
            unique("Export to DWG / DXF", dxf);
            var fmt = (OptionCardRow)get(dxf, "_format"); var cv = (ComboBox)get(dxf, "_converter"); var ver = (ComboBox)get(dxf, "_version");
            check(fmt.SelectedIndex == 0 && cv.Enabled && ver.Enabled, "DXF: DWG first when a converter exists; converter and version available");
            press(dxf, 'f'); check(fmt.SelectedIndex == 1 && !cv.Enabled && !ver.Enabled, "DXF: Alt+F picks DXF only; converter and version unavailable");
            var obj = (SegmentedControl)get(dxf, "_objects"); var blk = (ToggleSwitch)get(dxf, "_blocks");
            check(obj.SelectedIndex == 0 && obj.Enabled && blk.Checked, "DXF: meshes and blocks by default");
            press(dxf, 'd'); ver.SelectedIndex = 3; check(obj.SelectedIndex == 1 && !obj.Enabled, "DXF: DWG 2007 has polyface only");
            ver.SelectedIndex = 0; check(obj.SelectedIndex == 0 && obj.Enabled, "DXF: DWG 2018 gives the choice back");
            ver.SelectedIndex = 4; press(dxf, 'f'); check(obj.SelectedIndex == 0 && obj.Enabled, "DXF: DXF only is not bound to the DWG version");
            key(obj, Keys.Right); check(obj.SelectedIndex == 1 && ((Control)get(dxf, "_summary")).Text.Contains("polyface"), "DXF: Right arrow picks Polyface; the summary says so");
            var reg = (ToggleSwitch)get(dxf, "_register"); var rp = (SegmentedControl)get(dxf, "_props");
            reg.Checked = false; check(!rp.Enabled, "DXF: register off makes its properties unavailable");
            dxf.Close(); dxf.Dispose();
            var dxf0 = DxfExportDialog.Preview(0, new List<DwgConverterInfo>()); dxf0.Show(); Pump();
            var fmt0 = (OptionCardRow)get(dxf0, "_format");
            check(fmt0.SelectedIndex == 1 && !fmt0.Cards[0].Enabled && !((ComboBox)get(dxf0, "_converter")).Enabled, "DXF without a converter: DXF only, DWG unavailable");
            check(((OptionCardRow)get(dxf0, "_items")).SelectedIndex == 1, "DXF with nothing selected: Whole model");
            dxf0.Close(); dxf0.Dispose();

            // ---- the header line with a long model file name (1.18.0: "... Nothing selected - t..." on Windows at 150 %)
            {
                string longName = "DEMO-01-02-00-HV-MOD-0001_A_Office Building_HVAC 3D Ductwork model (2).nwd";
                var hdr = new DialogHeader(DsIcon.Spreadsheet, "Every parameter of every element, to one Excel workbook", longName + DsDraw.Dot + "Nothing selected", null);
                var fit = (string)typeof(DialogHeader).GetMethod("Fit", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(hdr, new object[] { longName + DsDraw.Dot + "Nothing selected", 300 });
                int w = TextRenderer.MeasureText(fit, hdr.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                check(fit.StartsWith("DEMO-") && fit.Contains("\u2026") && fit.EndsWith(".nwd" + DsDraw.Dot + "Nothing selected") && w <= 300,
                      "header: a long file name is shortened in the middle, the selection part kept, fits 300 px (" + w + " px): " + fit.Replace(DsDraw.Dot, " | "));
                hdr.Dispose();
            }

            // ---- Export Selection Tree
            var tr = TreeExportDialog.Preview(5187); tr.Show(); Pump();
            unique("Export Selection Tree", tr);
            var tview = (OptionCardRow)get(tr, "_view"); var titems = (OptionCardRow)get(tr, "_items"); var tlevel = (SegmentedControl)get(tr, "_compactLevel");
            check(tview.SelectedIndex == 0 && titems.SelectedIndex == 1 && tlevel.SelectedIndex == 2 && !tlevel.Enabled,
                  "Tree: defaults Standard, Whole model (as before), level Objects unavailable");
            press(tr, 'c'); check((SelectionTreeView)get(tr, "ViewChoice") == SelectionTreeView.Compact && tlevel.Enabled, "Tree: Alt+C picks Compact; level available");
            press(tr, 'l'); check(tlevel.SelectedIndex == 1, "Tree: Alt+L picks level Layers");
            press(tr, 'p'); check((SelectionTreeView)get(tr, "ViewChoice") == SelectionTreeView.Properties && !tlevel.Enabled, "Tree: Alt+P picks Properties; level unavailable");
            press(tr, 'b'); check(titems.SelectedIndex == 0, "Tree: Alt+B picks Selection and below");
            tr.Close(); tr.Dispose();
            var tr0 = TreeExportDialog.Preview(0); tr0.Show(); Pump();
            check(((OptionCardRow)get(tr0, "_items")).SelectedIndex == 1 && !((OptionCardRow)get(tr0, "_items")).Cards[0].Enabled, "Tree, nothing selected: Whole model, selection unavailable");
            tr0.Close(); tr0.Dispose();

            // ---- Colour by Category
            var cb = ColorByCategoryDialog.Preview(5187, "last search 14:32: 51,941 items, 28 categories"); cb.Show(); Pump();
            unique("Colour by Category", cb);
            var citems = (OptionCardRow)get(cb, "_items"); var cmode = (OptionCardRow)get(cb, "_mode"); var again = (ToggleSwitch)get(cb, "_searchAgain");
            check(citems.SelectedIndex == 1 && cmode.SelectedIndex == 0 && again.Enabled && !again.Checked, "Colour: defaults Whole model, Random, search again off (a search is remembered)");
            press(cb, 's'); check(citems.SelectedIndex == 0 && !again.Enabled, "Colour: Alt+S picks Current selection; search again unavailable");
            press(cb, 'w'); press(cb, 'f'); check(cmode.SelectedIndex == 1 && again.Enabled, "Colour: Alt+F picks Fixed; Whole model makes search again available");
            press(cb, 'g'); check(again.Checked, "Colour: Alt+G switches search again on");
            cb.Close(); cb.Dispose();
            var cb0 = ColorByCategoryDialog.Preview(0, null); cb0.Show(); Pump();
            var again0 = (ToggleSwitch)get(cb0, "_searchAgain");
            check(again0.Checked && !again0.Enabled && !((OptionCardRow)get(cb0, "_items")).Cards[0].Enabled, "Colour, first run, nothing selected: whole-model search on and fixed, selection unavailable");
            cb0.Close(); cb0.Dispose();

            // ---- Transparency
            var tp = TransparencyDialog.Preview(5187, 24256, true); tp.Show(); Pump();
            unique("Transparency", tp);
            var slider = (DsSlider)get(tp, "_slider"); var value = (NumericUpDown)get(tp, "_value"); var presets = (SegmentedControl)get(tp, "_presets");
            check(slider.Value == 50 && value.Value == 50 && presets.SelectedIndex == 2, "Transparency: 50 % (the value used last), preset 50 % lit");
            presets.SelectedIndex = 4; check(value.Value == 90 && slider.Value == 90, "Transparency: preset 90 % sets the value and the slider");
            value.Value = 37; check(slider.Value == 37 && presets.SelectedIndex == -1, "Transparency: 37 % typed - slider follows, no preset lit");
            key(slider, Keys.Right); check(value.Value == 42, "Transparency: Right arrow on the slider adds 5 (as the old track bar)");
            key(slider, Keys.End); check(value.Value == 100, "Transparency: End sets 100 %");
            check(((Button)get(tp, "OkButton")).Enabled, "Transparency: Apply available with a selection");
            tp.Close(); tp.Dispose();
            var tp0 = TransparencyDialog.Preview(0, 0, true); tp0.Show(); Pump();
            check(!((Button)get(tp0, "OkButton")).Enabled, "Transparency, nothing selected: Apply unavailable");
            var rs = Find<Button>(tp0).Where(b => b.Text == "&Restore selected" || b.Text == "Restore a&ll").ToList();
            check(rs.Count == 2 && rs.All(b => !b.Enabled), "Transparency, nothing selected or remembered: both restore buttons unavailable");
            tp0.Close(); tp0.Dispose();

            // ---- the parameter picker
            var found = SampleParameters();
            var pk = ParameterPickerDialog.Preview(found, 5187, new HashSet<ParameterKey>(), null); pk.Show(); Pump();
            unique("Parameter picker", pk);
            var plist = (ListView)get(pk, "_list"); var pok = (Button)get(pk, "_ok"); var psearch = (TextBox)get(pk, "_search");
            check(plist.Items.Count == found.Count && !pok.Enabled, "Picker: every parameter listed, nothing ticked, Export unavailable");
            press(pk, 'e'); check(pok.Enabled && plist.Items.Cast<ListViewItem>().Count(i => i.Checked) == found.Count(f => f.Key.Tab == "Element"), "Picker: Alt+E ticks the Element tab");
            psearch.Text = "level"; Pump();
            check(plist.Items.Count == found.Count(f => f.Key.Tab.IndexOf("level", StringComparison.OrdinalIgnoreCase) >= 0 || f.Key.Name.IndexOf("level", StringComparison.OrdinalIgnoreCase) >= 0),
                  "Picker: the search keeps the matching parameters (" + plist.Items.Count + ")");
            press(pk, 'c'); check(!pok.Enabled, "Picker: Alt+C clears every tick");
            pk.Close(); pk.Dispose();

            // ---- the panel: a host larger than the window that shows it (the right edge cut off in Navisworks 2027)
            {
                var host = new FakeHost { Next = null };
                var form = new Form { ClientSize = new Size(300, 600), StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                var clip = new Panel { Bounds = new Rectangle(0, 0, 300, 600) };
                var pane = new Panel { Bounds = new Rectangle(0, 0, 320, 600), BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0) };   // 20 px wider than shown
                form.Controls.Add(clip); clip.Controls.Add(pane);
                var ctrl = new PropertiesBrowserControl(host); ctrl.CreateControl(); pane.Controls.Add(ctrl);
                form.Show(); Pump();
                check(ctrl.Right <= clip.ClientSize.Width && ctrl.Width >= clip.ClientSize.Width - 1,
                      "Panel in a host cut off on the right: fits the part that shows (control " + ctrl.Bounds + ", visible width " + clip.ClientSize.Width + ")");
                pane.Bounds = new Rectangle(0, 0, 280, 600); Pump();
                check(ctrl.Bounds == pane.DisplayRectangle, "Panel in a host that shows whole: fills it (control " + ctrl.Bounds + ", host " + pane.DisplayRectangle + ")");
                form.Close(); form.Dispose();
            }

            Console.WriteLine(fails == 0 ? "RESULT PASS" : "RESULT FAIL (" + fails + ")");
            return fails == 0 ? 0 : 1;
        }
        if (args[0] == "--scope-dialog")
        {
            // Export Category Parameters start dialog: items selected / nothing selected.
            Directory.CreateDirectory(args[1]);
            // The layout choice is remembered: the selection case also shown with 'one sheet' remembered.
            foreach (var c in new[] { Tuple.Create(5187, ExportLayout.PerCategory, ""), Tuple.Create(0, ExportLayout.PerCategory, ""),
                                      Tuple.Create(5187, ExportLayout.SingleSheet, "-one-sheet") })
            {
                int sel = c.Item1;
                var dlg = ScopeDialog.Preview(sel, c.Item2);
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                Shot(dlg, Path.Combine(args[1], "scope-dialog-" + (sel > 0 ? "selection" : "no-selection") + c.Item3 + ".png"), true);
                Console.WriteLine("scope dialog (" + sel + " selected, " + c.Item2 + "): " + dlg.Size);
                dlg.Close(); dlg.Dispose();
            }
            {
                // the long model file name of the 1.18.0 screenshot: the header shortens it in the middle
                var dlg = ScopeDialog.Preview(0, "DEMO-01-02-00-HV-MOD-0001_A_Office Building_HVAC 3D Ductwork model (2).nwd");
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                Shot(dlg, Path.Combine(args[1], "scope-dialog-long-name.png"), true);
                dlg.Close(); dlg.Dispose();
            }
            {
                // keyboard focus on the Fast mode switch (the focus outline no other shot shows)
                var dlg = ScopeDialog.Preview(5187);
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                var fast = (Control)typeof(ScopeDialog).GetField("_fast", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(dlg);
                fast.Focus(); fast.Invalidate(); Pump();
                Shot(dlg, Path.Combine(args[1], "scope-dialog-focus-switch.png"), true);
                dlg.Close(); dlg.Dispose();
            }
            return 0;
        }
        if (args[0] == "--dxf-dialog")
        {
            // DWG / DXF dialog: AutoCAD and ODA found / nothing found (DXF only) and nothing selected.
            Directory.CreateDirectory(args[1]);
            var both = new List<DwgConverterInfo>
            {
                new DwgConverterInfo { Kind = DwgConverterKind.AutoCad, Exe = @"C:\Program Files\Autodesk\AutoCAD 2026\accoreconsole.exe", Label = "AutoCAD 2026 (accoreconsole)" },
                new DwgConverterInfo { Kind = DwgConverterKind.Oda, Exe = @"C:\Program Files\ODA\ODAFileConverter 25.12.0\ODAFileConverter.exe", Label = "ODA File Converter (ODAFileConverter 25.12.0)" }
            };
            foreach (var st in new[] { Tuple.Create("converters", 5187, both), Tuple.Create("no-converter-no-selection", 0, new List<DwgConverterInfo>()) })
            {
                var dlg = DxfExportDialog.Preview(st.Item2, st.Item3);
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                Shot(dlg, Path.Combine(args[1], "dxf-dialog-" + st.Item1 + ".png"), true);
                Console.WriteLine("dxf dialog (" + st.Item1 + "): " + dlg.Size);
                dlg.Close(); dlg.Dispose();
            }
            return 0;
        }
        if (args[0] == "--tree-dialog" || args[0] == "--colour-dialog" || args[0] == "--legend" || args[0] == "--picker" || args[0] == "--categories" || args[0] == "--result")
        {
            // The other card windows: Export Selection Tree, Colour by Category (+ legend), the parameter picker.
            Directory.CreateDirectory(args[1]);
            var shots = new List<Tuple<string, Func<Form>>>();
            if (args[0] == "--tree-dialog")
            {
                shots.Add(Tuple.Create("tree-dialog-selection", (Func<Form>)(() => TreeExportDialog.Preview(5187))));
                shots.Add(Tuple.Create("tree-dialog-no-selection", (Func<Form>)(() => TreeExportDialog.Preview(0))));
            }
            else if (args[0] == "--colour-dialog")
            {
                shots.Add(Tuple.Create("colour-dialog-remembered", (Func<Form>)(() => ColorByCategoryDialog.Preview(5187, "last search 14:32: 51,941 items, 28 categories"))));
                shots.Add(Tuple.Create("colour-dialog-first-run-no-selection", (Func<Form>)(() => ColorByCategoryDialog.Preview(0, null))));
            }
            else if (args[0] == "--categories")
                shots.Add(Tuple.Create("categories", (Func<Form>)(() => CategoryPickerDialog.Preview(SampleCategories(), new[] { "Rooms", "Generic Models" }))));
            else if (args[0] == "--result")
            {
                shots.Add(Tuple.Create("result-pass", (Func<Form>)(() => ResultDialog.Preview(@"C:\Projects\Demo\Demo-Office-Building-Consolidated-Parameter-Export.xlsx", "PASS", SampleFacts(), new string[0]))));
                shots.Add(Tuple.Create("result-ifc", (Func<Form>)(() => SampleModelResult(false))));
                shots.Add(Tuple.Create("result-dwg-failed", (Func<Form>)(() => SampleModelResult(true))));
                shots.Add(Tuple.Create("result-fail", (Func<Form>)(() => ResultDialog.Preview(@"C:\Projects\Demo\Demo-Office-Building-Consolidated-Parameter-Export.xlsx", "FAIL", SampleFacts(),
                    new[] { "3 elements could not be read. They are named on the Checks sheet." }))));
            }
            else if (args[0] == "--legend")
            {
                shots.Add(Tuple.Create("legend", (Func<Form>)(() => LegendForm.Preview(SampleLegend(), new ColorByCategoryDialog.Choice { FixedColours = true }, 0))));
                shots.Add(Tuple.Create("legend-selection", (Func<Form>)(() => LegendForm.Preview(SampleLegend(), new ColorByCategoryDialog.Choice { SelectionOnly = true }, 37))));
            }
            else
            {
                var found = SampleParameters();
                var ticked = new HashSet<ParameterKey>(found.Where(f => f.Key.Tab == "Element").Select(f => f.Key));
                shots.Add(Tuple.Create("picker", (Func<Form>)(() => ParameterPickerDialog.Preview(found, 5187, ticked, null))));
                shots.Add(Tuple.Create("picker-values", (Func<Form>)(() => ParameterPickerDialog.Preview(found, 5187, ticked, k => k.Name.Length * 7))));
            }
            foreach (var st in shots)
            {
                var dlg = st.Item2();
                dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(0, 0); dlg.TopMost = false;
                dlg.Show(); Pump();
                if (st.Item1 == "picker")
                {
                    var list = Find<ListView>(dlg).First();
                    if (list.Items.Count > 2) { list.Items[2].Selected = true; list.Items[2].Focused = true; }
                    Pump();
                }
                Shot(dlg, Path.Combine(args[1], st.Item1 + ".png"), true);
                Console.WriteLine(st.Item1 + ": " + dlg.Size);
                if (st.Item1 == "picker")
                {
                    var box = Find<TextBox>(dlg).First();
                    box.Text = "level"; Pump();
                    Shot(dlg, Path.Combine(args[1], "picker-searched.png"), true);
                }
                dlg.Close(); dlg.Dispose();
            }
            return 0;
        }
        if (args[0] == "--transparency-dialog")
        {
            // Transparency dialog: nothing remembered / 24,256 remembered / nothing selected.
            Directory.CreateDirectory(args[1]);
            var states = new[] { Tuple.Create("1-first-use", 5187, 0, true), Tuple.Create("2-remembered", 5187, 24256, true),
                                 Tuple.Create("3-nothing-selected", 0, 24256, true), Tuple.Create("4-no-geometry-api", 120, 0, false) };
            foreach (var st in states)
            {
                var dlg = TransparencyDialog.Preview(st.Item2, st.Item3, st.Item4);
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(0, 0);
                dlg.TopMost = false;
                dlg.Show();
                Pump();
                Shot(dlg, Path.Combine(args[1], "transparency-" + st.Item1 + ".png"), true);
                Console.WriteLine(st.Item1 + ": dialog " + dlg.Size);
                dlg.Close();
                dlg.Dispose();
            }
            return 0;
        }
        var index = Load(args[0]);
        string outDir = args[1];
        Directory.CreateDirectory(outDir);
        bool fixedHost = Array.IndexOf(args, "--fixed-host") >= 0;
        var sizes = new[] { new Size(240, 560), new Size(320, 640), new Size(420, 640) };
        foreach (var size in sizes)
        {
            var host = new FakeHost { Next = index };
            var form = new Form { ClientSize = size, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Text = "AVA Properties Browser" };
            var pane = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0) };   // Navisworks pane background
            form.Controls.Add(pane);
            var ctrl = new PropertiesBrowserControl(host);
            ctrl.CreateControl();
            pane.Controls.Add(ctrl);
            if (fixedHost) { ctrl.Dock = DockStyle.None; ctrl.Size = new Size(150, 150); }
            form.Show();
            Pump();
            if (fixedHost)
            {
                ctrl.Dock = DockStyle.None; ctrl.Bounds = new Rectangle(0, 0, 150, 150);    // host pins it again after showing
                Pump();
                Console.WriteLine(size.Width + "x" + size.Height + " shown: control " + ctrl.Bounds + " in host " + pane.ClientSize);
                form.ClientSize = new Size(size.Width + 40, size.Height + 40);    // user drags the pane wider, then back
                Pump();
                Console.WriteLine("  resized wider: control " + ctrl.Bounds + " in host " + pane.ClientSize);
                form.ClientSize = size;
                Pump();
            }
            string tag = size.Width + "x" + size.Height;
            Shot(form, Path.Combine(outDir, tag + "-1-not-scanned.png"));

            Click(ctrl, "&Scan");
            Pump();
            var tree = Find<TreeView>(ctrl).First();
            if (tree.Nodes.Count > 0)
            {
                var el = tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text.StartsWith("Element")) ?? tree.Nodes[0];
                el.Expand();
                var cat = el.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text.StartsWith("Category")) ?? el.Nodes[0];
                cat.Expand();
                tree.SelectedNode = cat.Nodes.Count > 0 ? cat.Nodes[0] : cat;
                Click(ctrl, "Se&lect");
            }
            Pump();
            Shot(form, Path.Combine(outDir, tag + "-2-scanned.png"));

            var filter = Find<TextBox>(ctrl).First();
            filter.Text = "cable tray";
            filter.Focus();
            SendKeysEnter(filter);
            Pump();
            Shot(form, Path.Combine(outDir, tag + "-3-filtered.png"));

            host.StaleNow = true;
            tree.SelectedNode = tree.Nodes.Count > 0 ? tree.Nodes[0] : null;
            Click(ctrl, "Se&lect");
            Pump();
            Shot(form, Path.Combine(outDir, tag + "-4-model-changed.png"));
            Console.WriteLine(tag + ": control " + ctrl.Bounds + " in host " + pane.ClientSize + "; tree " + tree.Bounds);
            form.Close();
            form.Dispose();
        }
        return 0;
    }

    private static List<KeyValuePair<string, int>> SampleCategories()
    {
        return new[] { "Pipes", "Ducts", "Generic Models", "Rooms", "Cable Trays", "Conduits", "Lighting Fixtures", "Electrical Equipment", "(no category)" }
            .Select((c, i) => new KeyValuePair<string, int>(c, 12000 / (i + 1))).ToList();
    }

    private static Form SampleModelResult(bool dwg)
    {
        var f = new List<KeyValuePair<string, string>>();
        Action<string, string> add = (k, v) => f.Add(new KeyValuePair<string, string>(k, v));
        add("Elements", "51,941 with 832,840 triangles; 280 shapes stored, 51,661 placed again");
        add("Classes", "CableCarrierFitting 22,010, CableCarrierSegment 9,004, ...");
        add("File", "IFC4, 96.7 MB");
        add("Saved in", @"C:\Projects\Demo");
        var kind = new ResultDialog.Kind { Title = dwg ? "Export to DWG / DXF" : "Export to IFC", Icon = dwg ? DsIcon.Dwg : DsIcon.Cube, OpenText = dwg ? "Open &drawing" : "Open &file", LogPath = @"C:\x.log.txt",
            CheckInfo = "x", Headline = dwg ? "DXF complete, DWG not written" : "Export complete",
            Meaning = dwg ? "The DWG conversion failed: AutoCAD ended with an error." : "All 51,941 elements checked lie inside their Navisworks bounding box." };
        return ResultDialog.Preview(kind, dwg ? @"C:\Projects\Demo\Demo-Office-Building-Model.dxf" : @"C:\Projects\Demo\Demo-Office-Building-Model.ifc", dwg ? "FAIL" : "PASS", f,
            new[] { "1,204 heavy elements reduced: 41,220,114 to 9,872,016 triangles.", "Left out by the mapping (Skip): Rooms 41, Center line 3." });
    }

    private static List<KeyValuePair<string, string>> SampleFacts()
    {
        return new[]
        {
            Tuple.Create("Elements", "80,474 written, 87,835 found in the whole model"),
            Tuple.Create("Never exported", "Center line 4,259, Center Line 3,102 (centre lines of pipes, ducts, fittings or conduits exported anyway)"),
            Tuple.Create("Parameters", "650 columns, all tabs"), Tuple.Create("Layout", "all on one sheet, 45 categories"), Tuple.Create("BOQ", "996 lines"),
            Tuple.Create("Type catalogue", "245 pictures of 267 types"), Tuple.Create("Data quality", "12 findings about the model"),
            Tuple.Create("Unit check", "3,004 values compared, 0 different"), Tuple.Create("Mode", "fast mode, 1,204,551 values read directly"),
            Tuple.Create("Time", "1:42"), Tuple.Create("Saved in", @"C:\Projects\Demo")
        }.Select(t => new KeyValuePair<string, string>(t.Item1, t.Item2)).ToList();
    }

    private static List<LegendRow> SampleLegend()
    {
        var names = new[] { "Cable Trays", "Cable Tray Fittings", "Conduits", "Conduit Fittings", "Electrical Equipment", "Electrical Fixtures",
                            "Lighting Fixtures", "Lighting Devices", "Communication Devices", "Fire Alarm Devices", "Data Devices", "Generic Models" };
        var rows = new List<LegendRow>();
        for (int i = 0; i < names.Length; i++)
        {
            var c = Color.FromArgb(0xFF, (i * 97 + 40) % 256, (i * 57 + 120) % 256, (i * 151 + 60) % 256);
            rows.Add(new LegendRow { Category = names[i], Items = 3000 / (i + 1), Color = new PaletteColor { R = c.R, G = c.G, B = c.B } });
        }
        return rows;
    }

    private static List<FoundParameter> SampleParameters()
    {
        var list = new List<FoundParameter>();
        var tabs = new[]
        {
            Tuple.Create("Element", new[] { "Category", "Family", "Type", "Level", "Length", "Area", "Volume", "Comments", "Mark" }),
            Tuple.Create("Item", new[] { "Name", "Type", "Source File", "Layer", "GUID" }),
            Tuple.Create("Revit Type", new[] { "Family Name", "Type Name", "Assembly Code", "Description" }),
            Tuple.Create("Reference Level", new[] { "Name", "Elevation" })
        };
        int seen = 0;
        foreach (var t in tabs)
            foreach (var n in t.Item2)
                list.Add(new FoundParameter { Key = new ParameterKey(t.Item1, n), Elements = 5187 - seen * 211, FirstSeen = seen++ });
        return list;
    }

    private static void SendKeysEnter(TextBox box)
    {
        var m = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        m.Invoke(box, new object[] { new KeyEventArgs(Keys.Enter) });
    }

    private static void Click(Control root, string text)
    {
        var b = Find<Button>(root).FirstOrDefault(x => x.Text == text);
        if (b != null && b.Enabled) b.PerformClick();
    }

    private static IEnumerable<T> Find<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T) yield return (T)c;
            foreach (var d in Find<T>(c)) yield return d;
        }
    }

    private static void Pump()
    {
        for (int i = 0; i < 30; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
    }

    private static void Shot(Form form, string path, bool client = true)
    {
        using (var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                Point p = form.PointToScreen(Point.Empty);
                g.CopyFromScreen(p, Point.Empty, form.ClientSize);
            }
            bmp.Save(path, ImageFormat.Png);
        }
    }

    private static PropertyBrowserIndex Load(string path)
    {
        var index = new PropertyBrowserIndex();
        string tab = null;
        bool open = false;
        using (var fs = File.OpenRead(path))
        using (Stream s = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? (Stream)new GZipStream(fs, CompressionMode.Decompress) : fs)
        using (var r = new StreamReader(s, Encoding.UTF8))
        {
            string line;
            while ((line = r.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                var f = line.Split('\t');
                switch (f[0])
                {
                    case "E": if (open) index.EndItem(); index.BeginItem(); open = true; break;
                    case "S": tab = f[1]; break;
                    case "P": index.Add(tab, f[1], f[2]); break;
                }
            }
        }
        if (open) index.EndItem();
        return index;
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'Export Category Parameters' (AVA Tools ribbon tab, see <see cref="AvaToolsRibbon"/>): exports every property
    /// of the current selection to the consolidated workbook (one sheet per category + BOQ + Checks + Method).
    /// </summary>
    public class ExportCommand
    {
        public int Execute(params string[] parameters)
        {
            string logPath = null;
            try
            {
                Document doc = NwApp.ActiveDocument;
                if (doc == null || doc.IsClear)
                {
                    Warn("Open a model first.");
                    return 0;
                }
                ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
                int selCount = sel == null ? 0 : sel.Count;

                string fileName = SafeFileName(doc);
                string projectName = string.IsNullOrEmpty(fileName) ? "Model" : Path.GetFileNameWithoutExtension(fileName);
                // "Select All" selects the file node, not the elements: such a selection is opened, never exported as one row
                int containers = ElementCollector.CountContainers(sel);
                RunOptions opts = ScopeDialog.Ask(selCount, containers, string.IsNullOrEmpty(fileName) ? null : Path.GetFileName(fileName));          // nothing selected: the dialog offers the whole model only
                if (opts == null) return 0;

                // ---- the items: exactly the selection, or the elements found below it / in the whole model
                List<ModelItem> items;
                string itemsNote = null;
                string opened = null;
                if (opts.Items == ItemScope.Selection && containers > 0)
                {
                    opts.Items = ItemScope.BelowSelection;
                    opened = "The selection held " + containers.ToString("N0") + (containers == 1 ? " file, layer or group" : " files, layers or groups") + ", not elements. It was opened and the elements inside were exported.";
                }
                if (opts.Items == ItemScope.Selection)
                {
                    items = new List<ModelItem>(selCount);
                    foreach (ModelItem m in sel) if (!opts.SkipHidden || !ObjectRules.IsHidden(m)) items.Add(m);
                    if (items.Count == 0) { Warn("Every selected item is hidden. Switch off 'Skip hidden items' to export them."); return 0; }
                    if (items.Count < selCount) itemsNote = (selCount - items.Count).ToString("N0") + " hidden item(s) of the selection left out.";
                }
                else
                {
                    ElementCollector.Result found;
                    Progress walk = NwApp.BeginProgress("Export Category Parameters", "Finding the elements");
                    try
                    {
                        found = ElementCollector.Collect(doc, opts.Items == ItemScope.WholeModel ? null : sel,
                                                         (t, f) => walk.Update(Math.Max(0.0, Math.Min(1.0, f))), () => walk.IsCanceled, opts.Detail, opts.SkipHidden);
                    }
                    finally
                    {
                        NwApp.EndProgress();
                    }
                    items = found.Items;
                    itemsNote = (opened == null ? "" : opened + " ") + found.Note();
                    if (items.Count == 0)
                    {
                        Warn("No elements were found " + (opts.Items == ItemScope.WholeModel ? "in the model." : "at or below the selected items.") + "\n\n" + itemsNote);
                        return 0;
                    }
                }

                // ---- the categories: listed before anything is read, so an unticked one costs nothing
                string categoryNote = null;
                if (opts.PickCategories && !PickCategories(ref items, out categoryNote)) return 0;

                List<ParameterKey> chosen = null;
                if (opts.Scope == ParameterScope.SelectedParameters)
                {
                    // Scan the items for every parameter the Properties panel shows (names only).
                    List<FoundParameter> foundParams;
                    Progress scan = NwApp.BeginProgress("Export Category Parameters", "Listing the parameters of " + items.Count + " item(s)");
                    try
                    {
                        foundParams = NavisworksElementReader.ScanParameters(items, f => scan.Update(Math.Max(0.0, Math.Min(1.0, f))), () => scan.IsCanceled);
                    }
                    finally
                    {
                        NwApp.EndProgress();
                    }
                    if (foundParams.Count == 0)
                    {
                        Warn("No parameters were found on the " + (opts.Items == ItemScope.Selection ? "selected items." : "elements found."));
                        return 0;
                    }
                    chosen = ParameterPickerDialog.Ask(foundParams, items.Count);
                    if (chosen == null) return 0;
                    opts.SelectedParameters = new HashSet<ParameterKey>(chosen);
                }
                string target = AskTarget(projectName, opts.Scope, opts.Layout);
                if (target == null) return 0;
                logPath = Path.ChangeExtension(target, ".log.txt");

                var watch = Stopwatch.StartNew();
                ExportInput input;
                ExportResult result;
                List<string> pictureLog = null;
                Progress progress = NwApp.BeginProgress("Export Category Parameters", "Reading " + items.Count + " item(s)");
                // Fast mode: ask the .NET garbage collector to avoid long blocking collections
                // while millions of short-lived objects are created; restored afterwards.
                System.Runtime.GCLatencyMode oldGc = System.Runtime.GCSettings.LatencyMode;
                if (opts.FastMode)
                {
                    try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
                }
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    // Reading the model is most of an export (fast mode, 60,370 elements: 44 s of 50 s), so it gets 80 % of the bar
                    // (1.15: 5 %, which looked like a hang); building and saving the workbook the rest.
                    // The pictures and boxes take their share from the reading part.
                    bool boxes = opts.Position || opts.DataQuality;
                    double readEnd = opts.Catalogue ? 0.55 : boxes ? 0.75 : 0.8, boxEnd = boxes ? readEnd + 0.05 : readEnd;
                    Action<string, double> readReport = (msg, frac) => progress.Update(readEnd * Math.Max(0.0, Math.Min(1.0, frac)));
                    Action<string, double> boxReport = (msg, frac) => progress.Update(readEnd + (boxEnd - readEnd) * Math.Max(0.0, Math.Min(1.0, frac)));
                    Action<string, double> pictureReport = (msg, frac) => progress.Update(boxEnd + (0.8 - boxEnd) * Math.Max(0.0, Math.Min(1.0, frac)));
                    Action<string, double> buildReport = (msg, frac) => progress.Update(0.8 + 0.2 * Math.Max(0.0, Math.Min(1.0, frac)));

                    input = NavisworksElementReader.Read(doc, items, opts, readReport, canceled);
                    input.Items = opts.Items;
                    input.Detail = opts.Detail;
                    input.Layout = opts.Layout;
                    input.SelectedItems = opts.Items == ItemScope.WholeModel ? 0 : selCount;
                    input.ItemsNote = itemsNote;
                    input.ProjectName = projectName;
                    input.SourceFile = string.IsNullOrEmpty(fileName) ? "Not stated (unsaved document)" : Path.GetFileName(fileName);
                    input.PluginVersion = Version();
                    input.SelectedParameters = chosen;
                    input.CategoryNote = categoryNote;
                    input.ValueCounts = opts.ValueCounts;
                    input.DataQuality = opts.DataQuality;
                    if (boxes)
                    {
                        var bw = Stopwatch.StartNew();
                        int withBox = TypePictures.ReadBoxes(doc, input, items, boxReport, canceled);
                        input.Position = opts.Position;
                        if (opts.Position) foreach (var e in input.Elements) ElementPosition.Add(e);
                        input.Timings.Add(new KeyValuePair<string, double>("Read the box of " + withBox + " element(s)", bw.Elapsed.TotalSeconds));
                    }
                    if (opts.Catalogue)
                    {
                        input.Catalogue = TypeCatalogue.Group(input, new ExportOptions());
                        var pictures = new TypePictures(doc);
                        pictures.Take(input.Catalogue, items, pictureReport, canceled);
                        input.PictureNote = pictures.Note;
                        input.Timings.Add(new KeyValuePair<string, double>("Type Catalogue pictures", pictures.Seconds));
                        pictureLog = pictures.Log;
                    }

                    var builder = new WorkbookBuilder(new ExportOptions(), buildReport, canceled);
                    result = builder.Build(input, target);
                }
                finally
                {
                    NwApp.EndProgress();
                    if (opts.FastMode)
                    {
                        try { System.Runtime.GCSettings.LatencyMode = oldGc; } catch { }
                    }
                }
                watch.Stop();

                WriteLog(logPath, input, result, watch.Elapsed, null, pictureLog);
                AppendHistory(input, result, watch.Elapsed);

                if (ShowResult(input, result, opened, selCount, chosen == null ? 0 : chosen.Count, watch.Elapsed))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(result.Path) { UseShellExecute = true });
                    }
                    catch (Exception openEx)
                    {
                        // The export itself succeeded; only opening it failed (e.g. no program registered for .xlsx).
                        Warn("The workbook was saved, but could not be opened automatically:\n\n" + openEx.Message + "\n\n" + result.Path);
                    }
                }
                return 0;
            }
            catch (ExportCanceledException)
            {
                Warn("Export canceled. No complete workbook was written.");
                return 0;
            }
            catch (Exception ex)
            {
                if (logPath != null) WriteLog(logPath, null, null, TimeSpan.Zero, ex);
                MessageBox.Show("Export failed:\n\n" + ex.GetType().Name + ": " + ex.Message +
                                (logPath != null ? "\n\nDetails: " + logPath : ""),
                    "Export Category Parameters", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return -1;
            }
        }

        /// <summary>The result window; true = open the workbook.</summary>
        private static bool ShowResult(ExportInput input, ExportResult result, string opened, int selCount, int chosen, TimeSpan elapsed)
        {
            var facts = new List<KeyValuePair<string, string>>();
            Action<string, string> f = (k, v) => facts.Add(new KeyValuePair<string, string>(k, v));
            var warn = new List<string>();
            f("Elements", result.RowsWritten.ToString("N0") + " written, " + input.SelectionSize.ToString("N0") +
                          (input.Items == ItemScope.Selection ? " selected" : input.Items == ItemScope.WholeModel ? " found in the whole model" : " found below the " + selCount.ToString("N0") + " selected items"));
            if (input.LeftOutCount > 0)
                f("Never exported", string.Join(", ", input.LeftOut.ConvertAll(kv => kv.Key + " " + kv.Value.ToString("N0"))) + " (centre lines of pipes, ducts, fittings or conduits exported anyway)");
            if (input.CategoryNote != null) f("Categories", input.CategoryNote.Substring(0, input.CategoryNote.IndexOf('.')));
            f("Parameters", result.IndexRows.ToString("N0") + " columns, " + (input.Scope == ParameterScope.ElementTabOnly ? "Element tab only"
                            : input.Scope == ParameterScope.SelectedParameters ? chosen + " picked parameters" : "all tabs"));
            f("Layout", input.Layout == ExportLayout.SingleSheet ? "all on one sheet, " + result.Categories + " categories" : result.Categories + " category sheets");
            f("BOQ", result.BoqRows.ToString("N0") + " lines");
            if (input.Catalogue != null) f("Type catalogue", result.Pictures.ToString("N0") + " pictures of " + result.Types.ToString("N0") + " types");
            if (input.ValueCounts) f("Value counts", result.ValueCountRows.ToString("N0") + " values");
            if (input.DataQuality) f("Data quality", result.QualityFindings.ToString("N0") + (result.QualityFindings == 1 ? " finding" : " findings") + " about the model");
            f("Unit check", result.UnitChecksCompared.ToString("N0") + " values compared, " + result.UnitCheckMismatches.ToString("N0") + " different");
            long fast = 0, mis = 0;
            foreach (var fs in input.FormatStats) { fast += fs.FastPath; mis += fs.FastMismatches; }
            f("Mode", input.FastMode ? "fast mode" + (input.VerifyAll ? ", every value verified" : "") + ", " + fast.ToString("N0") + " values read directly" : "fast mode off");
            f("Time", Elapsed(elapsed));
            f("Saved in", Path.GetDirectoryName(result.Path));
            if (opened != null) warn.Add(opened);
            if (input.OtherSources > 0)
                warn.Add(input.OtherSources.ToString("N0") + " elements do not come from Revit. Their category is the IFC class, layer or kind of object; the 'AVA Source' columns show file, path and type.");
            if (mis > 0) warn.Add(mis.ToString("N0") + " values read in fast mode differed from Navisworks. Export again with Fast mode off.");
            if (input.FailedReads.Count > 0) warn.Add(input.FailedReads.Count.ToString("N0") + " elements could not be read. They are named on the Checks sheet.");
            if (result.ColumnsCut > 0) warn.Add(result.ColumnsCut.ToString("N0") + " columns left out at Excel's limit of 16,384 columns. They are named on the Checks sheet.");
            if (result.SavedUnderNewName != null) warn.Add(result.SavedUnderNewName + ". Saved as " + Path.GetFileName(result.Path) + ".");
            return ResultDialog.Show(result.Path, result.Overall, facts, warn);
        }

        /// <summary>Lists the categories of the items, asks, and keeps the items of the ticked ones. False = canceled.</summary>
        private static bool PickCategories(ref List<ModelItem> items, out string note)
        {
            note = null;
            var of = new string[items.Count];
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            Progress p = NwApp.BeginProgress("Export Category Parameters", "Listing the categories of " + items.Count + " item(s)");
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((i & 255) == 0)
                    {
                        if (p.IsCanceled) throw new ExportCanceledException();
                        p.Update((double)i / items.Count);
                    }
                    string c = SourceReader.CategoryOf(items[i]);
                    if (c.Length == 0) c = new ExportOptions().UnclassifiedCategory;
                    of[i] = c;
                    int n;
                    counts.TryGetValue(c, out n);
                    counts[c] = n + 1;
                }
            }
            finally
            {
                NwApp.EndProgress();
            }
            HashSet<string> keep = CategoryPickerDialog.Ask(new List<KeyValuePair<string, int>>(counts));
            if (keep == null) return false;
            var kept = new List<ModelItem>();
            for (int i = 0; i < items.Count; i++) if (keep.Contains(of[i])) kept.Add(items[i]);
            var left = new List<string>();
            foreach (var kv in counts) if (!keep.Contains(kv.Key)) left.Add(kv.Key + " (" + kv.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + ")");
            left.Sort(NaturalComparer.Instance);
            if (left.Count > 0)
                note = keep.Count + " of " + counts.Count + " picked by the user. Not read and not in any count of this workbook: " + string.Join("; ", left);
            items = kept;
            return true;
        }

        /// <summary>One line per export in %APPDATA%\AVA Tools\CategoryParameterExport\export-history.csv.</summary>
        private static void AppendHistory(ExportInput input, ExportResult r, TimeSpan elapsed)
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA Tools", "CategoryParameterExport", "export-history.csv");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Func<object, string> q = v => "\"" + Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture).Replace("\"", "\"\"") + "\"";
                bool first = !File.Exists(path);
                using (var w = new StreamWriter(path, true, new UTF8Encoding(first)))
                {
                    if (first) w.WriteLine("Date,Version,Source file,Items,Layout,Parameters,Elements,Categories,Types,Pictures,Checks,Seconds,Workbook");
                    w.WriteLine(string.Join(",", q(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), q(input.PluginVersion), q(input.SourceFile), q(input.Items), q(input.Layout), q(input.Scope),
                                            q(r.RowsWritten), q(r.Categories), q(r.Types), q(r.Pictures), q(r.Overall), q((int)elapsed.TotalSeconds), q(r.Path)));
                }
            }
            catch
            {
                // the history is a convenience only
            }
        }

        private static string AskTarget(string projectName, ParameterScope scope, ExportLayout layout)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Save category parameter export";
                dlg.Filter = "Excel workbook (*.xlsx)|*.xlsx";
                dlg.FileName = projectName + (scope == ParameterScope.ElementTabOnly
                    ? "-Element-Parameter-Export.xlsx"
                    : scope == ParameterScope.SelectedParameters
                        ? "-Selected-Parameter-Export.xlsx"
                        : "-Consolidated-Parameter-Export.xlsx");
                if (layout == ExportLayout.SingleSheet) dlg.FileName = dlg.FileName.Replace("-Export.xlsx", "-Export-One-Sheet.xlsx");
                dlg.OverwritePrompt = true;
                dlg.AddExtension = true;
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                string path = dlg.FileName;
                if (IsLocked(path))
                {
                    Warn("The file is open in another program (probably Excel). Close it, or choose another name.");
                    return null;
                }
                return path;
            }
        }

        internal static bool IsLocked(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (IOException)
            {
                return true;
            }
        }

        internal static string SafeFileName(Document doc)
        {
            try
            {
                if (!string.IsNullOrEmpty(doc.FileName)) return doc.FileName;
                if (!string.IsNullOrEmpty(doc.CurrentFileName)) return doc.CurrentFileName;
                if (doc.Models.Count > 0) return doc.Models[0].FileName;
            }
            catch { }
            return null;
        }

        /// <summary>m:ss below one hour, h:mm:ss above (TimeSpan "mm" alone wraps at 60 minutes).</summary>
        internal static string Elapsed(TimeSpan t)
        {
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.ToString(@"mm\:ss") : ((int)t.TotalMinutes) + ":" + t.ToString(@"ss");
        }

        internal static string Version()
        {
            var a = Assembly.GetExecutingAssembly();
            var info = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(a, typeof(AssemblyInformationalVersionAttribute));
            return info != null ? info.InformationalVersion : a.GetName().Version.ToString();
        }

        private static void WriteLog(string path, ExportInput input, ExportResult result, TimeSpan elapsed, Exception ex, List<string> extra = null)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("CategoryParameterExport " + Version() + " - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                if (input != null)
                {
                    sb.AppendLine("Source file: " + input.SourceFile);
                    sb.AppendLine("Items: " + input.Items + "; in scope: " + input.SelectionSize + "; selected: " + input.SelectedItems + "; read: " + (input.Elements.Count + input.LeftOutCount) + "; left out: " + input.LeftOutCount +
                                  "; failed: " + input.FailedReads.Count);
                    if (!string.IsNullOrEmpty(input.ItemsNote)) sb.AppendLine("Element walk: " + input.ItemsNote);
                    sb.AppendLine("Scope: " + input.Scope + "; element level: " + input.Detail + "; not from Revit: " + input.OtherSources + "; layout: " + input.Layout + "; fast mode: " + input.FastMode + "; verify all: " + input.VerifyAll);
                    foreach (var t in input.Timings)
                        sb.AppendLine("Timing: " + t.Key + " = " + t.Value.ToString("0.00") + " s");
                    foreach (var fs in input.FormatStats)
                        sb.AppendLine("Format: " + fs.DataType + " values=" + fs.Values + " formatter=" + fs.PanelFormatter + " fast=" + fs.FastPath +
                                      " verified=" + fs.FastVerified + " mismatches=" + fs.FastMismatches + " other=" + (fs.PrettyPrint + fs.Fallback));
                    foreach (var m in input.FastMismatchSamples) sb.AppendLine("FAST MISMATCH " + m);
                    sb.AppendLine("Display units: " + input.DisplayUnitsNote);
                    foreach (var f in input.FailedReads) sb.AppendLine("FAILED " + f);
                }
                if (result != null)
                {
                    sb.AppendLine("Categories: " + result.Categories + "; rows: " + result.RowsWritten + "; BOQ rows: " + result.BoqRows +
                                  "; parameter columns: " + result.IndexRows + "; columns cut at Excel's limit: " + result.ColumnsCut);
                    sb.AppendLine("Checks: " + result.Overall + "; types: " + result.Types + "; pictures: " + result.Pictures + "; value count rows: " + result.ValueCountRows +
                                  "; quality findings: " + result.QualityFindings);
                    sb.AppendLine("Unit cross-check: compared " + result.UnitChecksCompared + ", mismatches " + result.UnitCheckMismatches);
                    sb.AppendLine("Truncated cells: " + result.TruncatedCells);
                    sb.AppendLine("Workbook: " + result.Path + (result.SavedUnderNewName != null ? " (" + result.SavedUnderNewName + ")" : ""));
                    sb.AppendLine("Elapsed: " + elapsed);
                }
                if (extra != null) foreach (var l in extra) sb.AppendLine("Type Catalogue: " + l);
                if (ex != null) sb.AppendLine("ERROR " + ex);
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }

        internal static void Warn(string text)
        {
            MessageBox.Show(text, "Export Category Parameters", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}

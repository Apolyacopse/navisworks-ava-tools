using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;
using WinForms = System.Windows.Forms;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'Export to IFC' (AVA Tools > Exchange): dialog, target file, progress and log around <see cref="IfcElementWalker"/>
    /// (which items become IFC elements, their geometry and data) and <see cref="IfcWriter"/>.
    /// </summary>
    public class IfcExportCommand
    {
        private const string Title = "Export to IFC";

        /// <summary>The model file name for the dialog header, or null for an unsaved document.</summary>
        internal static string ModelName(Document doc)
        {
            string f = ExportCommand.SafeFileName(doc);
            return string.IsNullOrEmpty(f) ? null : Path.GetFileName(f);
        }


        private static string MappingPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA Tools", "CategoryParameterExport", "ifc-class-mapping.txt"); }
        }

        private readonly StringBuilder _log = new StringBuilder();
        private readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
        private IfcElementWalker _walker;
        private IfcExportOptions _opts;
        private string _temp;

        public int Execute(params string[] parameters)
        {
            string target = null;
            _watch.Start();
            try
            {
                Document doc = NwApp.ActiveDocument;
                if (doc == null || doc.IsClear) { Say("Open a model first.", false); return 0; }
                ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
                int selCount = sel == null ? 0 : sel.Count;
                IfcClassMap.Load(MappingPath);                         // creates the editable file with the defaults on first use
                IfcExportDialog.Choice choice = IfcExportDialog.Ask(selCount, MappingPath, ModelName(doc));
                if (choice == null) return 0;
                IfcClassMap map = IfcClassMap.Load(MappingPath);       // again: the user may have edited it from the dialog

                string fileName = ExportCommand.SafeFileName(doc);
                string project = string.IsNullOrEmpty(fileName) ? "Model" : Path.GetFileNameWithoutExtension(fileName);
                target = AskTarget(project + (choice.SelectionOnly ? "-Selection" : "-Model") + (choice.Zip ? ".ifczip" : ".ifc"), choice.Zip);
                if (target == null) return 0;
                _temp = target + ".partial";

                _opts = new IfcExportOptions
                {
                    ProjectName = project, SourceFile = string.IsNullOrEmpty(fileName) ? "unsaved document" : Path.GetFileName(fileName),
                    PluginVersion = ExportCommand.Version(), Properties = choice.Properties != IfcPropertyScope.None, Colours = choice.Colours,
                    Tolerance = choice.Precision1mm ? 1e-3 : 1e-4, Schema = choice.Schema, Epsg = choice.Epsg
                };
                var walkOptions = new IfcWalkOptions { SkipHidden = choice.SkipHidden, Detail = choice.Detail, Properties = choice.Properties, Colours = choice.Colours,
                                                       LocalOrigin = choice.LocalOrigin, HeavyElementLimit = choice.HeavyLimit,
                                                       HeavyAsBox = choice.HeavyAsBox };
                _walker = new IfcElementWalker(doc, walkOptions, map.IsSkipped, origin => { _opts.Origin = origin; return new IfcWriter(_temp, _opts, map); }, Step);
                Step("start - " + (choice.SelectionOnly ? "selection (" + selCount + ")" : "whole model") + "; schema " + choice.Schema +
                     "; EPSG " + (choice.Epsg > 0 ? choice.Epsg.ToString(CultureInfo.InvariantCulture) : "not given") + "; properties " + choice.Properties +
                     "; colours " + choice.Colours + "; local origin " + choice.LocalOrigin + "; element level " + choice.Detail + "; skip hidden " + choice.SkipHidden +
                     "; precision " + (choice.Precision1mm ? "1 mm" : "0.1 mm") + "; reduce heavy elements " + (choice.HeavyLimit > 0 ? "over " + choice.HeavyLimit + " triangles (" + (choice.HeavyAsBox ? "bounding box" : "keep the shape") + ")" : "no") +
                     "; ifczip " + choice.Zip +
                     "; document units " + doc.Units + " (x " + _walker.ToMetre.ToString("R", CultureInfo.InvariantCulture) + " to metres)");
                foreach (var w in map.Warnings) Step("mapping: " + w);

                IfcExportResult result;
                Progress progress = NwApp.BeginProgress(Title, "Reading the model");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    int nested;
                    List<ModelItem> roots = SelectionTreeReader.TopLevelItems(doc, choice.SelectionOnly ? sel : null,
                        (t, f) => progress.Update(Math.Min(0.05, f * 0.05 / 0.09)), canceled, out nested);
                    Step("scope: " + roots.Count + " top-level item(s)" + (nested > 0 ? ", " + nested + " nested selection(s) inside them skipped" : ""));
                    WriteLog(target, null, true);
                    // Heartbeat: the log is rewritten every 5 s while the export runs, so a long run shows where it is.
                    _walker.Run(roots, frac => progress.Update(0.05 + 0.94 * Math.Max(0.0, Math.Min(1.0, frac))), canceled,
                                () => WriteLog(target, null, true));
                    if (_walker.Sink == null)
                    {
                        Step("nothing exported");
                        WriteLog(target, null, false);
                        Say("Nothing was exported: no element with geometry in the " + (choice.SelectionOnly ? "selection." : "model.") +
                            (_walker.HiddenSkipped > 0 ? "\n\n" + N(_walker.HiddenSkipped) + " hidden item(s) were skipped." : ""), true);
                        return 0;
                    }
                    progress.Update(0.99);
                    result = ((IfcWriter)_walker.Sink).Finish();
                }
                finally
                {
                    NwApp.EndProgress();
                }

                if (File.Exists(target)) File.Delete(target);           // the save dialog already asked before replacing
                if (choice.Zip)
                {
                    IfcZip.Write(_temp, target);
                    File.Delete(_temp);
                    Step("compressed: " + result.Bytes + " bytes of IFC -> " + new FileInfo(target).Length + " bytes .ifczip");
                }
                else File.Move(_temp, target);
                _watch.Stop();
                Step("finished");
                WriteLog(target, result, false);

                ShowResult(target, choice, result);
                return 0;
            }
            catch (ExportCanceledException)
            {
                Cleanup();
                Step("canceled");
                if (target != null) WriteLog(target, null, false);
                Say("Export canceled. No IFC file was written." + (target != null ? "\n\nLog: " + target + ".log.txt" : ""), false);
                return 0;
            }
            catch (Exception ex)
            {
                Cleanup();
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Step("ERROR " + inner);
                if (target != null) WriteLog(target, null, false);
                WinForms.MessageBox.Show("Export to IFC failed:\n\n" + inner.GetType().Name + ": " + inner.Message +
                    (target != null ? "\n\nDetails: " + target + ".log.txt" : ""), Title, WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Error);
                return -1;
            }
        }

        /// <summary>The result window: the position check, the numbers, anything to look at.</summary>
        private void ShowResult(string target, IfcExportDialog.Choice choice, IfcExportResult r)
        {
            var facts = new List<KeyValuePair<string, string>>();
            Action<string, string> f = (k, v) => facts.Add(new KeyValuePair<string, string>(k, v));
            f("Elements", N(r.Elements) + " with " + N(r.Triangles) + " triangles" + (r.PlacedCopies > 0 ? "; " + N(r.Shapes) + " shapes stored, " + N(r.PlacedCopies) + " placed again" : ""));
            f("Classes", string.Join(", ", r.Classes.OrderByDescending(kv => kv.Value).Take(5).Select(kv => kv.Key.Substring(3) + " " + N(kv.Value))) + (r.Classes.Count > 5 ? ", ..." : ""));
            f("Class source", "model " + N(r.ClassFromModel) + ", word rule " + N(r.ClassFromWord) + ", category " + N(r.ClassFromCategory));
            var storeys = r.StoreyElevations.Select(kv => kv.Key + " (" + kv.Value.ToString("0.00", CultureInfo.InvariantCulture) + " m)").ToList();
            if (r.StoreyNoLevels > 0) storeys.Add("Unassigned");
            f("Storeys", string.Join(", ", storeys.Take(8)) + (storeys.Count > 8 ? ", ... (" + N(storeys.Count) + ")" : ""));
            f("Data", N(r.Types) + " types, " + N(r.Materials) + " materials, " + N(r.Systems) + " systems, " + N(r.ClassificationCodes) + " classification codes, " + N(r.QuantitySets) + " elements with base quantities");
            if (_opts.Properties) f("Properties", N(r.Properties) + " in " + N(r.PropertySets) + " sets");
            if (_walker.Origin != null)
                f(choice.Epsg > 0 ? "Map position" : "Site position", "X " + _walker.Origin[0].ToString("0", CultureInfo.InvariantCulture) + " m, Y " + _walker.Origin[1].ToString("0", CultureInfo.InvariantCulture) +
                  " m, Z " + _walker.Origin[2].ToString("0", CultureInfo.InvariantCulture) + " m" + (choice.Epsg > 0 ? " in EPSG:" + choice.Epsg.ToString(CultureInfo.InvariantCulture) : ""));
            f("File", (choice.Schema == IfcSchema.Ifc4x3 ? "IFC4.3, " : "IFC4, ") + (new FileInfo(target).Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB" +
              (choice.Zip ? " (IFC inside: " + (r.Bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB)" : ""));
            f("Time", ExportCommand.Elapsed(_watch.Elapsed));
            f("Saved in", Path.GetDirectoryName(target));
            f("In Revit", "Insert > Link IFC (Positioning: By Shared Coordinates or Origin to Origin)");

            var warn = new List<string>();
            if (r.UnmappedCategories.Count > 0)
                warn.Add(N(r.UnmappedCategories.Values.Sum()) + " elements in " + N(r.UnmappedCategories.Count) + " categories without an IFC class were written as proxy: " +
                         string.Join(", ", r.UnmappedCategories.OrderByDescending(kv => kv.Value).Take(4).Select(kv => kv.Key + " " + N(kv.Value))) + (r.UnmappedCategories.Count > 4 ? ", ..." : "") +
                         ". Edit IFC class mapping sets their class.");
            _walker.AddNotes(warn, "Left out by the mapping (Skip): ");
            ResultDialog.ShowModel(new ResultDialog.Kind { Title = Title, Icon = DsIcon.Cube, OpenText = "Open &file", LogPath = target + ".log.txt", CheckInfo = IfcElementWalker.CheckInfo, Meaning = _walker.CheckText },
                                   target, _walker.CheckWord, facts, warn);
        }

        private static string AskTarget(string suggested, bool zip)
        {
            using (var dlg = new WinForms.SaveFileDialog())
            {
                dlg.Title = Title;
                dlg.Filter = zip ? "Compressed IFC (*.ifczip)|*.ifczip" : "IFC file (*.ifc)|*.ifc";
                dlg.FileName = suggested;
                dlg.OverwritePrompt = true;
                dlg.AddExtension = true;
                if (dlg.ShowDialog() != WinForms.DialogResult.OK) return null;
                if (ExportCommand.IsLocked(dlg.FileName))
                {
                    ExportCommand.Warn("The file is open in another program. Close it, or choose another name.");
                    return null;
                }
                return dlg.FileName;
            }
        }

        private void Cleanup()
        {
            try { if (_walker != null && _walker.Sink != null) _walker.Sink.Dispose(); } catch { }
            try { if (_temp != null && File.Exists(_temp)) File.Delete(_temp); } catch { }
        }

        private void Step(string text)
        {
            _log.AppendLine(_watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(8) + " s  " + text);
        }

        private void WriteLog(string target, IfcExportResult r, bool running)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("Export to IFC - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " - plugin " + ExportCommand.Version() +
                              (running ? " - STILL RUNNING (rewritten every 5 s)" : ""));
                sb.AppendLine("Source: " + (_opts == null ? "" : _opts.SourceFile) + "; IFC: " + target);
                sb.Append(_log);
                if (_walker != null)
                {
                    sb.AppendLine(_watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(8) + " s  " + _walker.Status);
                    sb.AppendLine("Largest element so far: '" + _walker.LargestElement + "' with " + _walker.LargestElementTriangles + " triangles");
                }
                if (r != null)
                {
                    sb.AppendLine("Elements " + r.Elements + "; triangles " + r.Triangles + "; vertices " + r.Vertices + "; degenerate triangles dropped " + r.DegenerateTriangles +
                                  "; property sets " + r.PropertySets + "; properties " + r.Properties + "; storeys " + r.Storeys + "; colour styles " + r.Styles +
                                  "; without GUID (GlobalId derived) " + r.WithoutGuid + "; duplicate GUIDs (GlobalId derived) " + r.DuplicateGuids +
                                  "; names cut to 255 characters " + r.TruncatedLabels + "; bytes " + r.Bytes);
                    sb.AppendLine("Stored once and used again: shapes " + r.Shapes + " (placed again " + r.PlacedCopies + "), triangles " + r.StoredTriangles + ", property sets " +
                                  r.StoredPropertySets + ", properties " + r.StoredProperties);
                    sb.AppendLine("Types " + r.Types + "; quantity sets " + r.QuantitySets + "; materials " + r.Materials + "; systems " + r.Systems + "; classification codes " + r.ClassificationCodes);
                    sb.AppendLine("IFC class from the model (Export to IFC As) " + r.ClassFromModel + "; from a word rule " + r.ClassFromWord + "; from the category " + r.ClassFromCategory);
                    foreach (var kv in r.Classes) sb.AppendLine("Class " + kv.Key + ": " + kv.Value);
                    sb.AppendLine("Storey source: Level property " + r.StoreyFromProperty + "; derived from height " + r.StoreyFromElevation +
                                  "; below the lowest level " + r.StoreyBelowLowest + "; no level in the export " + r.StoreyNoLevels);
                    if (r.LevelOffset.HasValue) sb.AppendLine("Storey heights from the Revit level elevations; model offset " + r.LevelOffset.Value.ToString("0.000", CultureInfo.InvariantCulture) + " m");
                    foreach (var kv in r.StoreyElevations)
                    {
                        int n;
                        sb.AppendLine("Storey " + kv.Key + " at " + kv.Value.ToString("0.000", CultureInfo.InvariantCulture) + " m: " + (r.StoreyCounts.TryGetValue(kv.Key, out n) ? n : 0) + " element(s)");
                    }
                    foreach (var d in r.StoreyDetails) sb.AppendLine("Storey detail " + d);
                    if (r.StoreyCounts.ContainsKey("Unassigned")) sb.AppendLine("Storey Unassigned: " + r.StoreyCounts["Unassigned"]);
                    foreach (var kv in r.UnmappedCategories.OrderByDescending(x => x.Value)) sb.AppendLine("Unmapped category (written as proxy) " + kv.Key + ": " + kv.Value);
                }
                if (_walker != null)
                {
                    sb.AppendLine(_walker.GeometryCheckLine() + " Not checked (no bounding box, or the element has child elements) " + _walker.NotChecked +
                                  "; fragments of other instances skipped " + _walker.OtherInstances + "; fragments left to child elements " + _walker.ExcludedFragments);
                    sb.AppendLine("Elements without triangles " + _walker.NoGeometry + "; written as lines (no surface) " + _walker.LineElements + "; not from Revit " + _walker.OtherSources + "; assemblies written as their parts " + _walker.Assemblies +
                                  "; wrappers opened " + _walker.Wrappers + "; only degenerate triangles " + _walker.OnlyDegenerate + "; containers walked into " +
                                  _walker.Containers + "; hidden skipped " + _walker.HiddenSkipped + "; failed " + _walker.Failed);
                    foreach (var h in _walker.Heaviest) sb.AppendLine("Heavy element '" + h.Item1 + "' (" + h.Item2 + "): " + h.Item3 + " triangles");
                    // reduced heavy elements: by category, then the 100 largest one by one (1.14.2 listed all 10,830)
                    foreach (var g in _walker.Reduced.GroupBy(x => x.Item2).OrderByDescending(g => g.Sum(x => (long)x.Item3)))
                        sb.AppendLine("Reduced, category " + (g.Key.Length == 0 ? "(none)" : g.Key) + ": " + g.Count() + " element(s), " + g.Sum(x => (long)x.Item3) +
                                      " -> " + g.Sum(x => (long)x.Item4) + " triangles; as bounding box " + g.Count(x => x.Item5 == "box"));
                    foreach (var h in _walker.Reduced.OrderByDescending(x => x.Item3).Take(100))
                        sb.AppendLine("Reduced '" + h.Item1 + "' (" + h.Item2 + "): " + h.Item3 + " -> " + h.Item4 + " triangles (" + h.Item5 + ")");
                    if (_walker.Reduced.Count > 100) sb.AppendLine("... " + (_walker.Reduced.Count - 100) + " more reduced element(s) (each says so in its 'AVA Export' property set)");
                    foreach (var kv in _walker.SkippedCategories) sb.AppendLine("Left out by the mapping (Skip), category " + kv.Key + ": " + kv.Value);
                    foreach (var kv in _walker.NoGeometryCategories.OrderByDescending(x => x.Value)) sb.AppendLine("Without triangles (not written), category " + kv.Key + ": " + kv.Value);
                    foreach (var m in _walker.PositionMisfits) sb.AppendLine("Not inside its Navisworks box: " + m);
                    foreach (var f in _walker.Failures) sb.AppendLine("FAILED " + f);
                }
                File.WriteAllText(target + ".log.txt", sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }

        private static void Say(string text, bool warning)
        {
            WinForms.MessageBox.Show(text, Title, WinForms.MessageBoxButtons.OK, warning ? WinForms.MessageBoxIcon.Warning : WinForms.MessageBoxIcon.Information);
        }

        private static string N(int n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

        private static string N(long n) { return n.ToString("N0", CultureInfo.InvariantCulture); }
    }
}

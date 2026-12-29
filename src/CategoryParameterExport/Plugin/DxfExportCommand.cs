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
    /// 'Export to DWG / DXF' (AVA Tools > Exchange): the shared export walk (<see cref="IfcElementWalker"/>) into
    /// <see cref="DxfWriter"/>, the element register workbook (<see cref="ElementRegister"/>), and the optional DWG
    /// conversion by AutoCAD's console engine or the ODA File Converter (<see cref="DwgConverter"/>).
    /// </summary>
    public class DxfExportCommand
    {
        private const string Title = "Export to DWG / DXF";

        private static string SettingsFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA Tools", "CategoryParameterExport"); }
        }

        /// <summary>Optional extra converter locations, one per line (an accoreconsole.exe / ODAFileConverter.exe or its folder).</summary>
        private static string ConverterListPath { get { return Path.Combine(SettingsFolder, "dwg-converters.txt"); } }

        private readonly StringBuilder _log = new StringBuilder();
        private readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
        private IfcElementWalker _walker;
        private DxfWriter _writer;
        private ElementRegister _register;
        private string _dxfTemp, _sourceFile = "";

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
                List<DwgConverterInfo> converters = DwgConverter.Find(ExtraConverterPaths());
                DxfExportDialog.Choice choice = DxfExportDialog.Ask(selCount, converters, IfcExportCommand.ModelName(doc));
                if (choice == null) return 0;

                string fileName = ExportCommand.SafeFileName(doc);
                string project = string.IsNullOrEmpty(fileName) ? "Model" : Path.GetFileNameWithoutExtension(fileName);
                _sourceFile = string.IsNullOrEmpty(fileName) ? "unsaved document" : Path.GetFileName(fileName);
                target = AskTarget(project + (choice.SelectionOnly ? "-Selection" : "-Model") + (choice.Dwg ? ".dwg" : ".dxf"), choice.Dwg);
                if (target == null) return 0;
                string dxfPath = choice.Dwg ? Path.ChangeExtension(target, ".dxf") : target;
                string registerPath = choice.Register ? Path.Combine(Path.GetDirectoryName(target) ?? "", Path.GetFileNameWithoutExtension(target) + "-Elements.xlsx") : null;
                // the save dialog asked about the target; the files written next to it are confirmed here (never replaced silently)
                var others = new[] { choice.Dwg ? dxfPath : null, registerPath }.Where(p => p != null && File.Exists(p)).ToList();
                if (others.Any(ExportCommand.IsLocked))
                {
                    ExportCommand.Warn("A file next to the drawing is open in another program:\n\n" + string.Join("\n", others.Where(ExportCommand.IsLocked)) + "\n\nClose it, or choose another name.");
                    return 0;
                }
                if (others.Count > 0 && WinForms.MessageBox.Show("These files already exist and will be replaced:\n\n" + string.Join("\n", others) + "\n\nReplace them?",
                        Title, WinForms.MessageBoxButtons.YesNo, WinForms.MessageBoxIcon.Question, WinForms.MessageBoxDefaultButton.Button2) != WinForms.DialogResult.Yes)
                    return 0;
                _dxfTemp = dxfPath + ".partial";

                var dxfOptions = new DxfExportOptions
                {
                    SourceFile = _sourceFile, PluginVersion = ExportCommand.Version(), Tolerance = choice.Precision1mm ? 1e-3 : 1e-4,
                    Millimetres = choice.Millimetres, Layers = choice.Layers, EntityColours = choice.EntityColours, ElementData = choice.ElementData,
                    HideCoplanarEdges = choice.HideEdges, Objects = choice.Objects, Blocks = choice.Blocks
                };
                bool registerProps = choice.Register && choice.RegisterProperties != IfcPropertyScope.None;
                if (choice.Register) _register = new ElementRegister(registerPath + ".rows", registerProps);
                var walkOptions = new IfcWalkOptions
                {
                    SkipHidden = choice.SkipHidden, Detail = choice.Detail, Colours = true, LocalOrigin = choice.LocalOrigin, HeavyElementLimit = choice.HeavyLimit, HeavyAsBox = choice.HeavyAsBox,
                    Properties = registerProps && choice.RegisterProperties == IfcPropertyScope.AllTabs ? IfcPropertyScope.AllTabs : IfcPropertyScope.ElementTab
                };
                var rooms = new IfcClassMap();                                   // its default Skip lines: rooms, spaces, areas, centre lines
                _walker = new IfcElementWalker(doc, walkOptions, choice.SkipRooms ? (Func<string, bool>)rooms.IsSkipped : null, origin =>
                {
                    dxfOptions.Origin = origin;
                    _writer = new DxfWriter(_dxfTemp, dxfOptions);
                    if (_register != null) _writer.Written = (e, handle, layer, meshes, faces) => _register.Add(e, handle, layer, meshes, faces);
                    return _writer;
                }, Step);
                Step("start - " + (choice.SelectionOnly ? "selection (" + selCount + ")" : "whole model") + "; format " +
                     (choice.Dwg ? "DWG " + choice.DwgVersion[1] + " via " + choice.Converter.Label + " (" + choice.Converter.Exe + ")" : "DXF") +
                     "; objects " + choice.Objects + "; blocks " + choice.Blocks + "; layers " + choice.Layers + "; colours " + choice.EntityColours + "; XDATA " + choice.ElementData + "; register " +
                     (choice.Register ? choice.RegisterProperties.ToString() : "no") + "; units " + (choice.Millimetres ? "mm" : "m") +
                     "; precision " + (choice.Precision1mm ? "1 mm" : "0.1 mm") + "; local origin " + choice.LocalOrigin + "; whole faces " + choice.HideEdges +
                     "; element level " + choice.Detail + "; skip hidden " + choice.SkipHidden + "; leave out rooms " + choice.SkipRooms +
                     "; reduce heavy elements " + (choice.HeavyLimit > 0 ? "over " + choice.HeavyLimit + " triangles (" + (choice.HeavyAsBox ? "bounding box" : "keep the shape") + ")" : "no") +
                     "; document units " + doc.Units + " (x " + _walker.ToMetre.ToString("R", CultureInfo.InvariantCulture) + " to metres)");
                foreach (var c in converters) Step("converter found: " + c.Label + " - " + c.Exe);

                DxfExportResult result;
                ElementRegisterResult reg = null;
                DwgConvertResult conversion = null;
                Progress progress = NwApp.BeginProgress(Title, "Reading the model");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    int nested;
                    List<ModelItem> roots = SelectionTreeReader.TopLevelItems(doc, choice.SelectionOnly ? sel : null,
                        (t, f) => progress.Update(Math.Min(0.05, f * 0.05 / 0.09)), canceled, out nested);
                    Step("scope: " + roots.Count + " top-level item(s)" + (nested > 0 ? ", " + nested + " nested selection(s) inside them skipped" : ""));
                    WriteLog(target, null, null, null, true);
                    double walkShare = choice.Dwg ? 0.75 : 0.88;
                    _walker.Run(roots, frac => progress.Update(0.05 + walkShare * Math.Max(0.0, Math.Min(1.0, frac))), canceled, () => WriteLog(target, null, null, null, true));
                    if (_writer == null)
                    {
                        Step("nothing exported");
                        Cleanup();
                        WriteLog(target, null, null, null, false);
                        Say("Nothing was exported: no element with geometry in the " + (choice.SelectionOnly ? "selection." : "model.") +
                            (_walker.HiddenSkipped > 0 ? "\n\n" + N(_walker.HiddenSkipped) + " hidden item(s) were skipped." : ""), true);
                        return 0;
                    }
                    progress.Update(0.05 + walkShare);
                    Step("writing the DXF file (header, layers, entities)");
                    result = _writer.Finish();
                    if (File.Exists(dxfPath)) File.Delete(dxfPath);          // confirmed above (or by the save dialog)
                    File.Move(_dxfTemp, dxfPath);
                    Step("DXF written: " + result.Bytes + " bytes");

                    if (_register != null)
                    {
                        progress.Update(0.05 + walkShare + 0.02);
                        var info = new ElementRegisterInfo
                        {
                            Drawing = Path.GetFileName(target), SourceFile = _sourceFile, PluginVersion = ExportCommand.Version(),
                            Units = choice.Millimetres ? "Millimetres" : "Metres", Layers = LayerText(choice.Layers),
                            Properties = !registerProps ? "None" : choice.RegisterProperties == IfcPropertyScope.AllTabs ? "All property tabs" : "Element tab",
                            ExpectedElements = result.Elements, ExpectedMeshes = result.Meshes, ExpectedLayerCounts = result.LayerCounts
                        };
                        double from = 0.05 + walkShare + 0.02, span = choice.Dwg ? 0.05 : 0.04;
                        reg = _register.Build(registerPath, info, (t, f) => progress.Update(from + span * f), canceled);
                        Step("element register written: " + reg.Rows + " rows, " + reg.PropertyColumns + " property columns" +
                             (reg.DroppedColumns > 0 ? ", " + reg.DroppedColumns + " columns over Excel's limit left out" : "") + (reg.AllPass ? "; checks PASS" : "; checks FAIL"));
                    }

                    if (choice.Dwg)
                    {
                        progress.Update(0.88);
                        Step("converting to DWG " + choice.DwgVersion[1] + " with " + choice.Converter.Label);
                        WriteLog(target, result, reg, null, true);
                        string dwgTemp = target + ".partial.dwg";
                        if (File.Exists(dwgTemp)) File.Delete(dwgTemp);
                        conversion = DwgConverter.Convert(choice.Converter, dxfPath, dwgTemp, choice.DwgVersion, canceled, TimeSpan.FromMinutes(120));
                        Step("conversion: " + (conversion.Ok ? "OK" : "FAILED") + " - " + conversion.Message + " (" + ExportCommand.Elapsed(conversion.Elapsed) + ")");
                        if (conversion.Ok)
                        {
                            if (File.Exists(target)) File.Delete(target);         // the save dialog asked before replacing
                            File.Move(dwgTemp, target);
                        }
                        else if (File.Exists(dwgTemp)) File.Delete(dwgTemp);
                    }
                    progress.Update(0.99);
                }
                finally
                {
                    NwApp.EndProgress();
                }
                _watch.Stop();
                Step("finished");
                WriteLog(target, result, reg, conversion, false);
                ShowResult(choice, target, dxfPath, registerPath, result, reg, conversion);
                return 0;
            }
            catch (ExportCanceledException)
            {
                Cleanup();
                Step("canceled");
                if (target != null) WriteLog(target, null, null, null, false);
                Say("Export canceled. Files finished before the cancel stay; nothing half-written was kept." + (target != null ? "\n\nLog: " + target + ".log.txt" : ""), false);
                return 0;
            }
            catch (Exception ex)
            {
                Cleanup();
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Step("ERROR " + inner);
                if (target != null) WriteLog(target, null, null, null, false);
                WinForms.MessageBox.Show(Title + " failed:\n\n" + inner.GetType().Name + ": " + inner.Message +
                    (target != null ? "\n\nDetails: " + target + ".log.txt" : ""), Title, WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Error);
                return -1;
            }
        }

        /// <summary>The result window: the checks, the numbers, anything to look at.</summary>
        private void ShowResult(DxfExportDialog.Choice choice, string target, string dxfPath, string registerPath, DxfExportResult r, ElementRegisterResult reg, DwgConvertResult conversion)
        {
            bool failed = conversion != null && !conversion.Ok;
            string open = failed ? dxfPath : target;
            var facts = new List<KeyValuePair<string, string>>();
            Action<string, string> f = (k, v) => facts.Add(new KeyValuePair<string, string>(k, v));
            f("Elements", N(r.Elements) + " with " + N(r.Faces) + " triangles, as " + (choice.Objects == DxfObjectType.Mesh ? "meshes" : "polyface meshes"));
            if (r.Blocks > 0) f("Blocks", N(r.Blocks) + " blocks, inserted for " + N(r.Inserts) + " elements");
            f("Layers", N(r.Layers) + ": " + string.Join(", ", r.LayerCounts.OrderByDescending(kv => kv.Value).Take(5).Select(kv => kv.Key + " " + N(kv.Value))) + (r.LayerCounts.Count > 5 ? ", ..." : ""));
            if (reg != null) f("Element register", N(reg.Rows) + " rows, " + N(reg.PropertyColumns) + " property columns, checks " + (reg.AllPass ? "PASS" : "FAIL"));
            f("Coordinates", (choice.Millimetres ? "millimetres" : "metres") + ", " + (_walker.Origin == null ? "as in Navisworks" : "from the local origin X " + _walker.Origin[0].ToString("0", CultureInfo.InvariantCulture) + " m, Y " +
              _walker.Origin[1].ToString("0", CultureInfo.InvariantCulture) + " m, Z " + _walker.Origin[2].ToString("0", CultureInfo.InvariantCulture) + " m"));
            f("Files", (conversion != null && conversion.Ok ? "DWG " + choice.DwgVersion[1] + " " + MB(target) + ", " : "") + "DXF " + MB(dxfPath) + (reg != null ? ", register " + MB(registerPath) : ""));
            f("Time", ExportCommand.Elapsed(_watch.Elapsed));
            f("Saved in", Path.GetDirectoryName(target));
            f("In AutoCAD", "VSCURRENT, Shaded shows the colours");
            f("In Revit", "Insert > Link CAD, Origin to Origin, units Auto-Detect");

            var warn = new List<string>();
            if (failed) warn.Add("The DXF is complete. Open it in AutoCAD and save it as DWG" + (choice.Objects == DxfObjectType.Mesh ? ", or export again with Objects: Polyface." : "."));
            if (reg != null && !reg.AllPass) warn.Add("A check of the element register failed. Look at its Checks sheet.");
            if (r.SplitElements > 0) warn.Add(N(r.SplitElements) + " elements over 32,767 vertices were split into several polyface meshes.");
            _walker.AddNotes(warn, "Left out (rooms, spaces, areas, centre lines): ");
            ResultDialog.ShowModel(new ResultDialog.Kind { Title = Title, Icon = DsIcon.Dwg, OpenText = "Open &drawing", LogPath = target + ".log.txt", CheckInfo = IfcElementWalker.CheckInfo,
                                                           Headline = failed ? "DXF complete, DWG not written" : "Export complete",
                                                           Meaning = failed ? "The DWG conversion failed: " + conversion.Message.TrimEnd('.') + "." : _walker.CheckText },
                                   open, failed ? "FAIL" : reg != null && !reg.AllPass ? "REVIEW" : _walker.CheckWord, facts, warn);
        }

        private static string MB(string path)
        {
            try { return (new FileInfo(path).Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"; } catch { return "?"; }
        }

        private static string LayerText(DxfLayerScheme s)
        {
            switch (s)
            {
                case DxfLayerScheme.CategoryAndLevel: return "By category and level ('Category - Level')";
                case DxfLayerScheme.Level: return "By level";
                case DxfLayerScheme.SingleLayer: return "One layer ('Navisworks')";
                default: return "By category";
            }
        }

        private static IEnumerable<string> ExtraConverterPaths()
        {
            try
            {
                if (!File.Exists(ConverterListPath))
                {
                    Directory.CreateDirectory(SettingsFolder);
                    File.WriteAllText(ConverterListPath,
                        "# Export to DWG / DXF looks for AutoCAD (Program Files\\Autodesk\\AutoCAD *\\accoreconsole.exe) and the ODA File Converter\r\n" +
                        "# (Program Files\\ODA\\*\\ODAFileConverter.exe). Installed somewhere else? Add the .exe or its folder below, one per line.\r\n",
                        new UTF8Encoding(false));
                }
                return File.ReadAllLines(ConverterListPath).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("#", StringComparison.Ordinal)).ToList();
            }
            catch
            {
                return new string[0];
            }
        }

        private static string AskTarget(string suggested, bool dwg)
        {
            using (var dlg = new WinForms.SaveFileDialog())
            {
                dlg.Title = Title;
                dlg.Filter = dwg ? "AutoCAD drawing (*.dwg)|*.dwg" : "DXF drawing (*.dxf)|*.dxf";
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
            try { if (_writer != null) _writer.Dispose(); } catch { }
            try { if (_register != null) _register.Dispose(); } catch { }
            try { if (_dxfTemp != null && File.Exists(_dxfTemp)) File.Delete(_dxfTemp); } catch { }
        }

        private void Step(string text)
        {
            _log.AppendLine(_watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(8) + " s  " + text);
        }

        private void WriteLog(string target, DxfExportResult r, ElementRegisterResult reg, DwgConvertResult conversion, bool running)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(Title + " - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " - plugin " + ExportCommand.Version() +
                              (running ? " - STILL RUNNING (rewritten every 5 s)" : ""));
                sb.AppendLine("Source: " + _sourceFile + "; drawing: " + target);
                sb.Append(_log);
                if (_walker != null)
                {
                    sb.AppendLine(_watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(8) + " s  " + _walker.Status);
                    sb.AppendLine("Largest element so far: '" + _walker.LargestElement + "' with " + _walker.LargestElementTriangles + " triangles");
                }
                if (r != null)
                {
                    sb.AppendLine("Elements " + r.Elements + "; meshes " + r.Meshes + "; split elements " + r.SplitElements + "; vertices " + r.Vertices + "; faces " + r.Faces +
                                  "; degenerate triangles dropped " + r.DegenerateTriangles + "; edges inside one plane removed or hidden " + r.HiddenEdges + "; layers " + r.Layers +
                                  "; elements with their own colour " + r.ColouredEntities + "; texts cut to the DXF limit " + r.TruncatedTexts + "; bytes " + r.Bytes);
                    sb.AppendLine("Blocks " + r.Blocks + " with " + r.Inserts + " inserts; stored in the file: triangles " + r.StoredTriangles + ", faces " + r.StoredFaces);
                    if (r.Extents != null)
                        sb.AppendLine("Extents (drawing units): " + string.Join(", ", r.Extents.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))));
                    foreach (var kv in r.LayerCounts.OrderByDescending(x => x.Value)) sb.AppendLine("Layer " + kv.Key + ": " + kv.Value + " element(s)");
                }
                if (reg != null)
                    sb.AppendLine("Element register: " + reg.Path + "; rows " + reg.Rows + "; property columns " + reg.PropertyColumns + "; columns over the Excel limit " +
                                  reg.DroppedColumns + "; cells cut to 32,767 characters " + reg.TruncatedCells + "; checks " + (reg.AllPass ? "PASS" : "FAIL"));
                if (conversion != null)
                {
                    sb.AppendLine("DWG conversion: " + (conversion.Ok ? "OK" : "FAILED") + " - " + conversion.Message);
                    if (conversion.Output.Trim().Length > 0) sb.AppendLine("Converter output:\n" + conversion.Output.Trim());
                }
                if (_walker != null)
                {
                    sb.AppendLine(_walker.GeometryCheckLine() + " Not checked (no bounding box, or the element has child elements) " + _walker.NotChecked +
                                  "; fragments of other instances skipped " + _walker.OtherInstances + "; fragments left to child elements " + _walker.ExcludedFragments);
                    sb.AppendLine("Elements without triangles " + _walker.NoGeometry + "; written as lines (no surface) " + _walker.LineElements + "; not from Revit " + _walker.OtherSources + "; assemblies written as their parts " + _walker.Assemblies +
                                  "; wrappers opened " + _walker.Wrappers + "; only degenerate triangles " + _walker.OnlyDegenerate + "; containers walked into " +
                                  _walker.Containers + "; hidden skipped " + _walker.HiddenSkipped + "; failed " + _walker.Failed);
                    foreach (var h in _walker.Heaviest) sb.AppendLine("Heavy element '" + h.Item1 + "' (" + h.Item2 + "): " + h.Item3 + " triangles");
                    foreach (var g in _walker.Reduced.GroupBy(x => x.Item2).OrderByDescending(g => g.Sum(x => (long)x.Item3)))
                        sb.AppendLine("Reduced, category " + (g.Key.Length == 0 ? "(none)" : g.Key) + ": " + g.Count() + " element(s), " + g.Sum(x => (long)x.Item3) +
                                      " -> " + g.Sum(x => (long)x.Item4) + " triangles; as bounding box " + g.Count(x => x.Item5 == "box"));
                    foreach (var h in _walker.Reduced.OrderByDescending(x => x.Item3).Take(100))
                        sb.AppendLine("Reduced '" + h.Item1 + "' (" + h.Item2 + "): " + h.Item3 + " -> " + h.Item4 + " triangles (" + h.Item5 + ")");
                    if (_walker.Reduced.Count > 100) sb.AppendLine("... " + (_walker.Reduced.Count - 100) + " more reduced element(s) (each says so in its XDATA and register row)");
                    foreach (var kv in _walker.SkippedCategories) sb.AppendLine("Left out (rooms, spaces, areas), category " + kv.Key + ": " + kv.Value);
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

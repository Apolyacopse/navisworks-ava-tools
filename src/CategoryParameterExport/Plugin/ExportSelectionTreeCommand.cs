using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'Export Selection Tree' (AVA Tools ribbon tab, see <see cref="AvaToolsRibbon"/>): exports the Selection Tree (Standard, Compact or Properties view) with its hierarchy to
    /// Excel, rows grouped by tree level so Excel's level buttons 1-8 open the tree level by level.
    /// </summary>
    public class ExportSelectionTreeCommand
    {
        public int Execute(params string[] parameters)
        {
            string logPath = null;
            try
            {
                Document doc = NwApp.ActiveDocument;
                if (doc == null || doc.IsClear)
                {
                    ExportCommand.Warn("Open a model first.");
                    return 0;
                }
                ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
                int selCount = sel == null ? 0 : sel.Count;
                TreeExportDialog.Choice choice = TreeExportDialog.Ask(selCount, IfcExportCommand.ModelName(doc));
                if (choice == null) return 0;

                string fileName = ExportCommand.SafeFileName(doc);
                string projectName = string.IsNullOrEmpty(fileName) ? "Model" : Path.GetFileNameWithoutExtension(fileName);
                string target = AskTarget(projectName, choice);
                if (target == null) return 0;
                logPath = Path.ChangeExtension(target, ".log.txt");

                var watch = Stopwatch.StartNew();
                TreeExportInput input;
                TreeExportResult result;
                PropertyTreeIndex index;
                Progress progress = NwApp.BeginProgress("Export Selection Tree", "Reading the Selection Tree");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    Action<string, double> report = (text, frac) => progress.Update(Math.Max(0.0, Math.Min(1.0, frac)));
                    input = SelectionTreeReader.Read(doc, sel, choice.SelectedBranches, choice.View, choice.CompactLevel, report, canceled, out index);
                    input.ProjectName = projectName;
                    input.SourceFile = string.IsNullOrEmpty(fileName) ? "Not stated (unsaved document)" : Path.GetFileName(fileName);
                    input.PluginVersion = ExportCommand.Version();
                }
                finally
                {
                    NwApp.EndProgress();
                }

                if (choice.View == SelectionTreeView.Properties)
                {
                    // Properties view: choose the (tab, property) pairs - a property with a different value on every item
                    // (GUID, Element ID) adds one row per item, which can exceed one Excel sheet.
                    var found = index.Parameters();
                    input.ParametersFound = found.Count;
                    if (found.Count == 0)
                    {
                        ExportCommand.Warn("No properties were found on the items in scope.");
                        return 0;
                    }
                    var chosen = ParameterPickerDialog.Ask(found, index.Items, "selection-tree-properties.txt", true,
                        found.Count.ToString("N0") + (found.Count == 1 ? " property" : " properties") + " found on " + index.Items.ToString("N0") +
                        (index.Items == 1 ? " item" : " items"),
                        "E&xport Properties tree", index.DistinctValues, "Tick the properties for the Properties tree",
                        "The Properties tree lists tab > property > value. 'Values' = distinct values = the rows that property adds.");
                    if (chosen == null) return 0;
                    input.ChosenParameters = chosen;
                    input.Nodes.AddRange(index.BuildNodes(chosen));
                }

                progress = NwApp.BeginProgress("Export Selection Tree", "Writing the workbook");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    Action<string, double> report = (text, frac) => progress.Update(Math.Max(0.0, Math.Min(1.0, frac)));
                    result = new TreeWorkbookBuilder(report, canceled).Build(input, target);
                }
                finally
                {
                    NwApp.EndProgress();
                }
                watch.Stop();
                WriteLog(logPath, input, result, watch.Elapsed, null);

                var msg = new StringBuilder();
                msg.AppendLine("Selection Tree export complete.");
                msg.AppendLine();
                msg.AppendLine("View: " + (input.View == SelectionTreeView.Compact ? "Compact (" + input.CompactLevel + ")" : input.View.ToString()) +
                               (input.View == SelectionTreeView.Properties
                                   ? "; " + input.ItemsRead.ToString("N0") + " item(s) read, " + (input.ChosenParameters == null ? 0 : input.ChosenParameters.Count) + " propert(ies) chosen"
                                   : ""));
                msg.AppendLine("Scope: " + (input.SelectedBranches ? "selected branches (" + input.SelectionSize.ToString("N0") + " selected)" : "whole model"));
                msg.AppendLine("Nodes: " + result.NodesRead.ToString("N0") + " read, " + result.RowsWritten.ToString("N0") + " written; deepest level: " + result.MaxDepth);
                if (result.MaxDepth > SheetWriter.MaxOutlineLevel + 1)
                    msg.AppendLine("Levels 9-" + result.MaxDepth + " open with level button 8 (Excel allows 8 levels).");
                if (result.RowLimitHit) msg.AppendLine("The tree exceeds one Excel sheet - export selected branches instead.");
                if (input.FailedReads.Count > 0) msg.AppendLine("Items that could not be read: " + input.FailedReads.Count.ToString("N0"));
                msg.AppendLine("Time: " + ExportCommand.Elapsed(watch.Elapsed));
                msg.AppendLine();
                if (result.SavedUnderNewName != null) msg.AppendLine(result.SavedUnderNewName + ". Saved as:");
                msg.AppendLine(result.Path);
                msg.AppendLine();
                msg.Append("Open the workbook now?");
                bool warn = result.RowLimitHit || input.FailedReads.Count > 0 || result.SavedUnderNewName != null;
                if (MessageBox.Show(msg.ToString(), "Export Selection Tree", MessageBoxButtons.YesNo,
                        warn ? MessageBoxIcon.Warning : MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(result.Path) { UseShellExecute = true }); }
                    catch (Exception openEx)
                    {
                        ExportCommand.Warn("The workbook was saved, but could not be opened automatically:\n\n" + openEx.Message + "\n\n" + result.Path);
                    }
                }
                return 0;
            }
            catch (ExportCanceledException)
            {
                ExportCommand.Warn("Export canceled. No complete workbook was written.");
                return 0;
            }
            catch (Exception ex)
            {
                if (logPath != null) WriteLog(logPath, null, null, TimeSpan.Zero, ex);
                MessageBox.Show("Export failed:\n\n" + ex.GetType().Name + ": " + ex.Message + (logPath != null ? "\n\nDetails: " + logPath : ""),
                    "Export Selection Tree", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return -1;
            }
        }

        private static string AskTarget(string projectName, TreeExportDialog.Choice choice)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Save Selection Tree export";
                dlg.Filter = "Excel workbook (*.xlsx)|*.xlsx";
                dlg.FileName = projectName + "-Selection-Tree-" +
                               (choice.View == SelectionTreeView.Compact ? "Compact-" + choice.CompactLevel : choice.View.ToString()) + ".xlsx";
                dlg.OverwritePrompt = true;
                dlg.AddExtension = true;
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                if (ExportCommand.IsLocked(dlg.FileName))
                {
                    ExportCommand.Warn("The file is open in another program (probably Excel). Close it, or choose another name.");
                    return null;
                }
                return dlg.FileName;
            }
        }

        private static void WriteLog(string path, TreeExportInput input, TreeExportResult result, TimeSpan elapsed, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("CategoryParameterExport " + ExportCommand.Version() + " - Export Selection Tree - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                if (input != null)
                {
                    sb.AppendLine("Source file: " + input.SourceFile);
                    sb.AppendLine("View: " + input.View + (input.View == SelectionTreeView.Compact ? " (" + input.CompactLevel + ")" : "") +
                                  (input.View == SelectionTreeView.Properties ? "; items read: " + input.ItemsRead + "; properties found: " + input.ParametersFound +
                                                                                 "; chosen: " + (input.ChosenParameters == null ? 0 : input.ChosenParameters.Count) : "") +
                                  "; selected branches: " + input.SelectedBranches + "; selection: " + input.SelectionSize +
                                  "; nested selections skipped: " + input.NestedSelectionsSkipped);
                    sb.AppendLine("Flags: " + input.FlagNote);
                    foreach (var t in input.Timings) sb.AppendLine("Timing: " + t.Key + " = " + t.Value.ToString("0.00") + " s");
                    foreach (var f in input.FailedReads) sb.AppendLine("FAILED " + f);
                    foreach (var d in input.Diagnostics) sb.AppendLine("Read speed: " + d);
                }
                if (result != null)
                {
                    sb.AppendLine("Nodes read: " + result.NodesRead + "; rows written: " + result.RowsWritten + "; deepest level: " + result.MaxDepth +
                                  "; row limit hit: " + result.RowLimitHit);
                    sb.AppendLine("Workbook: " + result.Path + (result.SavedUnderNewName != null ? " (" + result.SavedUnderNewName + ")" : ""));
                    sb.AppendLine("Elapsed: " + elapsed);
                }
                if (ex != null) sb.AppendLine("ERROR " + ex);
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }
    }
}

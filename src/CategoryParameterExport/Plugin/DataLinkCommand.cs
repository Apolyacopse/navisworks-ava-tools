using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'DataTools Link Table' (AVA Tools ribbon tab): writes the workbook Navisworks DataTools links back to the
    /// model - one row per selected element, keyed by Item > GUID, with its BOQ line and columns to fill in Excel.
    /// </summary>
    public class DataLinkCommand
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
                if (sel == null || sel.Count == 0)
                {
                    ExportCommand.Warn("Select the elements to link first (tip: Selection Resolution = First Object for Revit NWC/NWD; " +
                                       "the same selection as Export Category Parameters gives the same BOQ codes).");
                    return 0;
                }
                string fileName = ExportCommand.SafeFileName(doc);
                string projectName = string.IsNullOrEmpty(fileName) ? "Model" : Path.GetFileNameWithoutExtension(fileName);
                string target = AskTarget(projectName);
                if (target == null) return 0;
                logPath = Path.ChangeExtension(target, ".log.txt");

                // Read only the key plus the few properties the category rule and the BOQ need.
                var opts = new RunOptions
                {
                    Scope = ParameterScope.SelectedParameters,
                    SelectedParameters = new HashSet<ParameterKey> { new ParameterKey(LinkTableBuilder.KeyTab, LinkTableBuilder.KeyProperty) }
                };
                var watch = Stopwatch.StartNew();
                ExportInput input;
                LinkTableResult result;
                Progress progress = NwApp.BeginProgress("DataTools Link Table", "Reading " + sel.Count + " item(s)");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    Action<string, double> report = (text, frac) => progress.Update(Math.Max(0.0, Math.Min(1.0, frac)));
                    // files, layers and groups in the selection ("Select All") are opened: the table links elements
                    if (ElementCollector.CountContainers(sel) > 0)
                    {
                        var found = ElementCollector.Collect(doc, sel, (t, f) => progress.Update(0.02 * f), canceled);
                        input = NavisworksElementReader.Read(doc, found.Items, opts, (t, f) => report(t, 0.02 + 0.03 * f), canceled);
                    }
                    else input = NavisworksElementReader.Read(doc, sel, opts, report, canceled);
                    input.ProjectName = projectName;
                    input.SourceFile = string.IsNullOrEmpty(fileName) ? "Not stated (unsaved document)" : Path.GetFileName(fileName);
                    input.PluginVersion = ExportCommand.Version();
                    result = new LinkTableBuilder(new ExportOptions(), report, canceled).Build(input, target);
                }
                finally
                {
                    NwApp.EndProgress();
                }
                watch.Stop();
                WriteLog(logPath, input, result, watch.Elapsed, null);

                bool copied = false;
                try { Clipboard.SetText(LinkTableBuilder.Sql); copied = true; } catch { }

                var msg = new StringBuilder();
                msg.AppendLine("DataTools link table written.");
                msg.AppendLine();
                msg.AppendLine("Elements: " + result.ElementsRead.ToString("N0") + "; link rows: " + result.RowsWritten.ToString("N0") +
                               "; without a GUID: " + result.WithoutKey.ToString("N0") + "; repeated GUIDs: " + result.DuplicateKeys.ToString("N0"));
                msg.AppendLine("BOQ lines: " + result.BoqRows.ToString("N0") + "; time: " + ExportCommand.Elapsed(watch.Elapsed));
                msg.AppendLine();
                msg.AppendLine("Next: fill the columns you need on the '" + LinkTableBuilder.LinkSheet + "' sheet, save and close it, then follow the");
                msg.AppendLine("steps on its Summary sheet (File Options > DataTools > New).");
                msg.AppendLine(copied ? "The SQL for the link is on the clipboard." : "The SQL for the link is on the Summary sheet.");
                msg.AppendLine();
                if (result.SavedUnderNewName != null) msg.AppendLine(result.SavedUnderNewName + ". Saved as:");
                msg.AppendLine(result.Path);
                msg.AppendLine();
                msg.Append("Open the workbook now?");
                bool warn = result.WithoutKey > 0 || result.DuplicateKeys > 0 || input.FailedReads.Count > 0 || result.SavedUnderNewName != null;
                if (MessageBox.Show(msg.ToString(), "DataTools Link Table", MessageBoxButtons.YesNo,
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
                ExportCommand.Warn("Canceled. No complete workbook was written.");
                return 0;
            }
            catch (Exception ex)
            {
                if (logPath != null) WriteLog(logPath, null, null, TimeSpan.Zero, ex);
                MessageBox.Show("DataTools link table failed:\n\n" + ex.GetType().Name + ": " + ex.Message + (logPath != null ? "\n\nDetails: " + logPath : ""),
                    "DataTools Link Table", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return -1;
            }
        }

        private static string AskTarget(string projectName)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Save DataTools link table";
                dlg.Filter = "Excel workbook (*.xlsx)|*.xlsx";
                dlg.FileName = projectName + "-DataTools-Link.xlsx";
                dlg.OverwritePrompt = true;
                dlg.AddExtension = true;
                if (dlg.ShowDialog() != DialogResult.OK) return null;
                if (ExportCommand.IsLocked(dlg.FileName))
                {
                    ExportCommand.Warn("The file is open in another program (probably Excel or a DataTools link). Close it, or choose another name.");
                    return null;
                }
                return dlg.FileName;
            }
        }

        private static void WriteLog(string path, ExportInput input, LinkTableResult result, TimeSpan elapsed, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("CategoryParameterExport " + ExportCommand.Version() + " - DataTools Link Table - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                if (input != null)
                {
                    sb.AppendLine("Source file: " + input.SourceFile);
                    sb.AppendLine("Selection size: " + input.SelectionSize + "; read: " + input.Elements.Count + "; failed: " + input.FailedReads.Count);
                    foreach (var f in input.FailedReads) sb.AppendLine("FAILED " + f);
                }
                if (result != null)
                {
                    sb.AppendLine("Link rows: " + result.RowsWritten + "; without key: " + result.WithoutKey + "; repeated keys: " + result.DuplicateKeys +
                                  "; BOQ lines: " + result.BoqRows);
                    sb.AppendLine("SQL: " + LinkTableBuilder.Sql);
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;
using WinForms = System.Windows.Forms;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'Transparency' (AVA Tools > Appearance, next to Colour by Category): sets the transparency of the selected items
    /// and restores it exactly (see <see cref="TransparencyEngine"/>).
    /// </summary>
    public class TransparencyCommand
    {
        private const string Title = "Transparency";

        public int Execute(params string[] parameters)
        {
            var log = new StringBuilder();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Action<string> step = text => log.AppendLine(watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(7) + " s  " + text);
            try
            {
                Document doc = NwApp.ActiveDocument;
                if (doc == null || doc.IsClear) { Say("Open a model first."); return 0; }
                ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
                List<ModelItem> items = sel == null ? new List<ModelItem>() : sel.Cast<ModelItem>().ToList();
                string key = ColorByCategoryCommand.DocumentKey(doc);
                int remembered = TransparencyEngine.Remembered(key);
                TransparencyDialog.Choice choice = TransparencyDialog.Ask(items.Count, remembered, TransparencyEngine.GeometryAvailable, IfcExportCommand.ModelName(doc));
                if (choice == null) return 0;
                step(choice.Mode + (choice.Mode == TransparencyDialog.Mode.Apply ? " " + TransparencyEngine.Percent(choice.Transparency) : "") +
                     "; selected " + items.Count + "; remembered before " + remembered);

                TransparencyEngine.Result r;
                Progress progress = NwApp.BeginProgress(Title, choice.Mode == TransparencyDialog.Mode.Apply ? "Changing transparency" : "Restoring transparency");
                object tx = ColorByCategoryCommand.BeginTransaction(doc, "AVA Tools - transparency");
                step(tx == null ? "transaction: not available (one refresh per call)" : "transaction: one refresh at the end");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    Action<string, double> report = (text, frac) => progress.Update(Math.Max(0.0, Math.Min(1.0, frac)));
                    if (choice.Mode == TransparencyDialog.Mode.Apply)
                        r = TransparencyEngine.Apply(doc, key, items, choice.Transparency, report, canceled);
                    else
                        r = TransparencyEngine.Restore(doc, key, choice.Mode == TransparencyDialog.Mode.RestoreAll ? null : items, report, canceled);
                }
                finally
                {
                    ColorByCategoryCommand.EndTransaction(tx);
                    NwApp.EndProgress();
                }
                step("selected " + r.Selected + ", geometry " + r.Geometry + ", newly remembered " + r.NewlyRemembered + ", restored " + r.Restored +
                     ", not remembered " + r.NotRemembered + ", original unknown " + r.Unknown + ", override calls " + r.Calls +
                     (r.Note.Length > 0 ? "; " + r.Note : ""));
                if (r.Note.Length > 0) { WriteLog(log); Say(r.Note); return 0; }

                var msg = new StringBuilder();
                if (choice.Mode == TransparencyDialog.Mode.Apply)
                {
                    msg.AppendLine("Transparency " + TransparencyEngine.Percent(choice.Transparency) + " set on " + N(r.Geometry) + " geometry item(s) under " +
                                   N(r.Selected) + " selected item(s).");
                    msg.AppendLine(TransparencyEngine.Remembered(key) > 0
                        ? "Previous values remembered for Restore: " + N(TransparencyEngine.Remembered(key)) + " geometry item(s) in this session."
                        : "");
                    if (r.Unknown > 0) msg.AppendLine(N(r.Unknown) + " item(s): previous transparency could not be read - Restore will offer 'Reset appearance' for them " +
                                                      "(also removes colour overrides).");
                }
                else
                {
                    msg.AppendLine("Transparency restored on " + N(r.Restored) + " geometry item(s).");
                    if (r.NotRemembered > 0)
                        msg.AppendLine(N(r.NotRemembered) + " geometry item(s) in the selection were not changed by this tool in this session (left as they are).");
                }
                WriteLog(log);

                // No remembered value: offer Navisworks' own reset for these items (it also removes colour overrides).
                var resetItems = new List<ModelItem>(r.UnknownItems);
                if (choice.Mode == TransparencyDialog.Mode.RestoreSelected && r.Restored == 0 && r.UnknownItems.Count == 0) resetItems = items;
                if (choice.Mode != TransparencyDialog.Mode.Apply && resetItems.Count > 0 && (r.Restored == 0 || r.UnknownItems.Count > 0))
                {
                    string why = r.UnknownItems.Count > 0
                        ? N(r.UnknownItems.Count) + " item(s) have no readable previous transparency."
                        : "No transparency change of the selected items is remembered (changed in an earlier Navisworks session, or never changed by this tool).";
                    var answer = WinForms.MessageBox.Show(msg + "\n" + why + "\n\nReset the appearance of " + N(resetItems.Count) + " item(s) instead? " +
                        "This removes ALL their permanent overrides - transparency AND colour - back to the model's own appearance.",
                        Title, WinForms.MessageBoxButtons.YesNo, WinForms.MessageBoxIcon.Question, WinForms.MessageBoxDefaultButton.Button2);
                    if (answer == WinForms.DialogResult.Yes)
                    {
                        string note = "";
                        bool ok = TransparencyEngine.ResetAppearance(doc, resetItems, ref note);
                        step(ok ? "reset appearance of " + resetItems.Count + " item(s)" : note);
                        WriteLog(log);
                        Say(ok ? "Appearance reset on " + N(resetItems.Count) + " item(s)." : note + "\n\nUse Home > Project > Reset All > Appearances instead (removes every override).");
                    }
                    return 0;
                }
                Say(msg.ToString().TrimEnd());
                return 0;
            }
            catch (ExportCanceledException)
            {
                step("canceled");
                WriteLog(log);
                Say("Canceled before any change - the model is as it was.");
                return 0;
            }
            catch (Exception ex)
            {
                var inner = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                step("ERROR " + inner);
                WriteLog(log);
                WinForms.MessageBox.Show("Transparency failed:\n\n" + inner.GetType().Name + ": " + inner.Message + "\n\nDetails: " + LogPath,
                    Title, WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Error);
                return -1;
            }
        }

        private static void Say(string text)
        {
            WinForms.MessageBox.Show(text, Title, WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Information);
        }

        private static string N(int n)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string LogPath
        {
            get
            {
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AVA Tools", "CategoryParameterExport", "transparency.log.txt");
            }
        }

        private static void WriteLog(StringBuilder log)
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath));
                System.IO.File.WriteAllText(LogPath, "Transparency - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                                                     " - plugin " + ExportCommand.Version() + Environment.NewLine + log, new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }
    }
}

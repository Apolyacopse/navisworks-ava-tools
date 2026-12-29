using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;
using NwColor = Autodesk.Navisworks.Api.Color;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'Colour by Category' (AVA Tools ribbon tab): gives every value of Element > Category its own permanent
    /// override colour in the 3D view (the same override as right-click > Override Item > Override Color), shows a
    /// legend, and can reset the colours again.
    /// </summary>
    public class ColorByCategoryCommand
    {
        private const string Tab = "Element";
        private const string Prop = "Category";

        /// <summary>
        /// The last whole-model search of this Navisworks session: category -> items. Re-used by the next run on the
        /// same document (new colours, reset) so the model is searched once, not every time.
        /// </summary>
        private sealed class SearchCache
        {
            public string Key;
            public Dictionary<string, List<ModelItem>> Groups;
            public int Found, NoCategory;
            public DateTime Taken;
            public double Seconds;
        }
        private static SearchCache _cache;

        public int Execute(params string[] parameters)
        {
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
                string key = DocumentKey(doc);
                SearchCache cached = _cache != null && _cache.Key == key ? _cache : null;
                string cacheInfo = cached == null ? null
                    : "last search " + cached.Taken.ToString("HH:mm") + ": " + cached.Found.ToString("N0") + " items, " + cached.Groups.Count + " categories";
                ColorByCategoryDialog.Choice choice = ColorByCategoryDialog.Ask(selCount, cacheInfo, IfcExportCommand.ModelName(doc));
                if (choice == null) return 0;

                var log = new StringBuilder();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Action<string> step = text => log.AppendLine(watch.Elapsed.TotalSeconds.ToString("0.0").PadLeft(7) + " s  " + text);
                step("start - scope: " + (choice.SelectionOnly ? "selection (" + selCount + ")" : "whole model") + ", " +
                     (choice.Reset ? "reset" : choice.FixedColours ? "fixed colours" : "random colours"));

                var groups = new Dictionary<string, List<ModelItem>>(StringComparer.Ordinal);
                int noCategory = 0, total = 0;
                Dictionary<string, PaletteColor> palette = null;
                int reset = 0;
                // Progress bar with Cancel for every phase; the view repaints only after the command returns.
                Progress progress = NwApp.BeginProgress("Colour by Category", "Finding the items");
                System.Runtime.GCLatencyMode oldGc = System.Runtime.GCSettings.LatencyMode;
                try
                {
                    try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }

                    // 0. Whole model: re-use this session's search of the same document when its items are still valid.
                    bool reused = false;
                    if (!choice.SelectionOnly && !choice.SearchAgain && cached != null)
                    {
                        if (StillValid(cached))
                        {
                            foreach (var g in cached.Groups) groups[g.Key] = g.Value;
                            noCategory = cached.NoCategory;
                            total = cached.Found;
                            reused = true;
                            step("re-used the search of " + cached.Taken.ToString("HH:mm:ss") + " (" + total.ToString("N0") + " items, " + groups.Count +
                                 " categories; that search took " + cached.Seconds.ToString("0.0") + " s)");
                        }
                        else step("remembered search no longer valid (model reloaded?) - searching again");
                    }

                    // 1. Items in scope that carry Element > Category (whole model: one native Navisworks search, pruned
                    //    below each match so an element's own sub-parts are not counted again).
                    IEnumerable<ModelItem> items = new ModelItem[0];
                    if (reused) { }
                    else if (choice.SelectionOnly)
                    {
                        // files, layers and groups ("Select All") are opened, or the whole model would take one colour
                        List<ModelItem> picked = ElementCollector.CountContainers(sel) > 0
                            ? ElementCollector.Collect(doc, sel, (t, f) => progress.Update(0.15 * f), () => progress.IsCanceled).Parts : sel.Cast<ModelItem>().ToList();
                        items = picked;
                        total = picked.Count;
                    }
                    else
                    {
                        var search = new Search();
                        search.Selection.SelectAll();
                        search.Locations = SearchLocations.DescendantsAndSelf;
                        search.PruneBelowMatch = true;
                        search.SearchConditions.Add(SearchCondition.HasPropertyByDisplayName(Tab, Prop));
                        ModelItemCollection found = search.FindAll(doc, false);
                        var all = found.Cast<ModelItem>().ToList();
                        // files without any Revit element (IFC, DWG...): walked, coloured by IFC class, layer or kind of object
                        foreach (ModelItem file in FilesOf(doc))
                        {
                            var one = new List<ModelItem> { file };
                            var probe = ElementCollector.CollectBelow(one, (t, f) => { }, () => progress.IsCanceled, ElementDetail.Automatic, false, 50).Items;
                            if (probe.Count == 0 || probe.Any(SourceReader.HasRevitCategory)) continue;
                            var more = ElementCollector.CollectBelow(one, (t, f) => progress.Update(0.15 * f), () => progress.IsCanceled, ElementDetail.Automatic, false, 0).Parts;
                            step(SourceReader.FileOf(file) + ": not from Revit, " + more.Count.ToString("N0") + " element(s) found by walking the tree");
                            all.AddRange(more);
                        }
                        total = all.Count;
                        items = all;
                    }
                    if (!reused) step("found " + total.ToString("N0") + " item(s)");
                    progress.Update(0.15);

                    // 2. Group by category value (direct text read; the panel formatter only for non-text values).
                    int i = 0;
                    foreach (ModelItem it in items)
                    {
                        if ((++i & 511) == 0)
                        {
                            if (progress.IsCanceled) throw new ExportCanceledException();
                            progress.Update(0.15 + 0.55 * i / Math.Max(1, total));
                        }
                        string cat = SourceReader.CategoryOf(it);
                        if (cat.Length == 0) { noCategory++; continue; }
                        List<ModelItem> g;
                        if (!groups.TryGetValue(cat, out g)) { g = new List<ModelItem>(); groups[cat] = g; }
                        g.Add(it);
                    }
                    if (!reused)
                    {
                        step("grouped into " + groups.Count + " categor(ies); without a category: " + noCategory.ToString("N0"));
                        if (!choice.SelectionOnly && groups.Count > 0)
                            _cache = new SearchCache
                            {
                                Key = key, Groups = new Dictionary<string, List<ModelItem>>(groups, StringComparer.Ordinal),
                                Found = total, NoCategory = noCategory, Taken = DateTime.Now, Seconds = watch.Elapsed.TotalSeconds
                            };
                    }

                    // 3. One override (or reset) call per category, all inside one Navisworks transaction (when the API
                    //    offers it) so Navisworks refreshes once at the end instead of after every category.
                    if (groups.Count > 0)
                    {
                        object tx = BeginTransaction(doc, choice.Reset ? "AVA Tools - reset category colours" : "AVA Tools - colour by category");
                        step(tx != null ? "one transaction for all categories" : "no transaction API - one refresh per category");
                        try
                        {
                            if (choice.Reset)
                                reset = Reset(doc, groups.Values, progress, step);
                            else
                            {
                                palette = CategoryPalette.Assign(groups.Keys, choice.FixedColours, Environment.TickCount);
                                int k = 0;
                                foreach (var g in groups.OrderByDescending(x => x.Value.Count))
                                {
                                    if (progress.IsCanceled) throw new ExportCanceledException();
                                    PaletteColor c = palette[g.Key];
                                    doc.Models.OverridePermanentColor(g.Value, new NwColor(c.R / 255.0, c.G / 255.0, c.B / 255.0));
                                    step("coloured " + g.Key + " (" + g.Value.Count.ToString("N0") + ") " + c.Hex);
                                    progress.Update(0.70 + 0.30 * ++k / groups.Count);
                                }
                            }
                        }
                        finally
                        {
                            // Committed also after Cancel: the categories coloured so far stay coloured (as the message says).
                            EndTransaction(tx);
                            if (tx != null) step("transaction committed");
                        }
                    }
                }
                finally
                {
                    NwApp.EndProgress();
                    try { System.Runtime.GCSettings.LatencyMode = oldGc; } catch { }
                    step("end");
                    WriteLog(log);
                }

                if (groups.Count == 0)
                {
                    ExportCommand.Warn("No item with a category, IFC class, layer or object type was found in scope.");
                    return 0;
                }
                if (choice.Reset)
                {
                    ExportCommand.Warn(reset >= 0
                        ? "Override colours removed from " + reset.ToString("N0") + " item(s) in " + groups.Count + " categor(ies)."
                        : "This Navisworks version does not offer a per-item reset to the plugin.\n\nUse Home > Project > Reset All > Appearances " +
                          "(this also removes any other colour overrides in the file).");
                    return 0;
                }
                var legend = groups.Select(g => new LegendRow { Category = g.Key, Items = g.Value.Count, Color = palette[g.Key] })
                                   .OrderBy(r => r.Category, StringComparer.OrdinalIgnoreCase).ToList();
                LegendForm.ShowLegend(legend, choice, noCategory);
                return 0;
            }
            catch (ExportCanceledException)
            {
                ExportCommand.Warn("Canceled. Categories coloured before Cancel keep their colour - use Reset colours to remove them.\n\nLog: " + LogPath);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Colour by Category failed:\n\n" + ex.GetType().Name + ": " + ex.Message, "Colour by Category",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return -1;
            }
        }

        /// <summary>The innermost file nodes (a file that only holds other files is replaced by them).</summary>
        private static List<ModelItem> FilesOf(Document doc)
        {
            var files = new List<ModelItem>();
            Action<ModelItem> add = null;
            add = f =>
            {
                var kids = ObjectRules.KidsOf(f);
                var inner = kids.Where(ObjectRules.IsFile).ToList();
                if (inner.Count > 0 && inner.Count == kids.Count) foreach (var k in inner) add(k);
                else files.Add(f);
            };
            foreach (Model m in doc.Models)
            {
                ModelItem r = m.RootItem;
                if (r != null && r.Parent == null && !files.Contains(r)) add(r);
            }
            return files;
        }

        /// <summary>Identifies the open document and its model files; a different key = search again.</summary>
        internal static string DocumentKey(Document doc)
        {
            try
            {
                var sb = new StringBuilder(doc.FileName ?? "");
                sb.Append('|').Append(doc.Models.Count);
                foreach (Model m in doc.Models) sb.Append('|').Append(m.FileName);
                return sb.ToString();
            }
            catch
            {
                return Guid.NewGuid().ToString();   // unknown document state: never re-use
            }
        }

        /// <summary>The remembered items still answer (a reloaded model invalidates them).</summary>
        private static bool StillValid(SearchCache c)
        {
            try
            {
                foreach (var g in c.Groups)
                {
                    if (g.Value.Count == 0) continue;
                    // Touching a stale item throws; an element always has a parent node in the tree.
                    ModelItem first = g.Value[0], last = g.Value[g.Value.Count - 1];
                    if (first.Parent == null || last.Parent == null) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Document.BeginTransaction(name) by reflection (absent in some API versions); null when unavailable.</summary>
        internal static object BeginTransaction(Document doc, string name)
        {
            try
            {
                var m = doc.GetType().GetMethod("BeginTransaction", new[] { typeof(string) });
                return m == null ? null : m.Invoke(doc, new object[] { name });
            }
            catch
            {
                return null;
            }
        }

        internal static void EndTransaction(object tx)
        {
            if (tx == null) return;
            try { var commit = tx.GetType().GetMethod("Commit", Type.EmptyTypes); if (commit != null) commit.Invoke(tx, null); } catch { }
            try { var d = tx as IDisposable; if (d != null) d.Dispose(); } catch { }
        }

        private static string LogPath
        {
            get
            {
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AVA Tools", "CategoryParameterExport", "colour-by-category.log.txt");
            }
        }

        /// <summary>Phase timings of the last run (overwritten each run) - shows where the time goes on a large model.</summary>
        private static void WriteLog(StringBuilder log)
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath));
                System.IO.File.WriteAllText(LogPath, "Colour by Category - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " - plugin " +
                                            ExportCommand.Version() + Environment.NewLine + log, new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }

        /// <summary>
        /// Removes the permanent overrides from these items only (DocumentModels.ResetPermanentMaterials, called by
        /// reflection so a Navisworks version without it still runs). Returns the item count, or -1 when unavailable.
        /// </summary>
        private static int Reset(Document doc, ICollection<List<ModelItem>> groups, Progress progress, Action<string> step)
        {
            var models = doc.Models;
            var m = models.GetType().GetMethods().FirstOrDefault(x => x.Name == "ResetPermanentMaterials" && x.GetParameters().Length == 1);
            if (m == null) { step("ResetPermanentMaterials not available"); return -1; }
            int n = 0, k = 0;
            foreach (var g in groups)
            {
                if (progress.IsCanceled) throw new ExportCanceledException();
                m.Invoke(models, new object[] { g });
                n += g.Count;
                progress.Update(0.70 + 0.30 * ++k / groups.Count);
            }
            step("reset " + n.ToString("N0") + " item(s)");
            return n;
        }
    }
}

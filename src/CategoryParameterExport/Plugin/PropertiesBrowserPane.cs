using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NwApp = Autodesk.Navisworks.Api.Application;
using WinControl = System.Windows.Forms.Control;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// 'AVA Properties Browser' dock pane (AVA Tools > Browse > Properties Browser). One full scan builds the
    /// tab > property > value index in memory; the panel then expands, filters and selects without searching the model.
    /// The scan lives for the Navisworks session (closing and reopening the panel keeps it); nothing is written to the model.
    /// </summary>
    [Plugin(PluginName, PluginDeveloper, DisplayName = "AVA Properties Browser",
        ToolTip = "Browse every property tab, property and value of the model from one scan; click a value to select its items")]
    // FixedSize = false: without it Navisworks keeps the control at its own size in the pane's corner (1.12.0 / 1.12.1).
    // AutoScroll = false: the panel scrolls itself below its minimum, so the pane must not add a second set of bars.
    [DockPanePlugin(380, 640, FixedSize = false, AutoScroll = false, MinimumWidth = 240, MinimumHeight = 340)]
    public class PropertiesBrowserPane : DockPanePlugin
    {
        public const string PluginName = "AvaPropertiesBrowser";
        public const string PluginDeveloper = "AVAT";

        /// <summary>Id Navisworks gives this plugin (name.developer) - used by the ribbon button to show / hide the pane.</summary>
        public const string PluginId = PluginName + "." + PluginDeveloper;

        private sealed class ScanState
        {
            public PropertyBrowserIndex Index;
            public List<ModelItem> Items;     // item id n of the index = Items[n]
            public string DocumentKey;
            public string Info;
        }

        // Session state: survives the pane being closed and reopened (Navisworks destroys and recreates the control).
        private static ScanState _state;

        public override WinControl CreateControlPane()
        {
            var ctrl = new PropertiesBrowserControl(new Host()) { Size = new System.Drawing.Size(380, 640) };   // = preferred pane size
            ctrl.CreateControl();
            return ctrl;
        }

        public override void DestroyControlPane(WinControl pane)
        {
            try { if (pane != null) pane.Dispose(); } catch { }
        }

        private sealed class Host : IPropertiesBrowserHost
        {
            public PropertyBrowserIndex Index { get { return _state == null ? null : _state.Index; } }

            public string ScanInfo { get { return _state == null ? "" : _state.Info; } }

            public int SelectionCount()
            {
                try
                {
                    Document doc = NwApp.ActiveDocument;
                    if (doc == null || doc.IsClear) return 0;
                    var sel = doc.CurrentSelection.SelectedItems;
                    return sel == null ? 0 : sel.Count;
                }
                catch
                {
                    return 0;
                }
            }

            public string Stale()
            {
                if (_state == null) return null;
                try
                {
                    Document doc = NwApp.ActiveDocument;
                    if (doc == null || doc.IsClear) return "No model is open.";
                    return ColorByCategoryCommand.DocumentKey(doc) == _state.DocumentKey
                        ? null
                        : "Another model is open, or files were appended or removed since the scan.";
                }
                catch (Exception ex)
                {
                    return "The model could not be checked (" + ex.GetType().Name + ").";
                }
            }

            public bool Scan(bool selectionOnly)
            {
                Document doc = NwApp.ActiveDocument;
                if (doc == null || doc.IsClear)
                {
                    ExportCommand.Warn("Open a model first.");
                    return false;
                }
                ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
                if (selectionOnly && (sel == null || sel.Count == 0))
                {
                    ExportCommand.Warn("Select items first, or scan the whole model.");
                    return false;
                }
                if (selectionOnly && sel.Count > LargeSelection)
                {
                    // Clicking a property in the Selection Tree's Properties tab selects every item that carries it -
                    // often every element. Checking that selection first costs more than reading the whole model.
                    var answer = System.Windows.Forms.MessageBox.Show(
                        N(sel.Count) + " items are selected (a property chosen in the Selection Tree's Properties tab selects every item " +
                        "that carries it).\n\nWith a selection this large, scanning the whole model is faster and gives the same " +
                        "values plus the rest of the model.\n\nYes = scan the whole model\nNo = scan only the selected branches",
                        "AVA Properties Browser", System.Windows.Forms.MessageBoxButtons.YesNoCancel, System.Windows.Forms.MessageBoxIcon.Question);
                    if (answer == System.Windows.Forms.DialogResult.Cancel) return false;
                    if (answer == System.Windows.Forms.DialogResult.Yes) selectionOnly = false;
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                var index = new PropertyBrowserIndex();
                var items = new List<ModelItem>();
                TreeExportInput read;
                Progress progress = NwApp.BeginProgress("AVA Properties Browser", "Reading every property once");
                try
                {
                    Func<bool> canceled = () => progress.IsCanceled;
                    Action<string, double> report = (text, frac) => progress.Update(Math.Max(0.0, Math.Min(1.0, frac / 0.6)));
                    read = SelectionTreeReader.ReadProperties(doc, sel, selectionOnly, index, items.Add, report, canceled);
                }
                catch (ExportCanceledException)
                {
                    Release(items);
                    ExportCommand.Warn("Scan canceled. The previous scan (if any) is kept.");
                    return false;
                }
                catch (Exception ex)
                {
                    Release(items);
                    WriteLog(null, null, ex);
                    ExportCommand.Warn("Scan failed: " + ex.GetType().Name + ": " + ex.Message + "\n\nDetails: " + LogPath);
                    return false;
                }
                finally
                {
                    NwApp.EndProgress();
                }
                watch.Stop();

                var old = _state;
                _state = new ScanState
                {
                    Index = index,
                    Items = items,
                    DocumentKey = ColorByCategoryCommand.DocumentKey(doc),
                    Info = N(index.Items) + " item(s), " + N(index.PropertyCount) + " propert(ies) - " +
                           (selectionOnly ? "selected branches (" + N(sel.Count) + " selected)" : "whole model") +
                           ", scanned " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + " in " + ExportCommand.Elapsed(watch.Elapsed) +
                           (read.FailedReads.Count > 0 ? "; " + N(read.FailedReads.Count) + " item(s) could not be read (see log)" : "")
                };
                if (old != null) Release(old.Items);
                WriteLog(read, _state, null);
                return true;
            }

            public int Select(IList<int> itemIds, bool add, out string error)
            {
                error = null;
                var state = _state;
                if (state == null) { error = "Nothing scanned."; return -1; }
                try
                {
                    Document doc = NwApp.ActiveDocument;
                    if (doc == null || doc.IsClear) { error = "No model is open."; return -1; }
                    var target = new ModelItemCollection();
                    var seen = new HashSet<ModelItem>();
                    if (add)
                    {
                        var current = doc.CurrentSelection.SelectedItems;
                        if (current != null)
                            foreach (ModelItem it in current)
                                if (seen.Add(it)) target.Add(it);
                    }
                    foreach (int id in itemIds)
                    {
                        if (id < 0 || id >= state.Items.Count) continue;
                        ModelItem it = state.Items[id];
                        if (seen.Add(it)) target.Add(it);
                    }
                    doc.CurrentSelection.CopyFrom(target);
                    return seen.Count;
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                    return -1;
                }
            }
        }

        private static void Release(List<ModelItem> items)
        {
            if (items == null) return;
            foreach (var it in items)
            {
                try { ((IDisposable)it).Dispose(); } catch { }
            }
            items.Clear();
        }

        /// <summary>Above this many selected items the scan offers the whole model instead.</summary>
        private const int LargeSelection = 5000;

        private static string N(int n)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string LogPath
        {
            get
            {
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AVA Tools", "CategoryParameterExport", "properties-browser.log.txt");
            }
        }

        /// <summary>Last scan only (overwritten each scan): counts, read speed, failed items.</summary>
        private static void WriteLog(TreeExportInput read, ScanState state, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("AVA Properties Browser - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " - plugin " + ExportCommand.Version());
                if (state != null) sb.AppendLine("Scan: " + state.Info);
                if (state != null) sb.AppendLine("Items kept for selection: " + N(state.Items.Count) + "; items with properties: " + N(state.Index.ItemsWithProperties));
                if (read != null)
                {
                    foreach (var d in read.Diagnostics) sb.AppendLine("Read speed: " + d);
                    foreach (var f in read.FailedReads) sb.AppendLine("FAILED " + f);
                }
                if (ex != null) sb.AppendLine("ERROR " + ex);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath));
                System.IO.File.WriteAllText(LogPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // logging must never mask the real outcome
            }
        }

        /// <summary>
        /// Shows or hides the pane (ribbon button). Navisworks API members reached by reflection
        /// (Application.Plugins.FindPlugin, PluginRecord.LoadedPlugin / LoadPlugin, DockPanePlugin.Visible) so a
        /// version that names them differently still builds; false + <paramref name="error"/> (naming the step) when not found.
        /// </summary>
        internal static bool Toggle(out string error)
        {
            error = null;
            string step = "Application.Plugins";
            try
            {
                object plugins = Get(typeof(NwApp), null, "Plugins");
                step = "FindPlugin(\"" + PluginId + "\")";
                MethodInfo find = plugins == null ? null : plugins.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "FindPlugin" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                object record = find == null ? null : find.Invoke(plugins, new object[] { PluginId });
                if (record == null) { error = "Navisworks did not find the plugin (" + step + ")."; return false; }
                step = "PluginRecord.LoadedPlugin";
                object loaded = Get(record.GetType(), record, "LoadedPlugin");
                if (loaded == null)
                {
                    step = "PluginRecord.LoadPlugin";
                    MethodInfo load = record.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "LoadPlugin" && m.GetParameters().Length == 0);
                    if (load != null) load.Invoke(record, null);
                    step = "PluginRecord.LoadedPlugin";
                    loaded = Get(record.GetType(), record, "LoadedPlugin");
                }
                if (loaded == null) { error = "The pane could not be loaded (" + step + ")."; return false; }
                step = "DockPanePlugin.Visible";
                PropertyInfo read = Prop(loaded.GetType(), "Visible", false, false);
                PropertyInfo write = Prop(loaded.GetType(), "Visible", false, true);
                if (read == null || write == null) { error = "The pane has no Visible switch (" + step + ")."; return false; }
                write.SetValue(loaded, !(bool)read.GetValue(loaded, null), null);
                return true;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                error = inner.GetType().Name + " at " + step + ": " + inner.Message;
                return false;
            }
        }

        private static object Get(Type type, object target, string name)
        {
            PropertyInfo p = Prop(type, name, target == null, false);
            return p == null ? null : p.GetValue(target, null);
        }

        /// <summary>
        /// Public property by name, most-derived declaration first. Type.GetProperty(name) throws AmbiguousMatchException
        /// when a derived class redeclares the property ('new'), as the Navisworks plugin classes do (1.12.0 ribbon error).
        /// </summary>
        private static PropertyInfo Prop(Type type, string name, bool isStatic, bool writable)
        {
            BindingFlags flags = BindingFlags.Public | BindingFlags.DeclaredOnly | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            for (Type t = type; t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperties(flags).FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0 &&
                                                                         (writable ? x.CanWrite && x.GetSetMethod() != null : x.CanRead));
                if (p != null) return p;
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AvaTools.CategoryParameterExport.Core;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Reads every property tab of every selected item into the Navisworks-independent
    /// model. Must run on the Navisworks UI thread (the API is not thread-safe).
    /// </summary>
    internal static class NavisworksElementReader
    {
        // Fast-mode verification sample: first N fast values of each type, then every Kth.
        private const long VerifyFirst = 500;
        private const long VerifyEvery = 50;
        private const int MaxMismatchSamples = 50;

        // Per-run timing accumulators (Stopwatch ticks); the reader runs on one thread.
        private static long _tTabs, _tFormatter, _tFast;

        /// <summary>Exactly the selected items (DataTools Link Table): reading reports 0 - 0.05 of the caller's bar, as before.</summary>
        public static ExportInput Read(Document doc, ModelItemCollection selection, RunOptions opts,
            Action<string, double> progress, Func<bool> canceled)
        {
            var items = new List<ModelItem>(selection.Count);
            foreach (ModelItem m in selection) items.Add(m);
            return Read(doc, items, opts, (t, f) => progress(t, 0.05 * f), canceled);
        }

        /// <summary>
        /// Reads every property tab of <paramref name="items"/> (selection order or tree order). <paramref name="progress"/>
        /// receives 0..1 of the reading phase - reading is most of an export, so the caller gives it most of the bar.
        /// </summary>
        public static ExportInput Read(Document doc, IList<ModelItem> items, RunOptions opts,
            Action<string, double> progress, Func<bool> canceled)
        {
            var readWatch = System.Diagnostics.Stopwatch.StartNew();
            // Tab names, property names and short values repeat on thousands of elements: one string each instead of one per
            // element keeps the memory of a 60,000-element read down and leaves the garbage collector less to do.
            var pool = new Dictionary<string, string>(StringComparer.Ordinal);
            _tTabs = _tFormatter = _tFast = 0;
            SourceReader.Reset();
            ParameterScope scope = opts.Scope;
            bool fast = opts.FastMode;
            var input = new ExportInput();
            input.Scope = scope;
            input.FastMode = fast;
            input.VerifyAll = fast && opts.VerifyAll;
            HashSet<ParameterKey> selected = scope == ParameterScope.SelectedParameters ? opts.SelectedParameters : null;
            if (scope == ParameterScope.SelectedParameters && (selected == null || selected.Count == 0))
                throw new InvalidOperationException("No parameters were selected.");
            long lookupOnlyValues = 0;
            input.SelectionSize = items.Count;
            input.DocumentUnits = SafeDocUnits(doc);
            input.DisplayUnitsNote = DisplayUnitsNote();

            // Model-unit cache: one lookup per model root instead of an ancestor walk per property.
            var unitCache = new Dictionary<ModelItem, Units?>();
            var stats = new Dictionary<VariantDataType, FormatStat>();
            int panelSets = 0, allSetsFallback = 0;
            int i = 0;
            int total = Math.Max(1, items.Count);
            foreach (ModelItem item in items)
            {
                i++;
                if ((i & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress("Reading item " + i.ToString("N0", CultureInfo.InvariantCulture) + " of " +
                             total.ToString("N0", CultureInfo.InvariantCulture), (double)i / total);
                }

                var rec = new ElementRecord(i);
                try
                {
                    string unitSource;
                    Units? units = ResolveUnits(item, doc, unitCache, out unitSource);
                    rec.UnitSource = unitSource;

                    bool usedPanel;
                    rec.Sets.AddRange(ReadTabs(item, units, scope, selected, fast, input, stats, pool, ref lookupOnlyValues, out usedPanel));
                    if (!HasRevitCategory(rec.Sets))
                    {
                        // Not from Revit: 'Element tab only' would leave the row empty, so every tab is exported; the 'AVA Source'
                        // tab gives the element its category, type and place in the tree.
                        if (scope == ParameterScope.ElementTabOnly && !rec.Sets.Exists(x => x.Exported && IsElementTab(x.TabName)))
                        {
                            rec.Sets.Clear();
                            long none = 0;
                            rec.Sets.AddRange(ReadTabs(item, units, ParameterScope.AllTabs, null, fast, input, stats, pool, ref none, out usedPanel));
                        }
                        AddSource(item, units, rec, scope == ParameterScope.SelectedParameters, selected, pool);
                        input.OtherSources++;
                    }
                    else
                    {
                        var type = SourceReader.TypeTabsOf(item, node =>
                        {
                            bool panel;
                            long count = 0;
                            var tabs = ReadTabs(node, units, scope, selected, fast, input, stats, pool, ref count, out panel);
                            tabs.RemoveAll(t => !SourceRules.IsTypeTab(t.TabName) || t.Props.Count == 0);
                            return tabs;
                        });
                        if (type != null) { rec.Sets.AddRange(type); input.TypeFromNode++; }
                    }
                    if (usedPanel) panelSets++; else allSetsFallback++;
                    input.Elements.Add(rec);
                }
                catch (ExportCanceledException) { throw; }
                catch (Exception ex)
                {
                    input.FailedReads.Add("Source Row #" + i + " (" + SafeName(item) + "): " + ex.GetType().Name + " - " + ex.Message);
                }
            }

            input.PropertySourceNote = panelSets + " element(s) read from the Properties-panel view (ModelItem.GetUserFilteredPropertyCategories); " +
                                       allSetsFallback + " element(s) fell back to every property set (ModelItem.PropertyCategories)" +
                                       (input.TypeFromNode > 0 ? "; " + input.TypeFromNode + " element(s) have no type tab of their own and take it from the type node above them in the tree" : "") +
                                       (scope != ParameterScope.AllTabs
                                           ? "; " + lookupOnlyValues + " value(s) from other tabs read only for the category rule / BOQ, not exported"
                                           : "");
            foreach (var kv in stats.OrderBy(k => k.Key.ToString(), StringComparer.Ordinal)) input.FormatStats.Add(kv.Value);

            double f = 1.0 / System.Diagnostics.Stopwatch.Frequency;
            input.Timings.Add(new KeyValuePair<string, double>("Read from Navisworks: total", readWatch.Elapsed.TotalSeconds));
            input.Timings.Add(new KeyValuePair<string, double>("  of which: fetching tab lists", _tTabs * f));
            input.Timings.Add(new KeyValuePair<string, double>("  of which: Navisworks formatter calls", _tFormatter * f));
            if (fast) input.Timings.Add(new KeyValuePair<string, double>("  of which: fast direct reads", _tFast * f));
            input.Timings.Add(new KeyValuePair<string, double>("  of which: other (property / value access, Navisworks objects, memory)",
                Math.Max(0, readWatch.Elapsed.TotalSeconds - (_tTabs + _tFormatter + (fast ? _tFast : 0)) * f)));
            return input;
        }

        /// <summary>The tabs of one item in the given scope; values needed only for the category rule and the BOQ come as hidden sets.</summary>
        private static List<PropertySet> ReadTabs(ModelItem item, Units? units, ParameterScope scope, HashSet<ParameterKey> selected, bool fast, ExportInput input,
            Dictionary<VariantDataType, FormatStat> stats, Dictionary<string, string> pool, ref long lookupOnlyValues, out bool usedPanel)
        {
            var sets = new List<PropertySet>();
            IDisposable tabOwner = null;
            long tt = System.Diagnostics.Stopwatch.GetTimestamp();
            IEnumerable<PropertyCategory> tabs = fast ? PanelCategoriesOnce(item, out usedPanel, out tabOwner) : PanelCategories(item, out usedPanel);
            _tTabs += System.Diagnostics.Stopwatch.GetTimestamp() - tt;
            try
            {
                foreach (PropertyCategory pc in tabs)
                {
                    try
                    {
                        // Names exactly as Navisworks shows them - no trimming.
                        string tabName = Intern(pool, pc.DisplayName ?? string.Empty);
                        var set = new PropertySet(tabName);                          // written to the sheets
                        var hidden = new PropertySet(tabName) { Exported = false };  // category rule / BOQ lookups only
                        bool full = scope == ParameterScope.AllTabs ||
                                    (scope == ParameterScope.ElementTabOnly &&
                                     string.Equals(tabName.Trim(), "Element", StringComparison.OrdinalIgnoreCase));
                        DataPropertyCollection props = pc.Properties;
                        try
                        {
                            foreach (DataProperty dp in props)
                            {
                                try
                                {
                                    string pname = Intern(pool, dp.DisplayName ?? string.Empty);
                                    bool export = full || (selected != null && selected.Contains(new ParameterKey(tabName, pname)));
                                    if (!export)
                                    {
                                        // Not exported: read only the few properties the category rule
                                        // and the BOQ need, so the BOQ stays identical in every scope.
                                        if (!BoqBuilder.RuleLookupNames.Contains(pname.Trim())) continue;
                                        lookupOnlyValues++;
                                    }
                                    VariantData v = dp.Value;
                                    try
                                    {
                                        (export ? set : hidden).Props.Add(ToPropValue(pname, v, units, stats, fast, input, pool));
                                    }
                                    finally
                                    {
                                        if (fast) SafeDispose(v);
                                    }
                                }
                                finally
                                {
                                    // Fast mode: release each Navisworks wrapper now instead of leaving
                                    // millions of finalizable objects for the garbage collector.
                                    if (fast) SafeDispose(dp);
                                }
                            }
                        }
                        finally
                        {
                            if (fast) SafeDispose(props);
                        }
                        if (full || set.Props.Count > 0) sets.Add(set);
                        if (hidden.Props.Count > 0) sets.Add(hidden);
                    }
                    finally
                    {
                        if (fast) SafeDispose(pc);
                    }
                }
            }
            finally
            {
                if (fast) SafeDispose(tabOwner);
            }
            return sets;
        }

        private static bool IsElementTab(string tab) { return string.Equals((tab ?? "").Trim(), "Element", StringComparison.OrdinalIgnoreCase); }

        private static bool HasRevitCategory(List<PropertySet> sets)
        {
            foreach (var s in sets)
                if (IsElementTab(s.TabName))
                    foreach (var p in s.Props)
                        if (string.Equals(p.Name.Trim(), "Category", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Text)) return true;
            return false;
        }

        /// <summary>The 'AVA Source' tab. With picked parameters only the picked ones are exported; the rest serve the category rule.</summary>
        private static void AddSource(ModelItem item, Units? units, ElementRecord rec, bool picked, HashSet<ParameterKey> selected, Dictionary<string, string> pool)
        {
            var text = new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
            if (picked) ReadPanelTabs(item, units, text);                    // the picked parameters alone may not hold the class or the type
            else
                foreach (var s in rec.Sets)
                {
                    var l = new List<KeyValuePair<string, string>>();
                    foreach (var p in s.Props) l.Add(new KeyValuePair<string, string>(p.Name, p.Text));
                    text.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(s.TabName, l));
                }
            var shown = new PropertySet(SourceRules.Tab);
            var hidden = new PropertySet(SourceRules.Tab) { Exported = false };
            foreach (var p in SourceRules.Build(SourceReader.PlaceOf(item), text))
                (picked && !selected.Contains(new ParameterKey(SourceRules.Tab, p.Key)) ? hidden : shown).Props.Add(new PropValue(p.Key, Intern(pool, p.Value), QuantityKind.None, null));
            if (shown.Props.Count > 0) rec.Sets.Add(shown);
            if (hidden.Props.Count > 0) rec.Sets.Add(hidden);
        }

        /// <summary>
        /// Lists every (tab, parameter) pair the Properties panel shows on the selected items, with the
        /// number of items carrying it, for the parameter picker. Reads names only (no values) and
        /// releases every Navisworks object immediately.
        /// </summary>
        public static List<FoundParameter> ScanParameters(IList<ModelItem> selection, Action<double> progress, Func<bool> canceled)
        {
            var found = new Dictionary<ParameterKey, FoundParameter>();
            var perItem = new HashSet<ParameterKey>();
            SourceReader.Reset();
            int i = 0, total = Math.Max(1, selection.Count);
            foreach (ModelItem item in selection)
            {
                i++;
                if ((i & 255) == 0)
                {
                    if (canceled()) throw new ExportCanceledException();
                    progress((double)i / total);
                }
                perItem.Clear();
                bool usedPanel;
                IDisposable owner = null;
                try
                {
                    foreach (PropertyCategory pc in PanelCategoriesOnce(item, out usedPanel, out owner))
                    {
                        try
                        {
                            string tab = pc.DisplayName ?? string.Empty;
                            DataPropertyCollection props = pc.Properties;
                            try
                            {
                                foreach (DataProperty dp in props)
                                {
                                    try
                                    {
                                        var key = new ParameterKey(tab, dp.DisplayName ?? string.Empty);
                                        if (!perItem.Add(key)) continue;
                                        FoundParameter info;
                                        if (!found.TryGetValue(key, out info))
                                        {
                                            info = new FoundParameter { Key = key, FirstSeen = found.Count };
                                            found[key] = info;
                                        }
                                        info.Elements++;
                                    }
                                    finally { SafeDispose(dp); }
                                }
                            }
                            finally { SafeDispose(props); }
                        }
                        finally { SafeDispose(pc); }
                    }
                    if (perItem.Contains(new ParameterKey("Element", "Category")))
                    {
                        var type = SourceReader.TypeTabsOf(item, node =>
                        {
                            var names = new List<string[]>();
                            ReadPanelValues(node, null, (tab, name, value) => { if (SourceRules.IsTypeTab(tab)) names.Add(new[] { tab, name }); });
                            return names;
                        });
                        if (type != null)
                            foreach (var t in type)
                            {
                                var key = new ParameterKey(t[0], t[1]);
                                FoundParameter info;
                                if (!perItem.Add(key)) continue;
                                if (!found.TryGetValue(key, out info)) found[key] = info = new FoundParameter { Key = key, FirstSeen = found.Count };
                                info.Elements++;
                            }
                    }
                    else
                        foreach (string name in new[] { SourceRules.ModelFile, SourceRules.Path, SourceRules.Layer, SourceRules.Storey, SourceRules.ObjectType, SourceRules.IfcClassName, SourceRules.Type })
                        {
                            var key = new ParameterKey(SourceRules.Tab, name);
                            FoundParameter info;
                            if (!found.TryGetValue(key, out info)) found[key] = info = new FoundParameter { Key = key, FirstSeen = found.Count };
                            info.Elements++;
                        }
                }
                catch (ExportCanceledException) { throw; }
                catch
                {
                    // An unreadable item is reported by the export itself; the scan just skips it.
                }
                finally { SafeDispose(owner); }
            }
            return found.Values.OrderBy(x => x.FirstSeen).ToList();
        }

        /// <summary>
        /// Fast mode: same tab set as <see cref="PanelCategories"/>, but the filtered collection is
        /// fetched and enumerated once (the full list is only touched when the filtered one is empty).
        /// </summary>
        private static IEnumerable<PropertyCategory> PanelCategoriesOnce(ModelItem item, out bool usedPanel, out IDisposable owner)
        {
            owner = null;
            try
            {
                var list = new List<PropertyCategory>();
                PropertyCategoryCollection filtered = item.GetUserFilteredPropertyCategories();
                owner = filtered;
                if (filtered != null) foreach (PropertyCategory pc in filtered) list.Add(pc);
                if (list.Count > 0)
                {
                    usedPanel = true;
                    return list;
                }
                if (filtered != null)
                {
                    using (var all = item.PropertyCategories)
                    {
                        if (!all.Any())
                        {
                            usedPanel = true;
                            return list;
                        }
                    }
                }
            }
            catch
            {
                // fall through
            }
            SafeDispose(owner);
            usedPanel = false;
            PropertyCategoryCollection full = item.PropertyCategories;
            owner = full;
            return full;
        }

        /// <summary>One shared instance per distinct short string (names, Yes / No, level and type names); long texts are kept as read.</summary>
        private static string Intern(Dictionary<string, string> pool, string s)
        {
            if (s == null || s.Length > 64) return s;
            string shared;
            if (pool.TryGetValue(s, out shared)) return shared;
            pool[s] = s;
            return s;
        }

        private static void SafeDispose(IDisposable d)
        {
            if (d == null) return;
            try { d.Dispose(); } catch { }
        }

        /// <summary>
        /// The property tabs the Navisworks Properties panel shows for this item (respects the
        /// user's panel settings, e.g. internal properties on/off). Falls back to every set when
        /// the filtered call fails or returns nothing while the item does carry properties.
        /// </summary>
        private static IEnumerable<PropertyCategory> PanelCategories(ModelItem item, out bool usedPanel)
        {
            try
            {
                PropertyCategoryCollection filtered = item.GetUserFilteredPropertyCategories();
                if (filtered != null && (filtered.Any() || !item.PropertyCategories.Any()))
                {
                    usedPanel = true;
                    return filtered;
                }
            }
            catch
            {
                // fall through
            }
            usedPanel = false;
            return item.PropertyCategories;
        }

        // ------------------------------------------------------------------ Properties view of the Selection Tree
        /// <summary>The same as a list of tabs (consecutive values of one tab together).</summary>
        internal static void ReadPanelTabs(ModelItem item, Units? units, List<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            string lastTab = null;
            List<KeyValuePair<string, string>> current = null;
            ReadPanelValues(item, units, (tab, name, value) =>
            {
                if (current == null || !string.Equals(tab, lastTab, StringComparison.Ordinal))
                {
                    current = new List<KeyValuePair<string, string>>();
                    sets.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(tab, current));
                    lastTab = tab;
                }
                current.Add(new KeyValuePair<string, string>(name, value));
            });
        }

        /// <summary>The names of the tabs the Properties panel shows for an item (no values are read).</summary>
        internal static List<string> TabNames(ModelItem item)
        {
            var names = new List<string>();
            bool usedPanel;
            IDisposable owner = null;
            try
            {
                foreach (PropertyCategory pc in PanelCategoriesOnce(item, out usedPanel, out owner))
                {
                    try { names.Add(pc.DisplayName ?? string.Empty); }
                    finally { SafeDispose(pc); }
                }
            }
            catch { }
            finally { SafeDispose(owner); }
            return names;
        }

        /// <summary>
        /// Every (tab, property, value text) the Properties panel shows for one item, values formatted exactly as
        /// <see cref="ToPropValue"/> does (Navisworks' panel formatter; typed quantities never without a unit).
        /// Releases every Navisworks wrapper it creates. Returns false when the tab list could not be read.
        /// </summary>
        internal static bool ReadPanelValues(ModelItem item, Units? units, Action<string, string, string> add)
        {
            bool usedPanel;
            IDisposable owner = null;
            try
            {
                foreach (PropertyCategory pc in PanelCategoriesOnce(item, out usedPanel, out owner))
                {
                    try
                    {
                        string tab = pc.DisplayName ?? string.Empty;
                        DataPropertyCollection props = pc.Properties;
                        try
                        {
                            foreach (DataProperty dp in props)
                            {
                                try
                                {
                                    VariantData v = dp.Value;
                                    try { add(tab, dp.DisplayName ?? string.Empty, PanelText(v, units)); }
                                    finally { SafeDispose(v); }
                                }
                                finally { SafeDispose(dp); }
                            }
                        }
                        finally { SafeDispose(props); }
                    }
                    finally { SafeDispose(pc); }
                }
                return true;
            }
            finally { SafeDispose(owner); }
        }

        /// <summary>Panel text of one value (same rules as the category export, without the statistics).</summary>
        internal static string PanelText(VariantData v, Units? units)
        {
            if (v == null) return "";
            int path;
            string text = FormatWithNavisworks(v, units, out path) ?? Fallback(v, units);
            QuantityKind kind = QuantityKind.None;
            double? raw = null;
            try
            {
                switch (v.DataType)
                {
                    case VariantDataType.DoubleLength: kind = QuantityKind.Length; if (units.HasValue) raw = v.ToDoubleLength() * ToMeters(units.Value); break;
                    case VariantDataType.DoubleArea: kind = QuantityKind.Area; if (units.HasValue) raw = v.ToDoubleArea() * Math.Pow(ToMeters(units.Value), 2); break;
                    case VariantDataType.DoubleVolume: kind = QuantityKind.Volume; if (units.HasValue) raw = v.ToDoubleVolume() * Math.Pow(ToMeters(units.Value), 3); break;
                    case VariantDataType.DoubleAngle: kind = QuantityKind.Angle; raw = v.ToDoubleAngle() * 180.0 / Math.PI; break;
                }
            }
            catch { raw = null; }
            if (kind != QuantityKind.None && raw.HasValue)
            {
                ParsedQuantity q;
                if (string.IsNullOrWhiteSpace(text) || (QuantityParser.TryParse(text, out q) && q.IsBare))
                    text = raw.Value.ToString("0.000", CultureInfo.CurrentCulture) + (kind == QuantityKind.Angle ? "°" : " " + QuantityParser.SiUnitLabel(kind));
            }
            return text ?? "";
        }

        /// <summary>Model unit of an item: its own model, else the nearest ancestor's, else the document's.</summary>
        internal static Units? UnitsOf(ModelItem item, Document doc)
        {
            try
            {
                for (ModelItem cur = item; cur != null; cur = cur.Parent)
                    if (cur.HasModel && cur.Model != null) return cur.Model.Units;
            }
            catch { }
            try { return doc.Units; } catch { return null; }
        }

        // ------------------------------------------------------------------ values
        /// <summary>
        /// Text exactly as the Properties panel shows it, for every data type: Navisworks' own
        /// formatter first (LcOaData.ConvertAndPrettyPrint: model unit -> display units, radians ->
        /// display angle unit, unit label on), then LcOaData.PrettyPrint, then a per-type fallback.
        /// </summary>
        private static PropValue ToPropValue(string name, VariantData v, Units? units, Dictionary<VariantDataType, FormatStat> stats,
            bool fast, ExportInput input, Dictionary<string, string> pool)
        {
            if (v == null) return new PropValue(name, "", QuantityKind.None, null);
            VariantDataType type = v.DataType;
            FormatStat st;
            if (!stats.TryGetValue(type, out st)) { st = new FormatStat { DataType = type.ToString() }; stats[type] = st; }
            st.Values++;

            // ---- Fast mode: direct typed read for plain text / integers / yes-no, with verification.
            if (fast && !st.FastDisabled)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                string ft;
                bool ok = TryFast(v, type, out ft);
                _tFast += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                if (ok)
                {
                    long n = st.FastPath++;
                    string outText = ft;
                    if (input.VerifyAll || n < VerifyFirst || n % VerifyEvery == 0)
                    {
                        int vp;
                        string panel = FormatWithNavisworks(v, units, out vp);
                        st.FastVerified++;
                        if (panel != null && !string.Equals(panel, ft, StringComparison.Ordinal))
                        {
                            // Never trust the fast path for this type again in this run.
                            st.FastMismatches++;
                            st.FastDisabled = true;
                            outText = panel;
                            if (input.FastMismatchSamples.Count < MaxMismatchSamples)
                                input.FastMismatchSamples.Add(type + " | " + name + " | fast: \"" + ft + "\" | Navisworks: \"" + panel + "\"");
                        }
                    }
                    return new PropValue(name, Intern(pool, outText), QuantityKind.None, null);
                }
            }

            int path;
            string text = FormatWithNavisworks(v, units, out path);
            if (text == null) { text = Fallback(v, units); path = 3; }

            // Independent raw value for the Check sheet cross-check.
            QuantityKind kind = QuantityKind.None;
            double? raw = null;
            try
            {
                switch (type)
                {
                    case VariantDataType.DoubleLength: kind = QuantityKind.Length; if (units.HasValue) raw = v.ToDoubleLength() * ToMeters(units.Value); break;
                    case VariantDataType.DoubleArea: kind = QuantityKind.Area; if (units.HasValue) raw = v.ToDoubleArea() * Math.Pow(ToMeters(units.Value), 2); break;
                    case VariantDataType.DoubleVolume: kind = QuantityKind.Volume; if (units.HasValue) raw = v.ToDoubleVolume() * Math.Pow(ToMeters(units.Value), 3); break;
                    case VariantDataType.DoubleAngle: kind = QuantityKind.Angle; raw = v.ToDoubleAngle() * 180.0 / Math.PI; break;
                }
            }
            catch { raw = null; }

            // Never emit a typed quantity without its unit: a bare number would later be taken
            // for Revit-internal feet. Re-format from the raw value instead (counted as fallback).
            if (kind != QuantityKind.None && raw.HasValue)
            {
                ParsedQuantity q;
                bool bare = string.IsNullOrWhiteSpace(text) || (QuantityParser.TryParse(text, out q) && q.IsBare);
                if (bare)
                {
                    text = raw.Value.ToString("0.000", CultureInfo.CurrentCulture) +
                           (kind == QuantityKind.Angle ? "°" : " " + QuantityParser.SiUnitLabel(kind));
                    path = 3;
                }
            }

            if (path == 1) st.PanelFormatter++; else if (path == 2) st.PrettyPrint++; else st.Fallback++;
            return new PropValue(name, Intern(pool, text), kind, raw);
        }

        /// <summary>
        /// Navisworks' own Properties-panel formatting: ConvertAndPrettyPrint (path 1), else
        /// PrettyPrint (path 2). Returns null when both fail.
        /// </summary>
        private static string FormatWithNavisworks(VariantData v, Units? units, out int path)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (units.HasValue)
                {
                    try
                    {
                        string s;
                        if (LcOaData.ConvertAndPrettyPrint(v, units.Value, LcOaUnitAngular.eRADIANS, out s, true) && s != null) { path = 1; return s; }
                    }
                    catch { }
                }
                try
                {
                    string s;
                    if (LcOaData.PrettyPrint(v, out s, true) && s != null) { path = 2; return s; }
                }
                catch { }
                path = 3;
                return null;
            }
            finally
            {
                _tFormatter += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            }
        }

        /// <summary>
        /// Fast mode direct read. Only types whose panel text is the plain value: text and
        /// identifiers without control characters (the panel flattens line breaks, so those go
        /// through the formatter), integers, yes/no. Everything else returns false.
        /// </summary>
        private static bool TryFast(VariantData v, VariantDataType type, out string text)
        {
            text = null;
            try
            {
                switch (type)
                {
                    case VariantDataType.DisplayString: text = v.ToDisplayString(); return text != null && !HasControlChar(text);
                    case VariantDataType.IdentifierString: text = v.ToIdentifierString(); return text != null && !HasControlChar(text);
                    case VariantDataType.Int32: text = v.ToInt32().ToString(CultureInfo.InvariantCulture); return true;
                    case VariantDataType.Int64: text = v.ToInt64().ToString(CultureInfo.InvariantCulture); return true;
                    case VariantDataType.Nat32: text = v.ToNat32().ToString(CultureInfo.InvariantCulture); return true;
                    case VariantDataType.Nat64: text = v.ToNat64().ToString(CultureInfo.InvariantCulture); return true;
                    case VariantDataType.Boolean: text = v.ToBoolean() ? "Yes" : "No"; return true;
                    default: return false;
                }
            }
            catch
            {
                text = null;
                return false;
            }
        }

        private static bool HasControlChar(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x20 || c == 0x7F) return true;
            }
            return false;
        }

        /// <summary>Per-type formatting, used only when both Navisworks formatters fail.</summary>
        private static string Fallback(VariantData v, Units? units)
        {
            try
            {
                switch (v.DataType)
                {
                    case VariantDataType.None: return "";
                    case VariantDataType.DisplayString: return v.ToDisplayString();
                    case VariantDataType.IdentifierString: return v.ToIdentifierString();
                    case VariantDataType.Boolean: return v.ToBoolean() ? "Yes" : "No";
                    case VariantDataType.Int32: return v.ToInt32().ToString(CultureInfo.CurrentCulture);
                    case VariantDataType.Int64: return v.ToInt64().ToString(CultureInfo.CurrentCulture);
                    case VariantDataType.Nat32: return v.ToNat32().ToString(CultureInfo.CurrentCulture);
                    case VariantDataType.Nat64: return v.ToNat64().ToString(CultureInfo.CurrentCulture);
                    case VariantDataType.Double: return v.ToDouble().ToString("0.000", CultureInfo.CurrentCulture);
                    case VariantDataType.DateTime: return v.ToDateTime().ToString(CultureInfo.CurrentCulture);
                    case VariantDataType.NamedConstant:
                        {
                            var nc = v.ToNamedConstant();
                            return nc == null ? "" : (!string.IsNullOrEmpty(nc.DisplayName) ? nc.DisplayName : nc.Name);
                        }
                    case VariantDataType.Point3D:
                        {
                            var p = v.ToPoint3D();
                            return Num(p.X) + ", " + Num(p.Y) + ", " + Num(p.Z);
                        }
                    case VariantDataType.Point2D:
                        {
                            var p = v.ToPoint2D();
                            return Num(p.X) + ", " + Num(p.Y);
                        }
                    case VariantDataType.DoubleLength:
                    case VariantDataType.DoubleArea:
                    case VariantDataType.DoubleVolume:
                    case VariantDataType.DoubleAngle:
                        return ""; // replaced from the raw value by the caller
                    default: return v.ToString();
                }
            }
            catch
            {
                return "";
            }
        }

        public static double ToMeters(Units u)
        {
            switch (u)
            {
                case Units.Meters: return 1.0;
                case Units.Centimeters: return 0.01;
                case Units.Millimeters: return 0.001;
                case Units.Feet: return 0.3048;
                case Units.Inches: return 0.0254;
                case Units.Yards: return 0.9144;
                case Units.Kilometers: return 1000.0;
                case Units.Miles: return 1609.344;
                case Units.Micrometers: return 1e-6;
                case Units.Mils: return 2.54e-5;
                case Units.Microinches: return 2.54e-8;
                default: throw new ArgumentOutOfRangeException("u", u, "Unknown unit");
            }
        }

        // ------------------------------------------------------------------ units
        private static Units? ResolveUnits(ModelItem item, Document doc, Dictionary<ModelItem, Units?> cache, out string source)
        {
            try
            {
                ModelItem cur = item;
                var path = new List<ModelItem>();
                while (cur != null)
                {
                    Units? cached;
                    if (cache.TryGetValue(cur, out cached))
                    {
                        foreach (var p in path) cache[p] = cached;
                        source = cached.HasValue ? "model unit (ModelItem.Model.Units, via the item or its ancestors)" : Doc(doc, out cached);
                        return cached;
                    }
                    path.Add(cur);
                    if (cur.HasModel && cur.Model != null)
                    {
                        Units u = cur.Model.Units;
                        foreach (var p in path) cache[p] = u;
                        source = "model unit (ModelItem.Model.Units, via the item or its ancestors)";
                        return u;
                    }
                    cur = cur.Parent;
                }
            }
            catch
            {
                // fall through to the document unit
            }
            Units? d;
            source = Doc(doc, out d);
            return d;
        }

        private static string Doc(Document doc, out Units? u)
        {
            try
            {
                u = doc.Units;
                return "document primary-model unit (Document.Units = " + doc.Units + ")";
            }
            catch
            {
                u = null;
                return "unresolved - raw stored value left as displayed";
            }
        }

        private static string SafeDocUnits(Document doc)
        {
            try { return doc.Units.ToString(); } catch { return "Not stated"; }
        }

        private static string DisplayUnitsNote()
        {
            try
            {
                return "Linear Units = " + LcOaUnitProps.GetLinearUnitPref() +
                       ", Linear Format = " + LcOaUnitProps.GetLinearFormatPref() +
                       ", Angular Units = " + LcOaUnitProps.GetAngularUnitPref() +
                       ", Decimal Places = " + LcOaUnitProps.GetDecimalPlacesPref();
            }
            catch (Exception ex)
            {
                return "display-unit preferences could not be read (" + ex.GetType().Name + ")";
            }
        }

        // ------------------------------------------------------------------ helpers
        private static string Num(double d) { return d.ToString("0.000", CultureInfo.CurrentCulture); }

        private static string SafeName(ModelItem item)
        {
            try { return item.DisplayName; } catch { return "?"; }
        }
    }
}

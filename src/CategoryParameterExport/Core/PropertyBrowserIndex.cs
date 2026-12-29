using System;
using System.Collections.Generic;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// In-memory index behind the AVA Properties Browser: property tab > property > value text -> the items carrying it
    /// (item ids = order in which the scan met them). Built once by a full scan; every later expand, filter or
    /// selection is answered from here, without searching the model.
    /// </summary>
    public sealed class PropertyBrowserIndex : IPropertySink
    {
        private struct ValueKey : IEquatable<ValueKey>
        {
            public ParameterKey Key;
            public string Value;
            public bool Equals(ValueKey o) { return Key.Equals(o.Key) && string.Equals(Value, o.Value, StringComparison.Ordinal); }
            public override bool Equals(object obj) { return obj is ValueKey && Equals((ValueKey)obj); }
            public override int GetHashCode() { unchecked { return Key.GetHashCode() * 31 + Value.GetHashCode(); } }
        }

        private readonly Dictionary<ParameterKey, Dictionary<string, List<int>>> _values = new Dictionary<ParameterKey, Dictionary<string, List<int>>>();
        private readonly Dictionary<ParameterKey, List<int>> _propItems = new Dictionary<ParameterKey, List<int>>();
        private readonly Dictionary<string, List<int>> _tabItems = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        private readonly HashSet<ValueKey> _seenValues = new HashSet<ValueKey>();
        private readonly HashSet<ParameterKey> _seenKeys = new HashSet<ParameterKey>();
        private readonly HashSet<string> _seenTabs = new HashSet<string>(StringComparer.Ordinal);
        private int _current = -1;
        private bool _carries;

        /// <summary>Items read (with or without properties).</summary>
        public int Items { get; private set; }

        /// <summary>Items that carry at least one property.</summary>
        public int ItemsWithProperties { get; private set; }

        public void BeginItem()
        {
            _current = Items;
            _carries = false;
            _seenValues.Clear();
            _seenKeys.Clear();
            _seenTabs.Clear();
        }

        public void Add(string tab, string property, string value)
        {
            if (_current < 0) throw new InvalidOperationException("BeginItem first.");
            var key = new ParameterKey(tab, property);
            value = value ?? "";
            _carries = true;
            if (_seenTabs.Add(key.Tab)) Get(_tabItems, key.Tab).Add(_current);
            if (_seenKeys.Add(key)) Get(_propItems, key).Add(_current);
            if (_seenValues.Add(new ValueKey { Key = key, Value = value }))
            {
                Dictionary<string, List<int>> byValue;
                if (!_values.TryGetValue(key, out byValue)) { byValue = new Dictionary<string, List<int>>(StringComparer.Ordinal); _values[key] = byValue; }
                Get(byValue, value).Add(_current);
            }
        }

        public void EndItem()
        {
            if (_current < 0) return;
            Items++;
            if (_carries) ItemsWithProperties++;
            _current = -1;
        }

        private static List<int> Get<TK>(Dictionary<TK, List<int>> d, TK k)
        {
            List<int> l;
            if (!d.TryGetValue(k, out l)) { l = new List<int>(); d[k] = l; }
            return l;
        }

        private static IOrderedEnumerable<T> AZ<T>(IEnumerable<T> e, Func<T, string> s)
        {
            return e.OrderBy(s, StringComparer.OrdinalIgnoreCase).ThenBy(s, StringComparer.Ordinal);
        }

        public int PropertyCount { get { return _values.Count; } }

        // ---------------------------------------------------------------- queries (A-Z)
        public IList<string> Tabs() { return AZ(_tabItems.Keys, t => t).ToList(); }
        public int TabItemCount(string tab) { List<int> l; return _tabItems.TryGetValue(tab, out l) ? l.Count : 0; }

        public IList<ParameterKey> Properties(string tab) { return AZ(_values.Keys.Where(k => k.Tab == tab), k => k.Name).ToList(); }
        public int PropertyItemCount(ParameterKey key) { List<int> l; return _propItems.TryGetValue(key, out l) ? l.Count : 0; }
        public int ValueCount(ParameterKey key) { Dictionary<string, List<int>> d; return _values.TryGetValue(key, out d) ? d.Count : 0; }

        /// <summary>Values of a property with the number of items carrying each.</summary>
        public IList<KeyValuePair<string, int>> Values(ParameterKey key)
        {
            Dictionary<string, List<int>> d;
            if (!_values.TryGetValue(key, out d)) return new List<KeyValuePair<string, int>>();
            return AZ(d, kv => kv.Key).Select(kv => new KeyValuePair<string, int>(kv.Key, kv.Value.Count)).ToList();
        }

        public IList<int> ItemsOfTab(string tab) { List<int> l; return _tabItems.TryGetValue(tab, out l) ? l : new List<int>(); }
        public IList<int> ItemsOfProperty(ParameterKey key) { List<int> l; return _propItems.TryGetValue(key, out l) ? l : new List<int>(); }

        public IList<int> ItemsOfValue(ParameterKey key, string value)
        {
            Dictionary<string, List<int>> d;
            List<int> l;
            return _values.TryGetValue(key, out d) && d.TryGetValue(value ?? "", out l) ? l : new List<int>();
        }

        /// <summary>Filter: every (tab, property, value) whose tab, property or value contains <paramref name="text"/>, A-Z, at most <paramref name="max"/>.</summary>
        public IList<Tuple<ParameterKey, string, int>> Find(string text, int max, out bool truncated)
        {
            var hits = new List<Tuple<ParameterKey, string, int>>();
            truncated = false;
            foreach (var key in AZ(_values.Keys, k => k.Tab + "\u0001" + k.Name))
            {
                bool keyHit = key.Tab.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || key.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
                foreach (var v in AZ(_values[key], kv => kv.Key))
                {
                    if (!keyHit && v.Key.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (hits.Count >= max) { truncated = true; return hits; }
                    hits.Add(Tuple.Create(key, v.Key, v.Value.Count));
                }
            }
            return hits;
        }
    }
}

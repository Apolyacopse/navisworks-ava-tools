using System;
using System.Collections.Generic;
using System.Linq;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Properties view of the Selection Tree: property tab > property > value, each with the number of model items
    /// carrying it. Items are added one at a time; an item counts once per tab, property and value even when a
    /// property repeats on it (composite objects).
    /// </summary>
    /// <summary>Receives an item's (tab, property, value text) triples while the tree is walked.</summary>
    public interface IPropertySink
    {
        void BeginItem();
        void Add(string tab, string property, string value);
        void EndItem();
    }

    public sealed class PropertyTreeIndex : IPropertySink
    {
        private sealed class PropAgg
        {
            public int Items;
            public int FirstSeen;
            public readonly Dictionary<string, int> Values = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        private struct ValueKey : IEquatable<ValueKey>
        {
            public ParameterKey Key;
            public string Value;
            public bool Equals(ValueKey o) { return Key.Equals(o.Key) && string.Equals(Value, o.Value, StringComparison.Ordinal); }
            public override bool Equals(object obj) { return obj is ValueKey && Equals((ValueKey)obj); }
            public override int GetHashCode() { unchecked { return Key.GetHashCode() * 31 + Value.GetHashCode(); } }
        }

        private readonly Dictionary<ParameterKey, PropAgg> _props = new Dictionary<ParameterKey, PropAgg>();
        private readonly Dictionary<string, int> _tabItems = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<ParameterKey> _itemKeys = new HashSet<ParameterKey>();
        private readonly HashSet<ValueKey> _itemValues = new HashSet<ValueKey>();
        private readonly HashSet<string> _itemTabs = new HashSet<string>(StringComparer.Ordinal);
        private bool _open;

        public int Items { get; private set; }

        public void BeginItem()
        {
            _itemKeys.Clear();
            _itemValues.Clear();
            _itemTabs.Clear();
            _open = true;
        }

        public void Add(string tab, string property, string value)
        {
            if (!_open) throw new InvalidOperationException("BeginItem first.");
            var key = new ParameterKey(tab, property);
            PropAgg agg;
            if (!_props.TryGetValue(key, out agg)) { agg = new PropAgg { FirstSeen = _props.Count }; _props[key] = agg; }
            if (_itemKeys.Add(key)) agg.Items++;
            if (_itemTabs.Add(key.Tab))
            {
                int t;
                _tabItems.TryGetValue(key.Tab, out t);
                _tabItems[key.Tab] = t + 1;
            }
            value = value ?? "";
            if (_itemValues.Add(new ValueKey { Key = key, Value = value }))
            {
                int c;
                agg.Values.TryGetValue(value, out c);
                agg.Values[value] = c + 1;
            }
        }

        public void EndItem()
        {
            if (!_open) return;
            Items++;
            _open = false;
        }

        /// <summary>Every (tab, property) pair found, with the number of items carrying it, for the picker.</summary>
        public List<FoundParameter> Parameters()
        {
            return _props.Select(kv => new FoundParameter { Key = kv.Key, Elements = kv.Value.Items, FirstSeen = kv.Value.FirstSeen })
                         .OrderBy(p => p.FirstSeen).ToList();
        }

        /// <summary>Distinct values of one property (0 when not found).</summary>
        public int DistinctValues(ParameterKey key)
        {
            PropAgg a;
            return _props.TryGetValue(key, out a) ? a.Values.Count : 0;
        }

        /// <summary>
        /// The tree for the chosen pairs: tabs, properties and values each sorted A-Z (case-insensitive, then exact).
        /// Level 1 = tab, 2 = property, 3 = value.
        /// </summary>
        public List<SelectionTreeNode> BuildNodes(ICollection<ParameterKey> chosen)
        {
            var set = new HashSet<ParameterKey>(chosen);
            var nodes = new List<SelectionTreeNode>();
            var tabs = set.Where(k => _props.ContainsKey(k)).GroupBy(k => k.Tab)
                          .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key, StringComparer.Ordinal);
            foreach (var tab in tabs)
            {
                int tabItems;
                _tabItems.TryGetValue(tab.Key, out tabItems);   // items carrying any property on this tab
                var tabNode = new SelectionTreeNode { Level = 1, Depth = 1, Name = tab.Key, Kind = TreeKinds.PropertyTab, ItemCount = tabItems };
                int tabIndex = nodes.Count;
                nodes.Add(tabNode);
                foreach (var key in tab.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ThenBy(k => k.Name, StringComparer.Ordinal))
                {
                    var agg = _props[key];
                    var propNode = new SelectionTreeNode
                    {
                        Level = 2, Depth = 2, Name = key.Name, Kind = TreeKinds.Property, ItemCount = agg.Items, ParentIndex = tabIndex
                    };
                    int propIndex = nodes.Count;
                    nodes.Add(propNode);
                    tabNode.ChildCount++;
                    foreach (var v in agg.Values.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Key, StringComparer.Ordinal))
                    {
                        nodes.Add(new SelectionTreeNode
                        {
                            Level = 3, Depth = 3, Name = v.Key, Kind = TreeKinds.Value, ItemCount = v.Value, ParentIndex = propIndex
                        });
                        propNode.ChildCount++;
                    }
                }
            }
            return nodes;
        }
    }
}

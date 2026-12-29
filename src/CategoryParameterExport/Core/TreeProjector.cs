using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Turns the Standard Selection Tree, offered node by node in tree order, into the tree of the chosen view:
    /// Standard keeps every node; Compact keeps the nodes its level of detail shows and hangs each kept node under
    /// its nearest kept ancestor. Used by the Navisworks reader and by the fixture runner (same rules in both).
    /// </summary>
    public sealed class TreeProjector
    {
        private readonly SelectionTreeView _view;
        private readonly CompactTreeLevel _level;
        private readonly List<SelectionTreeNode> _out;
        // Per offered Standard node (by its offer id): index of the nearest kept node at or above it, its depth
        // and its level in this view.
        private readonly List<int> _keptIndex = new List<int>();
        private readonly List<int> _keptDepth = new List<int>();
        private readonly List<int> _keptLevel = new List<int>();

        public TreeProjector(SelectionTreeView view, CompactTreeLevel level, List<SelectionTreeNode> output)
        {
            if (view == SelectionTreeView.Properties) throw new ArgumentException("The Properties view is built by PropertyTreeIndex.");
            _view = view;
            _level = level;
            _out = output;
        }

        /// <summary>Does this view show a node of this tree icon kind?</summary>
        public bool Keeps(string kind)
        {
            if (_view == SelectionTreeView.Standard) return true;
            switch (_level)
            {
                case CompactTreeLevel.Models: return kind == TreeKinds.File;
                case CompactTreeLevel.Layers: return kind == TreeKinds.File || kind == TreeKinds.Layer;
                default: return kind != TreeKinds.Insert;   // Objects: everything except the levels of instancing
            }
        }

        /// <summary>Can anything below a node of this kind be shown? false = the reader skips its subtree.</summary>
        public bool Descends(string kind)
        {
            if (_view == SelectionTreeView.Standard) return true;
            switch (_level)
            {
                case CompactTreeLevel.Models: return kind == TreeKinds.File;
                case CompactTreeLevel.Layers: return kind == TreeKinds.File || kind == TreeKinds.Layer;
                default: return true;
            }
        }

        /// <summary>
        /// Offers the next Standard node (tree order, parent before children). <paramref name="parentId"/> is the
        /// offer id of its Standard parent (-1 for an export root); <paramref name="rootLevel"/> is the level an
        /// export root has in this view (1 for a model root). Returns the node's offer id.
        /// </summary>
        public int Offer(SelectionTreeNode node, int parentId, int rootLevel)
        {
            int id = _keptIndex.Count;
            int pIndex = -1, pDepth = 0, pLevel = rootLevel - 1;
            if (parentId >= 0)
            {
                pIndex = _keptIndex[parentId];
                pDepth = _keptDepth[parentId];
                pLevel = _keptLevel[parentId];
            }
            if (Keeps(node.Kind))
            {
                node.ParentIndex = pIndex;
                node.Depth = pDepth + 1;
                node.Level = pLevel + 1;
                node.ChildCount = 0;
                if (pIndex >= 0) _out[pIndex].ChildCount++;
                _keptIndex.Add(_out.Count);
                _keptDepth.Add(node.Depth);
                _keptLevel.Add(node.Level);
                _out.Add(node);
            }
            else
            {
                _keptIndex.Add(pIndex);
                _keptDepth.Add(pDepth);
                _keptLevel.Add(pLevel);
            }
            return id;
        }
    }
}

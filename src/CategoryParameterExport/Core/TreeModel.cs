// Navisworks-independent model of a Selection Tree export (compiled by the fixture runner too).
using System;
using System.Collections.Generic;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>Selection Tree views (the drop-down of the Navisworks Selection Tree window).</summary>
    public enum SelectionTreeView
    {
        Standard = 0,
        Compact = 1,
        Properties = 2
    }

    /// <summary>Level of detail of the Compact tree (Options Editor > Interface > Selection > Compact Tree).</summary>
    public enum CompactTreeLevel
    {
        /// <summary>Model files only.</summary>
        Models = 0,

        /// <summary>Down to the layer level.</summary>
        Layers = 1,

        /// <summary>Down to the objects level, without the levels of instancing.</summary>
        Objects = 2
    }

    /// <summary>One node of the tree, in the order the Selection Tree shows it (depth-first, parent before children).</summary>
    public sealed class SelectionTreeNode
    {
        /// <summary>1-based level in the Navisworks Selection Tree (the file at the top is level 1).</summary>
        public int Level;

        /// <summary>1-based depth inside this export (equals Level for a whole-model export; drives the Excel grouping).</summary>
        public int Depth;

        public string Name = "";

        /// <summary>Navisworks item type exactly as reported (ModelItem.ClassDisplayName), e.g. "Layer", "Composite Object".</summary>
        public string ItemType = "";

        /// <summary>Tree icon, derived from the Navisworks item flags (see TreeKinds).</summary>
        public string Kind = "";

        public int ChildCount;

        /// <summary>"Yes" / "No" / "Not available" (property missing in this Navisworks version).</summary>
        public string Hidden = "";
        public string Required = "";
        public string HasGeometry = "";

        public string SourceFile = "";

        /// <summary>Item GUID as text (never a number); empty when Navisworks has none.</summary>
        public string InstanceGuid = "";

        /// <summary>0-based index of the parent node in the export list; -1 for an export root.</summary>
        public int ParentIndex = -1;

        /// <summary>Properties view: items carrying this tab / property / value (-1 = not applicable).</summary>
        public int ItemCount = -1;
    }

    public static class TreeKinds
    {
        public const string File = "File";
        public const string Layer = "Layer";
        public const string Insert = "Instance (insert)";
        public const string Composite = "Composite object";
        public const string Group = "Group";
        public const string Geometry = "Geometry";
        public const string Item = "Item";

        // Properties view
        public const string PropertyTab = "Property tab";
        public const string Property = "Property";
        public const string Value = "Value";
    }

    public sealed class TreeExportInput
    {
        public TreeExportInput()
        {
            Nodes = new List<SelectionTreeNode>();
            FailedReads = new List<string>();
            Timings = new List<KeyValuePair<string, double>>();
        }

        public string ProjectName { get; set; }
        public string SourceFile { get; set; }
        public string PluginVersion { get; set; }
        public SelectionTreeView View { get; set; }

        /// <summary>Compact view: the level of detail used.</summary>
        public CompactTreeLevel CompactLevel { get; set; }

        /// <summary>Properties view: model items whose properties were read.</summary>
        public int ItemsRead { get; set; }

        /// <summary>Properties view: the (tab, property) pairs chosen in the picker.</summary>
        public List<ParameterKey> ChosenParameters { get; set; }

        /// <summary>Properties view: every (tab, property) pair found, before the picker.</summary>
        public int ParametersFound { get; set; }

        /// <summary>true = only the selected items and everything below them.</summary>
        public bool SelectedBranches { get; set; }

        /// <summary>Items selected in Navisworks (branches mode).</summary>
        public int SelectionSize { get; set; }

        /// <summary>Selected items skipped because an ancestor was selected too (exported once, inside that branch).</summary>
        public int NestedSelectionsSkipped { get; set; }

        public List<SelectionTreeNode> Nodes { get; private set; }
        public List<string> FailedReads { get; private set; }
        public List<KeyValuePair<string, double>> Timings { get; private set; }

        /// <summary>How each flag was read (e.g. which properties this Navisworks version lacks).</summary>
        public string FlagNote { get; set; }

        /// <summary>Reading-speed checkpoints for the .log.txt (nodes, seconds, rate, memory, garbage collections).</summary>
        public List<string> Diagnostics { get; } = new List<string>();
    }

    public sealed class TreeExportResult
    {
        public string Path;
        public int NodesRead;
        public int RowsWritten;
        public int MaxDepth;
        public bool RowLimitHit;
        public string SavedUnderNewName;
    }
}

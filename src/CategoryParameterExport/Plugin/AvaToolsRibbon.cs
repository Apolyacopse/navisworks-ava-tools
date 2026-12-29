using System;
using System.Windows.Forms;
using Autodesk.Navisworks.Api.Plugins;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// The 'AVA Tools' ribbon tab (layout: AvaToolsRibbon.xaml next to the DLL and in en-US\). Every button is a
    /// command below; the button ids must match the x:Uid / Id values in the XAML.
    /// </summary>
    [Plugin("AvaToolsRibbon", "AVAT", DisplayName = "AVA Tools")]
    [RibbonLayout("AvaToolsRibbon.xaml")]
    [RibbonTab("ID_AvaTools_Tab", DisplayName = "AVA Tools")]
    [Command(CmdExportParameters, DisplayName = "Export Category\nParameters",
        Icon = "Images\\ExportParameters16.png", LargeIcon = "Images\\ExportParameters32.png",
        ToolTip = "Export all properties of the selected items to Excel: one sheet per category, BOQ, checks")]
    [Command(CmdExportTree, DisplayName = "Export Selection\nTree",
        Icon = "Images\\ExportSelectionTree16.png", LargeIcon = "Images\\ExportSelectionTree32.png",
        ToolTip = "Export the Selection Tree (Standard, Compact or Properties) to Excel, grouped by level (buttons 1-8)")]
    [Command(CmdDataLink, DisplayName = "DataTools\nLink Table",
        Icon = "Images\\DataToolsLink16.png", LargeIcon = "Images\\DataToolsLink32.png",
        ToolTip = "Write the Excel table that Navisworks DataTools links back to the model: one row per selected element (Item GUID), its BOQ line and columns to fill")]
    [Command(CmdColorByCategory, DisplayName = "Colour by\nCategory",
        Icon = "Images\\ColorByCategory16.png", LargeIcon = "Images\\ColorByCategory32.png",
        ToolTip = "Give every Element > Category its own override colour in the 3D view, with a legend; reset again in the same dialog")]
    [Command(CmdTransparency, DisplayName = "Transparency",
        Icon = "Images\\Transparency16.png", LargeIcon = "Images\\Transparency32.png",
        ToolTip = "Set the transparency of the selected items, and restore it exactly as it was (colours stay)")]
    [Command(CmdExportIfc, DisplayName = "Export to\nIFC",
        Icon = "Images\\ExportIfc16.png", LargeIcon = "Images\\ExportIfc32.png",
        ToolTip = "Write the selected items or the whole model to an IFC4 file: geometry, IFC class from Category, GUIDs, properties - for Revit (Link IFC) and other IFC tools")]
    [Command(CmdExportDwg, DisplayName = "Export to\nDWG / DXF",
        Icon = "Images\\ExportDwg16.png", LargeIcon = "Images\\ExportDwg32.png",
        ToolTip = "Write the selected items or the whole model as 3D DWG or DXF: one mesh per element, layers by category, Navisworks colours, GUID on every element, plus an Excel element register")]
    [Command(CmdPropertiesBrowser, DisplayName = "Properties\nBrowser",
        Icon = "Images\\PropertiesBrowser16.png", LargeIcon = "Images\\PropertiesBrowser32.png",
        ToolTip = "Show or hide the AVA Properties Browser: scan the model once, then browse tab > property > value and click a value to select its items - no repeated searches")]
    public class AvaToolsRibbon : CommandHandlerPlugin
    {
        public const string CmdColorByCategory = "ID_AvaTools_ColorByCategory";
        public const string CmdExportParameters = "ID_AvaTools_ExportParameters";
        public const string CmdExportTree = "ID_AvaTools_ExportSelectionTree";
        public const string CmdDataLink = "ID_AvaTools_DataToolsLink";
        public const string CmdPropertiesBrowser = "ID_AvaTools_PropertiesBrowser";
        public const string CmdTransparency = "ID_AvaTools_Transparency";
        public const string CmdExportIfc = "ID_AvaTools_ExportIfc";
        public const string CmdExportDwg = "ID_AvaTools_ExportDwg";

        public override int ExecuteCommand(string name, params string[] parameters)
        {
            try
            {
                switch (name)
                {
                    case CmdExportParameters: return new ExportCommand().Execute(parameters);
                    case CmdExportTree: return new ExportSelectionTreeCommand().Execute(parameters);
                    case CmdDataLink: return new DataLinkCommand().Execute(parameters);
                    case CmdColorByCategory: return new ColorByCategoryCommand().Execute(parameters);
                    case CmdTransparency: return new TransparencyCommand().Execute(parameters);
                    case CmdExportIfc: return new IfcExportCommand().Execute(parameters);
                    case CmdExportDwg: return new DxfExportCommand().Execute(parameters);
                    case CmdPropertiesBrowser:
                        string error;
                        if (!PropertiesBrowserPane.Toggle(out error))
                            MessageBox.Show("The AVA Properties Browser panel could not be opened from the ribbon:\n\n" + error +
                                            "\n\nOpen it from View > Windows (unverified location) instead.", "AVA Tools",
                                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return 0;
                    default: return 0;
                }
            }
            catch (Exception ex)
            {
                // Each command handles its own errors; this only guards the ribbon itself.
                MessageBox.Show("AVA Tools: " + ex.GetType().Name + ": " + ex.Message, "AVA Tools", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return -1;
            }
        }
    }
}

// Compile-only stub of the Autodesk.Navisworks.Api members this plugin uses (signatures taken from
// reflection on the real 2027 DLL). Used to type-check the plugin when Navisworks is not available.
using System;
using System.Collections;
using System.Collections.Generic;
namespace Autodesk.Navisworks.Api
{
    public enum Units { Meters, Centimeters, Millimeters, Feet, Inches, Yards, Kilometers, Miles, Micrometers, Mils, Microinches }
    public enum VariantDataType { None, Double, Int32, Boolean, DisplayString, DateTime, DoubleLength, DoubleAngle, NamedConstant, IdentifierString, DoubleArea, DoubleVolume, Point3D, Point2D, Nat32, Int64, Nat64 }
    public class NativeHandle : IDisposable { public void Dispose() { } }
    public class NamedConstant : NativeHandle { public string Name => null; public string DisplayName => null; }
    public class Point3D { public double X, Y, Z; }
    public class Point2D { public double X, Y; }
    public class VariantData : NativeHandle
    {
        public VariantDataType DataType => 0;
        public string ToDisplayString() => null; public string ToIdentifierString() => null; public bool ToBoolean() => false;
        public int ToInt32() => 0; public long ToInt64() => 0; public uint ToNat32() => 0; public ulong ToNat64() => 0;
        public double ToDouble() => 0; public DateTime ToDateTime() => default(DateTime); public NamedConstant ToNamedConstant() => null;
        public Point3D ToPoint3D() => null; public Point2D ToPoint2D() => null;
        public double ToDoubleLength() => 0; public double ToDoubleArea() => 0; public double ToDoubleVolume() => 0; public double ToDoubleAngle() => 0;
    }
    public class DataProperty : NativeHandle { public string DisplayName => null; public VariantData Value => null; }
    public class DataPropertyCollection : NativeHandle, IEnumerable<DataProperty> { public IEnumerator<DataProperty> GetEnumerator() => null; IEnumerator IEnumerable.GetEnumerator() => null; }
    public class PropertyCategory : IDisposable { public string DisplayName => null; public DataPropertyCollection Properties => null; public void Dispose() { } }
    public class PropertyCategoryCollection : NativeHandle, IEnumerable<PropertyCategory>
    {
        public IEnumerator<PropertyCategory> GetEnumerator() => null; IEnumerator IEnumerable.GetEnumerator() => null;
        public DataProperty FindPropertyByDisplayName(string category, string property) => null;   // 1.11.0
    }
    public class Model : NativeHandle { public Units Units => 0; public string FileName => null; public ModelItem RootItem => null; }
    public class ModelItem : NativeHandle
    {
        public PropertyCategoryCollection PropertyCategories => null;
        public PropertyCategoryCollection GetUserFilteredPropertyCategories() => null;
        public string DisplayName => null; public bool HasModel => false; public Model Model => null; public ModelItem Parent => null;
        // Added for the Selection Tree export (1.7.0) - names as documented for the Navisworks .NET API; the flags
        // (IsHidden, IsRequired, HasGeometry, IsLayer, IsInsert, IsComposite, IsCollection) are read by reflection.
        public ModelItemEnumerableCollection Children => null;
        public string ClassDisplayName => null; public Guid InstanceGuid => Guid.Empty;
    }
    public class ModelItemEnumerableCollection : IEnumerable<ModelItem> { public IEnumerator<ModelItem> GetEnumerator() => null; IEnumerator IEnumerable.GetEnumerator() => null; }
    public class ModelItemCollection : NativeHandle, IEnumerable<ModelItem> { public int Count => 0; public void Add(ModelItem i) { } public IEnumerator<ModelItem> GetEnumerator() => null; IEnumerator IEnumerable.GetEnumerator() => null; }
    // 1.11.0 Colour by Category - Search API and colour overrides (compile-only).
    public class Color { public Color(double r, double g, double b) { } }
    // Navisworks API type names that also exist in System.Windows.Forms / System.Drawing. Declared here so the stub
    // build reports the same CS0104 ambiguity the real API does (1.11.0 failed on View and Graphics on the user's PC).
    public class View { } public class Graphics { } public class Selection { } public class Viewpoint { }
    public enum SearchLocations { Self, Descendants, DescendantsAndSelf }
    public class SearchCondition { public static SearchCondition HasPropertyByDisplayName(string category, string property) => null; }
    public class SearchConditionCollection { public void Add(SearchCondition c) { } }
    public class ModelItemSelection { public void SelectAll() { } }
    public class Search
    {
        public ModelItemSelection Selection => null; public SearchLocations Locations { get; set; } public bool PruneBelowMatch { get; set; }
        public SearchConditionCollection SearchConditions => null; public ModelItemCollection FindAll(Document d, bool b) => null;
    }
    public class DocumentModels : IEnumerable<Model> { public int Count => 0; public Model this[int i] => null;
        public void OverridePermanentColor(IEnumerable<ModelItem> items, Color c) { } public IEnumerator<Model> GetEnumerator() => null; IEnumerator IEnumerable.GetEnumerator() => null; }
    public class DocumentCurrentSelection { public ModelItemCollection SelectedItems => null;
        public void CopyFrom(IEnumerable<ModelItem> items) { } }   // 1.12.0 Properties Browser
    public class Document { public bool IsClear => false; public DocumentCurrentSelection CurrentSelection => null; public Units Units => 0; public string FileName => null; public string CurrentFileName => null; public DocumentModels Models => null; }
    public class Progress { public bool Update(double f) => true; public bool IsCanceled => false; }
    public static class Application { public static Document ActiveDocument => null; public static Progress BeginProgress(string a, string b) => null; public static void EndProgress() { } }
}
namespace Autodesk.Navisworks.Api.Interop
{
    using Autodesk.Navisworks.Api;
    public enum LcOaUnitAngular { eDEGREES, eRADIANS }
    public enum LcOaUnitLinearDisplayFormat { eFORMAT_LINEAR_DECIMAL }
    public static class LcOaData
    {
        public static bool PrettyPrint(VariantData v, out string s, bool b) { s = null; return false; }
        public static bool ConvertAndPrettyPrint(VariantData v, Units u, LcOaUnitAngular a, out string s, bool b) { s = null; return false; }
    }
    public static class LcOaUnitProps
    {
        public static Units GetLinearUnitPref() => 0; public static LcOaUnitAngular GetAngularUnitPref() => 0;
        public static int GetDecimalPlacesPref() => 0; public static LcOaUnitLinearDisplayFormat GetLinearFormatPref() => 0;
    }
}
namespace Autodesk.Navisworks.Api.Plugins
{
    public enum AddInLocation { None, AddIn }
    [AttributeUsage(AttributeTargets.Class)] public class PluginAttribute : Attribute { public PluginAttribute(string n, string d) { } public string DisplayName { get; set; } public string ToolTip { get; set; } }
    [AttributeUsage(AttributeTargets.Class)] public class AddInPluginAttribute : Attribute { public AddInPluginAttribute(AddInLocation l) { } }
    public abstract class AddInPlugin { public abstract int Execute(params string[] parameters); }
    // Ribbon (1.9.0) - names as in the Navisworks SDK CustomRibbon sample; compile-only.
    public abstract class CommandHandlerPlugin { public abstract int ExecuteCommand(string name, params string[] parameters); }
    [AttributeUsage(AttributeTargets.Class)] public class RibbonLayoutAttribute : Attribute { public RibbonLayoutAttribute(string file) { } }
    [AttributeUsage(AttributeTargets.Class)] public class RibbonTabAttribute : Attribute { public RibbonTabAttribute(string id) { } public string DisplayName { get; set; } }
    // Dock pane (1.12.0) - names as in the Navisworks SDK BasicDockPane sample; compile-only.
    public abstract class DockPanePlugin
    {
        public virtual System.Windows.Forms.Control CreateControlPane() => null;
        public virtual void DestroyControlPane(System.Windows.Forms.Control pane) { }
    }
    [AttributeUsage(AttributeTargets.Class)] public class DockPanePluginAttribute : Attribute
    {
        public DockPanePluginAttribute(int preferredWidth, int preferredHeight) { }
        // 1.12.2 - names as in Autodesk forum samples: [DockPanePlugin(250, 120, AutoScroll = true, FixedSize = false, MinimumHeight = 120, MinimumWidth = 250)]
        public bool FixedSize { get; set; } public bool AutoScroll { get; set; } public int MinimumWidth { get; set; } public int MinimumHeight { get; set; }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)] public class CommandAttribute : Attribute
    {
        public CommandAttribute(string id) { }
        public string DisplayName { get; set; } public string Icon { get; set; } public string LargeIcon { get; set; } public string ToolTip { get; set; }
    }
}

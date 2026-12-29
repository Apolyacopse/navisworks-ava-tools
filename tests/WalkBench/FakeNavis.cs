// Working fake of the Navisworks API members the Selection Tree reader uses - for timing and correctness tests only.
// Like Navisworks: every Parent / Children / RootItem access returns a NEW ModelItem wrapper; equality is by node.
// Fake.Calls counts every API member access; Fake.WeakHash makes ModelItem.GetHashCode return one constant.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Autodesk.Navisworks.Api
{
    public static class Fake
    {
        public static long Calls;
        public static bool WeakHash;
        public static void Hit() { Calls++; }
    }

    public sealed class FakeNode
    {
        public int Id;
        public FakeNode Parent;
        public List<FakeNode> Kids = new List<FakeNode>();
        public string Name = "", ClassName = "";
        public Guid Guid;
        public bool Hidden, LinesOnly;
        public List<double> Mesh;                              // own triangles (9 numbers each, local); null = the standard box
        public double[] Place, Rgb;                            // own matrix (translation in 12-14), own colour 0-1
        public Model Model;                                    // set on file nodes
        public double OriginalTransparency;                    // geometry nodes: from the "file"
        public double? OverrideTransparency;                   // permanent override (null = none)
        public string ColourOverride;                          // permanent colour override (must survive transparency changes)
        public bool HasGeometry { get { return ClassName == "Geometry"; } }
        public List<KeyValuePair<string, List<KeyValuePair<string, string>>>> Tabs =
            new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
    }

    public enum Units { Meters, Centimeters, Millimeters, Feet, Inches, Yards, Kilometers, Miles, Micrometers, Mils, Microinches }
    public enum VariantDataType { None, Double, Int32, Boolean, DisplayString, DateTime, DoubleLength, DoubleAngle, NamedConstant, IdentifierString, DoubleArea, DoubleVolume, Point3D, Point2D, Nat32, Int64, Nat64 }
    public class NativeHandle : IDisposable { public void Dispose() { Fake.Hit(); } }
    public class NamedConstant : NativeHandle { public string Name => null; public string DisplayName => null; }
    public class Point3D { public double X, Y, Z; }
    public class Point2D { public double X, Y; }
    public class VariantData : NativeHandle
    {
        internal string Text;
        public VariantDataType DataType { get { Fake.Hit(); return VariantDataType.DisplayString; } }
        public string ToDisplayString() { Fake.Hit(); return Text; }
        public string ToIdentifierString() => Text; public bool ToBoolean() => false;
        public int ToInt32() => 0; public long ToInt64() => 0; public uint ToNat32() => 0; public ulong ToNat64() => 0;
        public double ToDouble() => 0; public DateTime ToDateTime() => default(DateTime); public NamedConstant ToNamedConstant() => null;
        public Point3D ToPoint3D() => null; public Point2D ToPoint2D() => null;
        public double ToDoubleLength() => 0; public double ToDoubleArea() => 0; public double ToDoubleVolume() => 0; public double ToDoubleAngle() => 0;
    }
    public class DataProperty : NativeHandle
    {
        internal string Name, Text;
        public string DisplayName { get { Fake.Hit(); return Name; } }
        public VariantData Value { get { Fake.Hit(); return new VariantData { Text = Text }; } }
    }
    public class DataPropertyCollection : NativeHandle, IEnumerable<DataProperty>
    {
        internal List<KeyValuePair<string, string>> Props;
        public IEnumerator<DataProperty> GetEnumerator() { Fake.Hit(); return Props.Select(p => new DataProperty { Name = p.Key, Text = p.Value }).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public class PropertyCategory : IDisposable
    {
        internal string Name; internal List<KeyValuePair<string, string>> Props;
        public string DisplayName { get { Fake.Hit(); return Name; } }
        public DataPropertyCollection Properties { get { Fake.Hit(); return new DataPropertyCollection { Props = Props }; } }
        public void Dispose() { Fake.Hit(); }
    }
    public class PropertyCategoryCollection : NativeHandle, IEnumerable<PropertyCategory>
    {
        internal FakeNode Node;
        public IEnumerator<PropertyCategory> GetEnumerator() { Fake.Hit(); return Node.Tabs.Select(t => new PropertyCategory { Name = t.Key, Props = t.Value }).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public DataProperty FindPropertyByDisplayName(string category, string property)
        {
            Fake.Hit();
            foreach (var t in Node.Tabs) if (t.Key == category) foreach (var p in t.Value) if (p.Key == property) return new DataProperty { Name = p.Key, Text = p.Value };
            return null;
        }
    }
    public class Model : NativeHandle
    {
        internal FakeNode Root; internal string File;
        public Units Units { get { Fake.Hit(); return Units.Feet; } }
        public string FileName { get { Fake.Hit(); return File; } }
        public ModelItem RootItem { get { Fake.Hit(); return new ModelItem(Root); } }
    }
    public class ModelItem : NativeHandle
    {
        internal readonly FakeNode N;
        public ModelItem(FakeNode n) { N = n; }
        public PropertyCategoryCollection PropertyCategories { get { Fake.Hit(); return new PropertyCategoryCollection { Node = N }; } }
        public PropertyCategoryCollection GetUserFilteredPropertyCategories() { Fake.Hit(); return new PropertyCategoryCollection { Node = N }; }
        public string DisplayName { get { Fake.Hit(); return N.Name; } }
        public bool HasModel { get { Fake.Hit(); return N.Model != null; } }
        public Model Model { get { Fake.Hit(); return N.Model; } }
        public ModelItem Parent { get { Fake.Hit(); return N.Parent == null ? null : new ModelItem(N.Parent); } }
        public ModelItemEnumerableCollection Children { get { Fake.Hit(); return new ModelItemEnumerableCollection { Node = N }; } }
        public string ClassDisplayName { get { Fake.Hit(); return N.ClassName; } }
        public Guid InstanceGuid { get { Fake.Hit(); return N.Guid; } }
        public FakeGeometry Geometry { get { Fake.Hit(); return N.HasGeometry ? new FakeGeometry { Node = N } : null; } }
        public bool HasGeometry { get { Fake.Hit(); return N.HasGeometry; } }
        public bool IsHidden { get { Fake.Hit(); return N.Hidden; } }
        // Selection-tree node kinds (ElementCollector, Selection Tree export): Layer nodes, groups (Revit Category / Family / Type), composite elements.
        public bool IsLayer { get { Fake.Hit(); return N.ClassName == "Layer"; } }
        public bool IsCollection { get { Fake.Hit(); return N.ClassName == "Category" || N.ClassName == "Family" || N.ClassName == "Type" || N.ClassName == "Group"; } }
        public bool IsComposite { get { Fake.Hit(); return N.ClassName == "Element"; } }
        public bool IsInsert { get { Fake.Hit(); return N.ClassName == "Insert"; } }
        /// <summary>World box of all geometry at or below (like Navisworks: includes nested elements).</summary>
        public FakeBox BoundingBox() { Fake.Hit(); return FakeCom.BoxOf(N); }
        public override bool Equals(object obj) { Fake.Hit(); var m = obj as ModelItem; return m != null && ReferenceEquals(m.N, N); }
        public override int GetHashCode() { Fake.Hit(); return Fake.WeakHash ? 1 : N.Id; }
    }
    public class FakeGeometry
    {
        internal FakeNode Node;
        public static bool Colours;                            // off: no colour, as before the picture test
        public Color ActiveColor { get { return Node.Rgb != null ? new Color(Node.Rgb[0], Node.Rgb[1], Node.Rgb[2]) : Colours ? new Color(Node.Id % 5 / 4.0, Node.Id % 7 / 6.0, Node.Id % 3 / 2.0) : null; } }
        public double PermanentTransparency { get { Fake.Hit(); return Node.OverrideTransparency ?? Node.OriginalTransparency; } }
    }
    public class ModelItemEnumerableCollection : IEnumerable<ModelItem>
    {
        internal FakeNode Node;
        public IEnumerator<ModelItem> GetEnumerator() { Fake.Hit(); return Node.Kids.Select(k => new ModelItem(k)).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public class ModelItemCollection : NativeHandle, IEnumerable<ModelItem>
    {
        internal readonly List<ModelItem> Items = new List<ModelItem>();
        public int Count => Items.Count; public void Add(ModelItem i) { Items.Add(i); }
        public IEnumerator<ModelItem> GetEnumerator() => Items.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => Items.GetEnumerator();
    }
    public class Color { public readonly double R, G, B; public Color(double r, double g, double b) { R = r; G = g; B = b; } }
    public class View { } public class Graphics { } public class Selection { } public class Viewpoint { }
    public class DocumentModels : IEnumerable<Model>
    {
        internal List<Model> List = new List<Model>();
        public int Count => List.Count; public Model this[int i] => List[i];
        public static int OverrideCalls, ResetCalls;
        // Like Navisworks: an override on an item applies to it and everything below it.
        public void OverridePermanentTransparency(IEnumerable<ModelItem> items, double t)
        { Fake.Hit(); OverrideCalls++; foreach (var i in items) Walk(i.N, n => n.OverrideTransparency = t); }
        public void ResetPermanentMaterials(IEnumerable<ModelItem> items)
        { Fake.Hit(); ResetCalls++; foreach (var i in items) Walk(i.N, n => { n.OverrideTransparency = null; n.ColourOverride = null; }); }
        private static void Walk(FakeNode n, Action<FakeNode> a) { a(n); foreach (var k in n.Kids) Walk(k, a); }
        public IEnumerator<Model> GetEnumerator() => List.GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => List.GetEnumerator();
    }
    public class DocumentCurrentSelection { public ModelItemCollection SelectedItems { get; set; } public void CopyFrom(IEnumerable<ModelItem> items) { } }
    public class Document
    {
        public bool IsClear => false; public DocumentCurrentSelection CurrentSelection { get; } = new DocumentCurrentSelection();
        public Units Units => Units.Meters; public string FileName => "fake.nwf"; public string CurrentFileName => "fake.nwf";
        public DocumentModels Models { get; } = new DocumentModels();
    }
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
        public static bool PrettyPrint(VariantData v, out string s, bool b) { Fake.Hit(); s = v.Text; return true; }
        public static bool ConvertAndPrettyPrint(VariantData v, Units u, LcOaUnitAngular a, out string s, bool b) { Fake.Hit(); s = v.Text; return true; }
    }
    public static class LcOaUnitProps
    {
        public static Units GetLinearUnitPref() => 0; public static LcOaUnitAngular GetAngularUnitPref() => 0;
        public static int GetDecimalPlacesPref() => 3; public static LcOaUnitLinearDisplayFormat GetLinearFormatPref() => 0;
    }
}

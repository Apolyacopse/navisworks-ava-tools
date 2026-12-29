// Compile-only stub of the Navisworks COM interop members used by Export to IFC (names as in Autodesk's published
// "get the triangles of a model item" samples: InwOaPath.Fragments, InwOaFragment3.GenerateSimplePrimitives,
// InwSimplePrimitivesCB, InwLTransform3f3.Matrix, InwSimpleVertex.coord).
using System.Collections;
namespace Autodesk.Navisworks.Api.Interop.ComApi
{
    public enum nwEVertexProperty { eNORMAL = 1, eCOLOR = 2, eTEX_COORD = 4 }
    public interface InwSimpleVertex { object coord { get; } object normal { get; } }
    public interface InwSimplePrimitivesCB
    {
        void Line(InwSimpleVertex v1, InwSimpleVertex v2);
        void Point(InwSimpleVertex v1);
        void SnapPoint(InwSimpleVertex v1);
        void Triangle(InwSimpleVertex v1, InwSimpleVertex v2, InwSimpleVertex v3);
    }
    public interface InwLTransform3f3 { object Matrix { get; } }
    public interface InwFragmentsColl : IEnumerable { int Count { get; } }
    public interface InwOaPath { object ArrayData { get; } InwFragmentsColl Fragments(); }
    public interface InwOaFragment3
    {
        InwOaPath path { get; }
        object GetLocalToWorldMatrix();
        void GenerateSimplePrimitives(nwEVertexProperty vertexProperties, InwSimplePrimitivesCB callback);
    }
    public interface InwOpState10 { }
}

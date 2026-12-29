using System;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// A model file writer fed by the shared export walk (IFC, DXF): one element at a time, world triangles in metres.
    /// The walk decides which items are elements, reads their geometry, properties, level and colour; the sink only writes.
    /// </summary>
    public interface IElementSink : IDisposable
    {
        /// <summary>Writes one element. False when it has no usable triangles (nothing written).</summary>
        bool Add(IfcElementInput e);

        /// <summary>Elements written so far.</summary>
        int Elements { get; }
    }
}

using System.IO;
using System.IO.Compression;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>.ifczip: a zip archive holding the .ifc file (entry named like the archive, with .ifc).</summary>
    public static class IfcZip
    {
        /// <summary>Packs <paramref name="ifcPath"/> into <paramref name="zipPath"/> (written to a temporary name, renamed at the end).</summary>
        public static void Write(string ifcPath, string zipPath)
        {
            string temp = zipPath + ".partialzip";
            if (File.Exists(temp)) File.Delete(temp);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(Path.GetFileNameWithoutExtension(zipPath) + ".ifc", CompressionLevel.Optimal);
                using (var dst = entry.Open())
                using (var src = File.OpenRead(ifcPath)) src.CopyTo(dst, 1 << 20);
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(temp, zipPath);
        }
    }
}

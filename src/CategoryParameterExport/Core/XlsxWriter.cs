// Minimal streaming .xlsx writer (SpreadsheetML over System.IO.Compression).
// No third-party dependency on purpose: anything we ship next to the plugin DLL
// could clash with an assembly Navisworks or another add-in has already loaded.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace AvaTools.CategoryParameterExport.Core
{
    public enum HAlign { General, Left, Center, Right }

    /// <summary>Visual definition of a cell style. Registered once, referenced by index.</summary>
    public sealed class CellStyle
    {
        public string FontName = "Tahoma";
        public double FontSize = 10.5;
        public bool Bold;
        public bool Italic;
        public bool Underline;
        public string FontColor = "FF202020";
        public string FillColor;            // null = no fill
        public string BorderColor;          // null = no border
        public string LeftBorderStyle = "thin";
        public string LeftBorderColor;      // null = same as BorderColor
        public HAlign Align = HAlign.General;
        public bool VCenter;
        public bool Wrap;
        public string NumberFormat;         // null = General
        public int Indent;                  // 0-15 indent steps (left-aligned cells only)

        public CellStyle Clone() { return (CellStyle)MemberwiseClone(); }
    }

    public sealed class XlsxWriter : IDisposable
    {
        private readonly FileStream _file;
        private readonly ZipArchive _zip;
        // Shared strings: concurrent map so fast mode can write several sheets at once; indices are
        // assigned under a lock, lookups are lock-free.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _sst =
            new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        private readonly object _sstLock = new object();
        internal readonly object ZipLock = new object();
        private int _truncated;
        private readonly List<string> _sstList = new List<string>();
        private long _sstRefs;
        private readonly List<SheetInfo> _sheets = new List<SheetInfo>();
        private readonly List<CellStyle> _styles = new List<CellStyle>();
        private readonly Dictionary<string, int> _styleKeys = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<string> _dxfs = new List<string>();       // differential formats (conditional formatting), as XML
        private SheetWriter _open;
        private bool _closed;

        public const int MaxCellText = 32767;
        public const int MaxRows = 1048576;
        public const int MaxCols = 16384;

        /// <summary>Number of text values cut to Excel's 32,767-character cell limit.</summary>
        public int TruncatedCells { get { return _truncated; } }

        internal void AddTruncated() { System.Threading.Interlocked.Increment(ref _truncated); }

        public string Title { get; set; }

        public XlsxWriter(string path)
        {
            _file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            _zip = new ZipArchive(_file, ZipArchiveMode.Create, false, Encoding.UTF8);
            // Style 0 must be the workbook default.
            RegisterStyle(new CellStyle());
        }

        public int RegisterStyle(CellStyle s)
        {
            string key = string.Join("|", s.FontName, s.FontSize.ToString(CultureInfo.InvariantCulture), s.Bold, s.Italic,
                s.Underline, s.FontColor, s.FillColor, s.BorderColor, s.LeftBorderStyle, s.LeftBorderColor, s.Align,
                s.VCenter, s.Wrap, s.NumberFormat, s.Indent);
            int idx;
            if (_styleKeys.TryGetValue(key, out idx)) return idx;
            idx = _styles.Count;
            _styles.Add(s.Clone());
            _styleKeys[key] = idx;
            return idx;
        }

        /// <summary>Registers a fill colour (ARGB) for conditional formatting; returns its dxf index.</summary>
        public int RegisterDxfFill(string argb)
        {
            return RegisterDxf(argb, null);
        }

        /// <summary>
        /// Registers a conditional-formatting format: an optional solid fill and an optional thin border on all four sides
        /// (both ARGB). Returns its dxf index.
        /// </summary>
        public int RegisterDxf(string fillArgb, string borderArgb)
        {
            var sb = new StringBuilder("<dxf>");
            if (fillArgb != null)
                sb.Append("<fill><patternFill patternType=\"solid\"><bgColor rgb=\"" + fillArgb + "\"/></patternFill></fill>");
            if (borderArgb != null)
            {
                sb.Append("<border>");
                foreach (var side in new[] { "left", "right", "top", "bottom" })
                    sb.Append("<" + side + " style=\"thin\"><color rgb=\"" + borderArgb + "\"/></" + side + ">");
                sb.Append("</border>");
            }
            sb.Append("</dxf>");
            string xml = sb.ToString();
            int i = _dxfs.IndexOf(xml);
            if (i >= 0) return i;
            _dxfs.Add(xml);
            return _dxfs.Count - 1;
        }

        /// <summary>
        /// Starts a sheet. <paramref name="tabOrder"/> is its position in the workbook;
        /// sheets may be streamed in any order (e.g. Summary last, shown first).
        /// </summary>
        public SheetWriter AddSheet(string name, int tabOrder)
        {
            if (_open != null) throw new InvalidOperationException("Close the previous sheet first.");
            var info = new SheetInfo { Name = name, TabOrder = tabOrder, Part = _sheets.Count + 1 };
            _sheets.Add(info);
            _open = new SheetWriter(this, info, _zip.CreateEntry("xl/worksheets/sheet" + info.Part + ".xml", CompressionLevel.Fastest));
            return _open;
        }

        /// <summary>
        /// Fast mode: registers a sheet (fixing its part number and tab position) whose XML is
        /// produced into memory on any thread; <see cref="SheetWriter.Close"/> then adds it to the
        /// package under a lock. Several detached sheets may be written at the same time.
        /// </summary>
        public SheetWriter AddDetachedSheet(string name, int tabOrder)
        {
            var info = new SheetInfo { Name = name, TabOrder = tabOrder, Part = _sheets.Count + 1 };
            _sheets.Add(info);
            return new SheetWriter(this, info);
        }

        internal void SheetClosed() { _open = null; }

        internal void CommitDetached(SheetInfo info, MemoryStream buffer)
        {
            lock (ZipLock)
            {
                var e = _zip.CreateEntry("xl/worksheets/sheet" + info.Part + ".xml", CompressionLevel.Fastest);
                using (var s = e.Open())
                {
                    buffer.Position = 0;
                    buffer.CopyTo(s);
                }
            }
        }

        internal int StringIndex(string s)
        {
            int i;
            System.Threading.Interlocked.Increment(ref _sstRefs);
            if (_sst.TryGetValue(s, out i)) return i;
            lock (_sstLock)
            {
                if (_sst.TryGetValue(s, out i)) return i;
                i = _sstList.Count;
                _sstList.Add(s);
                _sst[s] = i;
                return i;
            }
        }

        public void Close()
        {
            if (_closed) return;
            if (_open != null) _open.Close();
            _sheets.Sort((a, b) => a.TabOrder.CompareTo(b.TabOrder));

            WritePictures();
            WritePart("[Content_Types].xml", ContentTypes());
            WritePart("_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
                "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/>" +
                "</Relationships>");
            // No creator / lastModifiedBy: deliverables never carry an author.
            WritePart("docProps/core.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" " +
                "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" " +
                "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<dc:title>" + Esc(Title ?? "") + "</dc:title>" +
                "<dcterms:created xsi:type=\"dcterms:W3CDTF\">" + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + "</dcterms:created>" +
                "</cp:coreProperties>");
            WritePart("docProps/app.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\">" +
                "<Application>Microsoft Excel</Application></Properties>");
            WritePart("xl/_rels/workbook.xml.rels", WorkbookRels());
            WritePart("xl/workbook.xml", WorkbookXml());
            WritePart("xl/styles.xml", StylesXml());
            WriteSharedStrings();

            _zip.Dispose();
            _file.Dispose();
            _closed = true;
        }

        public void Dispose()
        {
            if (!_closed)
            {
                try { _zip.Dispose(); } catch { }
                try { _file.Dispose(); } catch { }
                _closed = true;
            }
        }

        private void WritePart(string name, string xml)
        {
            var e = _zip.CreateEntry(name, CompressionLevel.Fastest);
            using (var s = e.Open())
            using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                w.Write(xml);
        }

        /// <summary>Pictures, drawings and their relationships (only for sheets that have pictures).</summary>
        private void WritePictures()
        {
            const string head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
            const string relNs = "http://schemas.openxmlformats.org/package/2006/relationships", docNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            int image = 0;
            foreach (var s in _sheets)
            {
                if (s.Pictures.Count == 0) continue;
                WritePart("xl/worksheets/_rels/sheet" + s.Part + ".xml.rels", head + "<Relationships xmlns=\"" + relNs + "\"><Relationship Id=\"rId1\" Type=\"" + docNs +
                          "/drawing\" Target=\"../drawings/drawing" + s.Part + ".xml\"/></Relationships>");
                var d = new StringBuilder(head + "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" " +
                                          "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"" + docNs + "\">");
                var rels = new StringBuilder(head + "<Relationships xmlns=\"" + relNs + "\">");
                for (int i = 0; i < s.Pictures.Count; i++)
                {
                    var p = s.Pictures[i];
                    image++;
                    var e = _zip.CreateEntry("xl/media/image" + image + ".png", CompressionLevel.NoCompression);
                    using (var o = e.Open()) o.Write(p.Png, 0, p.Png.Length);
                    rels.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"" + docNs + "/image\" Target=\"../media/image" + image + ".png\"/>");
                    // both corners in the picture's own cell: it moves, sizes, sorts out of view and filters with its row
                    string cell = "<xdr:col>" + (p.Col - 1) + "</xdr:col><xdr:colOff>{0}</xdr:colOff><xdr:row>" + (p.Row - 1) + "</xdr:row><xdr:rowOff>{1}</xdr:rowOff>";
                    const int emu = 9525;
                    d.Append("<xdr:twoCellAnchor editAs=\"twoCell\"><xdr:from>" + string.Format(cell, p.Pad * emu, p.Pad * emu) + "</xdr:from><xdr:to>" +
                             string.Format(cell, (p.Pad + p.Width) * emu, (p.Pad + p.Height) * emu) + "</xdr:to><xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"" + (i + 2) +
                             "\" name=\"Picture " + (i + 1) + "\" descr=\"" + Esc(p.Description ?? "") + "\"/><xdr:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></xdr:cNvPicPr></xdr:nvPicPr>" +
                             "<xdr:blipFill><a:blip r:embed=\"rId" + (i + 1) + "\"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill><xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" +
                             p.Width * emu + "\" cy=\"" + p.Height * emu + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:twoCellAnchor>");
                }
                WritePart("xl/drawings/drawing" + s.Part + ".xml", d.Append("</xdr:wsDr>").ToString());
                WritePart("xl/drawings/_rels/drawing" + s.Part + ".xml.rels", rels.Append("</Relationships>").ToString());
            }
        }

        private string ContentTypes()
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            if (_sheets.Exists(s => s.Pictures.Count > 0)) sb.Append("<Default Extension=\"png\" ContentType=\"image/png\"/>");
            foreach (var s in _sheets)
                if (s.Pictures.Count > 0) sb.Append("<Override PartName=\"/xl/drawings/drawing" + s.Part + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            foreach (var s in _sheets)
                sb.Append("<Override PartName=\"/xl/worksheets/sheet" + s.Part + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            sb.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
            sb.Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>");
            sb.Append("<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        private string WorkbookRels()
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            foreach (var s in _sheets)
                sb.Append("<Relationship Id=\"rIdS" + s.Part + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + s.Part + ".xml\"/>");
            sb.Append("<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("<Relationship Id=\"rIdSst\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private string WorkbookXml()
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            sb.Append("<bookViews><workbookView activeTab=\"0\"/></bookViews><sheets>");
            for (int i = 0; i < _sheets.Count; i++)
                sb.Append("<sheet name=\"" + Esc(_sheets[i].Name) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rIdS" + _sheets[i].Part + "\"/>");
            sb.Append("</sheets>");
            var names = new StringBuilder();
            for (int i = 0; i < _sheets.Count; i++)
            {
                var s = _sheets[i];
                string q = "'" + s.Name.Replace("'", "''") + "'";
                if (s.AutoFilterRef != null)
                    names.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"" + i + "\" hidden=\"1\">" + Esc(q + "!" + Abs(s.AutoFilterRef)) + "</definedName>");
                if (s.PrintTitleFirst > 0)
                    names.Append("<definedName name=\"_xlnm.Print_Titles\" localSheetId=\"" + i + "\">" + Esc(q + "!$" + s.PrintTitleFirst + ":$" + s.PrintTitleLast) + "</definedName>");
            }
            if (names.Length > 0) sb.Append("<definedNames>").Append(names).Append("</definedNames>");
            // Formulas carry cached values, but ask Excel to recalculate on open anyway.
            sb.Append("<calcPr calcId=\"191029\" fullCalcOnLoad=\"1\"/>");
            sb.Append("</workbook>");
            return sb.ToString();
        }

        private static string Abs(string rangeRef)
        {
            // "A4:K99" -> "$A$4:$K$99"
            var parts = rangeRef.Split(':');
            for (int p = 0; p < parts.Length; p++)
            {
                string c = parts[p];
                int k = 0;
                while (k < c.Length && char.IsLetter(c[k])) k++;
                parts[p] = "$" + c.Substring(0, k) + "$" + c.Substring(k);
            }
            return string.Join(":", parts);
        }

        private string StylesXml()
        {
            var fonts = new List<string>();
            var fills = new List<string> { "<fill><patternFill patternType=\"none\"/></fill>", "<fill><patternFill patternType=\"gray125\"/></fill>" };
            var borders = new List<string> { "<border><left/><right/><top/><bottom/><diagonal/></border>" };
            var numFmts = new List<string>();
            var xfs = new StringBuilder();

            foreach (var s in _styles)
            {
                string font = "<font>" + (s.Bold ? "<b/>" : "") + (s.Italic ? "<i/>" : "") + (s.Underline ? "<u/>" : "") +
                              "<sz val=\"" + s.FontSize.ToString(CultureInfo.InvariantCulture) + "\"/><color rgb=\"" + s.FontColor + "\"/>" +
                              "<name val=\"" + Esc(s.FontName) + "\"/><family val=\"2\"/></font>";
                int fontId = IndexOf(fonts, font);

                int fillId = 0;
                if (s.FillColor != null)
                    fillId = IndexOf(fills, "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"" + s.FillColor + "\"/><bgColor indexed=\"64\"/></patternFill></fill>");

                int borderId = 0;
                if (s.BorderColor != null)
                {
                    string lc = s.LeftBorderColor ?? s.BorderColor;
                    string b = "<border><left style=\"" + s.LeftBorderStyle + "\"><color rgb=\"" + lc + "\"/></left>" +
                               "<right style=\"thin\"><color rgb=\"" + s.BorderColor + "\"/></right>" +
                               "<top style=\"thin\"><color rgb=\"" + s.BorderColor + "\"/></top>" +
                               "<bottom style=\"thin\"><color rgb=\"" + s.BorderColor + "\"/></bottom><diagonal/></border>";
                    borderId = IndexOf(borders, b);
                }

                int numFmtId = 0;
                if (!string.IsNullOrEmpty(s.NumberFormat))
                {
                    int k = numFmts.IndexOf(s.NumberFormat);
                    if (k < 0) { numFmts.Add(s.NumberFormat); k = numFmts.Count - 1; }
                    numFmtId = 164 + k;
                }

                xfs.Append("<xf numFmtId=\"" + numFmtId + "\" fontId=\"" + fontId + "\" fillId=\"" + fillId + "\" borderId=\"" + borderId + "\" xfId=\"0\"");
                if (numFmtId != 0) xfs.Append(" applyNumberFormat=\"1\"");
                if (fontId != 0) xfs.Append(" applyFont=\"1\"");
                if (fillId != 0) xfs.Append(" applyFill=\"1\"");
                if (borderId != 0) xfs.Append(" applyBorder=\"1\"");
                if (s.Align != HAlign.General || s.VCenter || s.Wrap || s.Indent > 0)
                {
                    xfs.Append(" applyAlignment=\"1\"><alignment");
                    if (s.Align != HAlign.General) xfs.Append(" horizontal=\"" + s.Align.ToString().ToLowerInvariant() + "\"");
                    if (s.Indent > 0) xfs.Append(" indent=\"" + Math.Min(15, s.Indent).ToString(CultureInfo.InvariantCulture) + "\"");
                    if (s.VCenter) xfs.Append(" vertical=\"center\"");
                    if (s.Wrap) xfs.Append(" wrapText=\"1\"");
                    xfs.Append("/></xf>");
                }
                else xfs.Append("/>");
            }

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            if (numFmts.Count > 0)
            {
                sb.Append("<numFmts count=\"" + numFmts.Count + "\">");
                for (int i = 0; i < numFmts.Count; i++)
                    sb.Append("<numFmt numFmtId=\"" + (164 + i) + "\" formatCode=\"" + Esc(numFmts[i]) + "\"/>");
                sb.Append("</numFmts>");
            }
            sb.Append("<fonts count=\"" + fonts.Count + "\">").Append(string.Concat(fonts)).Append("</fonts>");
            sb.Append("<fills count=\"" + fills.Count + "\">").Append(string.Concat(fills)).Append("</fills>");
            sb.Append("<borders count=\"" + borders.Count + "\">").Append(string.Concat(borders)).Append("</borders>");
            sb.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
            sb.Append("<cellXfs count=\"" + _styles.Count + "\">").Append(xfs).Append("</cellXfs>");
            sb.Append("<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>");
            if (_dxfs.Count > 0)
            {
                sb.Append("<dxfs count=\"" + _dxfs.Count + "\">");
                foreach (var d in _dxfs) sb.Append(d);
                sb.Append("</dxfs>");
            }
            sb.Append("</styleSheet>");
            return sb.ToString();
        }

        private static int IndexOf(List<string> list, string item)
        {
            int i = list.IndexOf(item);
            if (i >= 0) return i;
            list.Add(item);
            return list.Count - 1;
        }

        private void WriteSharedStrings()
        {
            var e = _zip.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Fastest);
            using (var s = e.Open())
            using (var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
            {
                const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                w.WriteStartDocument(true);
                w.WriteStartElement("sst", ns);
                w.WriteAttributeString("count", _sstRefs.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("uniqueCount", _sstList.Count.ToString(CultureInfo.InvariantCulture));
                foreach (var str in _sstList)
                {
                    w.WriteStartElement("si", ns);
                    w.WriteStartElement("t", ns);
                    if (str.Length > 0 && (char.IsWhiteSpace(str[0]) || char.IsWhiteSpace(str[str.Length - 1])))
                        w.WriteAttributeString("xml", "space", null, "preserve");
                    w.WriteString(str);
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndDocument();
            }
        }

        internal static string Esc(string s)
        {
            return SecurityEscape(CleanXml(s));
        }

        private static string SecurityEscape(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        /// <summary>Removes characters that are illegal in XML 1.0 (control chars, lone surrogates).</summary>
        internal static string CleanXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? string.Empty;
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok;
                if (char.IsHighSurrogate(c))
                {
                    ok = i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
                    if (ok)
                    {
                        if (sb != null) { sb.Append(c).Append(s[i + 1]); }
                        i++;
                        continue;
                    }
                }
                else if (char.IsLowSurrogate(c)) ok = false;
                else ok = c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);

                if (!ok)
                {
                    if (sb == null) { sb = new StringBuilder(s.Length); sb.Append(s, 0, i); }
                    continue;
                }
                if (sb != null) sb.Append(c);
            }
            return sb == null ? s : sb.ToString();
        }

        public static string ColumnName(int col)
        {
            // 1-based
            var sb = new StringBuilder();
            while (col > 0)
            {
                int m = (col - 1) % 26;
                sb.Insert(0, (char)('A' + m));
                col = (col - 1) / 26;
            }
            return sb.ToString();
        }

        internal sealed class SheetInfo
        {
            public string Name;
            public int TabOrder;
            public int Part;
            public string AutoFilterRef;
            public int PrintTitleFirst;
            public int PrintTitleLast;
            public readonly List<PictureInfo> Pictures = new List<PictureInfo>();
        }

        internal sealed class PictureInfo
        {
            public int Row, Col, Width, Height, Pad;
            public byte[] Png;
            public string Description;
        }
    }

    /// <summary>Streams one worksheet. Configure columns/freeze/print before the first row.</summary>
    public sealed class SheetWriter
    {
        private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private readonly XlsxWriter _owner;
        private readonly XlsxWriter.SheetInfo _info;
        private readonly Stream _stream;
        private readonly XmlWriter _w;
        private bool _dataStarted;
        private bool _rowOpen;
        private int _lastRow;
        private int _lastCol;
        private bool _closed;

        public double[] ColumnWidths;
        public int FrozenRows;
        /// <summary>Columns frozen on the left (with <see cref="FrozenRows"/>, both at once).</summary>
        public int FrozenColumns;
        /// <summary>Switches off Excel's "number stored as text" marker (green triangle) for the whole sheet - IDs are text on purpose.</summary>
        public bool IgnoreNumbersStoredAsText;
        /// <summary>Height (pt) of every row written without its own height - one attribute for the sheet instead of one per row.</summary>
        public double? DefaultRowHeight;
        private readonly List<string[]> _conditional = new List<string[]>(); // { sqref, kind ("equal" | "expression"), value or formula, dxfId }
        public bool Landscape = true;
        public bool FitToWidth = true;
        public bool ShowGridLines = true;

        /// <summary>Used range written as &lt;dimension&gt; (e.g. "A1:L5000"); set it when known - ODBC readers use it to size the table.</summary>
        public string Dimension;

        /// <summary>Row grouping: expand/collapse button on the row above its group (tree style), not below.</summary>
        public bool OutlineSummaryAbove;

        /// <summary>Highest row outline level used (1-7); Excel shows buttons 1..(n+1).</summary>
        public int OutlineLevelMax;

        /// <summary>Excel's limit: row outline levels 0-7, i.e. level buttons 1-8.</summary>
        public const int MaxOutlineLevel = 7;

        private readonly MemoryStream _buffer; // detached (fast mode) sheets only

        internal SheetWriter(XlsxWriter owner, XlsxWriter.SheetInfo info)
        {
            _owner = owner;
            _info = info;
            _buffer = new MemoryStream(1 << 20);
            _stream = _buffer;
            _w = XmlWriter.Create(_stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        }

        internal SheetWriter(XlsxWriter owner, XlsxWriter.SheetInfo info, ZipArchiveEntry entry)
        {
            _owner = owner;
            _info = info;
            _stream = entry.Open();
            _w = XmlWriter.Create(_stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        }

        public string Name { get { return _info.Name; } }

        public void SetPrintTitles(int firstRow, int lastRow)
        {
            _info.PrintTitleFirst = firstRow;
            _info.PrintTitleLast = lastRow;
        }

        /// <summary>
        /// Tints every cell of <paramref name="sqref"/> whose (formula) value equals <paramref name="value"/>.
        /// Conditional, so the tint follows the live formula result; the status word stays in the cell.
        /// </summary>
        public void AddStatusTint(string sqref, string value, int dxfId)
        {
            _conditional.Add(new[] { sqref, "equal", value, dxfId.ToString(CultureInfo.InvariantCulture) });
        }

        /// <summary>
        /// Formats every cell of <paramref name="sqref"/> (one or more ranges separated by spaces) where
        /// <paramref name="formula"/> is true, e.g. "MOD(ROW(),2)=0" for zebra rows that stay in step after sorting.
        /// </summary>
        public void AddExpressionFormat(string sqref, string formula, int dxfId)
        {
            _conditional.Add(new[] { sqref, "expression", formula, dxfId.ToString(CultureInfo.InvariantCulture) });
        }

        public void SetAutoFilter(int firstRow, int firstCol, int lastRow, int lastCol)
        {
            _info.AutoFilterRef = XlsxWriter.ColumnName(firstCol) + firstRow + ":" + XlsxWriter.ColumnName(lastCol) + Math.Max(lastRow, firstRow);
        }

        /// <summary>
        /// Puts a PNG into a cell, <paramref name="width"/> x <paramref name="height"/> pixels at 100 % zoom, <paramref name="pad"/>
        /// pixels from its corner. The cell must be large enough: the picture is anchored to it. Any row, any time before Close.
        /// </summary>
        public void Picture(int row, int col, byte[] png, int width, int height, int pad, string description)
        {
            _info.Pictures.Add(new XlsxWriter.PictureInfo { Row = row, Col = col, Png = png, Width = width, Height = height, Pad = pad, Description = description });
        }

        private void StartData()
        {
            if (_dataStarted) return;
            _dataStarted = true;
            _w.WriteStartDocument(true);
            _w.WriteStartElement("worksheet", Ns);
            _w.WriteAttributeString("xmlns", "r", null, "http://schemas.openxmlformats.org/officeDocument/2006/relationships");

            _w.WriteStartElement("sheetPr", Ns);
            if (OutlineSummaryAbove)
            {
                _w.WriteStartElement("outlinePr", Ns);
                _w.WriteAttributeString("summaryBelow", "0");
                _w.WriteEndElement();
            }
            _w.WriteStartElement("pageSetUpPr", Ns);
            _w.WriteAttributeString("fitToPage", FitToWidth ? "1" : "0");
            _w.WriteEndElement();
            _w.WriteEndElement();

            if (!string.IsNullOrEmpty(Dimension))
            {
                _w.WriteStartElement("dimension", Ns);
                _w.WriteAttributeString("ref", Dimension);
                _w.WriteEndElement();
            }

            _w.WriteStartElement("sheetViews", Ns);
            _w.WriteStartElement("sheetView", Ns);
            if (!ShowGridLines) _w.WriteAttributeString("showGridLines", "0");
            if (_info.TabOrder == 0) _w.WriteAttributeString("tabSelected", "1");
            _w.WriteAttributeString("workbookViewId", "0");
            if (FrozenRows > 0 && FrozenColumns > 0)
            {
                string tl = XlsxWriter.ColumnName(FrozenColumns + 1) + (FrozenRows + 1);
                _w.WriteStartElement("pane", Ns);
                _w.WriteAttributeString("xSplit", FrozenColumns.ToString(CultureInfo.InvariantCulture));
                _w.WriteAttributeString("ySplit", FrozenRows.ToString(CultureInfo.InvariantCulture));
                _w.WriteAttributeString("topLeftCell", tl);
                _w.WriteAttributeString("activePane", "bottomRight");
                _w.WriteAttributeString("state", "frozen");
                _w.WriteEndElement();
                foreach (var pane in new[] { "topRight", "bottomLeft" })
                {
                    _w.WriteStartElement("selection", Ns);
                    _w.WriteAttributeString("pane", pane);
                    _w.WriteEndElement();
                }
                _w.WriteStartElement("selection", Ns);
                _w.WriteAttributeString("pane", "bottomRight");
                _w.WriteAttributeString("activeCell", tl);
                _w.WriteAttributeString("sqref", tl);
                _w.WriteEndElement();
            }
            else if (FrozenRows > 0)
            {
                _w.WriteStartElement("pane", Ns);
                _w.WriteAttributeString("ySplit", FrozenRows.ToString(CultureInfo.InvariantCulture));
                _w.WriteAttributeString("topLeftCell", "A" + (FrozenRows + 1));
                _w.WriteAttributeString("activePane", "bottomLeft");
                _w.WriteAttributeString("state", "frozen");
                _w.WriteEndElement();
            }
            _w.WriteEndElement();
            _w.WriteEndElement();

            if (OutlineLevelMax > 0 || DefaultRowHeight.HasValue)
            {
                _w.WriteStartElement("sheetFormatPr", Ns);
                _w.WriteAttributeString("defaultRowHeight", DefaultRowHeight.HasValue ? DefaultRowHeight.Value.ToString("0.##", CultureInfo.InvariantCulture) : "15");
                if (DefaultRowHeight.HasValue) _w.WriteAttributeString("customHeight", "1");
                if (OutlineLevelMax > 0)
                    _w.WriteAttributeString("outlineLevelRow", Math.Min(MaxOutlineLevel, OutlineLevelMax).ToString(CultureInfo.InvariantCulture));
                _w.WriteEndElement();
            }

            if (ColumnWidths != null && ColumnWidths.Length > 0)
            {
                _w.WriteStartElement("cols", Ns);
                for (int i = 0; i < ColumnWidths.Length; i++)
                {
                    _w.WriteStartElement("col", Ns);
                    string n = (i + 1).ToString(CultureInfo.InvariantCulture);
                    _w.WriteAttributeString("min", n);
                    _w.WriteAttributeString("max", n);
                    _w.WriteAttributeString("width", ColumnWidths[i].ToString("0.00", CultureInfo.InvariantCulture));
                    _w.WriteAttributeString("customWidth", "1");
                    _w.WriteEndElement();
                }
                _w.WriteEndElement();
            }
            _w.WriteStartElement("sheetData", Ns);
        }

        /// <summary>Rows must be written in ascending order.</summary>
        public void BeginRow(int row, double? height)
        {
            BeginRow(row, height, 0);
        }

        /// <summary>Starts a row; <paramref name="outlineLevel"/> 1-7 groups it (0 = not grouped).</summary>
        public void BeginRow(int row, double? height, int outlineLevel)
        {
            StartData();
            if (_rowOpen) EndRow();
            if (row <= _lastRow) throw new InvalidOperationException("Rows must be ascending (" + _info.Name + " row " + row + ").");
            if (row > XlsxWriter.MaxRows) throw new InvalidOperationException("Sheet '" + _info.Name + "' exceeds Excel's 1,048,576-row limit.");
            _w.WriteStartElement("row", Ns);
            _w.WriteAttributeString("r", row.ToString(CultureInfo.InvariantCulture));
            if (height.HasValue)
            {
                _w.WriteAttributeString("ht", height.Value.ToString("0.##", CultureInfo.InvariantCulture));
                _w.WriteAttributeString("customHeight", "1");
            }
            if (outlineLevel > 0)
                _w.WriteAttributeString("outlineLevel", Math.Min(MaxOutlineLevel, outlineLevel).ToString(CultureInfo.InvariantCulture));
            _rowOpen = true;
            _lastRow = row;
            _lastCol = 0;
        }

        public void EndRow()
        {
            if (!_rowOpen) return;
            _w.WriteEndElement();
            _rowOpen = false;
        }

        private void StartCell(int col, int style, string type)
        {
            if (!_rowOpen) throw new InvalidOperationException("BeginRow first.");
            if (col <= _lastCol) throw new InvalidOperationException("Cells must be ascending within a row.");
            if (col > XlsxWriter.MaxCols) throw new InvalidOperationException("Sheet '" + _info.Name + "' exceeds Excel's 16,384-column limit.");
            _lastCol = col;
            _w.WriteStartElement("c", Ns);
            _w.WriteAttributeString("r", XlsxWriter.ColumnName(col) + _lastRow.ToString(CultureInfo.InvariantCulture));
            if (style != 0) _w.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
            if (type != null) _w.WriteAttributeString("t", type);
        }

        /// <summary>Writes a text cell. Empty text still writes a styled blank cell.</summary>
        public void Text(int col, string value, int style)
        {
            value = XlsxWriter.CleanXml(value ?? string.Empty);
            if (value.Length == 0)
            {
                if (style == 0) return;
                StartCell(col, style, null);
                _w.WriteEndElement();
                return;
            }
            if (value.Length > XlsxWriter.MaxCellText)
            {
                int cut = XlsxWriter.MaxCellText;
                if (char.IsHighSurrogate(value[cut - 1])) cut--; // never split a surrogate pair
                value = value.Substring(0, cut);
                _owner.AddTruncated();
            }
            StartCell(col, style, "s");
            _w.WriteElementString("v", Ns, _owner.StringIndex(value).ToString(CultureInfo.InvariantCulture));
            _w.WriteEndElement();
        }

        public void Number(int col, double value, int style)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) { Text(col, "", style); return; }
            StartCell(col, style, null);
            _w.WriteElementString("v", Ns, value.ToString("R", CultureInfo.InvariantCulture));
            _w.WriteEndElement();
        }

        /// <summary>Formula with a cached text result (shown before Excel recalculates).</summary>
        public void FormulaText(int col, string formula, string cached, int style)
        {
            StartCell(col, style, "str");
            _w.WriteElementString("f", Ns, XlsxWriter.CleanXml(formula));
            _w.WriteElementString("v", Ns, XlsxWriter.CleanXml(cached ?? ""));
            _w.WriteEndElement();
        }

        /// <summary>Formula with a cached numeric result.</summary>
        public void FormulaNumber(int col, string formula, double cached, int style)
        {
            StartCell(col, style, null);
            _w.WriteElementString("f", Ns, XlsxWriter.CleanXml(formula));
            _w.WriteElementString("v", Ns, cached.ToString("R", CultureInfo.InvariantCulture));
            _w.WriteEndElement();
        }

        /// <summary>Sheet-internal hyperlink via HYPERLINK() - no relationship part needed.</summary>
        public void Link(int col, string targetSheet, string cell, string label, int style)
        {
            string target = "#'" + targetSheet.Replace("'", "''") + "'!" + cell;
            FormulaText(col, "HYPERLINK(\"" + target.Replace("\"", "\"\"") + "\",\"" + label.Replace("\"", "\"\"") + "\")", label, style);
        }

        public void Close()
        {
            if (_closed) return;
            StartData();
            if (_rowOpen) EndRow();
            _w.WriteEndElement(); // sheetData

            if (_info.AutoFilterRef != null)
            {
                _w.WriteStartElement("autoFilter", Ns);
                _w.WriteAttributeString("ref", _info.AutoFilterRef);
                _w.WriteEndElement();
            }

            int priority = 1;
            foreach (var cf in _conditional)
            {
                _w.WriteStartElement("conditionalFormatting", Ns);
                _w.WriteAttributeString("sqref", cf[0]);
                _w.WriteStartElement("cfRule", Ns);
                if (cf[1] == "expression")
                {
                    _w.WriteAttributeString("type", "expression");
                    _w.WriteAttributeString("dxfId", cf[3]);
                    _w.WriteAttributeString("priority", (priority++).ToString(CultureInfo.InvariantCulture));
                    _w.WriteElementString("formula", Ns, cf[2]);
                }
                else
                {
                    _w.WriteAttributeString("type", "cellIs");
                    _w.WriteAttributeString("dxfId", cf[3]);
                    _w.WriteAttributeString("priority", (priority++).ToString(CultureInfo.InvariantCulture));
                    _w.WriteAttributeString("operator", "equal");
                    _w.WriteElementString("formula", Ns, "\"" + cf[2].Replace("\"", "\"\"") + "\"");
                }
                _w.WriteEndElement();
                _w.WriteEndElement();
            }

            _w.WriteStartElement("printOptions", Ns);
            _w.WriteAttributeString("horizontalCentered", "1");
            _w.WriteEndElement();

            _w.WriteStartElement("pageMargins", Ns);
            _w.WriteAttributeString("left", "0.4");
            _w.WriteAttributeString("right", "0.4");
            _w.WriteAttributeString("top", "0.5");
            _w.WriteAttributeString("bottom", "0.5");
            _w.WriteAttributeString("header", "0.3");
            _w.WriteAttributeString("footer", "0.3");
            _w.WriteEndElement();

            _w.WriteStartElement("pageSetup", Ns);
            _w.WriteAttributeString("paperSize", "9"); // A4
            _w.WriteAttributeString("orientation", Landscape ? "landscape" : "portrait");
            if (FitToWidth)
            {
                _w.WriteAttributeString("fitToWidth", "1");
                _w.WriteAttributeString("fitToHeight", "0");
            }
            _w.WriteEndElement();

            _w.WriteStartElement("headerFooter", Ns);
            _w.WriteElementString("oddFooter", Ns, "&L&\"Tahoma,Regular\"&8&A&R&\"Tahoma,Regular\"&8Page &P of &N");
            _w.WriteEndElement();

            if (IgnoreNumbersStoredAsText)
            {
                // after headerFooter: the worksheet schema fixes the order of these elements
                _w.WriteStartElement("ignoredErrors", Ns);
                _w.WriteStartElement("ignoredError", Ns);
                _w.WriteAttributeString("sqref", "A1:XFD1048576");
                _w.WriteAttributeString("numberStoredAsText", "1");
                _w.WriteEndElement();
                _w.WriteEndElement();
            }

            if (_info.Pictures.Count > 0)
            {
                _w.WriteStartElement("drawing", Ns);
                _w.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId1");
                _w.WriteEndElement();
            }

            _w.WriteEndElement(); // worksheet
            _w.WriteEndDocument();
            _w.Flush();
            _w.Dispose();
            _closed = true;
            if (_buffer != null)
            {
                _owner.CommitDetached(_info, _buffer);
                _buffer.Dispose();
                return;
            }
            _stream.Dispose();
            _owner.SheetClosed();
        }
    }
}

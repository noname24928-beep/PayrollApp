using System.IO.Compression;
using System.Security;
using System.Text;

namespace PayrollApp;

/// كاتب ملفات إكسيل بسيط (بدون مكتبات خارجية) يدعم RTL والدمج والتنسيقات
public class XImg
{
    public int Row, Col;
    public long ColOff, RowOff, Cx, Cy;
    public byte[] Data = Array.Empty<byte>();
    public string Ext = "png";
    public string? Link;
}

public class XlsxBook
{
    public const int Normal = 0, Header = 1, Title = 2, Num = 3, Dur = 4, Bold = 5, Cell = 6, CellNum = 7, CellDur = 8, CellInt = 9, Total = 10, TotalNum = 11, TotalDur = 12, Sub = 13, Money = 14, TotalMoney = 15, Off = 16, Over = 17, Top = 18;

    public class Sheet
    {
        public List<XImg> Images = new();
        public string Name;
        public Dictionary<(int r, int c), (object v, int s)> Cells = new();
        public List<string> Merges = new();
        public Dictionary<int, double> Widths = new();
        public Dictionary<int, double> Heights = new();
        public int FreezeRow = 0;
        public bool Landscape = true;
        public void Set(int r, int c, object v, int style = Cell) => Cells[(r, c)] = (v, style);
        public void Merge(int r1, int c1, int r2, int c2) => Merges.Add($"{Col(c1)}{r1}:{Col(c2)}{r2}");
        public void FillStyle(int r, int c1, int c2, int style)
        { for (int c = c1; c <= c2; c++) if (!Cells.ContainsKey((r, c))) Cells[(r, c)] = ("", style); }
    }

    public List<Sheet> Sheets = new();

    public Sheet Add(string name)
    {
        var bad = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        foreach (var ch in bad) name = name.Replace(ch.ToString(), "");
        if (name.Length > 31) name = name.Substring(0, 31);
        if (name.Trim() == "") name = "Sheet";
        var baseName = name; int n = 2;
        while (Sheets.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        { var suf = " " + n++; name = baseName.Substring(0, Math.Min(baseName.Length, 31 - suf.Length)) + suf; }
        var sh = new Sheet { Name = name };
        Sheets.Add(sh);
        return sh;
    }

    public static string Col(int c)
    {
        var s = "";
        while (c > 0) { c--; s = (char)('A' + c % 26) + s; c /= 26; }
        return s;
    }

    static string Esc(string s) => SecurityElement.Escape(s ?? "") ?? "";

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string path, string content)
            {
                var e = zip.CreateEntry(path);
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(content);
            }
            void PutBytes(string path, byte[] b)
            {
                var e = zip.CreateEntry(path);
                using var st = e.Open();
                st.Write(b, 0, b.Length);
            }
            var drawings = new List<(int sheetNo, int k)>();
            int kk = 0;
            for (int i = 0; i < Sheets.Count; i++)
                if (Sheets[i].Images.Count > 0) drawings.Add((i + 1, ++kk));

            var ct = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/><Default Extension=\"gif\" ContentType=\"image/gif\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= Sheets.Count; i++)
                ct.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            foreach (var d in drawings)
                ct.Append($"<Override PartName=\"/xl/drawings/drawing{d.k}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>");
            ct.Append("</Types>");
            Put("[Content_Types].xml", ct.ToString());
            Put("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");

            var wb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><bookViews><workbookView/></bookViews><sheets>");
            var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= Sheets.Count; i++)
            {
                wb.Append($"<sheet name=\"{Esc(Sheets[i - 1].Name)}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>");
                rels.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
            }
            wb.Append("</sheets></workbook>");
            rels.Append($"<Relationship Id=\"rId{Sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Put("xl/workbook.xml", wb.ToString());
            Put("xl/_rels/workbook.xml.rels", rels.ToString());
            Put("xl/styles.xml", Styles());

            int mediaN = 0;
            for (int i = 0; i < Sheets.Count; i++)
            {
                var dr = drawings.FirstOrDefault(d => d.sheetNo == i + 1);
                Put($"xl/worksheets/sheet{i + 1}.xml", SheetXml(Sheets[i], dr.sheetNo != 0));
                if (dr.sheetNo == 0) continue;
                Put($"xl/worksheets/_rels/sheet{i + 1}.xml.rels", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing{dr.k}.xml\"/></Relationships>");
                var imgs = Sheets[i].Images;
                Put($"xl/drawings/drawing{dr.k}.xml", DrawingXml(imgs));
                var drels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                for (int j = 0; j < imgs.Count; j++)
                {
                    mediaN++;
                    PutBytes($"xl/media/image{mediaN}.{imgs[j].Ext}", imgs[j].Data);
                    drels.Append($"<Relationship Id=\"rIdE{j + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"../media/image{mediaN}.{imgs[j].Ext}\"/>");
                    if (imgs[j].Link != null)
                        drels.Append($"<Relationship Id=\"rIdL{j + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"{Esc(imgs[j].Link)}\" TargetMode=\"External\"/>");
                }
                drels.Append("</Relationships>");
                Put($"xl/drawings/_rels/drawing{dr.k}.xml.rels", drels.ToString());
            }
        }
        return ms.ToArray();
    }

    static string DrawingXml(List<XImg> imgs)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        for (int i = 0; i < imgs.Count; i++)
        {
            var m = imgs[i];
            string link = m.Link != null ? $"<a:hlinkClick r:id=\"rIdL{i + 1}\"/>" : "";
            sb.Append($"<xdr:oneCellAnchor><xdr:from><xdr:col>{m.Col}</xdr:col><xdr:colOff>{m.ColOff}</xdr:colOff><xdr:row>{m.Row}</xdr:row><xdr:rowOff>{m.RowOff}</xdr:rowOff></xdr:from><xdr:ext cx=\"{m.Cx}\" cy=\"{m.Cy}\"/><xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"{i + 2}\" name=\"Picture {i + 1}\">{link}</xdr:cNvPr><xdr:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></xdr:cNvPicPr></xdr:nvPicPr><xdr:blipFill><a:blip r:embed=\"rIdE{i + 1}\"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill><xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{m.Cx}\" cy=\"{m.Cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:oneCellAnchor>");
        }
        sb.Append("</xdr:wsDr>");
        return sb.ToString();
    }

    static string Styles()
    {
        // fonts: 0 normal, 1 bold white, 2 bold, 3 bold white 14
        // fills: 0 none, 1 gray125, 2 dark, 3 blue, 4 light green, 5 light gray
        // borders: 0 none, 1 thin
        // numFmts: 164 = 0.00 ; 165 = #,##0.00 ; 46 = [h]:mm (builtin)
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
        sb.Append("<numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"0.00\"/><numFmt numFmtId=\"165\" formatCode=\"#,##0.00\"/></numFmts>");
        sb.Append("<fonts count=\"4\"><font><sz val=\"11\"/><name val=\"Arial\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Arial\"/></font><font><b/><sz val=\"11\"/><name val=\"Arial\"/></font><font><b/><sz val=\"14\"/><color rgb=\"FFFFFFFF\"/><name val=\"Arial\"/></font></fonts>");
        sb.Append("<fills count=\"8\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF0B3B45\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF0D9488\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFD4EFDF\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEDEFF1\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFDE68A\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFCCFBF1\"/></patternFill></fill></fills>");
        sb.Append("<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border><border><left style=\"thin\"><color rgb=\"FFBDC3C7\"/></left><right style=\"thin\"><color rgb=\"FFBDC3C7\"/></right><top style=\"thin\"><color rgb=\"FFBDC3C7\"/></top><bottom style=\"thin\"><color rgb=\"FFBDC3C7\"/></bottom><diagonal/></border></borders>");
        sb.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
        string Xf(int num, int font, int fill, int border, string align = "center") =>
            $"<xf numFmtId=\"{num}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"{border}\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"{align}\" vertical=\"center\" wrapText=\"1\"/></xf>";
        sb.Append("<cellXfs count=\"19\">");
        sb.Append(Xf(0, 0, 0, 0, "general"));   // 0 Normal
        sb.Append(Xf(0, 1, 2, 1));              // 1 Header
        sb.Append(Xf(0, 3, 3, 0));              // 2 Title
        sb.Append(Xf(164, 0, 0, 0));            // 3 Num
        sb.Append(Xf(46, 0, 0, 0));             // 4 Dur
        sb.Append(Xf(0, 2, 0, 0, "general"));   // 5 Bold
        sb.Append(Xf(0, 0, 0, 1));              // 6 Cell
        sb.Append(Xf(164, 0, 0, 1));            // 7 CellNum
        sb.Append(Xf(46, 0, 0, 1));             // 8 CellDur
        sb.Append(Xf(1, 0, 0, 1));              // 9 CellInt
        sb.Append(Xf(0, 2, 4, 1));              // 10 Total
        sb.Append(Xf(164, 2, 4, 1));            // 11 TotalNum
        sb.Append(Xf(46, 2, 4, 1));             // 12 TotalDur
        sb.Append(Xf(0, 2, 5, 1));              // 13 Sub
        sb.Append(Xf(165, 0, 0, 1));            // 14 Money
        sb.Append(Xf(165, 2, 4, 1));            // 15 TotalMoney
        sb.Append(Xf(0, 2, 6, 1));              // 16 Off (amber)
        sb.Append(Xf(0, 2, 7, 1));              // 17 Over (light teal)
        sb.Append("<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"right\" vertical=\"top\" wrapText=\"1\"/></xf>");   // 18 Top
        sb.Append("</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
        return sb.ToString();
    }

    static string SheetXml(Sheet sh, bool drawing = false)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        sb.Append("<sheetViews><sheetView rightToLeft=\"1\" workbookViewId=\"0\">");
        if (sh.FreezeRow > 0) sb.Append($"<pane ySplit=\"{sh.FreezeRow}\" topLeftCell=\"A{sh.FreezeRow + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/>");
        sb.Append("</sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"18\"/>");
        if (sh.Widths.Count > 0)
        {
            sb.Append("<cols>");
            foreach (var w in sh.Widths.OrderBy(x => x.Key))
                sb.Append($"<col min=\"{w.Key}\" max=\"{w.Key}\" width=\"{w.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        foreach (var rg in sh.Cells.GroupBy(k => k.Key.r).OrderBy(g => g.Key))
        {
            sb.Append($"<row r=\"{rg.Key}\"");
            if (sh.Heights.TryGetValue(rg.Key, out var ht)) sb.Append($" ht=\"{ht.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" customHeight=\"1\"");
            sb.Append(">");
            foreach (var kv in rg.OrderBy(k => k.Key.c))
            {
                var (v, s) = kv.Value;
                var refc = $"{Col(kv.Key.c)}{kv.Key.r}";
                switch (v)
                {
                    case null: sb.Append($"<c r=\"{refc}\" s=\"{s}\"/>"); break;
                    case string str:
                        if (str == "") sb.Append($"<c r=\"{refc}\" s=\"{s}\"/>");
                        else sb.Append($"<c r=\"{refc}\" s=\"{s}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(str)}</t></is></c>");
                        break;
                    case int i: sb.Append($"<c r=\"{refc}\" s=\"{s}\"><v>{i}</v></c>"); break;
                    case long l: sb.Append($"<c r=\"{refc}\" s=\"{s}\"><v>{l}</v></c>"); break;
                    case double dbl: sb.Append($"<c r=\"{refc}\" s=\"{s}\"><v>{dbl.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}</v></c>"); break;
                    case decimal dm: sb.Append($"<c r=\"{refc}\" s=\"{s}\"><v>{dm.ToString(System.Globalization.CultureInfo.InvariantCulture)}</v></c>"); break;
                    default: sb.Append($"<c r=\"{refc}\" s=\"{s}\" t=\"inlineStr\"><is><t>{Esc(v.ToString())}</t></is></c>"); break;
                }
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");
        if (sh.Merges.Count > 0)
        {
            sb.Append($"<mergeCells count=\"{sh.Merges.Count}\">");
            foreach (var m in sh.Merges) sb.Append($"<mergeCell ref=\"{m}\"/>");
            sb.Append("</mergeCells>");
        }
        sb.Append($"<pageMargins left=\"0.3\" right=\"0.3\" top=\"0.4\" bottom=\"0.4\" header=\"0.2\" footer=\"0.2\"/><pageSetup paperSize=\"9\" orientation=\"{(sh.Landscape ? "landscape" : "portrait")}\" fitToWidth=\"1\" fitToHeight=\"0\"/>");
        if (drawing) sb.Append("<drawing r:id=\"rId1\"/>");
        sb.Append("</worksheet>");
        return sb.ToString();
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Grsms.Application.Common;

/// <summary>
/// 2 Dec 2026: reads the first worksheet of an Excel workbook (.xlsx) as rows of text, for Employees → Import. An .xlsx file is a
/// zip of XML parts, so no extra library is needed. Text, numbers, true/false and formula results are read; cells formatted as a
/// date come back as yyyy-MM-dd. Protected against oversized files (a size cap on every part) and XML tricks (no DTDs).
/// The old binary .xls format is not supported. Throws <see cref="InvalidDataException"/> with a message for the user.
/// </summary>
public static class XlsxReader
{
    private const long MaxPartBytes = 50L * 1024 * 1024; // uncompressed, per part
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static List<string[]> ReadFirstSheet(Stream xlsx)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(xlsx, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { throw new InvalidDataException("This is not an Excel workbook (.xlsx). Save it from Excel as \"Excel Workbook\" or as CSV UTF-8."); }

        using (zip)
        {
            var workbook = Load(zip, "xl/workbook.xml") ?? throw new InvalidDataException("This is not an Excel workbook (.xlsx): it has no worksheets.");
            var sheetPath = FirstSheetPath(zip, workbook);
            var sheet = Load(zip, sheetPath) ?? throw new InvalidDataException("The first worksheet of the workbook could not be read.");
            var shared = SharedStrings(zip);
            var dateStyles = DateStyles(zip);

            var rows = new List<string[]>();
            foreach (var row in sheet.Descendants(S + "row"))
            {
                // Empty rows are left out by Excel; keep the numbering right so "row 5" in a message is row 5 in Excel.
                if (int.TryParse((string?)row.Attribute("r"), out var number))
                    while (rows.Count < number - 1) rows.Add([]);
                var cells = new List<string>();
                var next = 0;
                foreach (var c in row.Elements(S + "c"))
                {
                    var index = ColumnIndex((string?)c.Attribute("r")) ?? next;
                    while (cells.Count < index) cells.Add("");
                    cells.Add(CellText(c, shared, dateStyles));
                    next = index + 1;
                }
                rows.Add([.. cells]);
            }
            return rows;
        }
    }

    private static string CellText(XElement c, IReadOnlyList<string> shared, IReadOnlySet<int> dateStyles)
    {
        var type = (string?)c.Attribute("t") ?? "n";
        var v = (string?)c.Element(S + "v") ?? "";
        switch (type)
        {
            case "s": return int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "";
            case "inlineStr": return Text(c.Element(S + "is"));
            case "b": return v == "1" ? "true" : "false";
            case "e": return "";
            case "str": return v;
        }
        if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return v;
        if (int.TryParse((string?)c.Attribute("s"), out var style) && dateStyles.Contains(style) && n is > 0 and < 2958466)
        {
            var date = DateTime.FromOADate(n);
            return date.TimeOfDay == TimeSpan.Zero ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        // Whole numbers (staff numbers, phone numbers) without "1E+07" or ".0".
        return n == Math.Floor(n) && Math.Abs(n) < 1e15 ? n.ToString("0", CultureInfo.InvariantCulture) : n.ToString("0.###############", CultureInfo.InvariantCulture);
    }

    /// <summary>The text of a shared or inline string: every run, without the phonetic guide.</summary>
    private static string Text(XElement? si) =>
        si is null ? "" : string.Concat(si.Descendants(S + "t").Where(t => t.Parent?.Name != S + "rPh").Select(t => t.Value));

    private static List<string> SharedStrings(ZipArchive zip) =>
        Load(zip, "xl/sharedStrings.xml")?.Root?.Elements(S + "si").Select(si => Text(si)).ToList() ?? [];

    /// <summary>The cell styles (index into cellXfs) whose number format is a date.</summary>
    private static HashSet<int> DateStyles(ZipArchive zip)
    {
        var styles = Load(zip, "xl/styles.xml")?.Root;
        var result = new HashSet<int>();
        if (styles is null) return result;
        var custom = styles.Element(S + "numFmts")?.Elements(S + "numFmt")
            .ToDictionary(f => (int?)f.Attribute("numFmtId") ?? -1, f => (string?)f.Attribute("formatCode") ?? "") ?? [];
        var xfs = styles.Element(S + "cellXfs")?.Elements(S + "xf").ToList() ?? [];
        for (var i = 0; i < xfs.Count; i++)
        {
            var id = (int?)xfs[i].Attribute("numFmtId") ?? 0;
            if (id is >= 14 and <= 22 or >= 45 and <= 47 || (custom.TryGetValue(id, out var code) && IsDateFormat(code))) result.Add(i);
        }
        return result;
    }

    /// <summary>A custom format with day, month or year codes outside quotes and [colour]/[locale] brackets.</summary>
    private static bool IsDateFormat(string code)
    {
        var bare = Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
        return bare.IndexOfAny(['d', 'm', 'y', 'D', 'M', 'Y']) >= 0 && !bare.Contains('0') && !bare.Contains('#');
    }

    private static string FirstSheetPath(ZipArchive zip, XDocument workbook)
    {
        var first = workbook.Root?.Element(S + "sheets")?.Elements(S + "sheet").FirstOrDefault()
                    ?? throw new InvalidDataException("The workbook has no worksheets.");
        var id = (string?)first.Attribute(R + "id");
        var target = Load(zip, "xl/_rels/workbook.xml.rels")?.Root?.Elements(Pr + "Relationship")
            .FirstOrDefault(r => (string?)r.Attribute("Id") == id)?.Attribute("Target")?.Value ?? "worksheets/sheet1.xml";
        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    /// <summary>"C7" → 2 (zero-based column), or null without a reference.</summary>
    private static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var col = 0;
        foreach (var ch in reference)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') col = col * 26 + (ch - 'a' + 1);
            else break;
            if (col > 16384) throw new InvalidDataException("The worksheet has a cell beyond Excel's last column.");
        }
        return col == 0 ? null : col - 1;
    }

    private static XDocument? Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        if (entry.Length > MaxPartBytes) throw new InvalidDataException("The workbook is too large. Import at most 2,000 employees at a time.");
        using var limited = new LimitedStream(entry.Open(), MaxPartBytes);
        try
        {
            using var reader = XmlReader.Create(limited, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw new InvalidDataException("The workbook could not be read. Open it in Excel, save it again and retry."); }
    }

    /// <summary>Stops reading past a size, whatever the zip says about itself.</summary>
    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if ((_read += n) > max) throw new InvalidDataException("The workbook is too large. Import at most 2,000 employees at a time.");
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal sealed class TableExportCell
    {
        public TableExportCell() { }
        public TableCellPosition Position { get; set; }
        public string Text { get; set; }
    }

    internal sealed class TableExportData
    {
        public TableExportData() { }
        public int Rows { get; set; }
        public int Columns { get; set; }
        public TableExportCell[] Cells { get; set; }
        public bool NestedTablesOmitted { get; set; }
    }

    internal static class TableExport
    {
        private const int TextLimit = 2 * 1024 * 1024;
        private const int CellLimit = 32767;
        private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string Package = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        internal static TableExportData Read(ClassicPdf pdf, PdfValue table)
        {
            var grid = TableGrid.Read(pdf, table);
            var tags = PdfEdits.Flatten(pdf.Tags).ToDictionary(tag => tag.Reference.Number);
            var reader = new TaggedTextReader(pdf);
            int total = 0;
            bool omitted = false;
            var cells = new List<TableExportCell>();
            foreach (var cell in grid.Cells)
            {
                var pieces = new List<string>();
                Collect(tags[cell.Number], reader, pieces, ref total, ref omitted);
                string text = string.Join(" ", pieces);
                if (text.Length > CellLimit) throw new InvalidDataException("A table cell exceeds the spreadsheet text limit.");
                cells.Add(new TableExportCell { Position = cell, Text = text });
            }
            if (!cells.Any(cell => !string.IsNullOrWhiteSpace(cell.Text)))
                throw new InvalidDataException("The table contains no supported cell text to export.");
            return new TableExportData { Rows = grid.Rows, Columns = grid.Columns, Cells = cells.ToArray(), NestedTablesOmitted = omitted };
        }

        private static void Collect(PdfTag tag, TaggedTextReader reader, List<string> pieces, ref int total, ref bool omitted)
        {
            if (tag.Role == "Table") { omitted = true; return; }
            string text = tag.Role == "Figure" ? DocumentAnalysis.Text(tag.Dictionary.Get("Alt")) : reader.Read(tag);
            if (!string.IsNullOrWhiteSpace(text))
            {
                text = DocumentExport.Clean(text);
                total += text.Length + 1;
                if (total > TextLimit) throw new InvalidDataException("Table text exceeds the export budget.");
                pieces.Add(text);
            }
            foreach (var child in tag.Children) Collect(child, reader, pieces, ref total, ref omitted);
        }

        internal static Task Save(string path, TableExportData data, CancellationToken cancellation)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".csv" && extension != ".xlsx") throw new InvalidDataException("Choose .csv or .xlsx for the table export.");
            if (File.Exists(path)) throw new IOException("Choose a new export filename.");
            Validate(data);
            cancellation.ThrowIfCancellationRequested();
            byte[] bytes = extension == ".csv" ? Csv(data) : Workbook(data);
            return VerifiedOutput.Publish(path, bytes, staged =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
        }

        private static void Validate(TableExportData data)
        {
            if (data == null || data.Rows < 1 || data.Rows > TableGrid.Limit || data.Columns < 1 || data.Columns > TableGrid.Limit ||
                data.Cells == null || data.Cells.Length > data.Rows * data.Columns)
                throw new InvalidDataException("Invalid table export dimensions.");
            var covered = new bool[data.Rows, data.Columns];
            int total = 0;
            foreach (var cell in data.Cells)
            {
                var p = cell == null ? null : cell.Position;
                if (p == null || cell.Text == null || cell.Text.Length > CellLimit || p.Row < 1 || p.Row > data.Rows ||
                    p.Column < 1 || p.Column > data.Columns || p.RowSpan < 1 || p.RowSpan > data.Rows - p.Row + 1 ||
                    p.ColSpan < 1 || p.ColSpan > data.Columns - p.Column + 1)
                    throw new InvalidDataException("Invalid table export cell.");
                total += cell.Text.Length + 1;
                if (total > TextLimit) throw new InvalidDataException("Table text exceeds the export budget.");
                for (int row = p.Row - 1; row < p.Row - 1 + p.RowSpan; row++)
                    for (int col = p.Column - 1; col < p.Column - 1 + p.ColSpan; col++)
                    {
                        if (covered[row, col]) throw new InvalidDataException("Overlapping table export cells.");
                        covered[row, col] = true;
                    }
            }
            foreach (bool position in covered)
                if (!position) throw new InvalidDataException("An uncovered position in the table export grid.");
        }

        private static bool FormulaLike(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char character = value[i];
                if (char.IsWhiteSpace(character) || char.IsControl(character) ||
                    char.GetUnicodeCategory(character) == UnicodeCategory.Format) continue;
                return "=+-@\uFF1D\uFF0B\uFF0D\uFF20".IndexOf(character) >= 0;
            }
            return false;
        }

        private static byte[] Csv(TableExportData data)
        {
            var values = new string[data.Rows, data.Columns];
            foreach (var cell in data.Cells) values[cell.Position.Row - 1, cell.Position.Column - 1] = cell.Text;
            var csv = new StringBuilder("\uFEFF");
            for (int y = 0; y < data.Rows; y++)
            {
                for (int x = 0; x < data.Columns; x++)
                {
                    if (x > 0) csv.Append(',');
                    string value = values[y, x] ?? "";
                    csv.Append('"');
                    if (FormulaLike(value)) csv.Append("Text: ");
                    csv.Append(value.Replace("\"", "\"\"")).Append('"');
                }
                csv.Append("\r\n");
            }
            return Encoding.UTF8.GetBytes(csv.ToString());
        }

        private static byte[] Workbook(TableExportData data)
        {
            using (var output = new MemoryStream())
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    DocumentExport.WriteEntry(zip, "[Content_Types].xml",
                        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
                    DocumentExport.WriteEntry(zip, "_rels/.rels", Relationships("officeDocument", "xl/workbook.xml"));
                    DocumentExport.WriteEntry(zip, "xl/_rels/workbook.xml.rels", Relationships("worksheet", "worksheets/sheet1.xml"));
                    DocumentExport.WriteEntry(zip, "xl/workbook.xml", "<workbook xmlns=\"" + Main + "\" xmlns:r=\"" +
                        Relationship + "\"><sheets><sheet name=\"Tagged table\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                    DocumentExport.WriteEntry(zip, "xl/worksheets/sheet1.xml", Worksheet(data));
                }
                return output.ToArray();
            }
        }

        private static string Relationships(string type, string target)
        {
            return "<Relationships xmlns=\"" + Package + "\"><Relationship Id=\"rId1\" Type=\"" +
                Relationship + "/" + type + "\" Target=\"" + target + "\"/></Relationships>";
        }

        private static string Worksheet(TableExportData data)
        {
            var sheet = new StringBuilder("<worksheet xmlns=\"" + Main + "\"><sheetData>");
            var merges = new List<string>();
            foreach (var row in data.Cells.OrderBy(cell => cell.Position.Row).ThenBy(cell => cell.Position.Column).GroupBy(cell => cell.Position.Row))
            {
                sheet.Append("<row r=\"").Append(row.Key.ToString(CultureInfo.InvariantCulture)).Append("\">");
                foreach (var cell in row)
                {
                    var p = cell.Position;
                    string start = Address(p.Row, p.Column);
                    string escaped = Regex.Replace(cell.Text, @"_[xX][0-9a-fA-F]{4}_", match => "_x005F_" + match.Value.Substring(1));
                    sheet.Append("<c r=\"").Append(start).Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                        .Append(SecurityElement.Escape(escaped)).Append("</t></is></c>");
                    if (p.RowSpan > 1 || p.ColSpan > 1)
                        merges.Add(start + ":" + Address(p.Row + p.RowSpan - 1, p.Column + p.ColSpan - 1));
                }
                sheet.Append("</row>");
            }
            sheet.Append("</sheetData>");
            if (merges.Count != 0)
            {
                sheet.Append("<mergeCells>");
                foreach (string merge in merges) sheet.Append("<mergeCell ref=\"").Append(merge).Append("\"/>");
                sheet.Append("</mergeCells>");
            }
            return sheet.Append("</worksheet>").ToString();
        }

        private static string Address(int row, int column)
        {
            string name = "";
            for (int index = column; index > 0; index = (index - 1) / 26)
                name = (char)('A' + (index - 1) % 26) + name;
            return name + row.ToString(CultureInfo.InvariantCulture);
        }
    }
}

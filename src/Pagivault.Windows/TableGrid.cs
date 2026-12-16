using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class TableCellPosition
    {
        public TableCellPosition() { }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Role { get; set; }
        public int Row { get; set; }
        public int Column { get; set; }
        public int RowSpan { get; set; }
        public int ColSpan { get; set; }
    }

    internal sealed class TableRowGroup
    {
        public TableRowGroup() { }
        public string Role { get; set; }
        public int FirstRow { get; set; }
        public int RowCount { get; set; }
    }

    internal sealed class TableGrid
    {
        internal const int Limit = 256;
        public TableGrid() { }
        public int Rows { get; set; }
        public int Columns { get; set; }
        public TableCellPosition[] Cells { get; set; }
        public TableRowGroup[] Groups { get; set; }

        internal static TableGrid Read(ClassicPdf pdf, PdfValue reference)
        {
            var table = PdfEdits.Flatten(pdf.Tags).FirstOrDefault(tag => ClassicPdf.Same(tag.Reference, reference));
            if (table == null || !ClassicPdf.Named(table.Dictionary.Get("S"), "Table") ||
                !pdf.CanUseStandardRole(table, "Table") || table.Children.Count == 0 || table.Children.Count > Limit + 1)
                throw new InvalidDataException("Choose a standard table with up to 256 rows.");
            CheckChildReferences(table);
            var groups = RowsByGroup(pdf, table);
            var rows = groups.SelectMany(group => group.Item2).ToArray();
            if (rows.Length == 0 || rows.Length > Limit)
                throw new InvalidDataException("Choose a table with 1 to 256 rows.");
            var groupEnds = new int[rows.Length];
            int boundary = 0;
            var details = new List<TableRowGroup>();
            foreach (var group in groups)
            {
                int end = boundary + group.Item2.Length;
                details.Add(new TableRowGroup { Role = group.Item1, FirstRow = boundary + 1, RowCount = group.Item2.Length });
                while (boundary < end) groupEnds[boundary++] = end;
            }
            var covered = new bool[rows.Length, Limit];
            var cells = new List<TableCellPosition>();
            for (int row = 0; row < rows.Length; row++)
            {
                var rowTag = rows[row];
                if (!ClassicPdf.Named(rowTag.Dictionary.Get("S"), "TR") || !pdf.CanUseStandardRole(rowTag, "TR"))
                    throw new InvalidDataException("Table grids require standard TR rows.");
                CheckChildReferences(rowTag);
                int column = 0;
                foreach (var cell in rowTag.Children)
                {
                    if (!IsStandardCell(pdf, cell))
                        throw new InvalidDataException("Table grids require standard TH and TD cells.");
                    var attributes = DirectAttributes(cell.Dictionary);
                    int height = Span(attributes, "RowSpan"), width = Span(attributes, "ColSpan");
                    while (column < Limit && covered[row, column]) column++;
                    if (row + height > groupEnds[row] || column + width > Limit)
                        throw new InvalidDataException("A cell span extends beyond the supported table grid or row group.");
                    for (int y = row; y < row + height; y++)
                        for (int x = column; x < column + width; x++)
                        {
                            if (covered[y, x]) throw new InvalidDataException("Table cell spans overlap.");
                            covered[y, x] = true;
                        }
                    cells.Add(new TableCellPosition { Number = cell.Reference.Number, Generation = cell.Reference.Generation,
                        Role = cell.Role, Row = row + 1, Column = column + 1, RowSpan = height, ColSpan = width });
                    column += width;
                }
            }
            if (cells.Count == 0) throw new InvalidDataException("The table has no grid cells.");
            int columns = cells.Max(cell => cell.Column + cell.ColSpan - 1);
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < columns; x++)
                    if (!covered[y, x]) throw new InvalidDataException("The tagged table grid has an uncovered position.");
            return new TableGrid { Rows = rows.Length, Columns = columns, Cells = cells.ToArray(), Groups = details.ToArray() };
        }

        private static Tuple<string, PdfTag[]>[] RowsByGroup(ClassicPdf pdf, PdfTag table)
        {
            var children = table.Children.ToList();
            var captions = children.Where(child => child.Role == "Caption").ToArray();
            if (captions.Length > 1 || (captions.Length == 1 && children[0] != captions[0] &&
                children[children.Count - 1] != captions[0]))
                throw new InvalidDataException("A supported table can have one caption before or after its rows.");
            if (captions.Length == 1) children.Remove(captions[0]);
            if (children.All(tag => tag.Role == "TR")) return new[] { Tuple.Create("TBody", children.ToArray()) };
            var groups = new List<Tuple<string, PdfTag[]>>();
            int previous = -1;
            foreach (var child in children)
            {
                int rank = child.Role == "THead" ? 0 : child.Role == "TBody" ? 1 : child.Role == "TFoot" ? 2 : -1;
                if (rank < 0 || rank < previous || (rank == previous && rank != 1) ||
                    !ClassicPdf.Named(child.Dictionary.Get("S"), child.Role) ||
                    !pdf.CanUseStandardRole(child, child.Role) || child.Children.Count == 0)
                    throw new InvalidDataException("The table has unsupported or unordered row groups.");
                previous = rank;
                CheckChildReferences(child);
                groups.Add(Tuple.Create(child.Role, child.Children.ToArray()));
            }
            return groups.ToArray();
        }

        internal static bool IsStandardCell(ClassicPdf pdf, PdfTag cell)
        {
            var type = cell.Dictionary.Get("S");
            return (ClassicPdf.Named(type, "TH") || ClassicPdf.Named(type, "TD")) && pdf.CanUseStandardRole(cell, type.Text);
        }

        internal static PdfValue DirectAttributes(PdfValue cell)
        {
            if (cell.Get("C") != null) throw new InvalidDataException("Table editing does not support class-based attributes.");
            var attributes = cell.Get("A");
            if (attributes != null && (attributes.Entries == null || !ClassicPdf.Named(attributes.Get("O"), "Table")))
                throw new InvalidDataException("Table editing requires direct Table attributes or an unset attribute.");
            return attributes;
        }

        internal static int Span(PdfValue attributes, string key)
        {
            var value = attributes == null ? null : attributes.Get(key);
            int span = value == null ? 1 : value.Integer();
            if (span < 1 || span > Limit) throw new InvalidDataException("Table spans must be from 1 to 256.");
            return span;
        }

        private static void CheckChildReferences(PdfTag tag)
        {
            var value = tag.Dictionary.Get("K");
            var references = value == null ? new PdfValue[0] : value.Items == null ? new[] { value } : value.Items.ToArray();
            if (references.Length != tag.Children.Count || !references.Zip(tag.Children,
                (reference, child) => ClassicPdf.Same(reference, child.Reference)).All(matches => matches))
                throw new InvalidDataException("The table contains unsupported or unresolved row or cell references.");
        }
    }
}

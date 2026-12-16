using System.Collections.Generic;
using System.IO;

namespace Pagivault.Windows
{
    internal static class PageMarkedContent
    {
        internal static void RequireUniqueSequence(ClassicPdf pdf, int page, int mcid)
        {
            var content = pdf.PageContent(page);
            if (content == null) throw new InvalidDataException("The page content could not be inspected.");
            var operands = new List<PdfValue>();
            int depth = 0, matches = 0;
            while (content.Skip())
            {
                var value = content.Read();
                if (value.Kind != "keyword")
                {
                    operands.Add(value);
                    if (operands.Count > 32)
                        throw new InvalidDataException("The page exceeds the marked-content operand budget.");
                    continue;
                }
                switch (value.Text)
                {
                    case "BI":
                    case "ID":
                    case "EI":
                    case "Do":
                        throw new InvalidDataException("Parent ownership repair does not support inline images or XObject paint operators.");
                    case "BMC":
                        if (operands.Count != 1 || operands[0].Kind != "name") throw InvalidSequence();
                        depth++;
                        break;
                    case "BDC":
                    case "DP":
                        if (operands.Count != 2 || operands[0].Kind != "name" || operands[1].Entries == null)
                            throw new InvalidDataException("Parent ownership repair requires direct marked-content property dictionaries.");
                        var id = operands[1].Get("MCID");
                        if (id != null)
                        {
                            int number = id.Integer();
                            if (number < 0 || value.Text == "DP") throw InvalidSequence();
                            if (number == mcid) matches++;
                        }
                        if (value.Text == "BDC") depth++;
                        break;
                    case "EMC":
                        if (operands.Count != 0 || depth == 0) throw InvalidSequence();
                        depth--;
                        break;
                }
                if (depth > 64) throw new InvalidDataException("The page exceeds the marked-content nesting budget.");
                operands.Clear();
            }
            if (depth != 0 || operands.Count != 0) throw InvalidSequence();
            if (matches != 1)
                throw new InvalidDataException("The selected MCID must occur in exactly one page marked-content sequence.");
        }

        private static InvalidDataException InvalidSequence()
        {
            return new InvalidDataException("The page contains invalid or unbalanced marked-content operators.");
        }
    }
}

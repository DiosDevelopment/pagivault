using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Pagivault.Windows
{
    internal static class MarkedText
    {
        private static readonly HashSet<string> LatinFonts = new HashSet<string>
        {
            "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique", "Courier",
            "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique", "Times-Roman", "Times-Bold",
            "Times-Italic", "Times-BoldItalic"
        };

        internal static IDictionary<int, string> Read(ClassicPdf document, int page)
        {
            return Read(document, page, false, false);
        }

        internal static IDictionary<int, string> ReadForExport(ClassicPdf document, int page)
        {
            return Read(document, page, false, true);
        }

        internal static IDictionary<int, string> ReadFormForExport(ClassicPdf document, int page, PdfValue form)
        {
            return Read(document, page, false, true, form);
        }

        internal static string ReadUntaggedPage(ClassicPdf document, int page)
        {
            string value;
            return Read(document, page, true, true).TryGetValue(0, out value) ? value : null;
        }

        private static IDictionary<int, string> Read(ClassicPdf document, int page, bool wholePage, bool export, PdfValue form = null)
        {
            var result = new Dictionary<int, StringBuilder>();
            var invalid = new HashSet<int>();
            var seen = new HashSet<int>();
            var operands = new List<PdfValue>();
            var marks = new Stack<int>();
            var savedFonts = new Stack<Func<byte[], string>>();
            var decoders = new Dictionary<string, Func<byte[], string>>();
            Func<byte[], string> decoder = null;
            bool text = false, newLine = false;
            try
            {
                PdfSyntax syntax;
                var resources = document.InheritedPageResources(page);
                if (form == null) syntax = document.PageContent(page);
                else
                {
                    var bytes = document.DecodedStream(form, 1024 * 1024);
                    syntax = new PdfSyntax(bytes, 0, bytes.Length);
                    resources = document.Dereference(document.Resolve(form).Get("Resources")) ?? resources;
                }
                var fonts = resources == null ? null : document.Dereference(resources.Get("Font"));
                if (syntax == null || fonts == null) return new Dictionary<int, string>();
                while (syntax.Skip())
                {
                    var token = syntax.Read();
                    if (token.Kind != "keyword")
                    {
                        operands.Add(token);
                        if (operands.Count > 32) return new Dictionary<int, string>();
                        continue;
                    }
                    var op = token.Text;
                    if (op == "BI")
                    {
                        if (text || operands.Count != 0) return new Dictionary<int, string>();
                        syntax.ReadInlineImage(document, resources);
                        continue;
                    }
                    if (op == "ID" || op == "EI") return new Dictionary<int, string>();
                    if (op == "q") savedFonts.Push(decoder);
                    if (op == "Q")
                    {
                        if (savedFonts.Count == 0) return new Dictionary<int, string>();
                        decoder = savedFonts.Pop();
                    }
                    if (op == "BT") { if (text) return new Dictionary<int, string>(); text = true; newLine = true; }
                    if (op == "ET") { if (!text) return new Dictionary<int, string>(); text = false; }
                    if (op == "Tf")
                    {
                        decoder = null;
                        if (operands.Count == 2 && operands[0].Kind == "name")
                        {
                            string name = operands[0].Text;
                            if (!decoders.TryGetValue(name, out decoder))
                                decoders.Add(name, decoder = Decoder(document, fonts.Get(name), export));
                        }
                    }
                    if (export && (op == "T*" || op == "'" || op == "\"" ||
                        ((op == "Td" || op == "TD") && operands.Count == 2 && operands[1].Real() != 0)))
                        newLine = true;
                    if (op == "BDC" || op == "BMC")
                    {
                        if (operands.Count != (op == "BDC" ? 2 : 1)) return new Dictionary<int, string>();
                        var property = op == "BDC" ? operands[1] : null;
                        if (property != null && property.Kind == "name" && resources != null)
                        {
                            var properties = document.Dereference(resources.Get("Properties"));
                            property = properties == null ? null : document.Dereference(properties.Get(property.Text));
                        }
                        var mcid = property == null || operands[0].IsName("Artifact") ? null : property.Get("MCID");
                        int id = mcid == null ? -1 : mcid.Integer();
                        if (id >= 0 && !seen.Add(id)) invalid.Add(id);
                        marks.Push(id);
                    }
                    if (op == "EMC")
                    {
                        if (marks.Count == 0) return new Dictionary<int, string>();
                        marks.Pop();
                    }
                    int owner = wholePage ? 0 : marks.Count == 0 ? -1 : marks.Peek();
                    if (owner >= 0 && (op == "Tj" || op == "TJ" || op == "'" || op == "\""))
                    {
                        if (!text || decoder == null || operands.Count == 0 || (!wholePage && marks.Count != 1))
                            invalid.Add(owner);
                        else
                        {
                            var piece = operands[operands.Count - 1];
                            var value = ReadRun(piece, op == "TJ", decoder);
                            if (value == null) invalid.Add(owner);
                            else
                            {
                                StringBuilder line;
                                if (!result.TryGetValue(owner, out line)) result.Add(owner, line = new StringBuilder());
                                if (line.Length + value.Length > (wholePage ? 64000 : 4000)) invalid.Add(owner);
                                else
                                {
                                    if (export && newLine && line.Length > 0) line.Append(wholePage ? '\n' : ' ');
                                    line.Append(value);
                                    if (!export) line.Append(' ');
                                }
                            }
                        }
                    }
                    if (op == "Tj" || op == "TJ" || op == "'" || op == "\"") newLine = false;
                    operands.Clear();
                }
                if (marks.Count != 0 || savedFonts.Count != 0 || text || operands.Count != 0) return new Dictionary<int, string>();
            }
            catch (InvalidDataException) { return new Dictionary<int, string>(); }
            return result.Where(item => !invalid.Contains(item.Key)).ToDictionary(item => item.Key, item => item.Value.ToString().Trim());
        }

        private static string ReadRun(PdfValue value, bool array, Func<byte[], string> decode)
        {
            if (!array) return value.ByteString == null ? null : decode(value.ByteString);
            if (value.Items == null) return null;
            var result = new StringBuilder();
            foreach (var item in value.Items)
            {
                if (item.Kind == "number")
                {
                    if (IsWordGap(item.Real())) result.Append(' ');
                }
                else
                {
                    var text = item.ByteString == null ? null : decode(item.ByteString);
                    if (text == null) return null;
                    result.Append(text);
                }
                if (result.Length > 4000) return null;
            }
            return result.ToString();
        }

        internal static bool IsWordGap(double adjustment) { return adjustment < -180; }

        private static Func<byte[], string> Decoder(ClassicPdf document, PdfValue reference, bool export)
        {
            var font = document.Dereference(reference);
            if (font == null) return null;
            var unicode = font.Get("ToUnicode");
            if (unicode != null)
            {
                if (!export) return null;
                var mapping = UnicodeFontMap.Read(document, unicode);
                return mapping == null ? null : (Func<byte[], string>)mapping.Decode;
            }
            if (export || font.Get("Widths") == null)
            {
                var editableFont = TextEditFont.Open(document, reference);
                if (editableFont != null) return editableFont.Decode;
            }
            if (!ClassicPdf.Named(font.Get("Subtype"), "Type1") || font.Get("FontDescriptor") != null) return null;
            var name = font.Get("BaseFont");
            var encoding = font.Get("Encoding");
            if (name == null || name.Kind != "name" || !LatinFonts.Contains(name.Text) ||
                (encoding != null && !encoding.IsName("WinAnsiEncoding") && !encoding.IsName("StandardEncoding"))) return null;
            return bytes => bytes.All(c => c >= 32 && c <= 126) ? PdfSyntax.Bytes.GetString(bytes) : null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class TextEditFont
    {
        private readonly StandardPdfFont standard;
        private readonly Encoding singleByte;
        private readonly UnicodeFontMap unicode;
        private readonly Dictionary<int, double> widths;
        private readonly double defaultWidth;
        private readonly int codeSize = 1;

        private TextEditFont(StandardPdfFont standard) { this.standard = standard; }

        private TextEditFont(UnicodeFontMap unicode, Encoding singleByte, Dictionary<int, double> widths, double defaultWidth, int codeSize)
        {
            this.unicode = unicode;
            this.singleByte = singleByte;
            this.widths = widths;
            this.defaultWidth = defaultWidth;
            this.codeSize = codeSize;
        }

        internal static TextEditFont Open(ClassicPdf pdf, PdfValue reference)
        {
            var font = pdf.Dereference(reference);
            if (font == null) return null;
            if (ClassicPdf.Named(font.Get("Subtype"), "Type0") && ClassicPdf.Named(font.Get("Encoding"), "Identity-H"))
            {
                var map = UnicodeFontMap.Read(pdf, font.Get("ToUnicode"));
                var descendants = pdf.Dereference(font.Get("DescendantFonts"));
                if (map == null || map.CodeByteCount != 2 || descendants == null ||
                    descendants.Items == null || descendants.Items.Count != 1) return null;
                var cid = pdf.Dereference(descendants.Items[0]);
                if (cid == null || !ClassicPdf.Named(cid.Get("Subtype"), "CIDFontType2")) return null;
                var metrics = pdf.Dereference(cid.Get("W"));
                var widths = new Dictionary<int, double>();
                if (metrics != null)
                {
                    if (metrics.Items == null) return null;
                    var items = metrics.Items;
                    for (int i = 0; i < items.Count;)
                    {
                        int first = items[i++].Integer();
                        if (i >= items.Count || first < 0 || first > 65535) return null;
                        var next = items[i++];
                        if (next.Items != null)
                        {
                            if (next.Items.Count > 65536 - first) return null;
                            foreach (var width in next.Items) widths[first++] = CheckWidth(width.Real());
                        }
                        else
                        {
                            int last = next.Integer();
                            if (last < first || last > 65535 || i >= items.Count || last - first > 8192) return null;
                            double width = CheckWidth(items[i++].Real());
                            for (int k = first; k <= last; k++) widths[k] = width;
                        }
                        if (widths.Count > 8192) return null;
                    }
                }
                var fallback = cid.Get("DW");
                return new TextEditFont(map, null, widths, fallback == null ? 1000 : CheckWidth(fallback.Real()), 2);
            }
            bool type1 = ClassicPdf.Named(font.Get("Subtype"), "Type1");
            if (!type1 && !ClassicPdf.Named(font.Get("Subtype"), "TrueType")) return null;
            var encoding = pdf.Dereference(font.Get("Encoding"));
            if (encoding != null && encoding.Entries != null && encoding.Get("Differences") == null)
                encoding = pdf.Dereference(encoding.Get("BaseEncoding"));
            if (encoding != null && encoding.Kind == "null") encoding = null;
            var winAnsi = ClassicPdf.Named(encoding, "WinAnsiEncoding")
                ? Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) : null;
            var mapRef = font.Get("ToUnicode");
            var explicitWidths = pdf.Dereference(font.Get("Widths"));
            if (explicitWidths != null)
            {
                var map = mapRef == null ? null : UnicodeFontMap.Read(pdf, mapRef);
                var start = font.Get("FirstChar");
                if ((mapRef != null && (map == null || map.CodeByteCount != 1)) || (map == null && winAnsi == null) ||
                    start == null || explicitWidths.Items == null) return null;
                int first = start.Integer();
                if (first < 0 || first > 255 || explicitWidths.Items.Count > 256 - first) return null;
                var widths = new Dictionary<int, double>();
                foreach (var item in explicitWidths.Items) widths.Add(first++, CheckWidth(item.Real()));
                return new TextEditFont(map, winAnsi, widths, 0, 1);
            }
            if (!type1 || font.Get("FontDescriptor") != null || mapRef != null) return null;
            var standard = StandardPdfFont.Open(font.Get("BaseFont"), encoding);
            return standard == null ? null : new TextEditFont(standard);
        }

        internal string Decode(byte[] data)
        {
            if (standard != null) return standard.Decode(data);
            if (data.Length % codeSize != 0) return null;
            for (int i = 0; i < data.Length; i += codeSize)
                if (Width(Code(data, i)) <= 0) return null;
            try
            {
                if (unicode != null) return unicode.Decode(data);
                return singleByte == null ? Encoding.ASCII.GetString(data) : singleByte.GetString(data);
            }
            catch (DecoderFallbackException) { return null; }
        }

        internal byte[] Encode(string value)
        {
            if (standard != null) return standard.Encode(value);
            try
            {
                byte[] encoded = unicode != null ? unicode.EncodeSingleCharacters(value) :
                    (singleByte ?? Encoding.ASCII).GetBytes(value);
                return encoded != null && Decode(encoded) == value ? encoded : null;
            }
            catch (EncoderFallbackException) { return null; }
        }

        internal double Advance(byte[] data, double size)
        {
            double width = 0;
            for (int i = 0; i < data.Length; i += codeSize) width += Width(Code(data, i));
            return width * size / 1000;
        }

        private int Code(byte[] data, int index) { return codeSize == 1 ? data[index] : (data[index] << 8) | data[index + 1]; }

        private double Width(int code)
        {
            if (standard != null) return standard.Width(code);
            double width;
            return widths.TryGetValue(code, out width) ? width : defaultWidth;
        }

        private static double CheckWidth(double value)
        {
            if (value < 0 || value > 4000) throw new InvalidDataException("Unsupported text font metrics.");
            return value;
        }
    }
}

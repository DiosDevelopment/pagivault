using System;

namespace Pagivault.Windows
{
    internal sealed class StandardPdfFont
    {
        private const int FirstCode = 32;
        private readonly ushort[] advances;
        private readonly string characters;
        private readonly byte[] glyphs;

        private StandardPdfFont(ushort[] advances, string characters, byte[] glyphs = null)
        {
            this.advances = advances;
            this.characters = characters;
            this.glyphs = glyphs;
        }

        internal static StandardPdfFont Open(PdfValue face, PdfValue encoding)
        {
            if (face == null || face.Kind != "name") return null;
            if (face.Text == "Symbol")
                return encoding == null ? new StandardPdfFont(StandardPdfFontData.SymbolAdvances, StandardPdfFontData.SymbolCharacters) : null;
            if (face.Text == "ZapfDingbats")
                return encoding == null ? new StandardPdfFont(StandardPdfFontData.ZapfDingbatsAdvances, StandardPdfFontData.ZapfDingbatsCharacters) : null;

            byte[] glyphs;
            if (encoding == null || encoding.IsName("StandardEncoding")) glyphs = StandardPdfFontData.Standard;
            else if (encoding.IsName("WinAnsiEncoding")) glyphs = StandardPdfFontData.WinAnsi;
            else if (encoding.IsName("MacRomanEncoding")) glyphs = StandardPdfFontData.MacRoman;
            else return null;

            ushort[] widths;
            switch (face.Text)
            {
                case "Helvetica": case "Helvetica-Oblique": widths = StandardPdfFontData.Helvetica; break;
                case "Helvetica-Bold": case "Helvetica-BoldOblique": widths = StandardPdfFontData.HelveticaBold; break;
                case "Courier": case "Courier-Bold": case "Courier-Oblique": case "Courier-BoldOblique":
                    widths = StandardPdfFontData.Courier; break;
                case "Times-Roman": widths = StandardPdfFontData.TimesRoman; break;
                case "Times-Bold": widths = StandardPdfFontData.TimesBold; break;
                case "Times-Italic": widths = StandardPdfFontData.TimesItalic; break;
                case "Times-BoldItalic": widths = StandardPdfFontData.TimesBoldItalic; break;
                default: return null;
            }
            return new StandardPdfFont(widths, StandardPdfFontData.LatinCharacters, glyphs);
        }

        private int Glyph(int code)
        {
            int index = code - FirstCode;
            if (index < 0 || code > byte.MaxValue) return -1;
            return glyphs == null ? index : glyphs[index];
        }

        internal int Width(int code)
        {
            int glyph = Glyph(code);
            return glyph < 0 ? 0 : advances[glyph];
        }

        internal string Decode(byte[] bytes)
        {
            var value = new char[bytes.Length];
            for (int i = 0; i < bytes.Length; i++)
            {
                int glyph = Glyph(bytes[i]);
                if (glyph < 0 || advances[glyph] == 0 || characters[glyph] == '\0') return null;
                value[i] = characters[glyph];
            }
            return new string(value);
        }

        internal byte[] Encode(string value)
        {
            var bytes = new byte[value.Length];
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\0') return null;
                int code = FirstCode;
                for (; code <= byte.MaxValue; code++)
                {
                    int glyph = Glyph(code);
                    if (advances[glyph] != 0 && characters[glyph] == value[i]) break;
                }
                if (code > byte.MaxValue) return null;
                bytes[i] = (byte)code;
            }
            return bytes;
        }
    }
}

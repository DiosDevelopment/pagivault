using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Pagivault.Windows
{
    internal sealed partial class PdfSyntax
    {
        private const int InlineLimit = 64 * 1024;
        private const int InlineDecodedLimit = 1024 * 1024;

        // Called immediately after BI. Position is left just after the verified EI token.
        internal PdfValue ReadInlineImage(ClassicPdf pdf, PdfValue resources)
        {
            var entries = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
            while (true)
            {
                var key = Read();
                if (key.Kind == "keyword" && key.Text == "ID") break;
                if (key.Kind != "name" || entries.Count >= 24) throw InvalidInline();
                string name = InlineKey(key.Text);
                if (entries.ContainsKey(name)) throw InvalidInline();
                var value = Read();
                if (value.Kind == "keyword" || value.Kind == "reference") throw InvalidInline();
                entries.Add(name, value);
            }

            if (Position >= limit || !Space(data[Position])) throw InvalidInline();
            int start = ++Position;
            int maximum = start + Math.Min(InlineLimit, limit - start);
            var dictionary = new PdfValue("dictionary", null, 0, 0) { Entries = entries };
            var specification = dictionary.Get("Filter");
            var filter = specification == null ? null : specification.Items == null ? specification :
                specification.Items.Count > 0 && specification.Items.Count <= 4 ? specification.Items[0] : null;
            var parameters = dictionary.Get("DecodeParms");
            int expected = InlineSize(dictionary, pdf, resources);
            if (specification != null && filter == null) throw InvalidInline();
            bool hex = ClassicPdf.Named(filter, "AHx") || ClassicPdf.Named(filter, "ASCIIHexDecode");
            bool ascii85 = ClassicPdf.Named(filter, "A85") || ClassicPdf.Named(filter, "ASCII85Decode");
            int end;
            if (filter == null)
            {
                if (parameters != null && parameters.Kind != "null" || expected > maximum - start) throw InvalidInline();
                end = start + expected;
            }
            else if (ascii85 || hex)
            {
                end = InlineAsciiEnd(start, maximum, ascii85);
                var outer = new PdfValue("dictionary", null, 0, 0) { Entries = new Dictionary<string, PdfValue> { { "Filter", filter } } };
                int count = PdfStreams.Decode(data, start, end - start, outer, InlineDecodedLimit).Length;
                if (OnlyInlineFilter(specification) && count != expected) throw InvalidInline();
            }
            else if (OnlyInlineFilter(specification) && (filter.IsName("Fl") || filter.IsName("FlateDecode")))
            {
                if (parameters != null && parameters.Items != null)
                {
                    if (parameters.Items.Count != 1) throw InvalidInline();
                    parameters = parameters.Items[0];
                }
                end = InlineFlateEnd(start, maximum, InlinePredictedSize(parameters, expected, dictionary.Get("Height").Integer()));
            }
            else if (OnlyInlineFilter(specification) && (filter.IsName("RL") || filter.IsName("RunLengthDecode")))
                end = InlineRunLengthEnd(start, maximum, expected);
            else if (OnlyInlineFilter(specification) && (filter.IsName("DCT") || filter.IsName("DCTDecode")))
                end = InlineJpegEnd(start, maximum);
            else throw new InvalidDataException("Inline image filter has no supported framing rule.");

            var length = dictionary.Get("Length");
            if (length != null && length.Integer() != end - start) throw InvalidInline();
            if (end >= limit || !Space(data[end])) throw InvalidInline();
            do { end++; } while (end < limit && Space(data[end]));
            if (end > limit - 2 || data[end] != 'E' || data[end + 1] != 'I' ||
                (end + 2 < limit && !Space(data[end + 2]) && !Delimiter(data[end + 2]))) throw InvalidInline();
            Position = end + 2;
            return dictionary;
        }

        private static bool OnlyInlineFilter(PdfValue filter) { return filter.Items == null || filter.Items.Count == 1; }

        private static string InlineKey(string key)
        {
            switch (key)
            {
                case "BPC": return "BitsPerComponent";
                case "CS": return "ColorSpace";
                case "D": return "Decode";
                case "DP": return "DecodeParms";
                case "F": return "Filter";
                case "H": return "Height";
                case "I": return "Interpolate";
                case "IM": return "ImageMask";
                case "L": return "Length";
                case "W": return "Width";
                default: return key;
            }
        }

        private static int InlineSize(PdfValue image, ClassicPdf pdf, PdfValue resources)
        {
            int width = InlineNumber(image.Get("Width"), 0), height = InlineNumber(image.Get("Height"), 0);
            var mask = image.Get("ImageMask");
            if (mask != null && mask.Kind != "true" && mask.Kind != "false") throw InvalidInline();
            bool stencil = mask != null && mask.Kind == "true";
            int bits = InlineNumber(image.Get("BitsPerComponent"), stencil ? 1 : 0);
            var space = image.Get("ColorSpace");
            if (width <= 0 || width > 16384 || height <= 0 || height > 16384 ||
                (bits != 1 && bits != 2 && bits != 4 && bits != 8 && bits != 16) ||
                (stencil && (bits != 1 || space != null))) throw InvalidInline();
            int components = stencil ? 1 : InlineComponents(space, pdf, resources);
            long length = ((width * (long)components * bits + 7) / 8) * height;
            if (length > 64 * 1024 * 1024) throw InvalidInline();
            return (int)length;
        }

        private static int InlineComponents(PdfValue space, ClassicPdf pdf, PdfValue resources)
        {
            int components = DeviceComponents(space);
            if (components != 0) return components;
            if (space != null && space.Kind == "name" && resources != null)
            {
                var spaces = pdf.Dereference(resources.Get("ColorSpace"));
                space = spaces == null ? null : pdf.Dereference(spaces.Get(space.Text));
                components = DeviceComponents(space);
                if (components != 0) return components;
            }
            if (space == null || space.Items == null || space.Items.Count != 4 ||
                !space.Items[0].IsName("I") && !space.Items[0].IsName("Indexed")) throw InvalidInline();
            int baseComponents = DeviceComponents(space.Items[1]);
            int high = space.Items[2].Integer();
            var lookup = space.Items[3].ByteString;
            if (baseComponents == 0 || high < 0 || high > 255 || lookup == null || lookup.Length != (high + 1) * baseComponents)
                throw InvalidInline();
            return 1;
        }

        private static int DeviceComponents(PdfValue space)
        {
            if (space == null || space.Kind != "name") return 0;
            switch (space.Text)
            {
                case "G": case "DeviceGray": return 1;
                case "RGB": case "DeviceRGB": return 3;
                case "CMYK": case "DeviceCMYK": return 4;
                default: return 0;
            }
        }

        private int InlineAsciiEnd(int start, int maximum, bool ascii85)
        {
            for (int i = start; i < maximum; i++)
            {
                if (!ascii85 && data[i] == '>') return i + 1;
                if (ascii85 && data[i] == '~')
                {
                    if (i + 1 < maximum && data[i + 1] == '>') return i + 2;
                    break;
                }
            }
            throw InvalidInline();
        }

        private static int InlinePredictedSize(PdfValue parameters, int expected, int rows)
        {
            if (expected > InlineDecodedLimit) throw InvalidInline();
            if (parameters == null || parameters.Kind == "null") return expected;
            if (parameters.Entries == null) throw InvalidInline();
            int predictor = InlineNumber(parameters.Get("Predictor"), 1);
            if (predictor == 1 || predictor == 2) return expected;
            if (predictor >= 10 && predictor <= 15 && expected + rows <= InlineDecodedLimit) return expected + rows;
            throw InvalidInline();
        }

        private int InlineRunLengthEnd(int cursor, int maximum, int expected)
        {
            int size = 0;
            while (cursor < maximum)
            {
                int packet = data[cursor++];
                if (packet == 128)
                {
                    if (size == expected) return cursor;
                    break;
                }
                int decoded = packet < 128 ? packet + 1 : 257 - packet;
                int encoded = packet < 128 ? decoded : 1;
                if (encoded > maximum - cursor || decoded > expected - size) break;
                cursor += encoded;
                size += decoded;
            }
            throw InvalidInline();
        }

        private int InlineJpegEnd(int cursor, int maximum)
        {
            if (maximum - cursor < 2 || data[cursor++] != 0xff || data[cursor++] != 0xd8) throw InvalidInline();
            bool entropy = false, seenScan = false;
            while (cursor < maximum)
            {
                if (data[cursor++] != 0xff)
                {
                    if (entropy) continue;
                    break;
                }
                while (cursor < maximum && data[cursor] == 0xff) cursor++;
                if (cursor >= maximum) break;
                int marker = data[cursor++];
                if (entropy && (marker == 0 || marker >= 0xd0 && marker <= 0xd7)) continue;
                if (marker == 0xd9 && seenScan) return cursor;
                if (marker < 0xc0 || marker >= 0xd0 && marker <= 0xd9 || marker == 0xff || maximum - cursor < 2) break;
                int length = data[cursor] * 256 + data[cursor + 1];
                if (length < 2 || length > maximum - cursor) break;
                cursor += length;
                entropy = marker == 0xda;
                seenScan |= entropy;
            }
            throw InvalidInline();
        }

        private int InlineFlateEnd(int start, int maximum, int expected)
        {
            if (maximum - start < 6 || (data[start] & 15) != 8 || data[start] >> 4 > 7 ||
                ((data[start] << 8) + data[start + 1]) % 31 != 0 || (data[start + 1] & 32) != 0) throw InvalidInline();
            using (var input = new InlineDeflateInput(data, start + 2, maximum - 4))
            using (var zip = new DeflateStream(input, CompressionMode.Decompress))
            {
                var buffer = new byte[4096];
                int size = 0, read;
                uint a = 1, b = 0;
                while ((read = zip.Read(buffer, 0, buffer.Length)) != 0)
                {
                    size += read;
                    if (size > expected) throw InvalidInline();
                    for (int i = 0; i < read; i++) { a = (a + buffer[i]) % 65521; b = (b + a) % 65521; }
                }
                int checksum = start + 2 + (int)input.Position;
                uint stored = (uint)data[checksum] << 24 | (uint)data[checksum + 1] << 16 |
                    (uint)data[checksum + 2] << 8 | data[checksum + 3];
                if (size != expected || (b << 16 | a) != stored) throw InvalidInline();
                return checksum + 4;
            }
        }

        // DeflateStream may buffer a whole read from its input. Limit each read so its
        // position stops at the end of DEFLATE and leaves the Adler checksum untouched.
        private sealed class InlineDeflateInput : MemoryStream
        {
            internal InlineDeflateInput(byte[] data, int start, int end) : base(data, start, end - start, false) { }
            public override int Read(byte[] buffer, int index, int count)
            {
                int read = base.Read(buffer, index, Math.Min(1, count));
                if (count != 0 && read == 0) throw InvalidInline();
                return read;
            }
        }

        private static int InlineNumber(PdfValue value, int fallback) { return value == null ? fallback : value.Integer(); }
        private static InvalidDataException InvalidInline() { return new InvalidDataException("Malformed inline image or unsupported image parameters."); }
    }
}

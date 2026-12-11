using System;
using System.IO;
using System.IO.Compression;

namespace Pagivault.Windows
{
    internal static class PdfStreams
    {
        internal static byte[] Decode(byte[] source, int offset, int count, PdfValue dictionary, int limit)
        {
            var filter = dictionary.Get("Filter");
            if (filter == null)
            {
                if (count > limit) throw new InvalidDataException("PDF stream exceeds its inspection budget.");
                var plain = new byte[count];
                Buffer.BlockCopy(source, offset, plain, 0, count);
                return plain;
            }
            var parameters = dictionary.Get("DecodeParms");
            if (filter.Items == null) return DecodeFilter(source, offset, count, filter, parameters, limit);
            if (filter.Items.Count == 0 || filter.Items.Count > 4 ||
                (parameters != null && parameters.Kind != "null" &&
                 (parameters.Items == null || parameters.Items.Count != filter.Items.Count)))
                throw new InvalidDataException("Invalid or excessive PDF filter pipeline.");
            byte[] result = null;
            for (int i = 0; i < filter.Items.Count; i++)
            {
                result = DecodeFilter(source, offset, count, filter.Items[i],
                    parameters == null || parameters.Items == null ? null : parameters.Items[i], limit);
                source = result;
                offset = 0;
                count = result.Length;
            }
            return result;
        }

        private static byte[] DecodeFilter(byte[] source, int offset, int count, PdfValue filter, PdfValue parameters, int limit)
        {
            if (filter.IsName("ASCIIHexDecode") || filter.IsName("AHx"))
                return DecodeAscii(source, offset, count, limit, false, parameters);
            if (filter.IsName("ASCII85Decode") || filter.IsName("A85"))
                return DecodeAscii(source, offset, count, limit, true, parameters);
            if (!filter.IsName("FlateDecode") && !filter.IsName("Fl"))
                throw new InvalidDataException("This PDF stream uses an unsupported filter.");
            if (count < 6 || (source[offset] & 15) != 8 || source[offset] >> 4 > 7 ||
                ((source[offset] << 8) + source[offset + 1]) % 31 != 0 || (source[offset + 1] & 32) != 0)
                throw new InvalidDataException("Invalid PDF zlib stream header.");
            byte[] decoded;
            using (var input = new MemoryStream(source, offset + 2, count - 6, false))
            using (var zip = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192];
                int read;
                while ((read = zip.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (output.Length + read > limit)
                        throw new InvalidDataException("Decoded PDF stream exceeds its inspection budget.");
                    output.Write(buffer, 0, read);
                }
                decoded = output.ToArray();
            }
            uint a = 1, b = 0;
            foreach (var value in decoded) { a = (a + value) % 65521; b = (b + a) % 65521; }
            int checksum = offset + count - 4;
            uint expected = (uint)source[checksum] << 24 | (uint)source[checksum + 1] << 16 |
                (uint)source[checksum + 2] << 8 | source[checksum + 3];
            if ((b << 16 | a) != expected) throw new InvalidDataException("PDF zlib checksum disagrees with decoded bytes.");
            if (parameters == null || parameters.Kind == "null")
                return decoded;
            if (parameters.Entries == null) throw new InvalidDataException("Unsupported PDF filter parameters.");
            if (Number(parameters, "Predictor", 1) == 1) return decoded;
            if (Number(parameters, "Colors", 1) != 1 || Number(parameters, "BitsPerComponent", 8) != 8)
                throw new InvalidDataException("Unsupported PDF prediction format.");
            int predictor = Number(parameters, "Predictor", 1), columns = Number(parameters, "Columns", 1);
            if (predictor < 10 || predictor > 15 || columns < 1 || columns > 65535 || decoded.Length % (columns + 1) != 0)
                throw new InvalidDataException("Unsupported PDF predictor or row length.");
            return UndoPrediction(decoded, columns);
        }

        private static byte[] DecodeAscii(byte[] source, int offset, int count, int limit, bool ascii85, PdfValue parameters)
        {
            if (parameters != null && parameters.Kind != "null" && (parameters.Entries == null || parameters.Entries.Count != 0))
                throw new InvalidDataException("Unexpected ASCII filter parameters.");
            int digits = 0;
            ulong group = 0;
            bool ended = false;
            using (var result = new MemoryStream())
            {
                for (int index = offset; index < offset + count; index++)
                {
                    byte value = source[index];
                    if (value == 0 || value == 9 || value == 10 || value == 12 || value == 13 || value == 32) continue;
                    if (ended) throw new InvalidDataException("Trailing data after ASCII filter EOD.");
                    if ((!ascii85 && value == '>') || (ascii85 && value == '~' && index + 1 < offset + count && source[index + 1] == '>'))
                    {
                        ended = true;
                        if (ascii85) index++;
                        continue;
                    }
                    if (ascii85)
                    {
                        if (value == 'z' && digits == 0) { PushWord(result, 0, 4, limit); continue; }
                        if (value < '!' || value > 'u')
                            throw new InvalidDataException("Invalid ASCII85 stream byte.");
                        group = group * 85 + (uint)(value - '!');
                        if (++digits == 5) { PushWord(result, group, 4, limit); digits = 0; group = 0; }
                    }
                    else
                    {
                        int hex = "0123456789abcdef".IndexOf(char.ToLowerInvariant((char)value));
                        if (hex < 0) throw new InvalidDataException("Invalid ASCIIHex stream byte.");
                        group = (group << 4) | (uint)hex;
                        if (++digits == 2)
                        {
                            if (result.Length == limit) throw new InvalidDataException("Decoded stream exceeds its budget.");
                            result.WriteByte((byte)group);
                            digits = 0;
                            group = 0;
                        }
                    }
                }
                if (!ended) throw new InvalidDataException("ASCII PDF stream is missing its EOD marker.");
                if (ascii85 && digits == 1) throw new InvalidDataException("Incomplete ASCII85 group.");
                if (ascii85 && digits > 1)
                {
                    for (int pad = digits; pad < 5; pad++) group = group * 85 + 84;
                    PushWord(result, group, digits - 1, limit);
                }
                else if (!ascii85 && digits == 1)
                {
                    if (result.Length == limit) throw new InvalidDataException("Decoded stream exceeds its budget.");
                    result.WriteByte((byte)(group << 4));
                }
                return result.ToArray();
            }
        }

        private static void PushWord(Stream output, ulong value, int count, int limit)
        {
            if (value > uint.MaxValue || output.Length + count > limit)
                throw new InvalidDataException("ASCII85 group exceeds the stream budget or valid word size.");
            for (int b = 0; b < count; b++) output.WriteByte((byte)(value >> ((3 - b) * 8)));
        }

        private static int Number(PdfValue value, string name, int defaultValue)
        {
            var item = value.Get(name);
            return item == null ? defaultValue : item.Integer();
        }

        private static byte[] UndoPrediction(byte[] filtered, int width)
        {
            int height = filtered.Length / (width + 1);
            var result = new byte[width * height];
            for (int y = 0; y < height; y++)
            {
                int row = y * width, sourceRow = y * (width + 1);
                int mode = filtered[sourceRow];
                if (mode > 4) throw new InvalidDataException("Unknown PDF PNG predictor row.");
                for (int x = 0; x < width; x++)
                {
                    int left = x > 0 ? result[row + x - 1] : 0;
                    int up = y > 0 ? result[row + x - width] : 0;
                    int prior = x > 0 && y > 0 ? result[row + x - width - 1] : 0;
                    int prediction = 0;
                    switch (mode)
                    {
                        case 1: prediction = left; break;
                        case 2: prediction = up; break;
                        case 3: prediction = (left + up) / 2; break;
                        case 4:
                            int baseValue = left + up - prior;
                            int dl = Math.Abs(baseValue - left), du = Math.Abs(baseValue - up), dp = Math.Abs(baseValue - prior);
                            prediction = dl <= du && dl <= dp ? left : du <= dp ? up : prior;
                            break;
                    }
                    result[row + x] = unchecked((byte)(filtered[sourceRow + x + 1] + prediction));
                }
            }
            return result;
        }
    }
}

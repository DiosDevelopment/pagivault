using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class UnicodeFontMap
    {
        private const int Maximum = 8192;
        private static readonly Encoding Unicode = new UnicodeEncoding(true, false, true);
        private readonly Dictionary<int, string> characters = new Dictionary<int, string>();
        private int codeSize;
        internal int CodeByteCount { get { return codeSize; } }

        internal static UnicodeFontMap Read(ClassicPdf document, PdfValue reference)
        {
            try
            {
                var data = document.DecodedStream(reference, 256 * 1024);
                var input = new PdfSyntax(data, 0, data.Length);
                var result = new UnicodeFontMap();
                PdfValue previous = null;
                while (input.Skip())
                {
                    var token = input.Read();
                    string op = token.Kind == "keyword" ? token.Text : "";
                    if (op == "usecmap") return null;
                    if (op == "begincodespacerange" || op == "beginbfchar" || op == "beginbfrange")
                    {
                        if (previous == null) return null;
                        int count = previous.Integer();
                        if (count < 1 || count > Maximum) return null;
                        for (int i = 0; i < count; i++)
                        {
                            if (op == "begincodespacerange")
                            {
                                var start = SourceBytes(input.Read());
                                var end = SourceBytes(input.Read());
                                if (start.Length != end.Length || (result.codeSize != 0 && start.Length != result.codeSize) ||
                                    Number(start) > Number(end)) return null;
                                result.codeSize = start.Length;
                            }
                            else
                            {
                                int first = result.Code(input.Read());
                                int last = op == "beginbfrange" ? result.Code(input.Read()) : first;
                                result.Add(first, last, input.Read());
                            }
                        }
                        input.Expect("end" + op.Substring(5));
                    }
                    previous = token;
                }
                return result.characters.Count > 0 ? result : null;
            }
            catch (InvalidDataException) { return null; }
            catch (DecoderFallbackException) { return null; }
        }

        private void Add(int first, int last, PdfValue target)
        {
            int count = last - first + 1;
            if (count < 1 || count > Maximum - characters.Count || (target.Items != null && target.Items.Count != count))
                throw new InvalidDataException("Unicode font range exceeds export bounds.");
            if (target.Items != null)
            {
                for (int i = 0; i < count; i++) Set(first + i, TargetBytes(target.Items[i]));
            }
            else
            {
                var bytes = (byte[])TargetBytes(target).Clone();
                for (int i = 0; i < count; i++)
                {
                    Set(first + i, bytes);
                    if (i + 1 < count)
                    {
                        int digit = bytes.Length - 1;
                        while (digit >= 0 && bytes[digit] == 255) bytes[digit--] = 0;
                        if (digit < 0) throw new InvalidDataException("Unicode font range overflows its destination.");
                        bytes[digit]++;
                    }
                }
            }
        }

        private void Set(int source, byte[] target)
        {
            if (characters.ContainsKey(source)) throw new InvalidDataException("Unicode font map contains duplicate source codes.");
            characters.Add(source, Unicode.GetString(target));
        }

        internal string Decode(byte[] bytes)
        {
            if (bytes.Length % codeSize != 0) return null;
            var text = new StringBuilder();
            for (int i = 0; i < bytes.Length; i += codeSize)
            {
                int key = codeSize == 1 ? bytes[i] : (bytes[i] << 8) | bytes[i + 1];
                string value;
                if (!characters.TryGetValue(key, out value)) return null;
                text.Append(value);
                if (text.Length > 64000) return null;
            }
            return text.ToString();
        }

        internal byte[] EncodeSingleCharacters(string value)
        {
            var codes = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in characters)
                if ((item.Value.Length == 1 || (item.Value.Length == 2 && char.IsSurrogatePair(item.Value, 0))) &&
                    !codes.ContainsKey(item.Value)) codes.Add(item.Value, item.Key);
            var bytes = new List<byte>(value.Length * codeSize);
            for (int i = 0; i < value.Length; i++)
            {
                int length = char.IsSurrogatePair(value, i) ? 2 : 1;
                int code;
                if (!codes.TryGetValue(value.Substring(i, length), out code)) return null;
                if (codeSize == 2) bytes.Add((byte)(code >> 8));
                bytes.Add((byte)code);
                i += length - 1;
            }
            return bytes.ToArray();
        }

        private int Code(PdfValue value)
        {
            var bytes = SourceBytes(value);
            if (bytes.Length != codeSize) throw new InvalidDataException("Unsupported mixed-width Unicode font codes.");
            return Number(bytes);
        }

        private static int Number(byte[] bytes) { return bytes.Length == 1 ? bytes[0] : (bytes[0] << 8) | bytes[1]; }

        private static byte[] SourceBytes(PdfValue value)
        {
            if (value.ByteString == null || value.ByteString.Length < 1 || value.ByteString.Length > 2)
                throw new InvalidDataException("Unsupported Unicode font code width.");
            return value.ByteString;
        }

        private static byte[] TargetBytes(PdfValue value)
        {
            if (value.ByteString == null || value.ByteString.Length < 2 || value.ByteString.Length > 32 || value.ByteString.Length % 2 != 0)
                throw new InvalidDataException("Unsupported Unicode font mapping result.");
            return value.ByteString;
        }
    }
}

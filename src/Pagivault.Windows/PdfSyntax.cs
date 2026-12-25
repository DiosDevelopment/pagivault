using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class PdfValue
    {
        internal readonly string Kind;
        internal readonly string Text;
        internal readonly int Start;
        internal readonly int End;
        internal byte[] Buffer;
        internal byte[] ByteString;
        internal List<PdfValue> Items;
        internal Dictionary<string, PdfValue> Entries;
        internal int Number;
        internal int Generation;

        internal PdfValue(string kind, string text, int start, int end)
        {
            Kind = kind;
            Text = text;
            Start = start;
            End = end;
        }

        internal PdfValue Get(string name)
        {
            PdfValue value;
            return Entries != null && Entries.TryGetValue(name, out value) ? value : null;
        }

        internal bool IsName(string name) { return Kind == "name" && Text == name; }

        internal int Integer()
        {
            int result;
            if (Kind != "number" || !int.TryParse(Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
                throw new InvalidDataException("Expected a PDF integer.");
            return result;
        }

        internal double Real()
        {
            double result;
            if (Kind != "number" || !double.TryParse(Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out result) || double.IsInfinity(result) || double.IsNaN(result))
                throw new InvalidDataException("Expected a finite PDF number.");
            return result;
        }
    }

    internal sealed partial class PdfSyntax
    {
        internal static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        private readonly byte[] data;
        private readonly int limit;
        private int remaining = 150000;
        internal int Position;

        internal PdfSyntax(byte[] data, int start, int end)
        {
            if (start < 0 || end < start || end > data.Length)
                throw new InvalidDataException("PDF offset is outside the input.");
            this.data = data;
            Position = start;
            limit = end;
        }

        private static bool Space(byte c) { return c == 0 || c == 9 || c == 10 || c == 12 || c == 13 || c == 32; }
        private static bool Delimiter(byte c) { return "()<>[]{}/%".IndexOf((char)c) >= 0; }

        internal bool Skip()
        {
            while (Position < limit)
            {
                if (Space(data[Position])) Position++;
                else if (data[Position] == '%')
                {
                    while (Position < limit && data[Position] != 10 && data[Position] != 13) Position++;
                }
                else break;
            }
            return Position < limit;
        }

        private bool At(char c) { return Position < limit && data[Position] == c; }

        internal string Word()
        {
            if (!Skip()) throw new InvalidDataException("Unexpected end of PDF data.");
            int start = Position;
            while (Position < limit && !Space(data[Position]) && !Delimiter(data[Position]))
            {
                Position++;
                if (Position - start > 256) throw new InvalidDataException("PDF token exceeds the supported size.");
            }
            if (Position == start) throw new InvalidDataException("Expected a PDF token.");
            return Bytes.GetString(data, start, Position - start);
        }

        internal void Expect(string word)
        {
            if (Word() != word) throw new InvalidDataException("Expected the PDF keyword " + word + ".");
        }

        internal int ReadInteger()
        {
            int value;
            if (!int.TryParse(Word(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                throw new InvalidDataException("Expected a PDF integer.");
            return value;
        }

        internal int StreamStart()
        {
            if (At('\r'))
            {
                Position++;
                if (At('\n')) Position++;
            }
            else if (At('\n')) Position++;
            else throw new InvalidDataException("PDF stream is missing its initial line break.");
            return Position;
        }

        internal PdfValue Read(int depth = 0)
        {
            var value = ReadCore(depth);
            value.Buffer = data;
            return value;
        }

        private PdfValue ReadCore(int depth)
        {
            if (depth > 48 || --remaining < 0)
                throw new InvalidDataException("PDF object exceeded the syntax inspection budget.");
            if (!Skip()) throw new InvalidDataException("Unexpected end of PDF object.");
            int start = Position;
            if (At('['))
            {
                Position++;
                var items = new List<PdfValue>();
                while (Skip() && !At(']')) items.Add(Read(depth + 1));
                Require(']');
                return new PdfValue("array", null, start, Position) { Items = items };
            }
            if (At('/'))
            {
                Position++;
                var name = new List<byte>();
                while (Position < limit && !Space(data[Position]) && !Delimiter(data[Position]))
                {
                    byte ch = data[Position++];
                    name.Add(ch == '#' ? (byte)((ReadHex() << 4) + ReadHex()) : ch);
                    if (name.Count > 1024) throw new InvalidDataException("PDF name exceeds the supported size.");
                }
                return new PdfValue("name", Bytes.GetString(name.ToArray()), start, Position);
            }
            if (At('('))
            {
                Position++;
                int balance = 1;
                var content = new List<byte>();
                while (Position < limit && balance > 0)
                {
                    byte next = data[Position++];
                    if (next == '\\')
                    {
                        if (Position == limit) break;
                        next = data[Position++];
                        if (next == 13 || next == 10)
                        {
                            if (next == 13 && At('\n')) Position++;
                            continue;
                        }
                        if (next >= '0' && next <= '7')
                        {
                            int octal = next - '0';
                            for (int i = 0; i < 2 && Position < limit && data[Position] >= '0' && data[Position] <= '7'; i++)
                                octal = octal * 8 + data[Position++] - '0';
                            next = (byte)octal;
                        }
                        else
                        {
                            const string escapes = "nrtbf";
                            int offset = escapes.IndexOf((char)next);
                            if (offset >= 0) next = (byte)"\n\r\t\b\f"[offset];
                        }
                    }
                    else if (next == '(') balance++;
                    else if (next == ')') balance--;
                    else if (next == 13)
                    {
                        if (At('\n')) Position++;
                        next = 10;
                    }
                    if (balance > 0) content.Add(next);
                    if (content.Count > 65536) throw new InvalidDataException("PDF string exceeds the inspection budget.");
                }
                if (balance != 0) throw new InvalidDataException("Unterminated PDF string.");
                var bytes = content.ToArray();
                return new PdfValue("string", Decode(bytes), start, Position) { ByteString = bytes };
            }
            if (At('<'))
            {
                Position++;
                if (At('<'))
                {
                    Position++;
                    var entries = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
                    while (Skip() && !At('>'))
                    {
                        var key = Read(depth + 1);
                        if (key.Kind != "name" || entries.ContainsKey(key.Text))
                            throw new InvalidDataException("Invalid or repeated PDF dictionary key.");
                        entries.Add(key.Text, Read(depth + 1));
                    }
                    Require('>');
                    Require('>');
                    return new PdfValue("dictionary", null, start, Position) { Entries = entries };
                }
                var bytes = new List<byte>();
                while (Position < limit && !At('>'))
                {
                    if (Space(data[Position])) { Position++; continue; }
                    int high = ReadHex();
                    while (Position < limit && Space(data[Position])) Position++;
                    bytes.Add((byte)((high << 4) + (At('>') ? 0 : ReadHex())));
                    if (bytes.Count > 65536) throw new InvalidDataException("PDF string exceeds the inspection budget.");
                }
                Require('>');
                var content = bytes.ToArray();
                return new PdfValue("string", Decode(content), start, Position) { ByteString = content };
            }
            string word = Word();
            if (word == "null" || word == "true" || word == "false")
                return new PdfValue(word, word, start, Position);
            bool numeric = word.Length > 0 && word.All(c => c >= '0' && c <= '9' || c == '+' || c == '-' || c == '.');
            if (!numeric) return new PdfValue("keyword", word, start, Position);
            int end = Position;
            int number;
            if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0)
            {
                if (Skip() && data[Position] >= '0' && data[Position] <= '9')
                {
                    int generation;
                    if (int.TryParse(Word(), NumberStyles.None, CultureInfo.InvariantCulture, out generation) && generation <= 65535 &&
                        Skip() && At('R') && Word() == "R")
                        return new PdfValue("reference", null, start, Position) { Number = number, Generation = generation };
                }
                Position = end;
            }
            return new PdfValue("number", word, start, Position);
        }

        private int ReadHex()
        {
            if (Position == limit) throw new InvalidDataException("Incomplete PDF hex value.");
            char ch = (char)data[Position++];
            int digit = "0123456789abcdef".IndexOf(char.ToLowerInvariant(ch));
            if (digit < 0) throw new InvalidDataException("Invalid PDF hex digit.");
            return digit;
        }

        private void Require(char value)
        {
            if (!At(value)) throw new InvalidDataException("Expected PDF delimiter " + value + ".");
            Position++;
        }

        private static string Decode(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
                return new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            return Bytes.GetString(bytes);
        }
    }
}

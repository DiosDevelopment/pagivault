using System;
using System.Collections.Generic;
using System.IO;

namespace Pagivault.Windows
{
    internal sealed class ImageFrameResolution
    {
        public int Frame { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double? DpiX { get; set; }
        public double? DpiY { get; set; }
        public string Source { get; set; }
        public double? ExifDpiX { get; set; }
        public double? ExifDpiY { get; set; }
    }

    internal sealed class ImageResolutionReport
    {
        public string Format { get; set; }
        public ImageFrameResolution[] Frames { get; set; }
    }

    internal sealed class ImageResolution
    {
        private readonly byte[] data;
        private readonly int start, end;
        private readonly bool little;

        private ImageResolution(byte[] data, int start, int end, bool little = false)
        { this.data = data; this.start = start; this.end = end; this.little = little; }

        internal static ImageResolutionReport Inspect(byte[] bytes)
        {
            var image = new ImageResolution(bytes, 0, bytes.Length);
            if (image.Has(0, "II") || image.Has(0, "MM")) return image.Tiff(false);
            if (image.Has(0, "\u0089PNG\r\n\u001a\n")) return Single("PNG", image.Png());
            if (image.Has(0, "\u00ff\u00d8")) return Single("JPEG", image.Jpeg());
            if (image.Has(0, "BM")) return Single("BMP", new ImageResolution(bytes, 0, bytes.Length, true).Bmp());
            if (image.Has(0, "GIF87a") || image.Has(0, "GIF89a"))
            {
                var gif = new ImageResolution(bytes, 0, bytes.Length, true);
                return Single("GIF", new ImageFrameResolution { Width = gif.Number(6, 2), Height = gif.Number(8, 2) });
            }
            throw new InvalidDataException("Choose a supported TIFF, JPEG, PNG, BMP or GIF image.");
        }

        private static ImageResolutionReport Single(string format, ImageFrameResolution frame)
        {
            frame.Frame = 1;
            if (frame.Width <= 0 || frame.Height <= 0) throw Invalid();
            return new ImageResolutionReport { Format = format, Frames = new[] { frame } };
        }

        private ImageResolutionReport Tiff(bool exif)
        {
            bool le = Has(start, "II");
            if (!le && !Has(start, "MM")) throw Invalid();
            var tiff = new ImageResolution(data, start, end, le);
            int version = tiff.Number(start + 2, 2);
            bool big = version == 43;
            if ((version != 42 && !big) || (big && (tiff.Number(start + 4, 2) != 8 || tiff.Number(start + 6, 2) != 0))) throw Invalid();
            int linkSize = big ? 8 : 4, countSize = big ? 8 : 2, entrySize = big ? 20 : 12;
            int offset = tiff.Number(start + (big ? 8 : 4), linkSize);
            var seen = new HashSet<int>();
            var frames = new List<ImageFrameResolution>();
            while (offset != 0)
            {
                if (frames.Count == 512 || offset < (big ? 16 : 8) || !seen.Add(offset)) throw Invalid();
                int first = tiff.Address(offset, countSize);
                int count = tiff.Number(first, countSize);
                if (count > 4096) throw Invalid();
                int entry = first + countSize;
                tiff.Check(entry, count * entrySize + linkSize);
                var frame = new ImageFrameResolution { Frame = frames.Count + 1 };
                int unit = 2;
                double x = 0, y = 0;
                var tags = new HashSet<int>();
                for (int i = 0; i < count; i++, entry += entrySize)
                {
                    int tag = tiff.Number(entry, 2);
                    if (tag != 256 && tag != 257 && tag != 282 && tag != 283 && tag != 296) continue;
                    if (!tags.Add(tag) || tiff.Unsigned(entry + 4, linkSize) != 1) throw Invalid();
                    int type = tiff.Number(entry + 2, 2), value = entry + 4 + linkSize;
                    if (tag == 282 || tag == 283)
                    {
                        if (type != 5) throw Invalid();
                        int ration = big ? value : tiff.Address(tiff.Number(value, 4), 8);
                        double divisor = tiff.Unsigned(ration + 4, 4);
                        double result = divisor == 0 ? 0 : tiff.Unsigned(ration, 4) / divisor;
                        if (tag == 282) x = result; else y = result;
                    }
                    else
                    {
                        int size = type == 3 ? 2 : type == 4 ? 4 : type == 16 && big ? 8 : 0;
                        if (size == 0) throw Invalid();
                        int number = tiff.Number(value, size);
                        if (tag == 256) frame.Width = number;
                        else if (tag == 257) frame.Height = number;
                        else unit = number;
                    }
                }
                if (unit == 2 || unit == 3) Density(frame, x, y, unit == 3 ? 2.54 : 1, exif ? "EXIF" : "TIFF resolution tags");
                if (!exif && (frame.Width <= 0 || frame.Height <= 0)) throw Invalid();
                frames.Add(frame);
                if (exif) break;
                offset = tiff.Number(entry, linkSize);
            }
            if (frames.Count == 0) throw Invalid();
            return new ImageResolutionReport { Format = big ? "BigTIFF" : "TIFF", Frames = frames.ToArray() };
        }

        private ImageFrameResolution Png()
        {
            if (!Has(12, "IHDR") || Number(8, 4) != 13) throw Invalid();
            var frame = new ImageFrameResolution { Width = Number(16, 4), Height = Number(20, 4) };
            for (int at = 33; at < end;)
            {
                int length = Number(at, 4);
                Check(at, 12);
                if (length > end - at - 12) throw Invalid();
                if (Has(at + 4, "pHYs"))
                {
                    if (length != 9) throw Invalid();
                    if (data[at + 16] == 1) Density(frame, Unsigned(at + 8, 4), Unsigned(at + 12, 4), .0254, "PNG pHYs");
                    return frame;
                }
                if (Has(at + 4, "IDAT") || Has(at + 4, "IEND")) return frame;
                at += length + 12;
            }
            throw Invalid();
        }

        private ImageFrameResolution Jpeg()
        {
            var frame = new ImageFrameResolution();
            ImageFrameResolution exif = null;
            for (int at = 2; at < end;)
            {
                if (data[at++] != 255) throw Invalid();
                while (at < end && data[at] == 255) at++;
                Check(at, 1);
                int marker = data[at++];
                if (marker == 0xda || marker == 0xd9) break;
                if (marker == 0x01) continue;
                int length = Number(at, 2);
                if (length < 2) throw Invalid();
                Check(at, length);
                int payload = at + 2;
                if (marker == 0xe0 && length >= 16 && Has(payload, "JFIF\0"))
                {
                    int unit = data[payload + 7];
                    if (unit == 1 || unit == 2) Density(frame, Number(payload + 8, 2), Number(payload + 10, 2),
                        unit == 2 ? 2.54 : 1, "JPEG JFIF");
                }
                if (marker == 0xe1 && length >= 16 && Has(payload, "Exif\0\0") && exif == null)
                    exif = new ImageResolution(data, payload + 6, at + length).Tiff(true).Frames[0];
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    if (length < 8) throw Invalid();
                    frame.Height = Number(payload + 1, 2);
                    frame.Width = Number(payload + 3, 2);
                }
                at += length;
            }
            if (exif != null)
            {
                if (frame.Source == null) { frame.DpiX = exif.DpiX; frame.DpiY = exif.DpiY; frame.Source = exif.Source; }
                else { frame.ExifDpiX = exif.DpiX; frame.ExifDpiY = exif.DpiY; }
            }
            return frame;
        }

        private ImageFrameResolution Bmp()
        {
            int header = Number(14, 4);
            if (header == 12) return new ImageFrameResolution { Width = Number(18, 2), Height = Number(20, 2) };
            if (header != 40 && header != 52 && header != 56 && header != 108 && header != 124) throw Invalid();
            Check(14, header);
            long height = Math.Abs((long)unchecked((int)Unsigned(22, 4)));
            if (height > int.MaxValue) throw Invalid();
            var frame = new ImageFrameResolution { Width = Number(18, 4), Height = (int)height };
            Density(frame, unchecked((int)Unsigned(38, 4)), unchecked((int)Unsigned(42, 4)), .0254, "BMP pixels per metre");
            return frame;
        }

        private static void Density(ImageFrameResolution frame, double x, double y, double scale, string source)
        {
            frame.DpiX = x > 0 ? (double?)Math.Round(x * scale, 4) : null;
            frame.DpiY = y > 0 ? (double?)Math.Round(y * scale, 4) : null;
            if (frame.DpiX.HasValue || frame.DpiY.HasValue) frame.Source = source;
        }

        private bool Has(int offset, string text)
        {
            if (offset < start || offset > end - text.Length) return false;
            for (int i = 0; i < text.Length; i++) if (data[offset + i] != text[i]) return false;
            return true;
        }

        private int Address(int relative, int size)
        { if (relative < 0 || relative > end - start - size) throw Invalid(); return start + relative; }

        private void Check(int offset, int count)
        { if (offset < start || count < 0 || offset > end - count) throw Invalid(); }

        private int Number(int offset, int count)
        { ulong value = Unsigned(offset, count); if (value > int.MaxValue) throw Invalid(); return (int)value; }

        private ulong Unsigned(int offset, int count)
        {
            Check(offset, count);
            ulong value = 0;
            for (int i = 0; i < count; i++) value = value * 256 + data[offset + (little ? count - i - 1 : i)];
            return value;
        }

        private static InvalidDataException Invalid() { return new InvalidDataException("Image metadata is malformed, incomplete or exceeds the inspection limit."); }
    }
}

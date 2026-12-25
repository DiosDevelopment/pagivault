using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using System.Drawing.Imaging;
using System.Drawing;

namespace Pagivault.Windows
{
    internal static class ScannedText
    {
        internal static RectangleF Selection(TextArea region)
        {
            if (region == null || !(region.X >= 0 && region.X < 1 && region.Y >= 0 && region.Y < 1 &&
                region.Width > 0 && region.Height > 0 && region.X + region.Width <= 1.000001f &&
                region.Y + region.Height <= 1.000001f))
                throw new InvalidDataException("Choose a text region inside the PDF page.");
            return new RectangleF(region.X, region.Y, Math.Min(region.Width, 1 - region.X),
                Math.Min(region.Height, 1 - region.Y));
        }

        internal static async Task<TextArea[]> Recognize(WindowsRenderer renderer, int page, bool searchable = false, TextArea region = null)
        {
            var selection = region == null ? new RectangleF(0, 0, 1, 1) : Selection(region);
            var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(item =>
                item.LanguageTag.Equals("en", StringComparison.OrdinalIgnoreCase) ||
                item.LanguageTag.StartsWith("en-", StringComparison.OrdinalIgnoreCase));
            var engine = language == null ? null : OcrEngine.TryCreateFromLanguage(language);
            if (engine == null)
                throw new InvalidDataException("English OCR is unavailable. Enable English optical character recognition in Windows language settings.");
            var result = new List<TextArea>();
            var maximum = (int)Math.Min(OcrEngine.MaxImageDimension - 1, 2800U);
            using (var bitmap = region == null ? await renderer.Render(page, renderer.ZoomForRaster(page, 2.5, maximum, 7000000)) :
                await renderer.RenderOcrRegion(page, selection, maximum, 7000000))
            using (var input = new MemoryStream())
            {
                bitmap.Save(input, ImageFormat.Png);
                input.Position = 0;
                using (var stream = input.AsRandomAccessStream())
                {
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    using (var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore))
                    {
                        var recognized = await engine.RecognizeAsync(pixels);
                        if (recognized.TextAngle.HasValue && Math.Abs(recognized.TextAngle.Value) > 8)
                            throw new InvalidDataException("Rotate or straighten this scan before editing its recognized text.");
                        foreach (var line in recognized.Lines)
                        {
                            var groups = SplitWords(line).ToArray();
                            foreach (var group in groups)
                            {
                                if (result.Count == 320)
                                {
                                    if (searchable) throw new InvalidDataException("A page exceeds the searchable OCR line budget.");
                                    return result.ToArray();
                                }
                                string text = groups.Length == 1 ? line.Text : string.Join(" ", group.Select(word => word.Text));
                                if (string.IsNullOrWhiteSpace(text)) continue;
                                if (text.Length > 200)
                                {
                                    if (searchable) throw new InvalidDataException("A line exceeds the searchable OCR text budget.");
                                    continue;
                                }
                                float left = (float)group.Min(word => word.BoundingRect.Left), right = (float)group.Max(word => word.BoundingRect.Right);
                                float top = (float)group.Min(word => word.BoundingRect.Top), bottom = (float)group.Max(word => word.BoundingRect.Bottom);
                                float margin = searchable ? 0 : Math.Max(2, (bottom - top) * 0.12f);
                                left = Math.Max(0, left - margin);
                                top = Math.Max(0, top - margin);
                                right = Math.Min(bitmap.Width, right + margin);
                                bottom = Math.Min(bitmap.Height, bottom + margin);
                                if (right <= left || bottom <= top) continue;
                                result.Add(new TextArea { Id = result.Count + 1, Text = text,
                                    X = selection.X + selection.Width * (left / bitmap.Width),
                                    Y = selection.Y + selection.Height * (top / bitmap.Height),
                                    Width = selection.Width * ((right - left) / bitmap.Width),
                                    Height = selection.Height * ((bottom - top) / bitmap.Height),
                                    PaperColor = searchable ? 0 : PaperColor(bitmap, left, top, right, bottom) });
                            }
                        }
                    }
                }
            }
            return result.ToArray();
        }

        private static IEnumerable<List<OcrWord>> SplitWords(OcrLine line)
        {
            var group = new List<OcrWord>();
            double right = 0;
            int length = 0;
            foreach (var word in line.Words)
            {
                var bounds = word.BoundingRect;
                if (group.Count > 0 && (bounds.Left - right > Math.Max(10, bounds.Height * 1.8) ||
                    length + word.Text.Length + 1 > 200))
                {
                    yield return group;
                    group = new List<OcrWord>();
                    length = 0;
                }
                group.Add(word);
                length += word.Text.Length + 1;
                right = bounds.Right;
            }
            if (group.Count > 0) yield return group;
        }

        private static int PaperColor(Bitmap image, float left, float top, float right, float bottom)
        {
            var reds = new List<int>();
            var greens = new List<int>();
            var blues = new List<int>();
            for (int i = 0; i < 20; i++)
            {
                int x = Math.Min(image.Width - 1, (int)(left + (right - left) * (i + 0.5) / 20));
                foreach (int y in new[] { (int)top, Math.Min(image.Height - 1, (int)bottom) })
                {
                    Color color = image.GetPixel(x, y);
                    reds.Add(color.R); greens.Add(color.G); blues.Add(color.B);
                }
            }
            reds.Sort(); greens.Sort(); blues.Sort();
            return (reds[20] << 16) | (greens[20] << 8) | blues[20];
        }

        internal static async Task<int> SamplePaper(WindowsRenderer renderer, int page, TextArea region)
        {
            if (region == null || !(region.X >= 0 && region.Y >= 0 && region.Width > 0 && region.Height > 0 &&
                region.X + region.Width <= 1.000001f && region.Y + region.Height <= 1.000001f))
                throw new InvalidDataException("Choose a text region inside the PDF page.");
            using (var bitmap = await renderer.Render(page, renderer.ZoomForRaster(page, 1.5, 2200, 4000000)))
                return PaperColor(bitmap, region.X * bitmap.Width, region.Y * bitmap.Height,
                    Math.Min(bitmap.Width, (region.X + region.Width) * bitmap.Width),
                    Math.Min(bitmap.Height, (region.Y + region.Height) * bitmap.Height));
        }
    }
}

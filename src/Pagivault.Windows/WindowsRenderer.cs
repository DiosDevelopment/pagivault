using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Pagivault.Windows
{
    internal sealed class WindowsRenderer : IDisposable
    {
        private readonly IRandomAccessStream stream;
        private readonly PdfDocument pdf;

        private WindowsRenderer(IRandomAccessStream stream, PdfDocument pdf)
        {
            this.stream = stream;
            this.pdf = pdf;
        }

        internal int PageCount { get { return checked((int)pdf.PageCount); } }
        internal bool PasswordProtected { get { return pdf.IsPasswordProtected; } }

        internal SizeF PageSize(int index)
        {
            using (var page = pdf.GetPage(checked((uint)index)))
                return new SizeF((float)page.Size.Width, (float)page.Size.Height);
        }

        internal double InitialZoom(int index)
        {
            return ZoomForRaster(index, 1, 12000, 12000000);
        }

        internal double ZoomForRaster(int index, double requested, int dimension, int area)
        {
            using (var page = pdf.GetPage(checked((uint)index)))
            {
                double width = page.Size.Width, height = page.Size.Height;
                if (!(width > 0 && height > 0)) throw new InvalidDataException("The PDF has invalid page dimensions.");
                return Math.Min(requested, Math.Min(Math.Sqrt(area / (width * height)),
                    dimension / Math.Max(width, height)));
            }
        }

        internal static async Task<WindowsRenderer> Open(byte[] source)
        {
            var stream = new MemoryStream(source, false).AsRandomAccessStream();
            try
            {
                var pdf = await PdfDocument.LoadFromStreamAsync(stream);
                return new WindowsRenderer(stream, pdf);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        internal Task<Bitmap> RenderOcrRegion(int index, RectangleF region, int dimension, int area)
        {
            var page = PageSize(index);
            double width = page.Width * (double)region.Width, height = page.Height * (double)region.Height;
            double zoom = Math.Min(4, Math.Min(Math.Sqrt(area / (width * height)), dimension / Math.Max(width, height)));
            if (width * zoom < 8 || height * zoom < 8)
                throw new InvalidDataException("Choose a larger area for text recognition.");
            return Render(index, zoom, region);
        }

        internal async Task<Bitmap> Render(int index, double zoom, RectangleF? region = null)
        {
            using (var page = pdf.GetPage(checked((uint)index)))
            using (var output = new InMemoryRandomAccessStream())
            {
                var width = Math.Ceiling(page.Size.Width * (region.HasValue ? (double)region.Value.Width : 1) * zoom);
                var height = Math.Ceiling(page.Size.Height * (region.HasValue ? (double)region.Value.Height : 1) * zoom);
                if (double.IsNaN(width) || double.IsNaN(height) || width < 1 || height < 1 ||
                    width > 16000 || height > 16000 || width * height > 16000000)
                    throw new InvalidDataException("Page raster exceeds the render limit. Try a lower zoom.");
                var options = new PdfPageRenderOptions { DestinationWidth = (uint)width, DestinationHeight = (uint)height };
                if (region.HasValue)
                {
                    var bounds = region.Value;
                    options.SourceRect = new global::Windows.Foundation.Rect(page.Size.Width * (double)bounds.X, page.Size.Height * (double)bounds.Y,
                        page.Size.Width * (double)bounds.Width, page.Size.Height * (double)bounds.Height);
                }
                await page.RenderToStreamAsync(output, options);
                output.Seek(0);
                using (var managed = output.AsStreamForRead())
                using (var decoded = Image.FromStream(managed))
                    return new Bitmap(decoded);
            }
        }

        public void Dispose() { stream.Dispose(); }
    }
}

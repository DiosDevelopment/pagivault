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

        internal async Task<Bitmap> Render(int index, double zoom)
        {
            using (var page = pdf.GetPage(checked((uint)index)))
            using (var output = new InMemoryRandomAccessStream())
            {
                var width = Math.Ceiling(page.Size.Width * zoom);
                var height = Math.Ceiling(page.Size.Height * zoom);
                if (double.IsNaN(width) || double.IsNaN(height) || width < 1 || height < 1 ||
                    width > 16000 || height > 16000 || width * height > 16000000)
                    throw new InvalidDataException("Page raster exceeds the render limit. Try a lower zoom.");
                var options = new PdfPageRenderOptions { DestinationWidth = (uint)width, DestinationHeight = (uint)height };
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

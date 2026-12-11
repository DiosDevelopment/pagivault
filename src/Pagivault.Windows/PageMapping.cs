using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal static class PageMapping
    {
        private static readonly HashSet<string> Paint = new HashSet<string> { "f", "F", "f*" };
        private static readonly HashSet<string> Simple = new HashSet<string>
        {
            "rg", "g", "k", "RG", "G", "K", "BT", "ET", "Tf", "Td", "TD", "Tm", "Tj", "TJ", "T*", "Tc", "Tw", "TL", "Ts", "Tz"
        };

        internal static RectangleF? Find(ClassicPdf document, PdfTag tag, Size raster)
        {
            if (tag.Page < 0 || tag.Mcid < 0) return null;
            var page = document.Resolve(document.Pages[tag.Page]);
            var media = page.Get("MediaBox");
            if (media == null || media.Items == null || media.Items.Count != 4 || page.Get("UserUnit") != null)
                return null;
            // Inherited geometry can invalidate the simple page-to-pixel transform.
            var current = page;
            int depth = 0;
            while (current != null)
            {
                if (++depth > 48 || current.Get("CropBox") != null || current.Get("Rotate") != null)
                    return null;
                var parent = current.Get("Parent");
                current = parent == null ? null : document.Resolve(parent);
            }
            var xy = media.Items.Select(v => v.Real()).ToArray();
            if (xy[0] != 0 || xy[1] != 0 || xy[2] <= 0 || xy[3] <= 0)
                return null;
            var syntax = document.PageContent(tag.Page);
            if (syntax == null) return null;
            var operands = new List<PdfValue>();
            var marks = new Stack<int>();
            RectangleF? rectangle = null;
            RectangleF? found = null;
            bool inText = false;
            int graphicsDepth = 0;
            try
            {
                while (syntax.Skip())
                {
                    var token = syntax.Read();
                    if (token.Kind != "keyword")
                    {
                        operands.Add(token);
                        if (operands.Count > 16) return null;
                        continue;
                    }
                    var op = token.Text;
                    if (op == "BDC" || op == "BMC")
                    {
                        if (operands.Count != (op == "BDC" ? 2 : 1) || operands[0].Kind != "name")
                            return null;
                        var properties = op == "BDC" ? operands[1] : null;
                        if (properties != null && properties.Entries == null) return null;
                        var mcid = properties == null ? null : properties.Get("MCID");
                        var id = mcid == null ? -1 : mcid.Integer();
                        if (id == tag.Mcid && (marks.Count != 0 || found.HasValue))
                            return null;
                        marks.Push(id);
                    }
                    else if (op == "EMC")
                    {
                        if (marks.Count == 0 || operands.Count != 0) return null;
                        marks.Pop();
                    }
                    else if (op == "re")
                    {
                        if (inText || operands.Count != 4 || rectangle.HasValue) return null;
                        var x = operands[0].Real();
                        var y = operands[1].Real();
                        var w = operands[2].Real();
                        var h = operands[3].Real();
                        if (w <= 0 || h <= 0 || x < 0 || y < 0 || x + w > xy[2] || y + h > xy[3])
                            return null;
                        rectangle = new RectangleF((float)(x / xy[2] * raster.Width),
                            (float)((xy[3] - y - h) / xy[3] * raster.Height),
                            (float)(w / xy[2] * raster.Width), (float)(h / xy[3] * raster.Height));
                    }
                    else if (Paint.Contains(op))
                    {
                        if (!rectangle.HasValue || operands.Count != 0) return null;
                        if (marks.Count == 1 && marks.Peek() == tag.Mcid)
                        {
                            if (found.HasValue) return null;
                            found = rectangle;
                        }
                        rectangle = null;
                    }
                    else if (op == "q" || op == "Q" || op == "n")
                    {
                        if (operands.Count != 0 || inText) return null;
                        if (op == "n") rectangle = null;
                        else
                        {
                            graphicsDepth += op == "q" ? 1 : -1;
                            if (graphicsDepth < 0 || graphicsDepth > 48) return null;
                        }
                    }
                    else if (op == "Do" && marks.Count == 1 && marks.Peek() == -1 && !inText &&
                        operands.Count == 1 && operands[0].Kind == "name") { }
                    else if (Simple.Contains(op))
                    {
                        if (op == "BT") { if (inText) return null; inText = true; }
                        if (op == "ET") { if (!inText) return null; inText = false; }
                    }
                    else return null;
                    operands.Clear();
                }
            }
            catch (InvalidDataException) { return null; }
            return marks.Count == 0 && operands.Count == 0 && !inText && graphicsDepth == 0 && !rectangle.HasValue ? found : null;
        }
    }
}

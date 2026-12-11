"""PDFium adapter. Call from one worker thread for the lifetime of the session."""

from contextlib import closing
from dataclasses import dataclass
from hashlib import sha256
from math import ceil, isfinite

import pypdfium2 as pdfium
from pypdfium2 import raw
from PIL import Image, ImageDraw


@dataclass(frozen=True)
class PageImage:
    image: Image.Image
    regions: dict[int, list[tuple[int, int, int, int]]]

    def highlight(self, mcids):
        result = self.image.copy()
        brush = ImageDraw.Draw(result)
        for mcid in mcids:
            for bounds in self.regions.get(mcid, ()):
                brush.rectangle(bounds, outline="#08272c", width=5)
                brush.rectangle(tuple(value + (1 if i < 2 else -1) for i, value in enumerate(bounds)),
                                outline="#54f0e5", width=2)
        return result

    def digest(self):
        return self.image.size, sha256(self.image.tobytes()).hexdigest()


class Renderer:
    def __init__(self, source, password=None, pixel_limit=16_000_000):
        self.pdf = pdfium.PdfDocument(source, password=password)
        self.pixel_limit = pixel_limit

    def __enter__(self):
        return self

    def __exit__(self, *_exc):
        self.close()

    def close(self):
        self.pdf.close()

    def size(self, page_index):
        return self.pdf.get_page_size(page_index)

    def render(self, page_index, scale=1.0, rotation=0, *, map_content=True):
        width, height = self.size(page_index)
        if (not all(isfinite(value) and value > 0 for value in (width, height, scale))
                or max(width, height) * scale > 32_767
                or ceil(width * scale) * ceil(height * scale) > self.pixel_limit):
            raise ValueError("Page raster exceeds the render limit. Choose a lower zoom.")
        with closing(self.pdf[page_index]) as page:
            with closing(page.render(scale=scale, rotation=rotation, draw_annots=True)) as bitmap:
                regions = self._regions(page, bitmap) if map_content else {}
                return PageImage(bitmap.to_pil().convert("RGB"), regions)

    @staticmethod
    def _regions(page, bitmap):
        regions = {}
        coordinate = bitmap.get_posconv(page)
        for obj in page.get_objects(max_depth=1):
            if obj.type not in (raw.FPDF_PAGEOBJ_TEXT, raw.FPDF_PAGEOBJ_PATH, raw.FPDF_PAGEOBJ_IMAGE):
                continue
            mcid = raw.FPDFPageObj_GetMarkedContentID(obj.raw)
            if mcid < 0:
                continue
            left, bottom, right, top = obj.get_bounds()
            if not all(isfinite(value) for value in (left, bottom, right, top)):
                continue
            corners = [coordinate.to_bitmap(x, y) for x in (left, right) for y in (bottom, top)]
            xs, ys = zip(*corners)
            bounds = (max(0, min(xs)), max(0, min(ys)),
                      min(bitmap.width - 1, max(xs)), min(bitmap.height - 1, max(ys)))
            if bounds[0] < bounds[2] and bounds[1] < bounds[3]:
                regions.setdefault(mcid, []).append(bounds)
        return regions

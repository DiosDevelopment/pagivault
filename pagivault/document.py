"""Document sessions and verified non-destructive structural editing."""

from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone
from decimal import Decimal
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
from tempfile import NamedTemporaryFile

import pikepdf
from pikepdf import Array, Dictionary, Name, Stream, String

from .rendering import Renderer
from .structure import Structure, label, ref, text
from .validation import report, run_checks, serialize


@contextmanager
def new_output(target):
    """Publish only a complete file, with an atomic no-overwrite operation."""
    target = Path(target)
    if os.path.lexists(target):
        raise FileExistsError(f"Choose a new output filename: {target.name}")
    with NamedTemporaryFile(dir=target.parent, prefix=".pagivault-", delete=False) as handle:
        temp = Path(handle.name)
    try:
        yield temp
        with temp.open("r+b") as stream:
            os.fsync(stream.fileno())
        if os.name == "nt":
            temp.rename(target)  # Windows rename fails if the destination exists.
        else:
            os.link(temp, target)
    finally:
        temp.unlink(missing_ok=True)


def graph_digest(pdf, *, preserve_id, limit=250_000):
    """Compare the reachable PDF graph while allowing rewritten object numbers."""
    seen = {}
    digest = sha256()
    todo = [(0, {"/Root": pdf.Root, "/Info": pdf.trailer.get("/Info"),
                 "/PermanentID": pdf.trailer["/ID"][0] if preserve_id and "/ID" in pdf.trailer else None,
                 **{key: pdf.trailer[key] for key in pdf.trailer.keys()
                    if key not in {"/Root", "/Info", "/ID", "/Size", "/Prev", "/XRefStm",
                                   "/Type", "/W", "/Index", "/Length", "/Filter", "/DecodeParms"}}})]
    count = 0
    while todo:
        depth, value = todo.pop()
        count += 1
        if count > limit or depth > 256:
            raise ValueError("PDF graph exceeds the export verification limit.")
        identifier = ref(value)
        if identifier:
            if identifier in seen:
                digest.update(f"ref:{seen[identifier]};".encode())
                continue
            seen[identifier] = len(seen)
            digest.update(f"obj:{seen[identifier]};".encode())
        if isinstance(value, Stream):
            digest.update(b"stream:" + sha256(value.read_raw_bytes()).digest())
            value = {k: value[k] for k in value.keys() if k != "/Length"}
        if isinstance(value, (dict, Dictionary)):
            keys = sorted(value.keys())
            if len(keys) + len(todo) > limit:
                raise ValueError("PDF dictionary exceeds the export verification limit.")
            digest.update(json.dumps(["dict", keys], ensure_ascii=True).encode())
            todo.extend((depth + 1, value[k]) for k in reversed(keys))
        elif isinstance(value, Array):
            if len(value) + len(todo) > limit:
                raise ValueError("PDF array exceeds the export verification limit.")
            digest.update(f"array:{len(value)};".encode())
            todo.extend((depth + 1, value[i]) for i in reversed(range(len(value))))
        elif isinstance(value, String):
            digest.update(json.dumps(["string", bytes(value).hex()]).encode())
        elif isinstance(value, Name):
            digest.update(json.dumps(["name", str(value)], ensure_ascii=True).encode())
        elif isinstance(value, (int, float, Decimal, bool)) or value is None:
            digest.update(json.dumps([type(value).__name__, str(value)]).encode())
        else:
            raise ValueError("Unsupported PDF object in export verification.")
    return digest.hexdigest()


def _signature_present(pdf):
    if "/Perms" in pdf.Root:
        return True
    return any(isinstance(obj, Dictionary) and (
        obj.get("/Type") in (Name.Sig, Name.DocTimeStamp)
        or obj.get("/FT") == Name.Sig or "/ByteRange" in obj
    ) for obj in pdf.objects)


@dataclass(frozen=True)
class Change:
    target: tuple[int, int]
    key: str
    before: bytes | tuple | None
    after: bytes | tuple | None
    description: str
    timestamp: str


class Document:
    def __init__(self, path, password="", *, source_limit=256 * 1024**2, pixel_limit=16_000_000):
        self.path = Path(path).resolve(strict=True)
        self.pixel_limit = pixel_limit
        with self.path.open("rb") as source:
            self.source = source.read(source_limit + 1)
        if len(self.source) > source_limit:
            raise ValueError("File exceeds the configured in-memory PDF input limit.")
        self.pdf = pikepdf.open(BytesIO(self.source), password=password, attempt_recovery=False)
        self.renderer = None
        try:
            if self.pdf.is_encrypted and not self.pdf.owner_password_matched:
                raise PermissionError("This build requires the owner password for encrypted PDFs.")
            self.renderer = Renderer(self.source, password or None, pixel_limit=pixel_limit)
            if len(self.renderer.pdf) != len(self.pdf.pages) or not len(self.pdf.pages):
                raise ValueError("PDF engines disagree on page count or the PDF has no pages.")
            self.structure = Structure(self.pdf)
            self.history = []
            self.future = []
            self._edit_block = None
        except BaseException:
            self.close()
            raise

    def __enter__(self):
        return self

    def __exit__(self, *_exc):
        self.close()

    def close(self):
        if self.renderer is not None:
            self.renderer.close()
        self.pdf.close()

    def overview(self, page):
        info = self.pdf.trailer.get("/Info")
        root = self.pdf.Root
        values = {}
        for key in ("Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate"):
            value = info.get("/" + key) if isinstance(info, Dictionary) else None
            values[key] = text(value) if isinstance(value, String) else ("Absent" if value is None else "Invalid PDF value")
        width, height = self.renderer.size(page)
        mark = root.get("/MarkInfo")
        marked = mark.get("/Marked") if isinstance(mark, Dictionary) else None
        names = root.get("/Names")
        resources = self.pdf.pages[page].obj.get("/Resources")
        fonts = resources.get("/Font") if isinstance(resources, Dictionary) else None
        font_names = []
        if isinstance(fonts, Dictionary):
            for key in sorted(fonts.keys())[:30]:
                font = fonts.get(key)
                base = font.get("/BaseFont") if isinstance(font, Dictionary) else None
                font_names.append(f"{key} {base}" if isinstance(base, Name) else key)
        values.update({
            "Language": text(root.get("/Lang")) or ("Absent" if "/Lang" not in root else "Empty or invalid"),
            "PDF version": self.pdf.pdf_version,
            "File size": f"{len(self.source):,} bytes",
            "Pages": len(self.pdf.pages),
            "Displayed dimensions": f"{width:g} × {height:g} PDF units",
            "MarkInfo /Marked": "Absent" if marked is None else str(marked),
            "Structure tree": "Present" if "/StructTreeRoot" in root else "Absent",
            "Encryption": "Present (owner access)" if self.pdf.is_encrypted else "Absent",
            "AcroForm": "Present" if "/AcroForm" in root else "Absent",
            "Outlines": "Present" if "/Outlines" in root else "Absent",
            "EmbeddedFiles name tree": "Present" if isinstance(names, Dictionary) and "/EmbeddedFiles" in names else "Absent",
            "Page font resources": ", ".join(font_names) + (" …" if len(fonts) > 30 else "") if font_names else "None found",
            "Digital signatures": "Catalog /Perms present" if "/Perms" in root else "Full scan on edit eligibility check",
            "Validation": "Local accessibility checks available",
        })
        return values

    def object_details(self, identifier):
        value = self.pdf.trailer if identifier == "trailer" else self.pdf.get_object(identifier)
        if value is None:
            raise ValueError("Object is absent or resolves to PDF null.")
        return describe(value)

    def checks(self):
        return list(run_checks(self.pdf, self.structure))

    def export_report(self, destination):
        data = report(self.checks(), len(self.history))
        content = serialize(data, Path(destination).suffix.lower())
        with new_output(destination) as output:
            output.write_text(content, encoding="utf-8")

    def require_editable(self):
        if self._edit_block is None:
            root = self.pdf.Root
            if self.pdf.is_encrypted:
                self._edit_block = "Encrypted PDFs are inspection-only."
            elif self.structure.problems:
                self._edit_block = "Resolve reported structure inconsistencies before editing."
            elif "/AcroForm" in root or _signature_present(self.pdf):
                self._edit_block = "Editing is disabled for forms and possible signatures."
            else:
                self._edit_block = ""
        if self._edit_block:
            raise ValueError(self._edit_block)

    def edit_text(self, identifier, key, value):
        self.require_editable()
        if key == "/Lang" and identifier == ref(self.pdf.Root):
            target = self.pdf.Root
        elif key == "/Alt" and identifier in self.structure.tags and self.structure.tags[identifier].role == "/Figure":
            target = self.pdf.get_object(identifier)
        else:
            raise ValueError("Supported properties are catalog /Lang and figure /Alt.")
        if len(value) > 4096 or "\x00" in value:
            raise ValueError("Text must be at most 4,096 characters and contain no NUL characters.")
        if key == "/Lang":
            import re
            if not re.fullmatch(r"[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*", value):
                raise ValueError("Enter a language identifier such as en or en-US.")
        old = target.get(key)
        if key in target and (not isinstance(old, String) or ref(old)):
            raise ValueError("The existing property is outside the supported editing scope.")
        self._record(identifier, key, bytes(old) if old is not None else None,
                     bytes(String(value)), f"Set {key} on {label(identifier)}")

    def move(self, identifier, step):
        self.require_editable()
        tag = self.structure.tags.get(identifier)
        if tag is None or tag.parent not in self.structure.tags or step not in (-1, 1):
            raise ValueError("Select a structure element with a supported parent.")
        parent = self.pdf.get_object(tag.parent)
        kids = parent.get("/K")
        if not isinstance(kids, Array):
            raise ValueError("Reorder requires an array of indirect structure siblings.")
        before = tuple(ref(child) for child in kids)
        sibling_roles = {"/Document", "/Part", "/Sect", "/Div"}
        if (self.structure.tags[tag.parent].role not in sibling_roles
                or len(set(before)) != len(before)
                or any(k not in self.structure.tags or self.structure.tags[k].parent != tag.parent for k in before)):
            raise ValueError("Reorder is supported only within a document, part, section or division containing structure siblings.")
        index = before.index(identifier)
        other = index + step
        if not 0 <= other < len(before):
            raise ValueError("The selected tag is already at that end of its sibling list.")
        after = list(before)
        after[index], after[other] = after[other], after[index]
        self._record(tag.parent, "/K", before, tuple(after), f"Move {label(identifier)} {'up' if step < 0 else 'down'}")

    def _record(self, target, key, before, after, description):
        if before == after:
            return
        change = Change(target, key, before, after, description, datetime.now(timezone.utc).isoformat())
        self._apply(change, forward=True)
        self.history.append(change)
        self.future.clear()

    def _apply(self, change, *, forward):
        old, new = (change.before, change.after) if forward else (change.after, change.before)
        target = self.pdf.get_object(change.target)

        def set_value(value):
            if change.key == "/K":
                target[change.key] = Array(self.pdf.get_object(item) for item in value)
            elif value is None:
                del target[change.key]
            else:
                target[change.key] = String(value)

        set_value(new)
        try:
            structure = Structure(self.pdf)
            if structure.problems:
                raise ValueError("The operation introduced a structure verification problem.")
        except BaseException:
            set_value(old)
            raise
        self.structure = structure

    def undo(self):
        if self.history:
            self._apply(self.history[-1], forward=False)
            self.future.append(self.history.pop())

    def redo(self):
        if self.future:
            self._apply(self.future[-1], forward=True)
            self.history.append(self.future.pop())

    def export_pdf(self, destination, *, cancelled=lambda: False):
        self.require_editable()
        if not self.history:
            raise ValueError("Make a supported change before exporting.")
        if Path(destination).resolve() == self.path:
            raise FileExistsError("Choose an output filename separate from the original PDF.")
        if cancelled():
            raise ValueError("Export cancelled.")
        preserve_id = "/ID" in self.pdf.trailer
        expected = graph_digest(self.pdf, preserve_id=preserve_id)
        with new_output(destination) as output:
            self.pdf.save(output, compress_streams=False, fix_metadata_version=False,
                          object_stream_mode=pikepdf.ObjectStreamMode.disable)
            with pikepdf.open(output, attempt_recovery=False) as saved:
                if (len(saved.pages) != len(self.pdf.pages) or saved.pdf_version != self.pdf.pdf_version
                        or Structure(saved).problems or graph_digest(saved, preserve_id=preserve_id) != expected):
                    raise ValueError("Export failed the reopened page, structure or preservation check.")
            with Renderer(output, pixel_limit=self.pixel_limit) as rendered:
                if len(rendered.pdf) != len(self.renderer.pdf):
                    raise ValueError("Export failed the PDFium page-count check.")
                for page in range(len(rendered.pdf)):
                    if cancelled():
                        raise ValueError("Export cancelled.")
                    before = self.renderer.render(page, map_content=False).digest()
                    after = rendered.render(page, map_content=False).digest()
                    if before != after:
                        raise ValueError(f"Export changed the raster appearance of page {page + 1}.")
            if cancelled():
                raise ValueError("Export cancelled.")
        return len(self.pdf.pages)


def describe(root):
    """Return a bounded display and drill-down references without decoding streams."""
    lines, links = [], []

    def visit(obj, prefix, depth):
        if len(lines) >= 250:
            return
        identifier = ref(obj)
        if identifier and depth:
            lines.append(prefix + label(identifier))
            links.append(identifier)
            return
        if depth >= 6 and isinstance(obj, (Array, Dictionary, Stream)):
            lines.append(prefix + "… nesting limit")
            return
        if isinstance(obj, (Dictionary, Stream)):
            if isinstance(obj, Stream):
                lines.append(prefix + "Stream dictionary (payload omitted)")
            else:
                lines.append(prefix + "Dictionary")
            for key in sorted(obj.keys())[:250]:
                visit(obj[key], "  " * (depth + 1) + key + "  ", depth + 1)
        elif isinstance(obj, Array):
            lines.append(prefix + f"Array ({len(obj)} items)")
            for i in range(min(len(obj), 250)):
                visit(obj[i], "  " * (depth + 1) + f"[{i}]  ", depth + 1)
        else:
            lines.append(prefix + (str(obj)[:400] if obj is not None else "null"))

    visit(root, "", 0)
    if len(lines) >= 250:
        lines.append("… object display limit")
    return "\n".join(lines), list(dict.fromkeys(links))

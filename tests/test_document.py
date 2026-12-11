from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import pikepdf

from pagivault.document import Document, new_output
from pagivault.structure import ref
from tests.fixtures import tagged


class DocumentTest(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.source = tagged(self.directory / "fixture.pdf")

    def test_gate(self):
        original = sha256(self.source.read_bytes()).hexdigest()
        result = self.directory / "edited.pdf"
        with Document(self.source) as document:
            tree = document.structure
            self.assertEqual(tree.problems, [])
            figure = tree.tags[(8, 0)]
            self.assertEqual((figure.type, figure.role, figure.page, figure.mcids),
                             ("/Diagram", "/Figure", 0, (0,)))
            frame = document.renderer.render(0)
            self.assertEqual(frame.regions[0], [(45, 100, 155, 165)])
            self.assertNotEqual(frame.highlight(figure.mcids).tobytes(), frame.image.tobytes())
            self.assertEqual(frame.image.getpixel((95, 130)), (0, 102, 140))
            self.assertIn((6, 0), document.object_details(ref(document.pdf.Root))[1])
            self.assertTrue(any(check.rule == "PV-005" and check.status == "Warning" for check in document.checks()))
            document.edit_text(figure.identifier, "/Alt", "Teal rectangle — sample")
            document.edit_text(ref(document.pdf.Root), "/Lang", "en-US")
            document.move(figure.identifier, 1)
            self.assertEqual(list(document.structure.tags), [(7, 0), (9, 0), (8, 0)])
            document.undo()
            self.assertEqual(list(document.structure.tags), [(7, 0), (8, 0), (9, 0)])
            document.undo()
            self.assertNotIn("/Lang", document.pdf.Root)
            document.undo()
            self.assertIsNone(document.structure.tags[figure.identifier].alt)
            for _ in range(3):
                document.redo()
            self.assertEqual(document.export_pdf(result), 1)
            with self.assertRaises(FileExistsError):
                document.export_pdf(self.source)
            report = self.directory / "report.json"
            document.export_report(report)
            checks = json.loads(report.read_text(encoding="utf-8"))["checks"]
            self.assertTrue(any(c["rule"] == "PV-005" and c["status"] == "Manual review" for c in checks))
            for suffix in (".html", ".md"):
                formatted = report.with_suffix(suffix)
                document.export_report(formatted)
                self.assertIn("Manual review", formatted.read_text(encoding="utf-8"))
        with Document(result) as reopened:
            self.assertEqual(reopened.structure.problems, [])
            ordered = list(reopened.structure.tags.values())
            self.assertEqual([tag.type for tag in ordered], ["/Document", "/P", "/Diagram"])
            self.assertEqual(ordered[-1].alt, "Teal rectangle — sample")
            self.assertEqual(ordered[-1].mcids, (0,))
            self.assertEqual(reopened.overview(0)["Language"], "en-US")
            self.assertEqual(frame.digest(), reopened.renderer.render(0).digest())
            self.assertEqual(reopened.pdf.check_pdf_syntax(), [])
        self.assertEqual(sha256(self.source.read_bytes()).hexdigest(), original)

    def test_crop_and_rotation(self):
        source = tagged(self.directory / "rotated.pdf", rotated=True)
        with Document(source) as document:
            frame = document.renderer.render(0, scale=2)
            self.assertEqual(frame.image.size, (620, 560))
            self.assertEqual(frame.regions[0], [(350, 70, 480, 290)])
            self.assertEqual(frame.image.getpixel((410, 170)), (0, 102, 140))
            rotated = document.renderer.render(0, rotation=90)
            self.assertEqual(rotated.image.size, (280, 310))

    def test_malformed_and_unsupported(self):
        source = tagged(self.directory / "malformed.pdf", malformed=True)
        with Document(source) as document:
            self.assertIn("8 0 R has an inconsistent /P.", document.structure.problems)
            with self.assertRaisesRegex(ValueError, "inconsistencies"):
                document.edit_text((8, 0), "/Alt", "Description")
        source = tagged(self.directory / "stream-scoped.pdf", form=True)
        with Document(source) as document:
            tag = document.structure.tags[(8, 0)]
            self.assertEqual(tag.mcids, ())
            self.assertIn("Stream-scoped marked content", tag.unsupported[0])
        source = tagged(self.directory / "untagged.pdf", tagged=False)
        with Document(source) as document:
            self.assertEqual(document.structure.tags, {})
            self.assertTrue(document.renderer.render(0).image)
        corrupt = self.directory / "corrupt.pdf"
        corrupt.write_bytes(b"Truncated PDF")
        with self.assertRaises(pikepdf.PdfError):
            Document(corrupt)

    def test_encryption_and_limits(self):
        encrypted = self.directory / "encrypted.pdf"
        with pikepdf.open(self.source) as pdf:
            pdf.save(encrypted, encryption=pikepdf.Encryption(owner="owner-secret", user="reader-secret"))
        with self.assertRaises(pikepdf.PasswordError):
            Document(encrypted)
        with self.assertRaises(PermissionError):
            Document(encrypted, "reader-secret")
        with Document(encrypted, "owner-secret") as document:
            self.assertTrue(document.pdf.is_encrypted)
            with self.assertRaisesRegex(ValueError, "inspection-only"):
                document.edit_text((8, 0), "/Alt", "Description")
        with self.assertRaisesRegex(ValueError, "input limit"):
            Document(self.source, source_limit=200)
        with Document(self.source, pixel_limit=40_000) as document:
            with self.assertRaisesRegex(ValueError, "render limit"):
                document.renderer.render(0)

    def test_atomic_failure(self):
        result = self.directory / "aborted.pdf"
        with Document(self.source) as document:
            document.edit_text((8, 0), "/Alt", "Description")
            # Allow export to start, then cancel before its first raster comparison.
            polls = iter((False, True))
            with self.assertRaisesRegex(ValueError, "cancelled"):
                document.export_pdf(result, cancelled=lambda: next(polls))
            self.assertFalse(result.exists())
        self.assertEqual(list(self.directory.glob(".pagivault-*")), [])
        with self.assertRaises(FileExistsError):
            with new_output(result) as temp:
                temp.write_bytes(b"verified")
                result.write_bytes(b"competing writer")
        self.assertEqual(result.read_bytes(), b"competing writer")

    def test_export_checks_later_pages(self):
        source = self.directory / "two-pages.pdf"
        result = self.directory / "verified.pdf"
        with pikepdf.open(self.source) as pdf:
            page = pdf.add_blank_page(page_size=(250, 250))
            page.obj.Contents = pdf.make_stream(b"15 15 30 30 re f\n")
            pdf.save(source)
        with Document(source) as document:
            figure_id = next(tag.identifier for tag in document.structure.tags.values() if tag.role == "/Figure")
            document.edit_text(figure_id, "/Alt", "Description")
            self.assertEqual(document.export_pdf(result), 2)
            # Introduce an unrelated, visually detectable change to a later page.
            document.pdf.pages[1].obj.Contents.write(b"15 15 80 80 re f\n")
            rejected = self.directory / "rejected.pdf"
            with self.assertRaisesRegex(ValueError, "appearance of page 2"):
                document.export_pdf(rejected)
            self.assertFalse(rejected.exists())

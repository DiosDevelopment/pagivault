"""Generate small PDFs with known object relationships and no external assets."""

from pathlib import Path


def tagged(path: Path, *, rotated=False, malformed=False, tagged=True, form=False):
    commands = (
        b"/Figure <</MCID 0>> BDC\n0 .4 .55 rg 45 195 110 65 re f\nEMC\n"
        b"/P <</MCID 1>> BDC\nBT /F1 18 Tf 0 g 45 145 Td (Pagivault fixture) Tj ET\nEMC\n"
    )
    def stream(data):
        return b"<< /Length %d >>\nstream\n" % len(data) + data + b"endstream"

    tag_root = b" /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R" if tagged else b""
    rotation = b" /Rotate 90 /CropBox [10 20 290 330]" if rotated else b""
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R" + tag_root + b" >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /StructParents 0"
        b" /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R" + rotation + b" >>",
        stream(commands if tagged else b"45 195 110 65 re f\n"),
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        b"<< /Type /StructTreeRoot /K 7 0 R /ParentTree 10 0 R /ParentTreeNextKey 1"
        b" /RoleMap << /Diagram /Figure >> >>",
        b"<< /Type /StructElem /S /Document /P 6 0 R /K [8 0 R 9 0 R] /Pg 3 0 R >>",
        b"<< /Type /StructElem /S /Diagram /P "
        + (b"6" if malformed else b"7") + b" 0 R /K "
        + (b"<< /Type /MCR /Stm 4 0 R /MCID 0 >>" if form else b"0") + b" >>",
        b"<< /Type /StructElem /S /P /P 7 0 R /K << /Type /MCR /Pg 3 0 R /MCID 1 >> >>",
        b"<< /Nums [0 [8 0 R 9 0 R]] >>",
        b"<< /Title (Engineering fixture) /Author (Pagivault tests) >>",
    ]
    if not tagged:
        objects[5:10] = [b"null"] * 5
    pdf = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
    offsets = [0]
    for number, body in enumerate(objects, 1):
        offsets.append(len(pdf))
        pdf.extend(b"%d 0 obj\n" % number + body + b"\nendobj\n")
    xref = len(pdf)
    pdf.extend(b"xref\n0 %d\n0000000000 65535 f \n" % len(offsets))
    for offset in offsets[1:]:
        pdf.extend(b"%010d 00000 n \n" % offset)
    pdf.extend(b"trailer\n<< /Size %d /Root 1 0 R /Info 11 0 R >>\n"
               b"startxref\n%d\n%%%%EOF\n" % (len(offsets), xref))
    path.write_bytes(pdf)
    return path

"""Deterministic inspection rules with explicit coverage and evidence."""

from dataclasses import asdict, dataclass
from collections import Counter
from html import escape
from importlib.metadata import version
import json

import pikepdf
from pikepdf import Dictionary

from . import __version__
from .structure import label, text


@dataclass(frozen=True)
class Check:
    rule: str
    status: str
    evidence: str
    guidance: str
    reference: str
    limitation: str
    page: int | None = None
    object_id: tuple[int, int] | None = None


def run_checks(pdf, structure):
    lang = text(pdf.Root.get("/Lang"))
    info = pdf.trailer.get("/Info")
    title = text(info.get("/Title")) if isinstance(info, Dictionary) else None
    yield Check("PV-001", "Passed" if lang and lang.strip() else "Warning",
                "Catalog /Lang contains text." if lang and lang.strip() else "Catalog /Lang is absent, empty, or invalid.",
                "Set the default document language and review language changes.", "WCAG technique PDF16",
                "Presence only. Language codes and language changes require further review.")
    yield Check("PV-002", "Passed" if title and title.strip() else "Warning",
                "Document Info /Title contains text." if title and title.strip() else "Document Info /Title is absent, empty, or invalid.",
                "Review the document title in metadata and viewer preferences.", "WCAG technique PDF18",
                "Checks Document Info only. XMP, viewer preferences and title quality are outside this rule.")
    yield Check("PV-003", "Passed" if isinstance(structure.root, Dictionary) else "Warning",
                "Catalog /StructTreeRoot is a dictionary." if isinstance(structure.root, Dictionary)
                else "Catalog /StructTreeRoot is absent or invalid.",
                "Review logical structure and reading order.", "WCAG technique PDF3",
                "Presence is independent of semantic quality and conformance.")
    if structure.problems:
        for problem in structure.problems:
            yield Check("PV-004", "Warning", problem, "Review the reported PDF reference.",
                        "ISO 32000-1 §14.7", "Covers references inspected by the Pagivault structure adapter.")
    else:
        yield Check("PV-004", "Passed" if structure.tags else "Not evaluated",
                    "No monitored structure inconsistencies found." if structure.tags else "No reachable structure elements.",
                    "Review structure and content associations.", "ISO 32000-1 §14.7",
                    "Limited to supported structure references. No full structural validation.")
    figures = [tag for tag in structure.tags.values() if tag.role == "/Figure"]
    if not figures:
        yield Check("PV-005", "Not applicable", "No reachable /Figure or mapped /Figure tags.",
                    "Review which images require alternatives.", "WCAG technique PDF1",
                    "Untyped and untagged images are outside this rule.")
    for tag in figures:
        has_alt = bool(tag.alt and tag.alt.strip())
        yield Check("PV-005", "Manual review" if has_alt or tag.actual_text else "Warning",
                    f"{label(tag.identifier)} " + ("has /Alt text." if has_alt else "has no nonblank /Alt text."),
                    "Review whether the description or replacement text conveys the figure's meaning.",
                    "WCAG technique PDF1", "Presence is checked. Meaning and other alternatives require human review.",
                    tag.page + 1 if tag.page is not None else None, tag.identifier)


def report(checks, history_count):
    return {
        "pagivault": __version__,
        "engines": {"pikepdf": version("pikepdf"), "qpdf": pikepdf.__libqpdf_version__,
                    "pypdfium2": version("pypdfium2")},
        "scope": "Five limited PDF accessibility inspection rules.",
        "limitations": ["PDF/UA and WCAG conformance were not evaluated.",
                        "Human review is required for meaning and reading order."],
        "pending_operations": history_count,
        "summary": dict(Counter(check.status for check in checks)),
        "checks": [asdict(check) for check in checks],
    }


def serialize(data, suffix):
    if suffix == ".json":
        return json.dumps(data, indent=2) + "\n"
    engines = ", ".join(f"{name} {number}" for name, number in data["engines"].items())
    summary = ", ".join(f"{status} {count}" for status, count in sorted(data["summary"].items()))
    sections = [
        ("Coverage", [data["scope"], *data["limitations"], summary, engines,
                     f"Pending operations: {data['pending_operations']}"]),
    ]
    for check in data["checks"]:
        location = ""
        if check["page"] is not None:
            location += f" · Page {check['page']}"
        if check["object_id"]:
            location += f" · {label(check['object_id'])}"
        sections.append((f"{check['rule']} · {check['status']}{location}",
                         [check[key] for key in ("evidence", "guidance", "reference", "limitation")]))
    title = f"Pagivault {data['pagivault']} · PDF accessibility inspection"
    if suffix == ".html":
        body = "".join(f"<section><h2>{escape(heading)}</h2>" + "".join(
            f"<p>{escape(line)}</p>" for line in lines) + "</section>" for heading, lines in sections)
        return ("<!doctype html>\n<html lang=\"en\"><meta charset=\"utf-8\">"
                f"<title>{escape(title)}</title><main><h1>{escape(title)}</h1>{body}</main></html>\n")
    if suffix == ".md":
        # Encode punctuation to keep document-controlled evidence literal in Markdown.
        def literal(line):
            return "".join(f"&#{ord(char)};" if char in "&<>\\`*_{}[]()#+-.!|~" else char for char in line)
        body = "\n\n".join(f"## {literal(heading)}\n\n" + "\n\n".join(map(literal, lines))
                           for heading, lines in sections)
        return f"# {literal(title)}\n\n{body}\n"
    raise ValueError("Choose a .json, .html or .md report.")

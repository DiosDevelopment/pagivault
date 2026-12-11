"""Produce a local reproducible audit of the §18 round trip."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from time import perf_counter
from xml.etree import ElementTree

from pagivault.document import Document
from pagivault.structure import ref
from tests.fixtures import tagged


def require(condition, description):
    if not condition:
        raise RuntimeError(description)


def verify_accessibility(command, pdf, output):
    run = subprocess.run([*command, "--format", "xml", "--flavour", "ua1", str(pdf.resolve())],
                         capture_output=True, timeout=120)
    output.write_bytes(run.stdout)
    output.with_suffix(".stderr.txt").write_bytes(run.stderr)
    result = {"exit_code": run.returncode, "report": output.name}
    try:
        tree = ElementTree.fromstring(run.stdout)
    except ElementTree.ParseError:
        return {**result, "status": "Error", "reason": "No parseable XML report."}
    validation = tree.find(".//{*}validationReport")
    if validation is None or validation.get("jobEndStatus") != "normal":
        return {**result, "status": "Error", "reason": "Validator did not complete a normal job."}
    details = validation.find("{*}details")
    return {
        **result, "status": "Evaluated", "compliant": validation.get("isCompliant") == "true",
        "counts": details.attrib if details is not None else {},
        "failed_rules": [
            {key: rule.get(key) for key in ("clause", "testNumber", "failedChecks")}
            for rule in validation.findall(".//{*}rule") if rule.get("status") == "failed"
        ],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New directory for gate artifacts")
    parser.add_argument("--verapdf-jar", type=Path, help="Local veraPDF CLI application JAR")
    args = parser.parse_args()
    directory = args.output
    directory.mkdir(parents=True, exist_ok=False)
    started = perf_counter()
    original = tagged(directory / "original.pdf")
    exported = directory / "edited.pdf"
    original_digest = sha256(original.read_bytes()).hexdigest()
    with Document(original) as document:
        opened = perf_counter()
        tree = document.structure
        figure = tree.tags[(8, 0)]
        require(not tree.problems and figure.mcids == (0,), "Expected a coherent figure and MCID.")
        frame = document.renderer.render(0)
        rendered = perf_counter()
        require(frame.regions.get(0) == [(45, 100, 155, 165)], "Unexpected figure bounds.")
        require(frame.image.getpixel((95, 130)) == (0, 102, 140), "Known marked shape is absent.")
        frame.image.save(directory / "page.png")
        frame.highlight(figure.mcids).save(directory / "highlight.png")
        document.export_report(directory / "before.json")
        document.edit_text(figure.identifier, "/Alt", "Solid teal rectangle")
        document.edit_text(ref(document.pdf.Root), "/Lang", "en-US")
        document.move(figure.identifier, 1)
        exporting = perf_counter()
        page_count = document.export_pdf(exported)
        export_duration = perf_counter() - exporting
    with Document(exported) as reopened:
        ordered = list(reopened.structure.tags.values())
        require([tag.type for tag in ordered] == ["/Document", "/P", "/Diagram"], "Sibling order did not persist.")
        require(ordered[-1].alt == "Solid teal rectangle", "Alternate description did not persist.")
        require(ordered[-1].mcids == (0,), "Parent tree association did not persist.")
        require(reopened.overview(0)["Language"] == "en-US", "Document language did not persist.")
        require(frame.digest() == reopened.renderer.render(0).digest(), "Page raster changed.")
        syntax = reopened.pdf.check_pdf_syntax()
        require(not syntax, f"qpdf reported syntax issues: {syntax}")
        reopened.export_report(directory / "after.json")
    require(sha256(original.read_bytes()).hexdigest() == original_digest, "Source file changed.")
    results = {
        "source_sha256": original_digest,
        "output_sha256": sha256(exported.read_bytes()).hexdigest(),
        "page_count": page_count,
        "page_raster_sha256": frame.digest()[1],
        "object": "8 0 R in source",
        "mcid": 0,
        "qpdf_syntax_warnings": syntax,
        "seconds": {"open": opened - started, "first_raster": rendered - opened, "export": export_duration},
        "external_pdf_ua": {"status": "Not evaluated", "reason": "No local veraPDF CLI JAR supplied."},
    }
    if args.verapdf_jar:
        command = ["java", "-Xmx512m", "-jar", str(args.verapdf_jar.resolve(strict=True))]
        version = subprocess.run([*command, "--version"], capture_output=True, timeout=60, check=True)
        results["external_pdf_ua"] = {
            "scope": "PDF/UA-1", "version": version.stdout.decode("utf-8", errors="replace").strip(),
            "original": verify_accessibility(command, original, directory / "verapdf-original.xml"),
            "modified": verify_accessibility(command, exported, directory / "verapdf-edited.xml"),
        }
    (directory / "gate.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(results, indent=2))
    if args.verapdf_jar:
        outcomes = results["external_pdf_ua"]
        require(all(outcomes[key]["status"] == "Evaluated" for key in ("original", "modified")),
                "veraPDF did not evaluate both inputs. Inspect the preserved output and diagnostics.")


if __name__ == "__main__":
    main()

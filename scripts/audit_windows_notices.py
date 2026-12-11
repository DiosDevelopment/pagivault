"""Extract original notices and inventory the audited Windows x64 inputs."""

import argparse
from email.parser import BytesParser
from hashlib import sha256
import json
from pathlib import Path, PurePosixPath
import sys
from zipfile import ZipFile


# Windows x64 CPython 3.14 inputs from the 2026-12-09 license review.
WHEELS = {
    "lxml-6.2.1-cp314-cp314-win_amd64.whl":
        "4507e3c6e0586c7d26aae76afe0c397a438f428ec8b9924ed60b2a482b6c24c7",
    "packaging-26.4-py3-none-any.whl":
        "81383611a09c1bc0b08b76e0fd5829d7c6824c65b27a6aee339da133f4233ea2",
    "pikepdf-10.18.4-cp314-abi3-win_amd64.whl":
        "af1a558cf963e23deaf113af2cf995d3eccb31f7f09ffb15c7997ecfe4f8b8ba",
    "pillow-13.0.0-cp314-cp314-win_amd64.whl":
        "f7cbb7a64e7ec664775195e4f81923bc8a93d9451b963f844e59118f63147a7a",
    "pypdfium2-5.15.2-py3-none-win_amd64.whl":
        "74d1bace34fb01c660d0b64344d5a4b7d276942b7c6623c88ab59ea21c5acfbd",
}


def safe_member(name):
    path = PurePosixPath(name)
    if path.is_absolute() or any(part in ("", ".", "..") for part in name.split("/")) or any(
            char in name for char in ("\\", ":")):
        raise ValueError(f"Invalid archive member: {name!r}")
    return path


def inventory(wheel):
    with ZipFile(wheel) as archive:
        names = archive.namelist()
        matching = [n for n in names if n.endswith(".dist-info/METADATA")]
        if len(matching) != 1:
            raise ValueError(f"Expected exactly one wheel metadata file in {wheel.name}.")
        metadata = BytesParser().parsebytes(archive.read(matching[0]))
        directory = matching[0].removesuffix("METADATA")
        notice_paths = {directory + "licenses/" + name for name in metadata.get_all("License-File", [])}
        notice_paths.update(n for n in names if n.startswith(directory + "licenses/") and not n.endswith("/"))
        if not notice_paths:
            raise ValueError(f"No license files found for {wheel.name}.")
        notices = {n: archive.read(n) for n in sorted(notice_paths)}
        files = {
            "name": metadata["Name"],
            "version": metadata["Version"],
            "license_expression": metadata["License-Expression"],
            "notices": {n: sha256(data).hexdigest() for n, data in notices.items()},
            "native_members": {n: sha256(archive.read(n)).hexdigest()
                               for n in sorted(names) if n.lower().endswith((".pyd", ".dll", ".exe"))},
        }
        return files, notices


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wheel_directory", type=Path)
    parser.add_argument("output", type=Path, help="New directory for notice review material")
    arguments = parser.parse_args()
    wheel_reports = {}
    notices = {}
    for filename, expected in WHEELS.items():
        wheel = arguments.wheel_directory / filename
        if sha256(wheel.read_bytes()).hexdigest() != expected:
            raise ValueError(f"Wheel differs from the reviewed artifact: {filename}")
        report, originals = inventory(wheel)
        wheel_reports[filename] = {"sha256": expected, **report}
        for name, contents in originals.items():
            notices[Path("wheels", *safe_member(name).parts)] = contents
    if sys.platform != "win32" or sys.version_info[:2] != (3, 14):
        raise ValueError("Use the Windows CPython 3.14 environment being audited.")
    runtime = Path(sys.base_prefix)
    python_notices = {
        relative: (runtime / relative).read_bytes()
        for relative in (Path("LICENSE.txt"), Path("tcl/tk8.6/license.terms"))
    }
    for name, contents in python_notices.items():
        notices[Path("runtime") / name] = contents
    result = {
        "scope": "Reviewed input materials. Final installer compliance requires its own review.",
        "windows_wheels": wheel_reports,
        "local_python": sys.version,
        "runtime_notices": {name.as_posix(): sha256(data).hexdigest() for name, data in python_notices.items()},
        "runtime_binaries_observed": {
            name: sha256((runtime / name).read_bytes()).hexdigest()
            for name in ("python314.dll", "vcruntime140.dll", "vcruntime140_1.dll",
                         "DLLs/_tkinter.pyd", "DLLs/tcl86t.dll", "DLLs/tk86t.dll")
        },
    }
    output = arguments.output
    output.mkdir(parents=True, exist_ok=False)
    for relative, contents in notices.items():
        target = output / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(contents)
    (output / "inventory.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(f"Verified {len(wheel_reports)} wheels and copied {len(notices)} upstream notices to {output}")


if __name__ == "__main__":
    main()

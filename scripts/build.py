"""Build the reproducible Python application archive and SHA-256 sidecar."""

from hashlib import sha256
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def main():
    root = Path(__file__).resolve().parents[1]
    target = root / "dist" / "pagivault.pyz"
    target.parent.mkdir(exist_ok=True)
    sources = {"__main__.py": b"from pagivault.app import main\nmain()\n"}
    sources.update({p.relative_to(root).as_posix(): p.read_bytes()
                    for p in (root / "pagivault").glob("*.py")})
    sources.update({p: (root / p).read_bytes() for p in ("LICENSE", "THIRD_PARTY_NOTICES.md")})
    for name, content in sources.items():
        if name.endswith(".py"):
            compile(content, name, "exec")
    with ZipFile(target, "w") as output:
        for name, content in sorted(sources.items()):
            output.writestr(ZipInfo(name), content, compress_type=ZIP_DEFLATED)
    digest = sha256(target.read_bytes()).hexdigest()
    target.with_suffix(".pyz.sha256").write_text(f"{digest}  {target.name}\n", encoding="ascii")
    print(f"{target.relative_to(root)}  {digest}")


if __name__ == "__main__":
    main()

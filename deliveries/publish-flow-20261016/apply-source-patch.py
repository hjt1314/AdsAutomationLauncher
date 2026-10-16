"""Reproduce changed sources into a new directory without changing the baseline."""
from pathlib import Path
import hashlib
import json
import subprocess
import sys

here = Path(__file__).resolve().parent
if len(sys.argv) != 3:
    raise SystemExit("Usage: python apply-source-patch.py <baseline-source-directory> <new-output-directory>")
baseline, output = (Path(value).resolve() for value in sys.argv[1:])
if output.exists():
    raise SystemExit("Output already exists; all existing files are preserved.")
manifest = [row for row in json.loads((here / "source-manifest.json").read_text(encoding="utf-8")) if row["changed"]]
formats = json.loads((here / "source-formats.json").read_text(encoding="utf-8"))
for row in manifest:
    path = Path(row["path"])
    if path.is_absolute() or ".." in path.parts:
        raise SystemExit("Unsafe source path.")
    if row["beforeSha256"]:
        data = (baseline / path).read_bytes()
        if hashlib.sha256(data).hexdigest() != row["beforeSha256"]:
            raise SystemExit("Baseline differs: " + row["path"])
output.mkdir(parents=True)
normalized_patch = output / "normalized.patch"
normalized_patch.write_bytes((here / "changes.patch").read_text(encoding="utf-8").encode("utf-8"))
for row in manifest:
    if row["beforeSha256"]:
        data = (baseline / row["path"]).read_text(encoding="utf-8-sig")
        target = output / "source" / row["path"]
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data.replace("\r\n", "\n").encode("utf-8"))
for check in [True, False]:
    args = ["git", "apply", "--whitespace=nowarn"]
    if check:
        args.append("--check")
    subprocess.run(args + [str(normalized_patch)], cwd=output, check=True)
for row in manifest:
    target = output / "source" / row["path"]
    text = target.read_text(encoding="utf-8")
    form = formats[row["path"]]
    if form["mixed"]:
        raise SystemExit("Mixed newline source requires the full package.")
    if form["newline"] == "CRLF":
        text = text.replace("\n", "\r\n")
    data = text.encode("utf-8-sig" if form["bom"] else "utf-8")
    if hashlib.sha256(data).hexdigest() != row["sha256"]:
        raise SystemExit("Reconstructed source differs: " + row["path"])
    target.write_bytes(data)
print("PASS:", len(manifest), "changed files match final source hashes. Baseline preserved; output:", output)

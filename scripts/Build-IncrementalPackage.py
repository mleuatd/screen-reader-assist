"""Derive an optional core ZIP from the exact tested full release."""
import hashlib
import json
import sys
import zipfile
from pathlib import Path

MODELS = ("models/ppocrv6_det.onnx", "models/ppocrv6_rec.onnx")
full, out = Path(sys.argv[1]), Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)
core = out / "ScreenReaderAssist-core.zip"
manifest = out / "model-reuse.json"
with zipfile.ZipFile(full) as src:
    names = {entry.filename.replace("\\", "/"): entry for entry in src.infolist()}
    if len(names) != len(src.infolist()):
        raise ValueError("Duplicate normalized archive paths")
    version = src.read(names["version.txt"]).decode("ascii").strip()
    models = {Path(name).name: hashlib.sha256(src.read(names[name])).hexdigest() for name in MODELS}
    with zipfile.ZipFile(core, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as dst:
        for name, entry in names.items():
            if name not in MODELS:
                dst.writestr(name, src.read(entry))
    with zipfile.ZipFile(core) as dst:
        assert set(dst.namelist()) == set(names) - set(MODELS)
        for name in dst.namelist():
            assert hashlib.sha256(dst.read(name)).digest() == hashlib.sha256(src.read(names[name])).digest()
    assert core.stat().st_size < full.stat().st_size
manifest.write_text(json.dumps({"version": version, "models": models}), encoding="utf-8")
print(f"PASS: core {core.stat().st_size:,} bytes, full {full.stat().st_size:,} bytes; every retained entry verified.")

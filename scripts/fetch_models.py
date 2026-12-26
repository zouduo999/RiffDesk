"""Download only the published model files, checking their SHA-256 before use."""
from pathlib import Path
import argparse
import hashlib
import os
import tempfile
import urllib.request
import zipfile


DEM = "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/"
BASIC = ("https://files.pythonhosted.org/packages/99/0e/3a36d22562daeb0ae3c78ac78da3f8dba96543c5576ed57d4acb8ddbab5b/"
         "basic_pitch-0.4.0-py2.py3-none-any.whl")
WHEEL = "738adb503aae7fdfc7d1e1511aa0ce35052315f260a19531ef4c356708425db0"
ONNX = "2c3c1d144bfa61ad236e92e169c13535c880469a12a047d4e73451f2c059a0ec"
MODELS = {
    "5c90dfd2-34c22ccb.th": "34c22ccb381c6f9fdbf324f04e1e2fe21aaaf293f5ded163a162697ff9a02ddd",
    "d12395a8-e57c48e6.th": "e57c48e6b0e38af4f7118d7bd08c49f0a0c0edf7d09143bdd902ea0d237303e6",
    "f7e0c4bc-ba3fe64a.th": "ba3fe64ae8ef66ac9a4857222ce48efbdc5eb3ad375cb79dd13debee5aaa4066",
}


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def fetch(url, dest, sha256):
    print("Downloading", dest.name, flush=True)
    with urllib.request.urlopen(url, timeout=120) as r, dest.open("wb") as file:
        if not r.geturl().startswith("https://"):
            raise ValueError("Expected HTTPS from the model provider")
        for chunk in iter(lambda: r.read(1024 * 1024), b""):
            file.write(chunk)
    if digest(dest) != sha256:
        raise ValueError("SHA-256 mismatch: " + dest.name)


def install(folder, lite=False):
    folder.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=folder) as tmp:
        stage = Path(tmp)
        for name, expected in MODELS.items():
            if lite and not name.startswith("5c90dfd2"):
                continue
            target = folder / name
            if target.is_file() and digest(target) == expected:
                print("Verified", name)
                continue
            fetch(DEM + name, stage / name, expected)
            os.replace(stage / name, target)
        config = stage / "htdemucs_6s.yaml"
        config.write_text("models: ['5c90dfd2']\n", encoding="ascii")
        os.replace(config, folder / config.name)
        name = "basic-pitch-icassp2022.onnx"
        target = folder / name
        if not target.is_file() or digest(target) != ONNX:
            wheel = stage / "basic_pitch.whl"
            fetch(BASIC, wheel, WHEEL)
            with zipfile.ZipFile(wheel) as z:
                (stage / name).write_bytes(z.read("basic_pitch/saved_models/icassp_2022/nmp.onnx"))
            if digest(stage / name) != ONNX:
                raise ValueError("Basic Pitch model failed verification")
            os.replace(stage / name, target)
        print("Verified", name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    parser.add_argument("--lite", action="store_true", help="Skip optional bass and drum specialists")
    opts = parser.parse_args()
    install(opts.directory, opts.lite)

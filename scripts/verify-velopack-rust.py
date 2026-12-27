"""Replay the Velopack x86 Rust notice review with Python 3.11 or newer.

Run with --download once to cache the five pinned upstream files. Subsequent
runs are offline. Nothing from the archives is installed or executed.
"""

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import shutil
import tarfile
import tempfile
import tomllib
from urllib.request import urlopen
from xml.etree import ElementTree
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[1]
LICENSES = ROOT / "licenses"


def check_hash(data, expected, name):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"SHA-256 mismatch: {name}")


def verify_file(path, expected):
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            raise ValueError(f"SHA-256 mismatch: {path}")


def artifact(entry, args):
    url = entry["url"]
    path = args.cache / url.rsplit("/", 1)[1]
    if path.exists():
        verify_file(path, entry["sha256"])
        return path
    if not args.download:
        raise FileNotFoundError(f"Missing {path}. Use --download to fetch reviewed files.")

    args.cache.mkdir(parents=True, exist_ok=True)
    print(f"Downloading {url}", flush=True)
    with tempfile.TemporaryDirectory(dir=args.cache) as folder:
        pending = Path(folder) / path.name
        with urlopen(url, timeout=90) as response, pending.open("wb") as stream:
            shutil.copyfileobj(response, stream)
        verify_file(pending, entry["sha256"])
        pending.rename(path)
    return path


def verify_release(native, rust, args):
    evidence = rust["evidence"]
    tool = native["tool"]
    with ZipFile(artifact(evidence["vpk"], args)) as package:
        repository = ElementTree.fromstring(package.read("vpk.nuspec")).find(".//{*}repository")
        if repository is None or repository.get("commit") != tool["commit"]:
            raise ValueError("Unexpected vpk source revision")
        for file in tool["files"]:
            check_hash(package.read(file["path"]), file["sha256"], file["path"])

    # The upstream x86 Cargo invocation produces this static library alongside
    # setup, stub and update. The executable files alone lack a version string.
    companion = evidence["companion"]
    with ZipFile(artifact(companion, args)) as package:
        library = package.read(companion["member"])
    check_hash(library, companion["memberSha256"], companion["member"])
    if b"rustc version " + rust["version"].encode() not in library:
        raise ValueError("Missing rustc version in the x86 static library")
    print(f"Verified vpk {tool['version']} inputs and x86 library marker: {rust['version']}")


def read_notices(path, rust):
    # Stream each tar once, without writing its contents to the filesystem.
    metadata = {"version": rust["version"], "git-commit-hash": rust["commit"]}
    prefixes = ("LICENSE", "LICENCE", "COPYING", "COPYRIGHT", "NOTICE", "UNLICENSE")
    with tarfile.open(path, "r|xz") as tar:
        for member in tar:
            if not member.isfile():
                continue
            p = PurePosixPath(member.name)
            if len(p.parts) == 2 and p.name in metadata:
                if tar.extractfile(member).read().decode().strip() != metadata.pop(p.name):
                    raise ValueError(f"Unexpected {member.name}")
            elif p.name.upper().startswith(prefixes):
                yield p, tar.extractfile(member).read()
    if metadata:
        raise ValueError(f"Missing {path.name} metadata: {list(metadata)}")


def verify_distribution(rust, files, texts, args):
    channel = tomllib.loads(artifact(rust["channel"], args).read_text(encoding="utf-8"))
    expected = {files[name]["source"]: name for name in rust["notices"]}
    crates = set(rust["registryCrates"])
    if not crates or not expected or len(expected) != len(rust["notices"]):
        raise ValueError("Incomplete Rust inventory or duplicate notice sources")
    seen = set()
    count = 0
    for name, target, entry in (
        ("rustc", "x86_64-pc-windows-msvc", rust),
        ("rust-src", "*", rust["rustSrc"]),
    ):
        package = channel["pkg"][name]
        archive = package["target"][target]
        if (
            package["version"] != rust["version"]
            or package["git_commit_hash"] != rust["commit"]
            or archive["xz_url"] != entry["url"]
            or archive["xz_hash"] != entry["sha256"]
        ):
            raise ValueError(f"{name} does not match the Rust channel manifest")
        for path, data in read_notices(artifact(entry, args), rust):
            source = entry["url"] + "#" + str(path)
            if source in expected and data != texts[expected.pop(source)]:
                raise ValueError(f"Notice bytes differ: {path}")
            if name != "rust-src" or "library" not in path.parts:
                continue
            if "vendor" in path.parts:
                crate = path.parts[path.parts.index("vendor") + 1]
                if crate not in crates:
                    continue
                seen.add(crate)
            if not any(data in text for text in texts.values()):
                raise ValueError(f"Missing source notice: {path}")
            count += 1
    if expected or seen != crates:
        raise ValueError(f"Missing files or crates: {list(expected.values())}, {crates - seen}")
    print(f"Verified rustc and rust-src at {rust['commit']}, including {count} source notices.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=ROOT / "artifacts" / "velopack-rust",
                        help="Directory for upstream files (default: artifacts/velopack-rust)")
    parser.add_argument("--download", action="store_true", help="Fetch missing files from GitHub and Rust")
    args = parser.parse_args()
    inventory = json.loads((LICENSES / "manifest.json").read_bytes())
    files = {file["path"]: file for file in inventory["files"]}
    name = inventory["nativeInventory"]
    verify_file(LICENSES / name, files[name]["sha256"])
    native = json.loads((LICENSES / name).read_bytes())
    rust = native["rustStandardLibrary"]
    texts = {}
    for name in [*rust["notices"], native["bundle"], "Apache-2.0.txt"]:
        texts[name] = (LICENSES / name).read_bytes()
        check_hash(texts[name], files[name]["sha256"], name)
    verify_release(native, rust, args)
    verify_distribution(rust, files, texts, args)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        raise SystemExit(f"Rust review failed: {error}") from error

"""Writes THIRD-PARTY-NOTICES.txt: the licenses of the Rust code inside rustuya_ffi.dll.

Run it again after a Rust package or Rust itself was updated, then build again: python make-notices.py
It takes the license texts from the packages that cargo downloaded, and from the Rust installation.
"""
import html
import json
import re
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
MANIFEST = HERE / "native" / "Cargo.toml"
OUTPUT = HERE / "THIRD-PARTY-NOTICES.txt"
TARGET = "x86_64-pc-windows-msvc"
LINE = "=" * 80


def run(*command):
    return subprocess.run(command, capture_output=True, check=True, encoding="utf-8").stdout


def tidy(text):
    """Also drops the unfilled copyright line of license templates; the real one is added by the caller."""
    text = re.sub(r"(?m)^Copyright \(c\) <year> <copyright holders>\s*\n", "", text)
    return "\n".join(line.rstrip() for line in text.replace("\ufeff", "").splitlines()).strip()


def packages():
    """Yields name, license and license text of each package that ends up in the DLL."""
    common = ["--manifest-path", str(MANIFEST), "--locked"]
    known = {(p["name"], p["version"]): p for p in json.loads(
        run("cargo", "metadata", *common, "--format-version", "1", "--filter-platform", TARGET))["packages"]}
    tree = run("cargo", "tree", *common, "-e", "normal,no-proc-macro", "--target", TARGET, "--prefix", "none")
    for name, version in sorted({(l.split()[0], l.split()[1][1:]) for l in tree.splitlines() if l.strip()}):
        package = known[name, version]
        if package["source"] is None:
            continue  # Our own code.
        if not re.search(r"\bMIT\b", package["license"]) or " AND " in package["license"]:
            raise SystemExit(f"{name} {version} is not plainly under MIT ({package['license']}): check it by hand.")
        folder = Path(package["manifest_path"]).parent
        files = [f for f in [*folder.iterdir(), *folder.glob("LICENSES/*")] if f.is_file()]
        texts = [f for f in files if re.fullmatch(r"(license[-_.])?mit(\.\w+)?", f.name, re.I)] \
            or [f for f in files if re.fullmatch(r"license(\.\w+)?", f.name, re.I)]
        if not texts:
            raise SystemExit(f"{name} {version} has no license file: check it by hand.")
        yield f"{name} {version}", tidy(texts[0].read_text(encoding="utf-8"))


def standard_library():
    """Yields the same for Rust's standard library and the packages built into it for this target."""
    root = Path(run("rustc", "--print", "sysroot").strip())
    documents = root / "share" / "doc" / "rust"
    version = run("rustc", "--version").split()[1]
    yield (f"Rust standard library {version}",
           "Copyright (c) The Rust Project Developers (see https://thanks.rust-lang.org)\n\n"
           + tidy((documents / "licenses" / "MIT.txt").read_text(encoding="utf-8")))
    yield (f"Unicode data in the Rust standard library {version}",
           "Copyright (c) 1991-2024 Unicode, Inc\n\n"
           + tidy((documents / "licenses" / "Unicode-3.0.txt").read_text(encoding="utf-8")))

    built_in = {re.sub(r"^lib|-[0-9a-f]+$", "", f.stem) for f in
                (root / "lib" / "rustlib" / TARGET / "lib").glob("*.rlib")}
    page = (documents / "COPYRIGHT-library.html").read_text(encoding="utf-8")
    for part in re.split(r"<h3[^>]*>", page)[1:]:
        title = html.unescape(part.split("</h3>")[0]).strip().lstrip("\U0001f4e6 ")
        match = re.fullmatch(r"([\w-]+?)-(\d+\.\d+.*)", title)
        if not match or match[1].replace("-", "_") not in built_in:
            continue
        texts = {tidy(html.unescape(re.sub(r"<[^>]+>", "", t))) for t in re.findall(r"<pre>(.*?)</pre>", part, re.S)}
        fitting = sorted(t for t in texts if "Permission is hereby granted, free of charge" in t)
        yield f"{match[1]} {match[2]} (in the Rust standard library)", \
            fitting[0] if fitting else "\n\n".join(sorted(texts))


def main():
    users = {}  # License text -> the packages under it. Many share the same one.
    for name, text in [*packages(), *standard_library()]:
        if "copyright" not in text.lower().split("permission is hereby")[0]:
            print(f"Note: {name} names no copyright holder in its license file.")
        if not text:
            raise SystemExit(f"No license text found for {name}: check it by hand.")
        users.setdefault(text, []).append(name)
    first = "rustuya "
    groups = sorted(users.items(), key=lambda g: (not any(n.startswith(first) for n in g[1]), g[1][0].lower()))
    parts = ["THIRD-PARTY NOTICES FOR RUSTUYA FOR C#\n\n"
             "rustuya_ffi.dll contains the software listed below. Its authors do not endorse this library.\n"
             "Where a package offers several licenses, it is used under the one shown here."]
    parts += [f"{LINE}\n" + "\n".join(names) + f"\n{LINE}\n\n{text}" for text, names in groups]
    OUTPUT.write_text("\n\n".join(parts) + "\n", encoding="utf-8", newline="\n")
    print(f"{sum(map(len, users.values()))} packages, {len(users)} license texts, {OUTPUT.stat().st_size} bytes")


if __name__ == "__main__":
    main()

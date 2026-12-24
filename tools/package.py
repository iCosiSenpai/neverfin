#!/usr/bin/env python3
"""Builds the release zip and keeps manifest.json up to date. Standard library only.

  package.py                     build the current commit into artifacts/neverfin_<version>.zip
  package.py manifest <zip>      add the zip (as downloaded from the release) to manifest.json
  package.py check               versions agree and the manifest is well formed
"""
import datetime
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PROJECT = "Jellyfin.Plugin.NeverFin"
REPOSITORY = "https://github.com/iCosiSenpai/neverfin"
MANIFEST = ROOT / "manifest.json"


def build_yaml():
    """Reads the few shapes build.yaml uses: scalars, one folded text and one list."""
    data, key = {}, None
    for line in (ROOT / "build.yaml").read_text(encoding="utf-8").splitlines():
        if re.match(r"\s*(#|---|$)", line):
            continue
        if m := re.match(r"(\w+):\s*(.*)$", line):
            key, value = m.group(1), m.group(2).strip().strip('"')
            data[key] = "" if value == ">" else value or []
        elif m := re.match(r'\s+-\s+"?([^"]+)"?$', line):
            data[key].append(m.group(1))
        else:
            data[key] = f"{data[key]} {line.strip()}".strip()
    return data


def changelog(version):
    """The section of CHANGELOG.md about one version, as plain text."""
    text = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    short = version.removesuffix(".0")
    m = re.search(rf"^## {re.escape(short)}\b[^\n]*\n(.*?)(?=^## |\Z)", text, re.M | re.S)
    if not m or not m.group(1).strip():
        sys.exit(f"CHANGELOG.md has no section for {short}")
    return m.group(1).strip()


def meta(info, stamp):
    return {k: info[k] for k in ("category", "description", "guid", "name", "overview", "owner", "targetAbi", "version")} | {
        "changelog": changelog(info["version"]), "timestamp": stamp}


def package(info):
    # A package must come from a commit, or nobody can tell what is inside it.
    if subprocess.run(["git", "-C", str(ROOT), "status", "--porcelain"], capture_output=True, text=True, check=True).stdout.strip():
        sys.exit("there are changes that are not committed: commit them first")
    subprocess.run(["dotnet", "build", str(ROOT / PROJECT), "-c", "Release", "--nologo", "-v", "q"], check=True)
    output = ROOT / PROJECT / "bin/Release/net10.0"
    # The date of the commit, so the same commit always gives the same zip.
    stamp = subprocess.run(["git", "-C", str(ROOT), "log", "-1", "--format=%ct"], capture_output=True, text=True, check=True).stdout.strip()
    when = datetime.datetime.fromtimestamp(int(stamp), datetime.timezone.utc)
    files = {name: (output / name).read_bytes() for name in info["artifacts"]}
    files["meta.json"] = (json.dumps(meta(info, when.strftime("%Y-%m-%dT%H:%M:%SZ")), indent=2, ensure_ascii=False) + "\n").encode()
    for name in ("LICENSE", "THIRD-PARTY.md"):
        files[name] = (ROOT / name).read_bytes()
    target = ROOT / "artifacts" / f"neverfin_{info['version']}.zip"
    target.parent.mkdir(exist_ok=True)
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
        for name in sorted(files):
            entry = zipfile.ZipInfo(name, when.timetuple()[:6])
            entry.compress_type, entry.external_attr = zipfile.ZIP_DEFLATED, 0o644 << 16
            z.writestr(entry, files[name])
    print(f"{target.relative_to(ROOT)}  {target.stat().st_size} bytes")
    print("md5    " + hashlib.md5(target.read_bytes()).hexdigest())
    print("sha256 " + hashlib.sha256(target.read_bytes()).hexdigest())


def update_manifest(info, zip_path):
    data = pathlib.Path(zip_path).read_bytes()
    with zipfile.ZipFile(zip_path) as z:
        inside = json.loads(z.read("meta.json"))
    if inside["version"] != info["version"]:
        sys.exit(f"the zip is {inside['version']}, build.yaml says {info['version']}")
    catalog = json.loads(MANIFEST.read_text(encoding="utf-8")) if MANIFEST.exists() else [{}]
    plugin = catalog[0]
    versions = plugin.pop("versions", [])
    if any(v["version"] == info["version"] for v in versions):
        sys.exit(f"{info['version']} is already published: publish a new version instead")
    plugin.update({k: info[k] for k in ("guid", "name", "description", "overview", "owner", "category")})
    if (ROOT / "assets/catalog.png").exists():
        plugin["imageUrl"] = "https://raw.githubusercontent.com/iCosiSenpai/neverfin/main/assets/catalog.png"
    tag = "v" + info["version"].removesuffix(".0")
    plugin["versions"] = [{
        "version": info["version"],
        "changelog": changelog(info["version"]),
        "targetAbi": info["targetAbi"],
        "sourceUrl": f"{REPOSITORY}/releases/download/{tag}/neverfin_{info['version']}.zip",
        "checksum": hashlib.md5(data).hexdigest(),
        "timestamp": inside["timestamp"],
    }, *versions]
    MANIFEST.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print("manifest.json: added", info["version"])


def check(info):
    props = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    plugin = (ROOT / PROJECT / "Plugin.cs").read_text(encoding="utf-8")
    problems = [f"Directory.Build.props: {tag} is not {info['version']}" for tag in ("Version", "AssemblyVersion", "FileVersion")
                if f"<{tag}>{info['version']}</{tag}>" not in props]
    if info["guid"] not in plugin or f'"{info["name"]}"' not in plugin:
        problems.append("Plugin.cs: name or GUID differ from build.yaml")
    if not re.fullmatch(r"0\.\d+\.\d+\.0", info["version"]):
        problems.append(f"{info['version']}: only 0.x.y.0 can be released for now")
    changelog(info["version"])
    if MANIFEST.exists():
        versions = json.loads(MANIFEST.read_text(encoding="utf-8"))[0]["versions"]
        numbers = [tuple(map(int, v["version"].split("."))) for v in versions]
        if numbers != sorted(set(numbers), reverse=True):
            problems.append("manifest.json: versions repeated or out of order")
        if any(not re.fullmatch(r"[0-9a-f]{32}", v["checksum"]) for v in versions):
            problems.append("manifest.json: bad checksum")
    print("\n".join(problems) or f"versions agree: {info['version']}")
    return 1 if problems else 0


if __name__ == "__main__":
    INFO = build_yaml()
    match sys.argv[1:]:
        case []:
            sys.exit(check(INFO) or package(INFO))
        case ["check"]:
            sys.exit(check(INFO))
        case ["manifest", path]:
            sys.exit(check(INFO) or update_manifest(INFO, path))
        case _:
            sys.exit(__doc__)

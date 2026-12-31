"""Run from the project root. Publish only the exact ZIP produced by the validated job."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from urllib.request import urlopen
import xml.etree.ElementTree as ET
import zipfile

name = "SentinelWorkshop"
repo = f"MarshalTitan/{name}"
props = ET.parse(name + ".csproj").getroot()
version = props.findtext("PropertyGroup/Version")
if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", version):
    raise ValueError("Invalid four-part version")
tag = "v" + version
installer = Path("bin/Release") / name / "latest.zip"
pins = json.loads(Path("sentinelcore-packages.json").read_text())


def fetch(url):
    for attempt in range(6):
        try:
            with urlopen(url, timeout=60) as response:
                return response.read()
        except OSError:
            if attempt == 5:
                raise
            time.sleep(5)


def packages(prepare):
    folder = Path(".packages")
    folder.mkdir(exist_ok=True)
    libraries = {}
    for p in pins["packages"]:
        path = folder / p["file"]
        if prepare:
            path.write_bytes(fetch(p["url"]))
        if hashlib.sha256(path.read_bytes()).hexdigest() != p["sha256"]:
            raise ValueError("Core package digest mismatch")
        with zipfile.ZipFile(path) as z:
            entry, = [i for i in z.namelist() if i.startswith("lib/") and i.endswith("/" + p["assembly"])]
            libraries[p["assembly"]] = z.read(entry)
    if set(libraries) != {"SentinelCore.dll", "SentinelCore.UI.dll"}:
        raise ValueError("Unexpected Core libraries")
    return libraries


def verify_hub():
    src = Path("Plugin.cs").read_text(encoding="utf-8-sig")
    command = "/s" + name.removeprefix("Sentinel").lower()
    route = f'"{name}", "{props.findtext("PropertyGroup/Name")}", "{command}"'
    if (route not in src or "SentinelHost" not in src or "feature.Summary" not in src
            or props.findtext("PropertyGroup/SupportsProfiles") != "true"):
        raise ValueError("Hub host, approved command, summary and Profiles are required")
    print(f"PASS {name} Hub host and approved settings route {command}")


def validate(libraries):
    verify_hub()
    with zipfile.ZipFile(installer) as z:
        files = set(libraries) | {name + ext for ext in (".json", ".dll", ".deps.json")} | {"assets/icon.png", "assets/SentinelSolver.exe", "assets/Raphael-LICENSES.txt"}
        paths = {key.replace(chr(92), "/"): key for key in z.namelist()}
        if len(paths) != len(z.namelist()) or files != set(paths) or z.testzip() is not None:
            raise ValueError(z.namelist())
        for dll, expected in libraries.items():
            if z.read(dll) != expected:
                raise ValueError("Embedded " + dll + " differs from public package")
        if not z.read(name + ".dll").startswith(b"MZ") or z.read(paths["assets/icon.png"]) != Path("assets/icon.png").read_bytes():
            raise ValueError("Invalid plugin or icon")
        worker = z.read(paths["assets/SentinelSolver.exe"])
        if os.name == "nt" and not worker.startswith(b"MZ"):
            raise ValueError("Missing Win64 solver")
        if hashlib.sha256(worker).hexdigest().encode("utf-16le") not in z.read(name + ".dll"):
            raise ValueError("Worker digest differs from DLL")
        if b"Raphael" not in z.read(paths["assets/Raphael-LICENSES.txt"]):
            raise ValueError("Missing notices")
        info = json.loads(z.read(name + ".json"))
        if (info["AssemblyVersion"], info["DalamudApiLevel"], info["InternalName"]) != (version, 15, name):
            raise ValueError("Wrong release identity")
        if info.get("IconUrl") != f"https://raw.githubusercontent.com/{repo}/main/assets/icon.png":
            raise ValueError("Wrong public icon URL")
        if hashlib.sha256(z.read(paths["assets/icon.png"])).hexdigest() != "cd6ac7f3d496ede50b4d516a9da1e22df22e0400f0760ef45ec1b372efb190da":
            raise ValueError("Unapproved installer artwork")
        print(name, version, hashlib.sha256(installer.read_bytes()).hexdigest())
        return info


def normalize():
    # A fresh archive removes varying file order, NTFS timestamps and ZIP metadata.
    # Keep every byte of the original files including the managed digest and notices.
    temporary = installer.with_suffix(".normalized")
    with zipfile.ZipFile(installer) as old, zipfile.ZipFile(temporary, "w") as output:
        for member in sorted(old.namelist()):
            entry = zipfile.ZipInfo(member.replace(chr(92), "/"), date_time=(2000,1,1,0,0,0))
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            output.writestr(entry, old.read(member), compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    temporary.replace(installer)


def publish(info):
    if "distribute@7b2dde20cd60ee1a5ec2915f8526557eee937c91" in Path(".github/workflows/release.yml").read_text():
        raise ValueError("Pin the central action to a commit with this plugin registered before uploading")
    if os.environ["GITHUB_REPOSITORY"] != repo or os.environ["GITHUB_REF"] != "refs/heads/main":
        raise ValueError("Distribution is restricted to the owning repository")
    path = Path(os.environ["RUNNER_TEMP"]) / (name + ".zip")
    path.write_bytes(installer.read_bytes())
    # No edit or clobber path. A version collision fails closed.
    subprocess.run(["gh", "release", "create", tag, str(path), "--repo", repo,
                    "--target", os.environ["GITHUB_SHA"], "--title", info["Name"] + " " + version,
                    "--notes", "Workshop 0.3.0.1 adds opt-in Leves batch production, live Hub controls, target-level stops, item and quality verification, HQ ingredient reserves, shared ingredient planning and guarded spending. It also records explicit cancellations interrupted before submission, preserves completed work and enforces per-teleport permissions and fare limits. Open Plugins to enable Leves batches. Linked orders use built-in gathering where supported. Other sources require compatible providers or manual preparation." if version == "0.3.0.1" else Path("docs/releases/"+version+".md").read_text(encoding="utf-8") if Path("docs/releases/"+version+".md").is_file() else info["Description"]], check=True)
    url = f"https://github.com/{repo}/releases/download/{tag}/{name}.zip"
    if fetch(url) != installer.read_bytes():
        raise ValueError("Public asset changed")
    manifest = Path("repo.json")
    if manifest.exists():
        return
    info.update(TestingAssemblyVersion=version, TestingDalamudApiLevel=15, SupportsProfiles=True,
                DownloadLinkInstall=url, DownloadLinkUpdate=url, DownloadLinkTesting=url,
                LastUpdate=int(time.time()))
    manifest.write_bytes((json.dumps([info], indent=2) + "\n").encode())
    data = dict(message=f"Bootstrap validated {name} {version} [skip ci]", branch="main",
                content=base64.b64encode(manifest.read_bytes()).decode())
    subprocess.run(["gh", "api", "--method", "PUT", f"repos/{repo}/contents/repo.json", "--input", "-"],
                   input=json.dumps(data).encode(), check=True)


if __name__ == "__main__":
    mode, = sys.argv[1:]
    libs = packages(mode in ("prepare", "publish"))
    if mode == "check":
        validate(libs)
        commit = subprocess.check_output(["git", "rev-parse", "HEAD"]).strip()
        with zipfile.ZipFile(installer) as package:
            if not re.fullmatch(b"[a-f0-9]{40}", commit) or commit not in package.read(name + ".dll"):
                raise ValueError("Missing source revision")
        normalize()
        validate(libs)
        if "GITHUB_OUTPUT" in os.environ:
            with open(os.environ["GITHUB_OUTPUT"], "a") as output:
                print("version=" + version, file=output)
    elif mode == "publish":
        publish(validate(libs))
    elif mode != "prepare":
        raise ValueError(mode)

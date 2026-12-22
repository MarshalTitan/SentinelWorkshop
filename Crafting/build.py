"""Build only the pinned solver and simulator, never run a downloaded binary."""
import hashlib,json,os,pathlib,shutil,subprocess,sys,time,urllib.request,zipfile
from pathlib import Path
base = Path(__file__).resolve().parent
work = base.parent/"obj"/"solver"
out = work/"dist"
out.mkdir(parents=True,exist_ok=True)
pin = "9311b0d262259bd8db727fbec2dfd08ff453b87b"
archive = work/"source.zip"
expected = "5bc5aaa70789222b65edf297112552a0c016719a04b8be3166084b36f4a4852b"
sha = lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
if not archive.exists() or sha(archive)!=expected:
    for i in range(4):
        try:
            with urllib.request.urlopen("https://codeload.github.com/KonaeAkira/raphael-rs/zip/"+pin,timeout=70) as r:
                archive.write_bytes(r.read())
            break
        except OSError:
            if i==3: raise
            time.sleep(3)
if sha(archive)!=expected: raise ValueError("Unexpected Raphael source digest")
dest = work/"upstream"
if dest.exists(): shutil.rmtree(dest)
with zipfile.ZipFile(archive) as z:
    for k in z.namelist():
        if k.endswith("/"):continue
        parts = k.split("/")[1:]
        if parts[0] not in ("LICENSE","Cargo.toml","raphael-solver","raphael-sim"):continue
        p = dest.joinpath(*parts)
        p.parent.mkdir(parents=True,exist_ok=True)
        p.write_bytes(z.read(k))

# Correct the pinned action model once, before both solver and simulator are
# compiled. A replay-only adjustment would still search with the wrong budget.
actions = dest / "raphael-sim" / "src" / "actions.rs"
rust = actions.read_text(encoding="utf-8")
marker = "impl ActionImpl for TrainedEye {"
cost = "fn base_durability_cost(_state: &SimulationState, _settings: &Settings) -> u16 {\n        10\n    }"
before, _, tail = rust.partition(marker)
body, end, after = tail.partition("\n}\n")
if rust.count(marker) != 1 or not end or body.count(cost) != 1:
    raise ValueError("Review the pinned Trained Eye durability model before building")
notice = "// Modified by Sentinel Workshop: Trained Eye consumes CP and no durability.\n"
body = body.replace(cost, cost.replace("        10", "        0"))
actions.write_bytes((before + notice + marker + body + end + after).encode("utf-8"))

(work/"src").mkdir(exist_ok=True)
for source,target in [("Worker.toml","Cargo.toml"),("Worker.lock","Cargo.lock"),("worker.rs","src/main.rs")]:
    shutil.copyfile(base/source, work/target)
# Stable worker bytes are required because the managed plugin checks this digest.
build_env = os.environ.copy()
if os.name == "nt":
    cargo_home = Path(os.environ.get("CARGO_HOME", Path.home()/".cargo")).resolve()
    flags = ["-Clink-arg=/Brepro", "--remap-path-prefix="+str(cargo_home)+"=/cargo",
             "--remap-path-prefix="+str(work.resolve())+"=/solver"]
    build_env["CARGO_ENCODED_RUSTFLAGS"] = "\x1f".join(flags)
subprocess.run(["cargo","build","--release","--locked"],cwd=work,check=True,env=build_env)
exe = out/"SentinelSolver.exe"
shutil.copy2(work/"target"/"release"/("sentinel-solver.exe" if os.name=="nt" else "sentinel-solver"),exe)
licenses = ["Sentinel Workshop uses the Raphael 0.29.3 solver and simulator.",
    "Sentinel Workshop modifies raphael-sim/src/actions.rs so Trained Eye costs zero durability.",
    "https://github.com/KonaeAkira/raphael-rs/tree/"+pin,
    "The command adapter is part of Workshop.", (dest/"LICENSE").read_text(encoding="utf-8")]
deps=json.loads(subprocess.check_output(["cargo","metadata","--locked","--format-version","1","--filter-platform","x86_64-pc-windows-msvc"],cwd=work))
for pkg in deps["packages"]:
    if not pkg["source"]:continue
    d=Path(pkg["manifest_path"]).parent
    licenses.append(pkg["name"]+" "+pkg["version"]+"  "+pkg["license"])
    files=sorted(x for x in d.iterdir() if x.name.lower().startswith(("license","copying","notice")) and x.is_file())
    if not files and "Apache-2.0" not in pkg["license"]:raise ValueError(pkg["name"])
    for f in files:licenses.append(f.read_text(encoding="utf-8"))
(out/"Raphael-LICENSES.txt").write_text("\n\n".join(dict.fromkeys(licenses)),encoding="utf-8")
(work/"WorkerDigest.g.cs").write_text(
    'namespace SentinelWorkshop; internal static partial class SolverWorker { static partial void SetDigest(ref string digest) { digest = "'+sha(exe)+'"; } }\n',encoding="utf-8")
print("Raphael v0.29.3",sha(exe))

def solve(base,actions="0",ok=True):
    args=[str(exe),"240","500","60",str(base),"45","100","400","0","500",
        "100001,100002,100003,19297,4631,100339,4574,100379,100403,100387,100323,100283,100475",actions]
    p=subprocess.run(args,timeout=30,capture_output=True,text=True,env={**os.environ,"RAYON_NUM_THREADS":"1"})
    line=p.stdout.strip()
    if ok:
        if p.returncode!=0 or not line.startswith("SW1 500 500 "):raise RuntimeError(line)
        print("Solved",base,line)
    elif p.returncode!=2 or not line.startswith("ERR "):raise RuntimeError(line)
    return line
a=solve(40)
b=solve(180)
if a==b: raise RuntimeError("Changing the base progress did not change the rotation")
custom = solve(180,"100283,100323")
if custom.split()[-1] != "100283:0:60:150,100323:270:50:118":
    raise RuntimeError("Unexpected Trained Eye or Delicate Synthesis cost: " + custom)
solve(40,"100283,100323",False)
solve(180,"100001,100283",False)
solve(180,"100371,100001",False)
print("Verified two gear profiles, valid custom, incomplete, invalid and condition-dependent rotations")

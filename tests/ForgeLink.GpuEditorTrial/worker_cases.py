"""Exercise the packaged baker with a live editor capture and private scene copies."""
import copy
from hashlib import sha256
import json
from pathlib import Path
import shutil
from statistics import median
from subprocess import run
import sys
from time import perf_counter
from verify import check, editable, split, verify_layer

exe, trial, out = map(Path, sys.argv[1:])
out.mkdir(exist_ok=False)
base = json.loads((trial / "capture10.json").read_text("utf-8-sig"))
scene_id = (trial / "cases.txt").read_text(encoding="ascii").splitlines()[0]
if not scene_id.startswith("prt_lab_") or Path(scene_id).name != scene_id:
    raise ValueError("Expected an isolated trial map")
scene = trial / "Modules/PrtLab/SceneObj" / scene_id
check(exe.name == "ForgeLink.GpuBake.exe" and exe.is_file(), "Missing standalone worker")
check(len(base["Draws"]) == 544 and len(base["Lights"]) == 42, "Use the isolated empire tavern capture")


def bake(tag, job, mode="Quick", previous=None, cache=None, selection=0, prior_edit=False):
    dest = out / tag
    dest.mkdir()
    for name in ("scene.xscene", "navmesh.bin", "terrain.bin", "flora.bin", "atmosphere.xml"):
        if (scene / name).exists():
            shutil.copyfile(scene / name, dest / name)
    if previous:
        shutil.copyfile(out / previous / "result.bin", dest / "prt_data.bin")
        if prior_edit:
            shutil.copyfile(out / previous / "prt_edit_data.bin", dest / "prior-probes.bin")
    req = dict(job, Selection=selection, Mode=mode, CacheBase=str(out / (cache or previous)) if cache or previous else None)
    (dest / "request.json").write_text(json.dumps(req), "utf-8")
    t = perf_counter()
    with (dest / "run.log").open("wb") as log:
        proc = run([exe, "--bake", dest], stdout=log, stderr=log, timeout=100)
    duration = perf_counter() - t
    log = (dest / "run.log").read_text("utf-8-sig")
    check(proc.returncode == 0, log[-900:])
    digest, traced, total, levels, fallback, neutral = (dest / "result.txt").read_text().split("\t")
    result = (dest / "result.bin").read_bytes()
    check(sha256(result).hexdigest().upper() == digest and neutral == "0", "Integrity or material failure")
    print(f"{tag}: {duration:.3f}s, {traced}/{total}, fallback {fallback}, {digest[:12]}", flush=True)
    return split(result), int(traced), int(total), int(fallback), duration, log


reference = {}
for mode in ("Quick", "Quality"):
    tests = [bake(mode + str(i), base, mode) for i in range(3)]
    check(all(t[0] == tests[0][0] for t in tests), "Repeated cold output differs")
    print(f"Median cold {mode}: {median(t[4] for t in tests):.3f}s", flush=True)
    reference[mode] = tests[0][0]
    verify_layer(out / (mode + "0") / "cache-0.bin", reference[mode][0][1], 128 if mode == "Quick" else 512)
warm = bake("warm", base, "Quality", "Quick0")
check(warm[0] == reference["Quality"] and "Reused " in warm[5], "Warm quality mismatch")
unchanged = bake("unchanged", base, "Incremental", "warm", "Quick0")
# Wrong previous body on purpose. Quality must be recomputed if the cache is stale.
check(unchanged[3] == 1 and unchanged[1] > 0, "Stale transfer accepted")
reuse = bake("reuse", base, "Incremental", "Quality0")
check(reuse[1] == 0 and reuse[0] == reference["Quality"], "Unchanged input missed")
reopened = copy.deepcopy(base)
reopened["Draws"].reverse()
reopened["Lights"].reverse()
reloaded = bake("reopened", reopened, "Incremental", "Quality0")
check(reloaded[1] == 0 and reloaded[3] == 0 and reloaded[0] == reference["Quality"],
      "Engine re-enumeration invalidated lighting")
shifted = copy.deepcopy(reopened)
shifted["Lights"][0]["Position"][0] += .001
shift = bake("shifted", shifted, "Incremental", "Quality0")
check(shift[1] == shift[2] and shift[3] == 1, "Changed light position was ignored")
rgb = copy.deepcopy(base)
rgb["Lights"][11]["Color"] = [0.15, 0.9, 0.33]
relit = bake("partial", rgb, "Incremental", "Quality0")
full = bake("complete", rgb, "Quality")
check(0 < relit[1] < relit[2] and relit[0] == full[0] != reference["Quality"], "Local light color mismatch")

# Construct two isolated masks using real tavern meshes. The table is only
# present on the second level. Nothing in the input capture or game is edited.
two = copy.deepcopy(base)
two["Levels"] = [dict(Name=f"level_{i} ", Mask=1 | 1 << i, Groups=[6, 0]) for i in (1, 2)]
for item in two["Draws"] + two["Lights"]:
    item["Mask"] = 3
table = [d for d in two["Draws"] if d["Model"] == "bd_table_c" and abs(d["Frame"][3] - 9.933) < .01]
check(len(table) == 2, "Expected both table parts")
for part in table:
    part["Mask"] = 2
prior = bake("two", two)
for layer in (1, 2):
    tag = f"only{layer}"
    isolated = bake(tag, two, previous="two", selection=layer, prior_edit=True)
    check(isolated[0] == prior[0] and 0 < isolated[2] < prior[2], tag + " changed runtime data")
    check((out / tag / "prt_edit_data.bin").read_bytes() == (out / "two/prt_edit_data.bin").read_bytes(),
          tag + " changed the order or lighting of editable probes")
restored = bake("restore_first", two, previous="two", selection=2)
check(restored[0] == prior[0], "Runtime fallback changed the PRT4")
check(list(editable(out / "restore_first/prt_edit_data.bin")) == [v["Name"] for v in two["Levels"]],
      "PRT5 reconstruction changed layer order")
for action in ("move", "duplicate", "remove"):
    job = copy.deepcopy(two)
    if action == "remove":
        job["Draws"] = [d for d in job["Draws"] if d["Mask"] != 2]
    else:
        moved = [d for d in job["Draws"] if d["Mask"] == 2]
        if action == "duplicate":
            moved = copy.deepcopy(moved)
            job["Draws"].extend(moved)
        for part in moved:
            part["Frame"][3] -= 1.7
    inc = bake(action, job, "Incremental", "two")
    all_layers = bake(action + "_full", job)
    check(inc[3] == 1 and 0 < inc[1] < inc[2] and "Reused " in inc[5], action + " did not reuse resources")
    check(inc[0][0] == prior[0][0] and inc[0][1] != prior[0][1], action + " changed the wrong layers")
    check(inc[0] == all_layers[0], action + " left stale geometry or lighting")
    check(list(editable(out / action / "prt_edit_data.bin")) == [v["Name"] for v in two["Levels"]],
          action + " changed PRT5 layer order")
    verify_layer(out / action / "cache-1.bin", inc[0][1][1], 128)
bad = out / "corrupt"
bad.mkdir()
for name in ["world.txt", "world.bin", "cache-0.bin"]:
    shutil.copyfile(out / "Quick0" / name, bad / name)
for name in ["world.bin", "cache-0.bin"]:
    with (bad / name).open("r+b") as f:
        f.seek(220)
        v = f.read(1)[0]
        f.seek(220)
        f.write(bytes([v ^ 1]))
recovered = bake("recover", base, "Incremental", "Quick0", "corrupt")
check(recovered[0] == reference["Quick"] and recovered[3] == 1 and "Reused " not in recovered[5], "Corrupt cache used")
print("PASS deterministic cold bakes, cached geometry, edits, selective tracking, stale and corrupt cache fallback")

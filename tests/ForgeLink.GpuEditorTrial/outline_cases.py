"""Check the packaged GPU baker with a moved inset stone and unchanged AABB."""
import json
import shutil
import subprocess
import sys
from hashlib import sha256
from pathlib import Path
from time import perf_counter

import numpy as np
from verify import check, split, probe_xy, outside_ring, read_outline


def main(exe, trial, out, prior=None):
    scene_id = (trial / "cases.txt").read_text("ascii").strip()
    check(scene_id.startswith("prt_lab_fl_") and Path(scene_id).name == scene_id, "Private fixture required")
    scene = trial / "Modules/PrtLab/SceneObj" / scene_id
    job = json.loads((trial / "capture-stones.json").read_text("utf-8-sig"))
    check(len(job["SoftStones"]) == 15 and len(job["Levels"]) == 1, "Use the winter fixture")
    out.mkdir(exist_ok=False)
    original = read_outline(trial)
    shifted = original.copy()
    idx = np.argmin(np.linalg.norm(original - [305.932, 631.22], axis=1))
    check(np.linalg.norm(original[idx] - [305.932, 631.22]) < .01, "Missing notch")
    shifted[idx, 0] += 27

    def bake(tag, ring, previous=None, binary=exe, clip=True, force=False):
        folder = out / tag
        folder.mkdir()
        for item in ("scene.xscene", "terrain.bin", "navmesh.bin", "flora.bin"):
            shutil.copyfile(scene / item, folder / item)
        source = out / previous if previous else None
        shutil.copyfile(source / "result.bin" if source else trial / "prior.bin", folder / "prt_data.bin")
        request = dict(job, CacheBase=str(source) if source else None,
                       Mode="Incremental" if previous and not force else "Quick", Selection=0)
        (folder / "request.json").write_text(json.dumps(request), "utf-8")
        start = perf_counter()
        with (folder / "log.txt").open("wb") as log:
            rc = subprocess.run([binary, "--bake", folder], stdout=log, stderr=log, timeout=240).returncode
        check(rc == 0, (folder / "log.txt").read_text("utf-8-sig")[-1000:])
        digest, traced, total, count, fallback, missing = (folder / "result.txt").read_text().split("\t")
        raw = (folder / "result.bin").read_bytes()
        check(sha256(raw).hexdigest().upper() == digest and count == "1" and missing == "0", "Invalid result")
        body = split(raw)[0][1]
        centers, points = probe_xy(body)
        outside = int(outside_ring(ring, points).sum())
        outside_centers = int(outside_ring(ring, centers).sum())
        check(len(points) == int(total) and (not clip or (outside == 0 and outside_centers == 0)), "Leaked samples")
        print(f"{tag}: {traced}/{total} traced, {outside} points / {outside_centers} centers outside, "
              f"{perf_counter()-start:.1f}s", flush=True)
        return digest, body[:52], int(traced), int(fallback), outside

    base = bake("auto", original)
    job["SoftStones"].reverse()
    again = bake("reordered", original, "auto")
    check(again[0] == base[0] and again[2] == 0, "Same loop unexpectedly missed the cache")
    stone = next(p for p in job["SoftStones"] if abs(p[0]-305.932) < .01)
    stone[0] += 27
    moved = bake("changed", shifted, "auto")
    check(moved[1] == base[1] and moved[0] != base[0] and moved[2] > 0 and moved[3] == 1,
          "Moving a non-extreme stone did not invalidate cached lighting")
    full = bake("full", shifted, "auto", force=True)
    check(full[0] == moved[0], "Incremental and full bake differ after moving a stone")
    if prior:
        stone[0] -= 27
        job["SoftStones"].reverse()
        legacy = bake("rectangle", original, binary=prior, clip=False)
        check(legacy[4] > 0 and legacy[1] == base[1], "Expected exterior points with the old rectangular worker")
    print("PASS changed polygon, identical grid, incremental/full equality")


if __name__ == "__main__":
    main(*map(Path, sys.argv[1:]))

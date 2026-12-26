"""Independent checks on completed, isolated editor runs (Python, numpy, Pillow)."""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import sys
import xml.etree.ElementTree as ET
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "research" / "gpu-prt"))
from prt_codec import split, from_transfer


def check(test, message):
    if not test:
        raise ValueError(message)


def verify_layer(cache, body, paths=None):
    buf = cache.read_bytes()
    check(buf[:8] == b"FLPRTC01", "Unknown cache format")
    check(hashlib.sha256(buf[:-32]).digest() == buf[-32:], "Cache checksum")
    check(hashlib.sha256(body).digest() == buf[40:72], "Layer checksum")
    depth, n, lamps = struct.unpack_from("<iii", buf, 72)
    check(lamps % 48 == 0 and 0 < n < 524288 and depth in (128, 512), "Cache header")
    check(paths is None or paths == depth, "Wrong mode")
    pos = 84 + lamps
    check(pos + n * (496 + 4 * ((lamps // 48 + 31) // 32)) + 32 == len(buf), "Dependency mask layout")
    points = np.frombuffer(buf, "<f", n * 4, pos).reshape(n, 4)
    values = np.frombuffer(buf, "<f", n * 120, pos + 16 * n).reshape(n, 6, 5, 4)
    check(np.isfinite(points).all() and np.isfinite(values).all(), "Non-finite results")
    config = {"Grid": struct.unpack_from("<3I", body), "Step": struct.unpack_from("<3f", body, 12),
              "Low": struct.unpack_from("<3f", body, 24)}
    layer = from_transfer(config, points, values)
    # Compares positions, both bitmaps, decoded 16-bit sky, SH coefficients and
    # local lights. Uses Pillow and numpy, independent of the production codec.
    layer.verify(body)
    print(f"PASS {cache.name} · {n} probes · {depth} paths · {layer.sky.mean():.5f} sky", flush=True)
    return n


def check_activation(root, case, path):
    # Fixed winter-scene camera. Compare the solid section of the back wall,
    # away from the doorway, editor arrows and the foreground marker.
    def wall(name):
        with Image.open(root / (name + ".bmp")) as shot:
            array = np.asarray(shot.convert("RGB"), dtype=float)
        h, w, _ = array.shape
        block = array[int(.18*h):int(.35*h), int(.34*w):int(.50*w)]
        return float((block @ [.2126, .7152, .0722]).mean())

    before, after = wall("before"), wall("after")
    print(f"Wall luma {before:.2f} -> {after:.2f}", flush=True)
    check(before > 20 and after < .4*before, "No visible GI in the covered room")
    prop = ET.parse(path.with_name("scene.xscene")).find("./environment_properties/property[@name='gi_data_exists']")
    if case == "apply-legacy":
        check(prop.get("value") == "true", "Old export was not enabled")
        check(path.read_bytes() == (root / "generated.bin").read_bytes(), "Reload changed existing PRT")
        return
    restored = wall("undo")
    check(not path.exists() and prop.get("value") == "false", "Undo did not remove first bake")
    check(abs(restored - before) < .20 * before, "Undo did not restore the unbaked view")
    print(f"PASS restored luma {restored:.2f}")


def editable(path):
    data = path.read_bytes()
    tag, size, reserved, x, y, z = struct.unpack_from("<4s5I", data)
    check(tag == b"PRT5" and size == len(data)-12 and not reserved, "PRT5 header")
    layers = {}
    pos = 72
    for _ in range(struct.unpack_from("<I", data, 68)[0]):
        start = pos
        n, = struct.unpack_from("<I", data, pos)
        key = data[pos+4:pos+4+n].decode("utf8")
        pos += 4+n
        total, = struct.unpack_from("<I", data, pos)
        pos += 4
        check(total == x*y*z and key not in layers, "Grid/level mismatch")
        active = np.zeros(total, dtype=np.uint8)
        visible = np.zeros_like(active)
        positions = bytearray()
        for cell in range(total):
            on, show = data[pos:pos+2]
            check(on in (0, 1) and show in (0, 1), "Probe flags")
            active[cell], visible[cell] = on, show
            if on:
                positions.extend(data[pos+2:pos+14])
            pos += 18 + 408*on
        layers[key] = (np.packbits(active, bitorder="little").tobytes(),
                       np.packbits(visible, bitorder="little").tobytes(),
                       bytes(positions), hashlib.sha256(data[start:pos]).digest())
    check(pos == len(data), "PRT5 trailing data")
    return layers


def verify_probes(root, case, path):
    if case == "probe-multi":
        before, after = editable(root / "generated.bin"), editable(root / "single-edit.bin")
        check(len(before) == 6 and before.keys() == after.keys(), "Missing layers")
        check([k for k in before if before[k] != after[k]] == ["civilian level_2 "], "Unselected probes changed")
        print("PASS single-level write left the other five native probe layers untouched")
        return
    if case in ("probe-flow", "probe-manual"):
        after = editable(root / "edited.bin")
        if (root / "relit-edit.bin").exists():
            updated = editable(root / "relit-edit.bin")
            check(all(after[name][:3] == updated[name][:3] for name in after), "Relight altered saved probe state")
        if case == "probe-flow":
            check(editable(root / "generated.bin")[""][2] != after[""][2], "No probes moved")
        runtime = root / "relit.bin"
    else:
        after = editable(root / "generated.bin")
        runtime = path
    verify_layout(runtime, after)


def verify_layout(runtime, after):
    layers = dict(split(runtime.read_bytes()))
    check(layers.keys() == after.keys(), "Inconsistent scene levels")
    for key, (active, visible, positions, _) in after.items():
        body = layers[key]
        length, = struct.unpack_from("<I", body, 56)
        count, = struct.unpack_from("<I", body, 64+2*length)
        offset = 68 + 2*length
        check(active == body[60:60+length] and visible == body[64+length:64+2*length], "Flags changed")
        check(body[offset:offset+4*count] == positions, "Active probe positions changed")
        print(f"PASS {key or 'base'} · {count//3} saved positions and both masks match exactly")


def read_outline(root):
    job = json.loads((root / "capture-stones.json").read_text("utf-8-sig"))
    vertices = np.asarray(job["SoftStones"], np.float32)[:, :2].astype(float)
    if not job.get("SoftOrdered"):
        offsets = vertices - vertices.mean(axis=0)
        vertices = vertices[np.argsort(np.arctan2(offsets[:, 1], offsets[:, 0]))]
    return vertices


def outside_ring(vertices, points):
    # Independent winding number, including the edge. Pixel previews are
    # insufficient to catch a single escaped subcell or a flipped XY index.
    x, y = points[:, 0].astype(float), points[:, 1].astype(float)
    winding = np.zeros(len(points), dtype=np.int32)
    on = np.zeros(len(points), dtype=bool)
    for (x0, y0), (x1, y1) in zip(vertices, np.roll(vertices, -1, axis=0)):
        cross = (x1-x0)*(y-y0) - (y1-y0)*(x-x0)
        on |= ((abs(cross) < 1e-8) & ((x-x0)*(x-x1) <= 0) & ((y-y0)*(y-y1) <= 0))
        winding += ((y0 <= y) & (y < y1) & (cross > 0)).astype(int)
        winding -= ((y1 <= y) & (y < y0) & (cross < 0)).astype(int)
    return (winding == 0) & ~on


def probe_xy(body):
    nx, ny, nz = struct.unpack_from("<3I", body)
    step = np.frombuffer(body, "<f4", 2, 12)
    low = np.frombuffer(body, "<f4", 2, 24)
    size, = struct.unpack_from("<I", body, 56)
    active = np.unpackbits(np.frombuffer(body, np.uint8, size, 60), bitorder="little")
    check(len(active) >= nx*ny*nz and not active[nx*ny*nz:].any(), "Invalid mask padding")
    cells, = np.nonzero(active)
    xy = cells // nz
    centers = low + (np.column_stack((xy % nx, xy // nx)).astype("f4") + .5) * step
    length, = struct.unpack_from("<I", body, 64+2*size)
    positions = np.frombuffer(body, "<f4", length, 68+2*size).reshape(-1, 3)
    check(len(positions) == len(centers) and np.isfinite(positions).all(), "Invalid PRT positions")
    return centers, positions[:, :2]


def verify_bounds(root, case, path):
    history, = (root / "profile/Documents/Mount and Blade II Bannerlord/ForgeLink/GpuBake").iterdir()
    records = (root / "results.tsv").read_text().splitlines()
    results = [row.split("\t") for row in records]
    switched = case == "bounds-winter"
    check(len(results) == (3 if switched else 2), "Missing editor outputs")
    check(results[0][0] == results[1][0] and results[1][1] == "0", "No-op changed light")
    check(path.read_bytes() == (root / "stones.bin").read_bytes(), "Final runtime differs from stone bake")
    check(len(list(history.glob("*/rolling-undo.txt"))) == int(not switched), "Unexpected rollback slots")
    check((history / "last.txt").exists() != switched, "Unexpected undo action")
    stones = ET.parse(path.with_name("scene.xscene")).findall(".//game_entity[@prefab='border_soft']")
    check(len(stones) >= 2, "No boundary stones")
    for label, index in ([("stones", 0), ("pair", 2)] if switched else [("stones", 0)]):
        runtime = root / (label + ".bin")
        data = runtime.read_bytes()
        check(hashlib.sha256(data).hexdigest().upper() == results[index][0], "PRT checksum")
        (_, body), = split(data)
        grid = struct.unpack_from("<3I", body)
        cell_count = int(np.prod(grid))
        check(4_000_000 < cell_count <= 8_000_000, "Did not exercise large-grid path")
        after = editable(root / (label + "-edit.bin"))
        verify_layout(runtime, after)
        if label == "stones":
            ring = read_outline(root)
            centers, positions = probe_xy(body)
            check(not outside_ring(ring, positions).any(), "Out-of-bound XYZ values")
            check(not outside_ring(ring, centers).any(), "Out-of-bound active columns")
            print(f"PASS all {len(positions)} probe positions and grid centers inside {len(ring)} stones")
        check(sum(len(layer[2]) // 12 for layer in after.values()) == int(results[index][2]), "Probe count")
        print(f"PASS {label} · {grid} · {cell_count} cells")
    if switched:
        check(results[0][0] != results[2][0], "Range switch ignored")
    print("PASS boundary selection, no-op and rollback slot")


def verify_native_editor(root):
    log = (root / "editor.log").read_text("utf-8-sig")
    check(log.count("Native viewer, no ForgeLink and no PRT5") == 3, "Missing independent viewer")
    samples = []
    for name in ("baked", "empty", "repeat"):
        with Image.open(root / (name + ".bmp")) as shot:
            a = np.asarray(shot.convert("RGB"))
        h, w, _ = a.shape
        region = a[round(.03*h):round(.18*h), round(.28*w):round(.53*w)]
        samples.append(float((region @ [.2126, .7152, .0722]).mean()))
    first, empty, repeat = samples
    check(first < .5*empty and abs(first-repeat)<3, "No visible PRT effect in native editor")
    print("PASS editor light without ForgeLink or PRT5", samples)


def verify(root):
    log = (root / "editor.log").read_text("utf-8-sig")
    check("PASS all scenes" in log and "FAIL " not in log, "Editor trial incomplete")
    check((root / "exit.txt").read_text().strip() == "0", "Editor did not exit successfully")
    case = (root / "product-test.txt").read_text().strip()
    print(root.name, case, flush=True)
    scene = (root / "cases.txt").read_text(encoding="ascii").splitlines()[0]
    check(scene.startswith("prt_lab_") and Path(scene).name == scene, "Private scene")
    path = root / "Modules/PrtLab/SceneObj" / scene / "prt_data.bin"
    if case == "ai-delete":
        check("Box stage 4 helpers=1 saved=1" in log and "Box stage 6 helpers=0 saved=0" in log, "Box lifecycle")
        print("PASS original helper restored once, then stayed deleted on reopen")
        return
    if case == "winter-native":
        verify_native_editor(root)
        return
    if case == "portable":
        exported = root / "profile/Documents/prt_data.bin"
        check(path.read_bytes() == exported.read_bytes() == (root / "quick.bin").read_bytes(), "Export changed lighting")
        check("Exported runtime file" in log, "No native save dialog confirmation")
        print("PASS Save As dialog wrote an identical runtime file")
        return
    if case in ("bounds-stones", "bounds-winter"):
        verify_bounds(root, case, path)
        return
    if case in ("probe-flow", "probe-manual", "probe-multi", "probe-extract", "probe-winter"):
        verify_probes(root, case, path)
        return
    if case in ("apply-bake", "apply-legacy"):
        check_activation(root, case, path)
        if case == "apply-legacy":
            return
    if case in ("sunlight", "sun-save"):
        for label in ["sun-on", "sun-before", "sun-off"]:
            check((root / (label + ".bmp")).stat().st_size > 65536 and label in log, label)
        check((root / "sun-off.bmp").read_bytes() != (root / "sun-on.bmp").read_bytes(), "No change in images")
        print("PASS shadow control captures and in-editor file + sun checks")
        if case == "sunlight":
            return
        case = "save"
    logs = root / "profile/Documents/Mount and Blade II Bannerlord/ForgeLink/GpuBake"
    history, = list(logs.iterdir())
    cache = history / "cache"
    records = root / "results.tsv"
    results = ([line.split("\t") for line in records.read_text().splitlines()] if records.exists()
               else [p.read_text().split("\t") for p in sorted(history.glob("*/result.txt"))])
    current = (root / "generated.bin" if case == "apply-bake" else path).read_bytes()
    if case == "apply-bake":
        check(len(results) == 2 and results[1][1] == "0", "Expected full then cached bake")
        check(results[0][0] == results[1][0] == hashlib.sha256(current).hexdigest().upper(), "PRT checksum")
        check(verify_layer(cache / "cache-0.bin", split(current)[0][1], 512) == int(results[0][2]), "Probe count")
    elif case == "town":
        previous = split((root / "all.bin").read_bytes())
        final = split((root / "single.bin").read_bytes())
        check(current == (root / "single.bin").read_bytes(), "Reopen changed the file")
        check(len(previous) == len(final) == 6, "Missing layers")
        check([i for i in range(6) if previous[i] != final[i]] == [1], "Unselected level modified")
        check(previous[1][0] == final[1][0] == "civilian level_2 ", "Wrong single level")
        print("PASS five untouched layer bodies identical")
        total = sum(verify_layer(cache / f"cache-{i}.bin", body, 512 if i == 1 else 128)
                    for i, (_, body) in enumerate(final))
        check(total == int(results[0][2]), "Probe count")
    elif case == "product":
        quick, high, changed = [(root / (k + ".bin")).read_bytes() for k in ["quick", "quality", "incremental"]]
        check(current == high, "Undo or change guard failed")
        check(len({quick, high, changed}) == 3, "Mode or light change ignored")
        check("Incremental matches full" in log and "已取消" in log and "未写回" in log, "Guards not exercised")
        check(results[2][1] == "0" and results[2][0] == results[1][0], "Cache miss with no changes")
        check(0 < int(results[3][1]) < int(results[3][2]), "Unexpected incremental coverage")
        check(results[3][0] == results[4][0] == hashlib.sha256(changed).hexdigest().upper(), "Relight mismatch")
        verify_layer(cache / "cache-0.bin", dict(split(changed))[""], 512)
        print("PASS reuse, selective relighting, full equivalence, cancellation, undo and stale input")
    elif case in ("smoke", "save"):
        check(current == (root / "quick.bin").read_bytes(), "Reopen or save changed the result")
        layers = split(current)
        check(len(layers) == 1, "Expected one level")
        verify_layer(cache / "cache-0.bin", layers[0][1], 128)
    else:
        raise ValueError(f"Unsupported case {case}")
    for backup in history.glob("*/backup.txt"):
        keys = backup.read_text().splitlines()
        check(len(keys) in (2, 3), "Invalid backup manifest")
        for key, name in zip(keys, ["prt_data.bin", "prt_edit_data.bin", "scene.xscene"]):
            if key != "-":
                check(hashlib.sha256((backup.parent / name).read_bytes()).hexdigest().upper() == key, "Backup checksum")
    print("PASS backups")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("trials", nargs="+", type=Path)
    for trial in parser.parse_args().trials:
        verify(trial)

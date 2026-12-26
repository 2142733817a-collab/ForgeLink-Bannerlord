"""Compare placed-flora records in a disposable editor trial; never writes a scene.

The FLR2 layout was cross-checked against the MIT-licensed Bannerlord
Editor-Free SDK: https://github.com/theartur2000/bannerlord-editor-free-sdk
"""
import collections
import math
import os
import struct
import sys


def read(path):
    data = open(path, "rb").read()
    if len(data) < 12 or len(data) > 128 * 1024 * 1024 or data[:4] != b"FLR2":
        raise ValueError("unexpected flora header or size")
    size, count = struct.unpack_from("<II", data, 4)
    if size != len(data) - 8 or count > 1000000:
        raise ValueError("invalid flora size or count")
    records = []
    at = 12
    for _ in range(count):
        if at + 4 > len(data):
            raise ValueError("truncated flora name length")
        length = struct.unpack_from("<I", data, at)[0]
        at += 4
        if length == 0 or length > 512 or at + length + 84 > len(data):
            raise ValueError("invalid flora record")
        name = data[at:at + length].decode("utf-8", "strict")
        at += length
        raw = data[at:at + 84]
        x, y, z = struct.unpack_from("<fff", raw, 52)
        if not all(math.isfinite(v) for v in (x, y, z)):
            raise ValueError("invalid flora position")
        records.append((name, raw, x, y, z))
        at += 84
    if at != len(data):
        raise ValueError("unexpected trailing flora bytes")
    return records


def main(root):
    root = os.path.abspath(root)
    parent = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "work", "isolated-terrain-trial"))
    name = os.path.basename(root)
    if os.path.dirname(root).lower() != parent.lower() or not name.startswith("trial-") or len(name) != 38:
        raise ValueError("expected a direct isolated trial directory")
    if os.path.islink(root) or not os.path.isfile(os.path.join(root, "ai-placed-flora-probe")):
        raise ValueError("trial marker missing or root is a link")
    before = read(os.path.join(root, "flora-before.bin"))
    after = read(os.path.join(root, "Modules", "ForgeLinkTerrainTrial", "SceneObj", "forgelink_trial_scene", "flora.bin"))
    key = lambda r: (r[0], r[1])
    old = collections.Counter(map(key, before))
    new = collections.Counter(map(key, after))
    removed, added = old - new, new - old
    if removed or sum(added.values()) != 3:
        raise AssertionError("existing flora records changed or exactly three records were not added")
    actual = []
    for record in after:
        item = key(record)
        if added[item] > 0:
            actual.append(record)
            added[item] -= 1
    kind = "tree_high_a" if os.path.isfile(os.path.join(root, "ai-placed-flora-visual")) else "flora_grass_b"
    if any(r[0] != kind or abs(r[3] - 245) > 0.001 or not -100 <= r[4] <= 100 for r in actual):
        raise AssertionError("new flora kind or position differs from the trial request")
    if sorted(round(r[2], 3) for r in actual) != [130.0, 132.0, 134.0]:
        raise AssertionError("new flora X positions differ from the trial request")
    print("PASS: all %d original placed-flora records are unchanged; three new instances lie inside the trial box" % len(before))


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: verify-placed-flora-trial.py <isolated trial root>")
    main(sys.argv[1])

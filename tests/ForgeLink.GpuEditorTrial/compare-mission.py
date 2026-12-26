"""Check two standalone game runs and embed their unmodified BMP captures."""
import argparse
import base64
import hashlib
from pathlib import Path
import re
import numpy as np
from PIL import Image


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def load(root, baked):
    log = (root / "editor.log").read_text("utf-8-sig")
    require((root / "exit.txt").read_text().strip() == "0" and "FAIL" not in log, "Client failed")
    require("No ForgeLink, no PRT5" in log and "PASS all scenes" in log, "Not an isolated game mission")
    require((root / "client.txt").is_file() and (root / "private-mission.txt").is_file(), "Wrong client")
    scene = (root / "cases.txt").read_text().strip()
    require(re.fullmatch(r"prt_lab_v3_[a-z0-9]+", scene), "Not a fixture")
    folder = root / "Modules/PrtLab/SceneObj" / scene
    text = (folder / "scene.xscene").read_text(encoding="utf-8-sig").replace(scene, "scene")
    flag = 'name="gi_data_exists" value="' + ("true" if baked else "false") + '"'
    require(text.count(flag) == 1 and (folder / "prt_data.bin").exists() == baked, "Unexpected lighting state")
    poses = [line.split(" ", 1)[1] for line in log.splitlines() if "view_" in line and ".bmp position " in line]
    require(len(poses) == 18 and all("loading_finished" in line for line in poses), "Missing stable views")
    return folder, text.replace(flag, "gi"), poses


def wall_luma(path):
    with Image.open(path) as img:
        array = np.asarray(img.convert("RGB"))
    h, w, _ = array.shape
    patch = array[int(.035*h):int(.30*h), int(.30*w):int(.51*w)]
    return float((patch @ [.2126, .7152, .0722]).mean())


def compare(args):
    a, xml, poses = load(args.baked, True)
    b, other, other_poses = load(args.control, False)
    require(xml == other and poses == other_poses, "Scene or cameras differ")
    for file in ("atmosphere.xml", "terrain.bin", "flora.bin", "navmesh.bin"):
        require((a / file).read_bytes() == (b / file).read_bytes(), file)
    result = (a / "prt_data.bin").read_bytes()
    require(result == args.lighting.read_bytes() and result[4:8] == b"PRT4", "Different export")
    files = [(root / f"view_{pose}_1.bmp") for pose in (1, 5, 8) for root in (args.control, args.baked)]
    off, on = map(wall_luma, files[:2])
    day_off, day_on = map(wall_luma, files[2:4])
    dark_enough = off > 30 and on < 0.65 * off
    digest = hashlib.sha256(result).hexdigest()
    print(f"Matched PRT4 {digest}, 18 captures per run. Wall {off:.1f} -> {on:.1f}, day {day_off:.1f} -> {day_on:.1f}")
    template = Path(__file__).with_name("mission-compare.html").read_text("utf8")
    details = ""
    if args.probes is not None:
        require(0 < args.probes < 524288, "Invalid probe count")
        details = f"高质量烘焙启用 {args.probes:,} 个探针。"
    template = template.replace("__DETAILS__", details)
    template = template.replace("__DAY_OFF__", f"{day_off:.1f}").replace("__DAY_ON__", f"{day_on:.1f}")
    template = template.replace("__TARGET__", "" if dark_enough else "这块墙面的亮度降幅未达到旧测试的 35% 目标。")
    preview_hash = ""
    if args.preview:
        for root, marker in zip(args.preview, ("Control without ForgeLink or temporary PRT, source ", "Verified live mission PRT ")):
            log = (root / "editor.log").read_text("utf-8-sig")
            require("PASS all scenes" in log and "FAIL " not in log and
                    "Loaded mission temp_mission_scene" in log, "Incomplete editor mission")
            hashes = re.findall(re.escape(marker) + r"([0-9A-F]{64})", log)
            require(len(hashes) == 1 and (not preview_hash or preview_hash == hashes[0]), "Preview PRT mismatch")
            preview_hash = hashes[0]
            files.append(root / "mission-0.bmp")
    template = template.replace("__PREVIEW__", '<button aria-pressed="false">编辑器 · 开始任务</button>' if preview_hash else "")
    template = template.replace("__PREVIEW_HASH__", preview_hash)
    template = template.replace("__OFF__", f"{off:.1f}").replace("__ON__", f"{on:.1f}").replace("__SHA__", digest)
    with args.report.open("w", encoding="utf8") as output:
        head, tail = template.split("<!-- CAPTURES -->")
        output.write(head)
        for i, file in enumerate(files):
            data = base64.b64encode(file.read_bytes()).decode("ascii")
            output.write(f'<img alt="游戏内对照截图 {i+1}" src="data:image/bmp;base64,{data}">')
        output.write(tail)
    # Keep the evidence for inspection even on a failed visual target.
    require(dark_enough, "Indoor reference missed 35% darkening target. See report for actual lighting.")
    print("PASS indoor lighting reference")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--probes", type=int)
    parser.add_argument("--preview", type=Path, nargs=2, metavar=("CONTROL", "WITH_PRT"))
    for name in ("control", "baked", "lighting", "report"):
        parser.add_argument(name, type=Path)
    compare(parser.parse_args())

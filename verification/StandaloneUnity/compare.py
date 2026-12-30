"""Separate visible changes from evidence of successful loading or XR routing."""
import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image, ImageChops, ImageStat

CAMERA = ("width", "height", "slice", "viewMatrix", "projection", "viewport")


def rgb(path):
    with Image.open(path) as source:
        return source.convert("RGB")


def changed(first, second):
    delta = ImageChops.difference(first, second)
    r, g, b = delta.split()
    peak = ImageChops.lighter(r, ImageChops.lighter(g, b))
    return delta, peak.point(lambda v: 255 if v > 4 else 0)


def pixels(mask):
    return mask.histogram()[255]


def thresholds(image):
    r, g, b = image.split()
    high = [x.point(lambda v: 255 if v > 200 else 0) for x in (r, g, b)]
    low = [x.point(lambda v: 255 if v < 64 else 0) for x in (r, g, b)]

    def count(a, b, c):
        return pixels(ImageChops.darker(a, ImageChops.darker(b, c)))

    return dict(magenta=count(high[0], low[1], high[2]),
                red=count(high[0], low[1], low[2]), cyan=count(low[0], high[1], high[2]))


def measure(directory, report, calibration):
    views = ["left", "right"] if report["stereo"] else ["mono"]
    expected = {(name, view) for view in views for name in ("empty", "subject")}
    frames = {(f["frame"], f["view"]): f for f in report["captures"]}
    if set(frames) != expected or len(frames) != len(report["captures"]):
        raise ValueError("Missing or duplicate capture")
    instance = report["instance"]
    draw = report["rendered"]
    flags = []
    result = dict(renderers=len(draw["renderers"]), canvasRenderers=len(draw["canvasRenderers"]),
                  surfaces=len(draw["materials"]),
                  missingScripts=instance["missingScripts"], missingMaterials=draw["missingMaterials"],
                  unsupported=draw["shaderErrors"], errors=report["errors"], warnings=report["warnings"],
                  particles=sum(r["live"] for r in draw["renderers"]),
                  fonts=[t["font"] for t in draw["labels"]], views={})
    for key in ("missingScripts", "missingMaterials", "unsupported", "errors"):
        if result[key]:
            flags.append(key)
    if any(slot["active"] and not slot["graphic"] and not slot["materials"] for slot in draw["canvasRenderers"]):
        flags.append("canvas renderer without graphic or materials")
    if any(text["active"] and not text["linked"] for text in draw["labels"]):
        flags.append("unlinked font atlas")
    if any(text["active"] and not text["fontMaterial"] for text in draw["labels"]):
        flags.append("missing font material")
    if any(text["active"] and text["text"].strip() and not text["vertices"] for text in draw["labels"]):
        flags.append("text has no mesh vertices")
    if [t["font"] for t in instance["labels"]] != result["fonts"]:
        flags.append("font changed on activation")
    for view in views:
        frame = frames["subject", view]
        other = frames["empty", view]
        if any(frame[k] != other[k] for k in CAMERA):
            raise ValueError(f"{view} control camera changed")
        first = rgb(directory / frame["file"])
        second = rgb(directory / other["file"])
        if first.size != second.size or first.size != (frame["width"], frame["height"]):
            raise ValueError(f"{view} readback dimensions changed")
        _, mask = changed(first, second)
        count = pixels(mask)
        colors = thresholds(first)
        if count == 0:
            flags.append(f"{view} no visible contribution")
        if colors["magenta"]:
            flags.append(f"{view} magenta pixels")
        if calibration and (min(colors["red"], colors["cyan"]) < 100 or count < 500):
            raise ValueError(f"{view} missing calibration geometry")
        result["views"][view] = dict(changed=count, total=first.width * first.height,
                                     bounds=mask.getbbox(), magenta=colors["magenta"],
                                     rgbSha256=hashlib.sha256(first.tobytes()).hexdigest())
    if len(views) == 2 and result["views"]["left"]["rgbSha256"] == result["views"]["right"]["rgbSha256"]:
        flags.append("identical eye pixels")
    result.update(status="review" if flags else "captured", flags=flags)
    return result


def material_changes(before, after):
    # Match by renderer and slot rather than possibly duplicated material names.
    # Retain one example per shared pair and count the affected slots.
    changes = {}
    for a, b in zip(before["renderers"], after["renderers"]):
        for slot, (i, j) in enumerate(zip(a["materials"], b["materials"])):
            if min(i, j) < 0:
                continue
            left, right = before["materials"][i], after["materials"][j]
            if (i, j) in changes:
                changes[i, j]["slots"] += 1
                continue
            delta = {k: [left[k], right[k]] for k in ("name", "shader", "queue", "shaderQueue", "renderType")
                     if left[k] != right[k]}
            if len(left["passes"]) != len(right["passes"]):
                delta["passCount"] = [len(left["passes"]), len(right["passes"])]
            if sorted(left["keywords"]) != sorted(right["keywords"]):
                delta["keywords"] = [left["keywords"], right["keywords"]]
            if delta:
                changes[i, j] = dict(path=a["path"], slot=slot, slots=1, changes=delta)
    return list(changes.values())


def compare(output, runs):
    pairs = {}
    for mode in ("mono", "spi"):
        for a, b in (("reference", "upgrade"), ("reference", "converted"),
                     ("upgrade", "converted"), ("unpatched", "converted")):
            x, y = mode + "-" + a, mode + "-" + b
            if not all(runs.get(name, {}).get("views") for name in (x, y)):
                continue
            key = x + "-to-" + b
            pair = pairs[key] = {}
            before, after = [json.loads((output / name / "report.json").read_text()) for name in (x, y)]
            left, right = before["rendered"], after["rendered"]
            pair["addressesMatch"] = before["addresses"] == after["addresses"]
            pair["rendererLayoutMatches"] = [
                (r["path"], r["type"], len(r["materials"])) for r in left["renderers"]] == [
                (r["path"], r["type"], len(r["materials"])) for r in right["renderers"]]
            pair["canvasLayoutMatches"] = [(s["path"], s["mode"]) for s in left["canvasRenderers"]] == [
                (s["path"], s["mode"]) for s in right["canvasRenderers"]]
            if pair["rendererLayoutMatches"]:
                pair["materialChanges"] = material_changes(left, right)
            for eye in runs[x]["views"]:
                if abs(before["sampleTime"] - after["sampleTime"]) > .00001:
                    pair[eye] = {"unmatched": "sample time"}
                    continue
                one, two = [next(f for f in report["captures"] if f["frame"] == "subject" and f["view"] == eye)
                            for report in (before, after)]
                if any(one[k] != two[k] for k in CAMERA):
                    pair[eye] = {"unmatched": "camera or viewport"}
                    continue
                first, second = rgb(output / x / one["file"]), rgb(output / y / two["file"])
                delta, mask = changed(first, second)
                # BiRP may black out the eye corners with its XR occlusion mesh.
                # Retain the raw comparison even when only the empty rigs differ.
                first_empty = rgb(output / x / f"empty-{eye}.png")
                second_empty = rgb(output / y / f"empty-{eye}.png")
                _, first_mask = changed(first, first_empty)
                _, second_mask = changed(second, second_empty)
                affected = ImageChops.lighter(first_mask, second_mask)
                subject_delta = ImageChops.darker(affected, mask)
                filename = f"{key}-{eye}.png"
                delta.save(output / filename)
                pair[eye] = dict(changed=pixels(mask), subjectChanged=pixels(subject_delta),
                                 affected=pixels(affected), subjectBounds=subject_delta.getbbox(),
                                 bounds=mask.getbbox(), meanAbsoluteRGB=ImageStat.Stat(delta).mean,
                                 delta=filename)
    return pairs


def control(before, after, variable, output):
    """Isolate a single rig change on the same player and bundle."""
    def pair(filename):
        return [json.loads((folder / filename).read_bytes()) for folder in (before, after)]

    for file in ("identity.json", "../dxvk.json"):
        one, two = pair(file)
        if one != two:
            raise ValueError(f"Different player, bundle or driver input in {file}")
    a, b = pair("request.json")
    keys = {k for k in a.keys() | b.keys() if a.get(k) != b.get(k)}
    if keys != {variable}:
        raise ValueError(f"Expected only {variable} to change. Changed fields {sorted(keys)}")
    first, second = pair("report.json")
    if first["status"] != "captured" or second["status"] != "captured":
        raise ValueError("Two completed captures are required")
    if any(first[k] != second[k] for k in ("sampleTime", "adapter", "device", "colorSpace")):
        raise ValueError("Different sample times or graphics environments")
    frames = [{(f["frame"], f["view"]): f for f in r["captures"] + r["opaque"]} for r in (first, second)]
    result = dict(variable=variable, before=a[variable], after=b[variable], views={},
                  captures=[str(path.resolve()) for path in (before, after)])
    for view in (["left", "right"] if a["stereo"] else ["mono"]):
        camera = frames[0]["subject", view]
        masks = {}
        for phase in ("empty", "subject", "opaque"):
            if phase == "opaque" and not (a["sceneColor"] and b["sceneColor"]):
                continue
            images = []
            for folder, lookup in zip((before, after), frames):
                f = lookup[phase, view]
                if any(camera[k] != f[k] for k in CAMERA):
                    raise ValueError(f"Camera or viewport changed in {phase} {view}")
                image = rgb(folder / f["file"])
                if image.size != (camera["width"], camera["height"]):
                    raise ValueError(f"Wrong image dimensions in {phase} {view}")
                images.append(image)
            _, masks[phase] = changed(*images)
        if pixels(masks["empty"]):
            raise ValueError(f"Empty control differs in {view}")
        metrics = result["views"][view] = dict(changed=pixels(masks["subject"]))
        if "opaque" in masks:
            outside = ImageChops.subtract(masks["subject"], masks["opaque"])
            metrics.update(opaqueChanged=pixels(masks["opaque"]), outsideOpaqueChange=pixels(outside),
                           outsideBounds=outside.getbbox())
    output.mkdir(parents=True, exist_ok=False)
    (output / "control.json").write_text(json.dumps(result, indent=2) + "\n")
    return result


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=control.__doc__)
    cli.add_argument("before", type=Path, help="First capture directory, including the mode and lane")
    cli.add_argument("after", type=Path, help="Second capture directory")
    cli.add_argument("--vary", required=True, help="The only rig field allowed to change")
    cli.add_argument("--output", required=True, type=Path)
    args = cli.parse_args()
    print(json.dumps(control(args.before, args.after, args.vary, args.output), indent=2))

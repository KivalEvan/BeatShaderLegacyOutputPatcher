"""Request a game-only bundle preview and collect its screenshot and diagnostics.

The AssetBundlePreview mod must be installed. --launch starts Steam app 620980
with fpfc; this deliberately validates non-VR rendering, not SPI rendering.
"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
import uuid

from PIL import Image

from preview_colors import preview_coloring


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_GAME = Path(os.environ.get("BEAT_SABER_DIR", "/path/to/Beat Saber"))


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def publish_request(state, request):
    temporary = state / (request["id"] + ".request.tmp")
    temporary.write_text(json.dumps(request), encoding="utf-8")
    os.replace(temporary, state / "request.json")


def request_preview(
    bundle,
    game,
    output,
    *,
    launch,
    child,
    distance,
    scale,
    timeout,
    fpfc_in_steam=False,
    center_bounds=False,
    color=None,
    raw_material_colors=False,
):
    bundle = bundle.resolve(strict=True)
    game = game.resolve(strict=True)
    if not (game / "Beat Saber.exe").is_file():
        raise ValueError("The game directory does not contain Beat Saber.exe")
    if not (game / "Plugins/AssetBundlePreview.dll").is_file():
        raise ValueError(
            "Install Plugins/AssetBundlePreview.dll before requesting a preview"
        )
    if (game / "UserData/AssetBundlePreview/gallery.json").is_file():
        raise ValueError(
            "The persistent gallery is enabled. Remove UserData/AssetBundlePreview/gallery.json "
            "and restart Beat Saber before requesting a single-asset preview."
        )
    if (
        not bundle.is_file()
        or not child
        or not 0.25 <= distance <= 10
        or not 0.05 <= scale <= 10
    ):
        raise ValueError(
            "A bundle file, child name, distance 0.25–10, and scale 0.05–10 are required"
        )
    request_id = "preview_" + uuid.uuid4().hex
    state = game / "UserData/AssetBundlePreview"
    bundles = state / "bundles"
    bundles.mkdir(parents=True, exist_ok=True)
    staged_bundle = bundles / (request_id + ".bloq")
    shutil.copyfile(bundle, staged_bundle)
    expected_hash = sha256(bundle)
    if sha256(staged_bundle) != expected_hash:
        raise ValueError("The staged bundle differs from the requested bundle")
    request = {
        "id": request_id,
        "bundlePath": f"UserData/AssetBundlePreview/bundles/{request_id}.bloq",
        "assetAddress": "assets/_customnote.prefab",
        "childName": child,
        "distance": distance,
        "scale": scale,
        "centerBounds": center_bounds,
    }
    coloring = (
        {"request": {}, "source": {"mode": "raw-material-colors"}}
        if raw_material_colors
        else preview_coloring(staged_bundle, child, color)
    )
    request.update(coloring["request"])
    publish_request(state, request)
    attempts = [request_id]
    if launch:
        if sys.platform != "linux":
            raise ValueError(
                "--launch currently uses Steam on Linux; launch Beat Saber with fpfc manually"
            )
        # Keep the user's Steam compatibility configuration. Do not create a Wine prefix
        # or silently switch between Wine and Proton for the actual-game check.
        subprocess.run(
            ["steam", "-applaunch", "620980"]
            + ([] if fpfc_in_steam else ["fpfc"])
            + [
                "-force-d3d11",
                "-windowed",
                "-screen-width",
                "1280",
                "-screen-height",
                "720",
            ],
            check=True,
            timeout=30,
        )
    deadline = time.monotonic() + timeout
    result_path = state / "results" / (request_id + ".json")
    while time.monotonic() < deadline:
        if result_path.is_file():
            try:
                result = json.loads(result_path.read_text(encoding="utf-8-sig"))
            except json.JSONDecodeError:
                time.sleep(0.2)
                continue
            if result.get("id") != request_id:
                raise ValueError("The result does not match this preview request")
            if result.get("status") == "error":
                if result.get("retryable") is True and time.monotonic() + 1 < deadline:
                    # A scene transition explicitly cancelled this attempt. The mod
                    # destroys its preview and unloads the CAB before the next request.
                    time.sleep(1)
                    request_id = "preview_" + uuid.uuid4().hex
                    request["id"] = request_id
                    attempts.append(request_id)
                    publish_request(state, request)
                    result_path = state / "results" / (request_id + ".json")
                    continue
                raise ValueError(
                    "The game preview failed: "
                    + str(result.get("error", "No diagnostic supplied"))
                )
            if result.get("status") != "captured":
                time.sleep(0.2)
                continue
            image_path = result_path.with_suffix(".png")
            if not image_path.is_file():
                raise ValueError("The game reported a capture, but its PNG is missing")
            with Image.open(image_path) as image:
                dimensions = image.size
                image.verify()
            if result.get("sourceSha256", "").lower() != expected_hash:
                raise ValueError("The game loaded a different bundle than the request")
            output.mkdir(parents=True, exist_ok=True)
            captured = output / image_path.name
            shutil.copyfile(image_path, captured)
            result["hostBundlePath"] = str(bundle)
            result["hostCapturePath"] = str(captured.resolve())
            result["captureDimensions"] = dimensions
            result["requestAttempts"] = attempts
            result["noteColorSetup"] = coloring["source"]
            if (
                result.get("xrEnabled") is False
                and result.get("cameraStereoEnabled") is False
            ):
                result["validationBoundary"] = (
                    "non-VR game view; SPI rendering not validated"
                )
            else:
                result["validationBoundary"] = (
                    "game-view capture; individual stereo eye layers not validated"
                )
            (output / result_path.name).write_text(
                json.dumps(result, indent=2), encoding="utf-8"
            )
            return result
        time.sleep(0.2)
    raise TimeoutError(
        f"No preview result within {timeout:g}s for {request_id}. "
        f"Check the game log and {state / 'request.json'}; the request may still complete."
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("--game-dir", type=Path, default=DEFAULT_GAME)
    parser.add_argument("--output-dir", type=Path, default=ROOT / "work/previews")
    parser.add_argument("--launch", action="store_true")
    parser.add_argument(
        "--fpfc-in-steam",
        action="store_true",
        help="Steam already has fpfc in launch options; do not pass it twice",
    )
    parser.add_argument("--child", default="NoteLeft")
    parser.add_argument("--distance", type=float, default=2.0)
    parser.add_argument("--scale", type=float, default=0.5)
    parser.add_argument(
        "--center-bounds",
        action="store_true",
        help="Center active renderer bounds without changing source child transforms",
    )
    parser.add_argument("--timeout", type=float, default=120)
    colors = parser.add_mutually_exclusive_group()
    colors.add_argument(
        "--color",
        nargs=4,
        type=float,
        metavar=("R", "G", "B", "A"),
        help="Override the red/blue preview preset; preserve fixed-color parts",
    )
    colors.add_argument(
        "--raw-material-colors",
        action="store_true",
        help="Do not apply the note-color setup to the preview",
    )
    args = parser.parse_args()
    try:
        if not 1 <= args.timeout <= 600:
            raise ValueError("Timeout must be between 1 and 600 seconds")
        result = request_preview(
            args.bundle,
            args.game_dir,
            args.output_dir,
            launch=args.launch,
            child=args.child,
            distance=args.distance,
            scale=args.scale,
            timeout=args.timeout,
            fpfc_in_steam=args.fpfc_in_steam,
            center_bounds=args.center_bounds,
            color=args.color,
            raw_material_colors=args.raw_material_colors,
        )
    except (OSError, ValueError, TimeoutError, subprocess.SubprocessError) as error:
        parser.exit(2, f"Preview failed: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

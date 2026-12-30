"""Run a controlled Windows D3D11 experiment on Linux in a private Wine prefix."""
import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from build import DEFAULT_WORK, digest, player_files

DXVK = Path.home() / ".local/share/Steam/steamapps/common/Proton - Experimental/files/lib/wine/dxvk/x86_64-windows"
LANES = ("reference", "upgrade", "converted", "unpatched")
RIG = dict(position=[0, 0, -2], euler=[0, 0, 0], fit=True, backdrop=False, forceActive=False,
           verticalFov=54, nearClip=.005, farClip=5000, ambient=.25, directional=1, keyEuler=[32, -30, 0], shadows=False,
           seed=113, particleTime=-1, frames=8, sceneColor=[], afterOpaqueCopyLayers=0, directionalBank=None)


def save(path, data):
    path.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n", encoding="utf-8")


def windows(path):
    return "Z:" + str(path.resolve()).replace("/", "\\")


def vector(values):
    if not isinstance(values, list) or len(values) != 3 or not all(
            type(f) in (float, int) and math.isfinite(f) and abs(f) <= 1e6 for f in values):
        raise ValueError(f"Expected three finite coordinates: {values}")
    return dict(zip("xyz", values))


def rig_request(rig, names):
    custom = json.loads(rig.read_text()) if rig else {}
    if not isinstance(custom, dict):
        raise ValueError("A rig must be a JSON object")
    if names and "objects" in custom:
        raise ValueError("Use --asset or rig objects, not both")
    objects = custom.pop("objects", [dict(address=name) for name in names])
    if not isinstance(objects, list) or not all(isinstance(item, dict) for item in objects):
        raise ValueError("Expected an array of object placements")
    unknown = set(custom) - set(RIG)
    if unknown:
        raise ValueError(f"Unknown rig options: {sorted(unknown)}")
    values = {**RIG, **custom}
    aliases = values["sceneColor"]
    if (not isinstance(aliases, list) or len(aliases) > 8 or
            any(not isinstance(s, str) or not re.fullmatch(r"[A-Za-z_][A-Za-z_0-9]*", s) for s in aliases)
            or len(set(aliases)) != len(aliases)):
        raise ValueError("sceneColor expects up to eight unique shader property names")
    layers = values["afterOpaqueCopyLayers"]
    if type(layers) is not int or not -2**31 <= layers < 2**31:
        raise ValueError("afterOpaqueCopyLayers expects a signed 32-bit layer mask")
    if layers and not aliases:
        raise ValueError("afterOpaqueCopyLayers requires sceneColor aliases")
    bank = values["directionalBank"]
    if bank is not None:
        if not isinstance(bank, dict) or set(bank) != {"byteSize", "euler", "intensity"}:
            raise ValueError("directionalBank expects byteSize, euler and intensity")
        if type(bank["byteSize"]) is not int or bank["byteSize"] not in (768, 1280):
            raise ValueError("directionalBank byteSize must be 768 or 1280")
        if type(bank["intensity"]) not in (int, float) or not 0 <= bank["intensity"] <= 100:
            raise ValueError("directionalBank intensity must be between 0 and 100")
        values["directionalBank"] = dict(bank, euler=vector(bank["euler"]))
    for key in ("position", "euler", "keyEuler"):
        values[key] = vector(values[key])
    for key in ("fit", "backdrop", "forceActive", "shadows"):
        if type(values[key]) is not bool:
            raise ValueError(f"Expected boolean {key}")
    for key, low, high in (("frames", 1, 300), ("seed", 1, 2**31 - 1), ("verticalFov", 1, 170),
                           ("nearClip", .0001, 1e5), ("farClip", .001, 1e7),
                           ("ambient", 0, 100), ("directional", 0, 100), ("particleTime", -1, 120)):
        if (type(values[key]) not in (int, float) or not low <= values[key] <= high or
                key in ("frames", "seed") and type(values[key]) is not int):
            raise ValueError(f"Invalid {key}")
    if values["farClip"] <= values["nearClip"]:
        raise ValueError("farClip must exceed nearClip")
    values["objects"] = []
    for item in objects:
        if set(item) - {"address", "branch", "position", "scale", "euler"} or not isinstance(item.get("address"), str) or not item["address"]:
            raise ValueError("Each placement requires an exact address and optional position, euler and scale")
        branch = item.get("branch", "")
        if not isinstance(branch, str) or branch and not all(re.fullmatch(r"[0-9]+-.+", x) for x in branch.split("/")):
            raise ValueError("Each branch segment must be childIndex-name")
        values["objects"].append(dict(address=item["address"], branch=branch,
                                      overrideTransform=bool({"position", "euler", "scale"} & item.keys()),
                                      position=vector(item.get("position", [0, 0, 0])),
                                      euler=vector(item.get("euler", [0, 0, 0])),
                                      scale=vector(item.get("scale", [1, 1, 1]))))
    return values


@contextmanager
def isolated_wine(dxvk, output):
    for name in ("wine", "wineboot", "wineserver"):
        if not shutil.which(name):
            raise FileNotFoundError(name)
    libraries = [dxvk / name for name in ("d3d11.dll", "dxgi.dll")]
    save(output / "dxvk.json", {p.name: digest(p) for p in libraries})
    with tempfile.TemporaryDirectory(prefix="bslop-wine-") as temp:
        prefix = Path(temp) / "prefix"
        env = dict(os.environ, WINEPREFIX=str(prefix), WINEARCH="win64", WINEDEBUG="-all",
                   DXVK_FRAME_RATE="60", DXVK_LOG_LEVEL="info", DXVK_SHADER_CACHE="0",
                   WINEDLLOVERRIDES="winemenubuilder.exe=d;mscoree,mshtml=d")
        for name in ("XR_RUNTIME_JSON", "XR_API_LAYER_PATH", "XR_ENABLE_API_LAYERS", "DXVK_CONFIG_FILE",
                     "DXVK_CONFIG", "DXVK_HUD", "VK_INSTANCE_LAYERS"):
            env.pop(name, None)
        with (output / "boot.log").open("wb") as log:
            try:
                subprocess.run(["wineboot", "-i"], env=env, cwd=temp, stdout=log, stderr=log, check=True, timeout=90)
                for lib in libraries:
                    shutil.copyfile(lib, prefix / "drive_c/windows/system32" / lib.name)
                env["WINEDLLOVERRIDES"] += ";d3d11,dxgi,openxr_loader=n"
                yield env
            finally:
                if prefix.is_dir():
                    subprocess.run(["wineserver", "-k"], env=env, stdout=log, stderr=log, timeout=20)
                    subprocess.run(["wineserver", "-w"], env=env, stdout=log, stderr=log, timeout=20)


def verify_player(root, version, pipeline, stereo):
    folder = root / "players" / version / pipeline
    meta = json.loads((folder / "player.json").read_text())
    if meta["unity"] != version or meta["pipeline"] != pipeline:
        raise ValueError(f"Player identity mismatch at {folder}")
    actual = player_files(folder)
    if actual != meta["files"]:
        changed = sorted(k for k in set(actual) | set(meta["files"]) if actual.get(k) != meta["files"].get(k))
        raise ValueError(f"Player files changed in {folder}: {changed[:3]}")
    if stereo:
        plugins = folder / "BundleProbe_Data/Plugins/x86_64"
        for name in ("openxr_loader.dll", "mock_runtime.dll"):
            if str((plugins / name).relative_to(folder)) not in meta["files"]:
                raise ValueError("Rebuild the player to verify the package's mock loader")
        for name in ("openxr_loader.dll", "mock_runtime.dll", "UnityOpenXR.dll"):
            if not (plugins / name).is_file():
                raise FileNotFoundError(plugins / name)
    return folder, meta


def run_one(directory, player, env, request, timeout):
    control = directory / "request.json"
    save(control, request)
    launch = ["wine", windows(player / "BundleProbe.exe"), "-force-d3d11", "-popupwindow",
              "-screen-fullscreen", "0", "-screen-width", "640", "-screen-height", "640",
              "-noaudio", "-silent-crashes", "-logFile", windows(directory / "player.log"),
              "-probe", windows(control)]
    with (directory / "wine.log").open("wb") as log:
        proc = subprocess.run(launch, env=dict(env, DXVK_LOG_PATH=windows(directory)), cwd=directory,
                              stdout=log, stderr=log, timeout=timeout)
    path = directory / "report.json"
    report = json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}
    saved = "listed" if request["list"] else "captured"
    if proc.returncode or report.get("status") != saved:
        raise RuntimeError(f"Player exit {proc.returncode}, status {report.get('status')}, "
                           f"{report.get('error', 'see player.log')}")
    if report["loaded"] != bool(request["path"]) or report["stereo"] != request["stereo"]:
        raise RuntimeError("Player did not execute the requested mode")
    if request["stereo"]:
        log = (directory / "player.log").read_text(errors="replace")
        if "Runtime Name: Unity Mock Runtime" not in log:
            raise RuntimeError("No Unity Mock Runtime confirmation")
    if request["sceneColor"] and not request["list"]:
        views = {"left", "right"} if request["stereo"] else {"mono"}
        if {f["view"] for f in report["opaque"] if (directory / f["file"]).is_file()} != views:
            raise RuntimeError("Missing opaque input capture")
    layers = request["afterOpaqueCopyLayers"]
    if layers and report.get("afterOpaqueCopyLayers") != layers:
        raise RuntimeError("Player did not confirm the requested opaque reader layers. Rebuild the player")
    bank = request["directionalBank"]
    if bank is not None:
        actual = report.get("directionalBank")
        if (actual is None or actual["byteSize"] != bank["byteSize"] or
                not math.isclose(actual["intensity"], bank["intensity"], rel_tol=1e-6) or
                any(not math.isclose(actual["euler"][axis], bank["euler"][axis], rel_tol=1e-6) for axis in "xyz")):
            raise RuntimeError("Player did not confirm the requested directional bank. Rebuild the player")
    return report


def reference_version(original):
    if not original or not original.is_file():
        raise ValueError("Automatic reference selection needs the original file")
    import UnityPy
    env = UnityPy.load(str(original))
    versions = {obj.assets_file.unity_version for obj in env.objects}
    if len(versions) != 1:
        raise ValueError(f"Expected one serialized Unity version in original, got {sorted(versions)}")
    return versions.pop()


def main(args):
    from compare import measure, compare
    rig = rig_request(args.rig, args.asset)
    calibration = not (args.original or args.converted)
    if (calibration and (args.list or rig["objects"])) or (not calibration and not args.list and not rig["objects"]):
        raise ValueError("A bundle requires --asset, --list or rig objects. Calibration takes no bundle")
    if not 0 <= args.source_crc <= 0xffffffff or (not args.original and args.source_crc):
        raise ValueError("--source-crc is for the original file only")
    if args.list and rig["objects"]:
        raise ValueError("Listing does not instantiate objects")
    if args.reference == "auto":
        args.reference = reference_version(args.original)
        print("Serialized reference", args.reference, flush=True)
    if args.lane:
        lanes = list(dict.fromkeys(args.lane))
    else:
        lanes = (["reference"] if args.reference else []) + (["upgrade"] if calibration or args.original else [])
        if calibration or args.converted:
            lanes.append("converted")
    if (rig["afterOpaqueCopyLayers"] or rig["directionalBank"]) and (
            args.list or not {"converted", "unpatched"}.intersection(lanes)):
        raise ValueError("The optional URP inputs require a drawing run with a URP lane")
    versions = [args.target] + ([args.reference] if args.reference else [])
    if not all(re.fullmatch(r"\d+\.\d+\.\d+f\d+", version) for version in versions):
        raise ValueError("Expected a Unity release version")
    if not args.target.startswith("6000.3."):
        raise ValueError("The comparison target must be Unity 6.3")
    jobs = []
    verified = {}
    for mode in (["mono", "spi"] if args.mode == "both" else [args.mode]):
        for lane in lanes:
            version = args.reference if lane == "reference" else args.target
            if not version:
                raise ValueError("Reference lane requires --reference")
            if lane == "reference" and mode == "spi" and not version.startswith("6000."):
                if args.mode == "spi":
                    raise ValueError("Legacy references only support mono. Use --mode both or omit the reference")
                continue
            is_output = lane == "converted"
            bundle = args.converted if is_output else args.original
            if not calibration and not bundle:
                raise ValueError(f"No input for {lane}")
            pipeline = "urp" if lane in ("converted", "unpatched") else "birp"
            key = version, pipeline
            if key not in verified:
                want_stereo = args.mode != "mono" and version.startswith("6000.")
                verified[key] = verify_player(args.work, version, pipeline, want_stereo)
            player, meta = verified[key]
            if jobs and meta["source"] != jobs[0][3]["source"]:
                raise ValueError("Player probe sources differ. Rebuild the mismatched players")
            jobs.append((mode, lane, player, meta, bundle, 0 if is_output else args.source_crc))
    out = args.output.resolve()
    out.mkdir(parents=True, exist_ok=False)
    print(f"Evidence {out}", flush=True)
    summary = {"runs": {}, "comparisons": {}, "calibration": calibration}
    inputs = {p: digest(p) for p in (args.original, args.converted) if p}
    status = 0
    first_addresses = None
    with isolated_wine(args.dxvk.resolve(), out) as env:
        for mode, lane, player, meta, bundle, crc in jobs:
            name = mode + "-" + lane
            directory = out / name
            directory.mkdir()
            save(directory / "identity.json", dict(player=meta, bundleSha256=inputs.get(bundle)))
            request = dict(rig, path=windows(bundle) if bundle else "", crc=crc, stereo=mode == "spi",
                           pipeline=meta["pipeline"], unity=meta["unity"], list=args.list)
            if meta["pipeline"] != "urp":
                request["sceneColor"] = []
                request["afterOpaqueCopyLayers"] = 0
                request["directionalBank"] = None
            print(f"{name} {meta['unity']} {meta['pipeline']}", flush=True)
            try:
                report = run_one(directory, player, env, request, args.timeout)
                if bundle and digest(bundle) != inputs[bundle]:
                    raise RuntimeError("Bundle changed during the experiment")
                if args.list:
                    if first_addresses is None:
                        first_addresses = report["addresses"]
                    same = report["addresses"] == first_addresses
                    result = dict(status="listed" if same else "review", addresses=len(report["addresses"]),
                                  addressesMatchFirst=same)
                else:
                    if rig["fit"]:
                        # Freeze the first measured pose for all subsequent players.
                        rig = dict(rig, position=report["cameraPosition"], fit=False,
                                   nearClip=report["nearClip"], farClip=report["farClip"])
                    result = measure(directory, report, calibration)
                if result["status"] == "review" and not status:
                    status = 2
                summary["runs"][name] = result
                print(result["status"], result.get("flags", []), flush=True)
            except (RuntimeError, ValueError, OSError, subprocess.TimeoutExpired) as error:
                summary["runs"][name] = {"status": "failed", "error": str(error)}
                status = 1
                print(f"{name} failed {error}", flush=True)
                if isinstance(error, subprocess.TimeoutExpired):
                    raise
            finally:
                save(out / "summary.json", summary)
    if not args.list:
        summary["comparisons"] = compare(out, summary["runs"])
        for pair in summary["comparisons"].values():
            mismatch = any("unmatched" in eye or (calibration and eye["subjectChanged"])
                           for eye in pair.values() if isinstance(eye, dict))
            if mismatch or not pair["addressesMatch"] or not pair["rendererLayoutMatches"] or not pair["canvasLayoutMatches"]:
                status = 1 if calibration or status == 1 else 2
    summary["exitCode"] = status
    save(out / "summary.json", summary)
    return status


def headless(output):
    # Gamescope may return success even if its child failed. Only accept a
    # completed report written into the fresh directory for this invocation.
    if output.exists():
        raise FileExistsError(output)
    command = ["gamescope", "--backend", "headless", "-W", "800", "-H", "800", "-w", "640",
               "-h", "640", "-r", "60", "--", sys.executable, "-B", str(Path(__file__).resolve())]
    command.extend(arg for arg in sys.argv[1:] if arg != "--headless")
    if not any(arg == "--output" or arg.startswith("--output=") for arg in sys.argv[1:]):
        command.extend(["--output", str(output)])
    process = subprocess.run(command)
    summary = output / "summary.json"
    if process.returncode or not summary.is_file():
        return 1
    return json.loads(summary.read_text()).get("exitCode", 1)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--headless", action="store_true", help="Private hardware-accelerated Gamescope display")
    parser.add_argument("--work", type=Path, default=DEFAULT_WORK)
    parser.add_argument("--output", type=Path, help="New evidence directory")
    parser.add_argument("--dxvk", type=Path, default=DXVK)
    parser.add_argument("--target", default="6000.3.19f1")
    parser.add_argument("--reference", help="BiRP version or auto to read the original serialized version. Legacy players are mono only")
    parser.add_argument("--lane", action="append", choices=LANES)
    parser.add_argument("--mode", choices=("mono", "spi", "both"), default="both")
    parser.add_argument("--original", type=Path)
    parser.add_argument("--converted", type=Path)
    parser.add_argument("--source-crc", type=lambda s: int(s, 0), default=0)
    parser.add_argument("--asset", action="append", default=[])
    parser.add_argument("--rig", type=Path)
    parser.add_argument("--list", action="store_true")
    parser.add_argument("--timeout", type=int, default=90)
    options = parser.parse_args()
    if options.timeout < 1:
        parser.error("--timeout must be positive")
    if options.output is None:
        options.output = options.work / "runs" / datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S.%fZ")
    raise SystemExit(headless(options.output) if options.headless else main(options))

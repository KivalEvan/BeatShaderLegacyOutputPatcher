"""Build isolated D3D11 diagnostic players. All Unity-generated files stay in the work directory."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
from datetime import datetime, timezone

HERE = Path(__file__).resolve().parent
DEFAULT_WORK = HERE.parents[1] / "work" / "standalone-unity"
MODULES = ("animation", "assetbundle", "audio", "imageconversion", "jsonserialize",
           "particlesystem", "physics", "terrain", "ui", "video", "xr")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def player_files(directory):
    return {str(path.relative_to(directory)): digest(path) for path in sorted(directory.rglob("*"))
            if path.is_file() and path != directory / "player.json"}


def prepare(project, version):
    if project.exists() and not (project / ".harness").is_file():
        raise ValueError(f"Not a disposable harness project: {project}")
    project.mkdir(exist_ok=True, parents=True)
    (project / ".harness").touch()
    for name in ("Packages", "ProjectSettings", "Assets"):
        (project / name).mkdir(exist_ok=True)
    vfile = project / "ProjectSettings/ProjectVersion.txt"
    if not vfile.exists():
        vfile.write_text("m_EditorVersion: " + version + "\n")
    deps = {"com.unity.modules." + name: "1.0.0" for name in MODULES}
    if version.startswith("6000.3."):
        deps.update({"com.unity.render-pipelines.universal": "17.3.0", "com.unity.ugui": "2.0.0",
                     "com.unity.xr.management": "4.5.4", "com.unity.xr.openxr": "1.16.1"})
    elif version.startswith(("2021.", "2022.")):
        deps.update({"com.unity.ugui": "1.0.0", "com.unity.textmeshpro": "3.0.9"})
    else:
        deps.update({"com.unity.ugui": "1.0.0", "com.unity.textmeshpro": "2.1.6"})
    manifest = project / "Packages/manifest.json"
    data = json.dumps({"dependencies": deps}, indent=2) + "\n"
    if not manifest.exists() or manifest.read_text() != data:
        manifest.write_text(data)
    for folder in ("Editor", "Runtime"):
        out = project / "Assets" / folder
        out.mkdir(exist_ok=True)
        if version.startswith("6000."):
            # MockRuntime is a public package assembly with autoReferenced=false.
            refs = ["UnityEngine.UI", "Unity.TextMeshPro", "Unity.XR.Management",
                    "Unity.XR.OpenXR", "Unity.XR.OpenXR.Features.MockRuntime",
                    "Unity.RenderPipelines.Universal.Runtime", "Unity.RenderPipelines.Core.Runtime"]
            asm = {"name": "Probe." + folder, "references": refs}
            if folder == "Editor":
                asm["includePlatforms"] = ["Editor"]
                refs.extend(["Probe.Runtime", "Unity.XR.OpenXR.Editor", "Unity.XR.Management.Editor"])
            asmfile = out / (asm["name"] + ".asmdef")
            value = json.dumps(asm, indent=2) + "\n"
            if not asmfile.exists() or asmfile.read_text() != value:
                asmfile.write_text(value)
        for path in out.glob("*.cs"):
            if not (HERE / folder / path.name).exists():
                path.unlink()
        for path in (HERE / folder).glob("*.cs"):
            dest = out / path.name
            if not dest.exists() or dest.read_bytes() != path.read_bytes():
                shutil.copyfile(path, dest)


def build(editor, version, work, target):
    if not re.fullmatch(r"(?:6000\.3|2022\.3|2021\.3|2019\.4)\.\d+f\d+", version):
        raise ValueError("Use Unity 6000.3, 2022.3, 2021.3 or 2019.4 with Windows Mono support")
    modern = version.startswith("6000.")
    if target == "urp" and not modern:
        raise ValueError("Only Unity 6 has a URP comparison target")
    if not editor.is_file() or not (editor.parent / "Data/PlaybackEngines/WindowsStandaloneSupport").is_dir():
        raise ValueError(f"Missing Unity Editor or Windows Build Support: {editor}")
    project = work / "build" / version
    prepare(project, version)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    log = work / "logs" / f"{version}-{target}-{stamp}.log"
    log.parent.mkdir(parents=True, exist_ok=True)
    output = work / "players" / version
    output.mkdir(parents=True, exist_ok=True)
    targets = (["birp", "urp"] if modern else ["birp"]) if target == "all" else [target]
    if target != "import":
        for name in targets:
            (output / name / "player.json").unlink(missing_ok=True)
    cmd = ["unity", "run", str(project), "--editor-path", str(editor),
           "--timeout", "1500", "--no-tail", "--log-file", str(log), "--",
           "-nographics", "-buildTarget", "Win64", "-job-worker-count", "4"]
    if target != "import":
        cmd += ["-executeMethod", "HarnessBuilder.Build", "-harnessOutput", str(output),
                "-harnessTarget", target, "-harnessVersion", version]
    print(f"{version} {target} | {log}", flush=True)
    env = dict(os.environ, DO_NOT_TRACK="1", UNITY_NO_CRASH_REPORT="1")
    if not modern and "HARNESS_LEGACY_LIBS" in env:
        env["LD_LIBRARY_PATH"] = os.pathsep.join(filter(None, (
            env["HARNESS_LEGACY_LIBS"], env.get("LD_LIBRARY_PATH"))))
    subprocess.run(cmd, env=env, check=True)
    if target == "import":
        return
    result = log.read_text(errors="replace")
    for name in targets:
        directory = output / name
        player = directory / "BundleProbe.exe"
        if f"HARNESS_BUILD_OK {version} {name}" not in result or not player.is_file():
            raise RuntimeError(f"Missing {name} build evidence in {log}")
        script = "Probe.Runtime.dll" if modern else "Assembly-CSharp.dll"
        if not (directory / "BundleProbe_Data/Managed" / script).is_file():
            raise FileNotFoundError(script)
        if modern:
            packages = project / "Library/PackageCache"
            for dll in ("openxr_loader.dll", "mock_runtime.dll"):
                plugin = directory / "BundleProbe_Data/Plugins/x86_64" / dll
                candidates = packages.glob(f"com.unity.xr.openxr@*/Runtime/MockRuntime/windows/x64/{dll}")
                if not any(digest(plugin) == digest(original) for original in candidates):
                    raise RuntimeError(f"Player does not have the packaged mock {dll}")
        hashes = player_files(directory)
        lock = json.loads((project / "Packages/packages-lock.json").read_text())["dependencies"]
        packages = {k: v["version"] for k, v in lock.items() if v["depth"] == 0}
        code = {str(p.relative_to(project / "Assets")): digest(p) for p in (project / "Assets").glob("*/*.cs")}
        manifest = dict(unity=version, pipeline=name, files=hashes, source=code, packages=packages, build=stamp)
        (directory / "player.json").write_text(json.dumps(manifest, indent=2) + "\n")
        print(f"Built {player}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--work", type=Path, default=DEFAULT_WORK)
    parser.add_argument("--target", choices=("all", "import", "birp", "urp"), default="all")
    args = parser.parse_args()
    build(args.editor.resolve(), args.version, args.work.resolve(), args.target)

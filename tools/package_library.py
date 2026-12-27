#!/usr/bin/env python3
"""Package Beat Shader Legacy Output Patcher (BSLOP) libraries from an explicit build receipt.

Record the normal project builds with --build-provenance, or prepare and complete
provenance around an existing build system. Receipts attest build inputs and bind
exact bytes; they do not authenticate their producer or establish rendering
correctness. Building provenance never creates a distribution archive.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import posixpath
import re
import stat
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path
from urllib.parse import unquote, urlsplit


REPOSITORY_ROOT = Path(__file__).resolve().parents[1]
OUTPUT_DIRECTORY = REPOSITORY_ROOT / "work" / "library-package"
PROJECT_FILE = REPOSITORY_ROOT / "ShaderConversion" / "ShaderConversion.csproj"
PREPARATION_SCHEMA = "ShaderConversion.PackagePreparation/1"
EVIDENCE_SCHEMA = "ShaderConversion.PackageBuildEvidence/2"
PROVENANCE_SCHEMA = "ShaderConversion.PackageProvenance/2"
UNITY_OUTPUTS = ("ShaderConversion.Unity.dll", "ShaderConversion.Unity.xml")
LIBRARY_REFERENCES = ("ShaderConversion.dll", "ShaderConversion.Core.dll")
RUNTIME_PREPARATION_SCHEMA = "ShaderConversion.RuntimePackagePreparation/1"
RUNTIME_EVIDENCE_SCHEMA = "ShaderConversion.RuntimePackageBuildEvidence/1"
RUNTIME_PROVENANCE_SCHEMA = "ShaderConversion.RuntimePackageProvenance/1"
RUNTIME_OUTPUTS = ("BeatShaderRuntime.dll",)
RUNTIME_REFERENCES = LIBRARY_REFERENCES + ("ShaderConversion.Unity.dll",)

# Keep this list explicit. In particular, do not pick up preview or CLI outputs
# that may be placed beside the library by other build or development tasks.
LIBRARY_OUTPUTS = (
    "ShaderConversion.dll",
    "ShaderConversion.Core.dll",
    "ShaderConversion.xml",
    "ShaderConversion.Core.xml",
    "AssetsTools.NET.dll",
    "K4os.Compression.LZ4.dll",
    "System.Buffers.dll",
    "System.Memory.dll",
    "System.Numerics.Vectors.dll",
    "System.Runtime.CompilerServices.Unsafe.dll",
)
DEPENDENCY_OUTPUTS = tuple(
    name
    for name in LIBRARY_OUTPUTS
    if name.endswith(".dll") and name not in LIBRARY_REFERENCES
)
UNITY_BUILD_OUTPUTS = UNITY_OUTPUTS + DEPENDENCY_OUTPUTS

OTHER_FILES = {
    "LICENSE": REPOSITORY_ROOT / "LICENSE",
    "DEPENDENCY-LICENSES.txt": REPOSITORY_ROOT
    / "ShaderConversion"
    / "DEPENDENCY-LICENSES.txt",
    "THIRD-PARTY-NOTICES.txt": REPOSITORY_ROOT
    / "ShaderConversion.Core"
    / "THIRD-PARTY-NOTICES.txt",
}

DIRECT_DEPENDENCIES = {
    "AssetsTools.NET.dll": "AssetsTools.NET",
    "K4os.Compression.LZ4.dll": "K4os.Compression.LZ4",
}

CONSUMER_GUIDE = """# Beat Shader Legacy Output Patcher (BSLOP) SDK

This experimental library package is for mod and tool authors. The assembly
and API names use `ShaderConversion`. The version identifies the build and
does not guarantee API stability.

## Reference the libraries

Reference `ShaderConversion.dll` and `ShaderConversion.Core.dll` together.
Both target .NET Standard 2.0. Resolve the matching dependencies through your
application or mod loader. Check for compatible copies before adding DLLs to
a shared installation. The XML files provide editor help.

{{UNITY_SETUP}}

## Choose a load path

- For ordinary conversion, start with [the C# example](CONVERSION-GUIDE.md#start-here).
  Call `BundleConverter.ConvertAsync` with the original bytes. Read
  `Diagnostics`, `RuntimeRequirements` and `RuntimeBufferPlanConflicts` before
  loading. A successful conversion can still need live shader inputs.
- For a complete conversion requiring no extra shader services, try
  `BundleConverter.ConvertForDirectLoad`. A rejection leaves other routes open.
- To accept shader-free archives, use `BundleUpdater.Update` or `UpdateAsync`.
  Set `StripScripts` only when you intend to discard scripted behavior.

{{UNITY_RUNTIME}}

The original bytes remain unchanged. With explicit partial conversion,
`HasOutput` can be true while `Success` is false. Check `IsPartial` and keep
uses of unconverted shaders isolated. If your consumer cannot isolate those
uses, require complete conversion. Verify the selected draws in the player.

## Package identity

`PROVENANCE.json` identifies build inputs and file hashes. It cannot
authenticate the producer or demonstrate rendered output. The package
excludes game assemblies, community assets, the preview plugin and the CLI.
The libraries need neither Python nor the Unity Editor at runtime.

Keep the [MIT License](LICENSE), [dependency licenses](DEPENDENCY-LICENSES.txt)
and [third-party notices](THIRD-PARTY-NOTICES.txt) with redistributed copies.
Third-party components retain their own terms.
"""



class PackageError(Exception):
    """An input, output, or packaging contract was not met."""


def is_within(path: Path, parent: Path) -> bool:
    try:
        path.relative_to(parent)
        return True
    except ValueError:
        return False


def package_version(project: Path = PROJECT_FILE) -> str:
    try:
        root = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as error:
        raise PackageError(
            f"cannot read library project version from {project}: {error}"
        ) from error

    versions = [element.text for element in root.iter("Version") if element.text]
    version = versions[0] if len(versions) == 1 else None
    if (
        version is None
        or re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?", version)
        is None
    ):
        raise PackageError(f"{project.name} must declare one safe three-part Version")
    return version


def project_dependencies(source_root: Path, component: str) -> dict[str, str]:
    project_name = (
        "ShaderConversion.Unity" if component == "unity" else "ShaderConversion"
    )
    project = source_root / project_name / (project_name + ".csproj")
    try:
        root = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as error:
        raise PackageError(
            f"cannot read dependency declarations from {project}: {error}"
        ) from error
    result: dict[str, str] = {}
    for filename, package in DIRECT_DEPENDENCIES.items():
        references = [
            entry
            for entry in root.iter("PackageReference")
            if entry.get("Include") == package
        ]
        if len(references) != 1:
            raise PackageError(
                f"{project_name} must declare one pinned {package} dependency"
            )
        version = references[0].get("Version", "")
        if (
            re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?", version)
            is None
        ):
            raise PackageError(
                f"{project_name} must declare an exact {package} version"
            )
        result[filename] = package + "/" + version
    return result


def validate_project_contracts(source_root: Path, include_unity: bool) -> str:
    version = package_version(source_root / "ShaderConversion/ShaderConversion.csproj")
    projects = {
        "ShaderConversion": "netstandard2.0",
        "ShaderConversion.Core": "netstandard2.0",
    }
    if include_unity:
        projects["ShaderConversion.Unity"] = "net472"
    for name, target in projects.items():
        project = source_root / name / (name + ".csproj")
        if package_version(project) != version:
            raise PackageError(f"selected project versions must match: {name}")
        root = ET.parse(project).getroot()
        if root.findtext(".//TargetFramework") != target:
            raise PackageError(f"{name} must target {target} for this package layout")
        for property_name in ("AssemblyName", "RootNamespace"):
            value = root.findtext(".//" + property_name, name)
            if value != name:
                raise PackageError(f"{name} must retain its {property_name} identity")
    if include_unity and project_dependencies(
        source_root, "library"
    ) != project_dependencies(source_root, "unity"):
        raise PackageError(
            "converter and adapter must declare the same direct runtime dependency versions"
        )
    return version


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Package existing library outputs against provenance, or record normal Release builds without creating an archive."
    )
    parser.add_argument(
        "--source-dir",
        type=Path,
        help="existing library output directory (default: ShaderConversion/bin/Release/netstandard2.0); required fresh output directory when building provenance",
    )
    parser.add_argument(
        "--unity-source-dir",
        type=Path,
        help="optional existing adapter output directory, or fresh adapter output directory when building provenance; never packages engine DLLs",
    )
    parser.add_argument(
        "--provenance",
        type=Path,
        help="completed versioned build manifest (required when packaging; new manifest path when completing)",
    )
    parser.add_argument(
        "--runtime-source-dir",
        type=Path,
        help="opt-in runtime component output directory; requires --unity-source-dir; fresh when building provenance",
    )
    parser.add_argument(
        "--game-libs-dir",
        type=Path,
        help="target game Libs directory; required only for an opt-in runtime provenance build",
    )
    parser.add_argument(
        "--layout",
        choices=("library", "runtime"),
        default="library",
        help="archive layout (default: library); runtime requires the opt-in runtime component",
    )
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument(
        "--verify-archive",
        type=Path,
        help="verify a local review ZIP against its layout and embedded file hashes; does not extract it",
    )
    mode.add_argument(
        "--build-provenance",
        type=Path,
        help="record normal Release builds into fresh selected output directories and write this new manifest; creates no archive",
    )
    mode.add_argument(
        "--prepare-provenance",
        type=Path,
        help="write a new source/documentation preparation before building; creates no archive",
    )
    mode.add_argument(
        "--complete-provenance",
        type=Path,
        help="complete this preparation using --build-receipt and write a new --provenance file; creates no archive",
    )
    parser.add_argument(
        "--game-managed-dir",
        type=Path,
        help="target Unity/URP managed assemblies; required when --build-provenance includes an adapter",
    )
    parser.add_argument(
        "--no-restore",
        action="store_true",
        help="use existing restored assets for --build-provenance instead of restoring dependencies",
    )
    parser.add_argument(
        "--build-receipt",
        type=Path,
        help="successful build evidence recorded against the preparation, including output and adapter reference hashes",
    )
    parser.add_argument(
        "--source-root",
        type=Path,
        default=REPOSITORY_ROOT,
        help="source snapshot containing the projects, guides and notices (default: this repository)",
    )
    parser.add_argument(
        "--output",
        type=Path,
        help="new ZIP path directly inside work/library-package (default: versioned archive there)",
    )
    return parser.parse_args()


def json_bytes(value: object) -> bytes:
    return (json.dumps(value, indent=2, sort_keys=True) + "\n").encode("utf-8")


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def identity(data: bytes) -> dict[str, object]:
    return {"sha256": sha256(data), "size": len(data)}


def read_regular_file(path: Path) -> bytes:
    if path.is_symlink() or not path.is_file():
        raise PackageError(f"required regular input file is missing: {path}")
    try:
        return path.read_bytes()
    except OSError as error:
        raise PackageError(f"cannot read input file {path}: {error}") from error


def read_json(path: Path) -> dict[str, object]:
    return read_json_object(read_regular_file(path), str(path))


def read_json_object(data: bytes, name: str) -> dict[str, object]:
    def unique_keys(pairs: list[tuple[str, object]]) -> dict[str, object]:
        result: dict[str, object] = {}
        for key, value in pairs:
            if key in result:
                raise PackageError(f"duplicate JSON key in {name}: {key}")
            result[key] = value
        return result

    try:
        result = json.loads(data, object_pairs_hook=unique_keys)
    except (ValueError, UnicodeError) as error:
        raise PackageError(f"cannot read JSON manifest {name}: {error}") from error
    if not isinstance(result, dict):
        raise PackageError(f"manifest must be a JSON object: {name}")
    return result


def write_new_json(path: Path, value: object) -> None:
    # Exclusive creation also preserves preparations and historical receipts.
    try:
        with path.open("xb") as stream:
            stream.write(json_bytes(value))
    except OSError as error:
        raise PackageError(f"cannot create new manifest {path}: {error}") from error


def source_snapshot(
    source_root: Path,
    include_unity: bool,
    include_runtime: bool = False,
) -> dict[str, object]:
    def fail_walk(error: OSError) -> None:
        raise PackageError(f"cannot enumerate source snapshot: {error}") from error

    directories = ["ShaderConversion", "ShaderConversion.Core"]
    if include_unity:
        directories.append("ShaderConversion.Unity")
    if include_runtime:
        directories.append("RuntimeMod")
    files: dict[str, object] = {}
    for name in directories:
        directory = source_root / name
        if directory.is_symlink() or not directory.is_dir():
            raise PackageError(f"required source directory is missing: {directory}")
        for parent, child_dirs, child_files in os.walk(directory, onerror=fail_walk):
            child_dirs[:] = sorted(
                name for name in child_dirs if name not in ("bin", "obj", ".git")
            )
            for name in child_dirs + sorted(child_files):
                path = Path(parent) / name
                if path.is_symlink():
                    raise PackageError(
                        f"source snapshot must not contain symlinks: {path}"
                    )
            for name in sorted(child_files):
                path = Path(parent) / name
                files[path.relative_to(source_root).as_posix()] = identity(
                    read_regular_file(path)
                )
    for name in (
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "global.json",
        "NuGet.Config",
        "NuGet.config",
        "nuget.config",
    ):
        path = source_root / name
        if path.exists() or path.is_symlink():
            files[name] = identity(read_regular_file(path))
    return {"files": files, "sha256": sha256(json_bytes(files))}


def prepare_provenance(source_root: Path, include_unity: bool) -> dict[str, object]:
    return {
        "schema": PREPARATION_SCHEMA,
        "version": validate_project_contracts(source_root, include_unity),
        "include_unity": include_unity,
        "source": source_snapshot(source_root, include_unity),
        "package_tool": identity(read_regular_file(Path(__file__).resolve())),
    }


def validate_preparation(
    preparation: object, source_root: Path, include_unity: bool
) -> dict[str, object]:
    if (
        not isinstance(preparation, dict)
        or preparation.get("schema") != PREPARATION_SCHEMA
    ):
        raise PackageError(f"expected preparation schema {PREPARATION_SCHEMA}")
    if preparation != prepare_provenance(source_root, include_unity):
        raise PackageError(
            "source, documentation, version, adapter selection or packaging tool "
            "changed since preparation"
        )
    return preparation


def dependency_target(component: str) -> str:
    return (
        ".NETFramework,Version=v4.7.2"
        if component == "unity"
        else ".NETStandard,Version=v2.0"
    )


def validate_dependency_inputs(
    inputs: object,
    component: str,
    outputs: dict[str, object],
    source_root: Path = REPOSITORY_ROOT,
) -> None:
    def valid_identity(value: object) -> bool:
        return (
            isinstance(value, dict)
            and value.keys() == {"sha256", "size"}
            and isinstance(value["sha256"], str)
            and re.fullmatch(r"[0-9a-f]{64}", value["sha256"]) is not None
            and type(value["size"]) is int
            and value["size"] >= 0
        )

    if any(name not in outputs for name in DEPENDENCY_OUTPUTS):
        raise PackageError(
            f"{component} build is missing required runtime dependency outputs"
        )
    if (
        not isinstance(inputs, dict)
        or inputs.get("target") != dependency_target(component)
        or not valid_identity(inputs.get("assets_manifest"))
        or not isinstance(inputs.get("dependencies"), dict)
        or inputs["dependencies"].keys() != set(DEPENDENCY_OUTPUTS)
    ):
        raise PackageError(
            f"{component} build must record its resolved compile/runtime dependency closure"
        )
    declared = project_dependencies(source_root, component)
    for name, dependency in inputs["dependencies"].items():
        if (
            not isinstance(dependency, dict)
            or not isinstance(dependency.get("package"), str)
            or not dependency["package"]
        ):
            raise PackageError(
                f"invalid resolved dependency package for {component}/{name}"
            )
        if (
            name in declared
            and dependency["package"].casefold() != declared[name].casefold()
        ):
            raise PackageError(
                f"{component} resolved dependency differs from its project declaration: {name}"
            )
        for kind in ("compile", "runtime"):
            asset = dependency.get(kind)
            if not isinstance(asset, dict) or not isinstance(asset.get("asset"), str):
                raise PackageError(
                    f"missing resolved {kind} dependency for {component}/{name}"
                )
            path = Path(asset["asset"])
            if (
                path.is_absolute()
                or ".." in path.parts
                or path.name != name
                or not valid_identity(asset.get("identity"))
            ):
                raise PackageError(
                    f"invalid resolved {kind} dependency for {component}/{name}"
                )
        if dependency["runtime"]["identity"] != outputs[name]:
            raise PackageError(
                f"{component} runtime dependency output differs from its resolved package asset: {name}"
            )


def record_dependency_inputs(
    source_root: Path, component: str, outputs: dict[str, object]
) -> dict[str, object]:
    project_name = (
        "ShaderConversion.Unity" if component == "unity" else "ShaderConversion"
    )
    assets_path = source_root / project_name / "obj/project.assets.json"
    assets = read_json(assets_path)
    target_name = dependency_target(component)
    targets = assets.get("targets")
    # .NET SDK 11 writes the short target alias (net472 / netstandard2.0) as
    # the assets target key. Accept either spelling while recording the
    # canonical dependency target used by existing manifests.
    short_alias = "net472" if component == "unity" else "netstandard2.0"
    target = None
    if isinstance(targets, dict):
        target = targets.get(target_name)
        if target is None:
            target = targets.get(short_alias)
    folders = assets.get("packageFolders")
    libraries = assets.get("libraries")
    if (
        not isinstance(target, dict)
        or not isinstance(folders, dict)
        or not isinstance(libraries, dict)
    ):
        raise PackageError(
            f"cannot resolve {component} dependency assets from {assets_path}"
        )
    dependencies: dict[str, object] = {}
    for name in DEPENDENCY_OUTPUTS:
        matches = []
        for package, data in target.items():
            if not isinstance(data, dict) or not isinstance(
                data.get("runtime", {}), dict
            ):
                raise PackageError(
                    f"invalid resolved runtime inputs for {component}/{package}"
                )
            for asset in data.get("runtime", {}):
                if Path(asset).name == name:
                    matches.append((package, data, asset))
        if len(matches) != 1:
            raise PackageError(
                f"expected one resolved runtime asset for {component}/{name}"
            )
        package, data, runtime_asset = matches[0]
        compile_inputs = data.get("compile", {})
        if not isinstance(compile_inputs, dict):
            raise PackageError(
                f"invalid resolved compile inputs for {component}/{package}"
            )
        compile_assets = [asset for asset in compile_inputs if Path(asset).name == name]
        library = libraries.get(package)
        if (
            len(compile_assets) != 1
            or not isinstance(library, dict)
            or not isinstance(library.get("path"), str)
        ):
            raise PackageError(
                f"cannot resolve compile/package input for {component}/{name}"
            )
        dependency = {"package": package}
        for kind, asset in (("compile", compile_assets[0]), ("runtime", runtime_asset)):
            relative = Path(library["path"]) / asset
            if relative.is_absolute() or ".." in relative.parts:
                raise PackageError(
                    f"resolved package asset must be relative: {relative}"
                )
            candidates = [Path(folder) / relative for folder in folders]
            path = next((path for path in candidates if path.is_file()), None)
            if path is None:
                raise PackageError(
                    f"resolved package asset is missing for {component}/{name}: {asset}"
                )
            dependency[kind] = {
                "asset": asset,
                "identity": identity(read_regular_file(path)),
            }
        dependencies[name] = dependency
    result = {
        "target": target_name,
        "assets_manifest": identity(read_regular_file(assets_path)),
        "dependencies": dependencies,
    }
    validate_dependency_inputs(result, component, outputs, source_root)
    return result


def validate_build_evidence(
    evidence: object,
    preparation: dict[str, object],
    files: dict[str, bytes],
    library_outputs: dict[str, bytes],
    source_root: Path = REPOSITORY_ROOT,
) -> dict[str, object]:
    """Check a trusted caller's actual build record against prepared inputs.

    The caller records source identities before/after each executed build, the
    effective toolchain, project and output identities, and the adapter's actual
    pure-library reference identities before/after its build. This validator
    cannot distinguish an honest record from a fabricated one.
    """
    if not isinstance(evidence, dict) or evidence.get("schema") != EVIDENCE_SCHEMA:
        raise PackageError(f"expected build evidence schema {EVIDENCE_SCHEMA}")
    if evidence.get("preparation_sha256") != sha256(json_bytes(preparation)):
        raise PackageError("build evidence does not refer to this preparation")
    components = {
        "library": ("ShaderConversion/ShaderConversion.csproj", LIBRARY_OUTPUTS)
    }
    if preparation["include_unity"]:
        components["unity"] = (
            "ShaderConversion.Unity/ShaderConversion.Unity.csproj",
            UNITY_BUILD_OUTPUTS,
        )
    builds = evidence.get("builds")
    if not isinstance(builds, dict) or builds.keys() != components.keys():
        raise PackageError(
            "build evidence must contain exactly the selected library and optional adapter builds"
        )
    source = preparation["source"]
    for component, (project, names) in components.items():
        build = builds[component]
        if not isinstance(build, dict):
            raise PackageError(f"invalid {component} build evidence")
        if type(build.get("exit_code")) is not int or build["exit_code"] != 0:
            raise PackageError(f"{component} build did not succeed")
        command = build.get("command")
        if (
            not isinstance(command, list)
            or not command
            or any(not isinstance(arg, str) or not arg for arg in command)
        ):
            raise PackageError(f"{component} build must record its executed command")
        if (
            not isinstance(build.get("toolchain"), str)
            or not build["toolchain"].strip()
        ):
            raise PackageError(
                f"{component} build must identify its effective toolchain"
            )
        if (
            build.get("project") != project
            or build.get("project_input") != source["files"][project]
        ):
            raise PackageError(
                f"{component} build project input does not match the source snapshot"
            )
        if any(
            build.get(name) != source["sha256"]
            for name in ("source_sha256_before", "source_sha256_after")
        ):
            raise PackageError(
                f"{component} build did not retain the prepared source/documentation snapshot"
            )
        if component == "library":
            outputs = {name: identity(library_outputs[name]) for name in names}
        else:
            outputs = {
                name: identity(
                    files[("unity/" if name in UNITY_OUTPUTS else "") + name]
                )
                for name in names
            }
        if build.get("outputs") != outputs:
            raise PackageError(
                f"{component} build outputs do not match the selected files"
            )
        validate_dependency_inputs(
            build.get("dependency_inputs"), component, outputs, source_root
        )
        if component == "unity":
            references = {name: identity(files[name]) for name in LIBRARY_REFERENCES}
            if (
                build.get("library_references_before") != references
                or build.get("library_references_after") != references
            ):
                raise PackageError(
                    "adapter build reference inputs do not match the selected pure library DLLs"
                )
            if (
                "game_references_before" in build or "game_references_after" in build
            ) and (
                not isinstance(build.get("game_references_before"), dict)
                or build.get("game_references_before")
                != build.get("game_references_after")
            ):
                raise PackageError(
                    "target game reference assemblies changed during adapter build"
                )
    return evidence


def completed_manifest(
    preparation: dict[str, object],
    evidence: dict[str, object],
    files: dict[str, bytes],
    library_outputs: dict[str, bytes],
    source_root: Path = REPOSITORY_ROOT,
) -> dict[str, object]:
    validate_build_evidence(evidence, preparation, files, library_outputs, source_root)
    return {
        "schema": PROVENANCE_SCHEMA,
        "preparation": preparation,
        "build_evidence": evidence,
        "package_inputs": {
            name: identity(data) for name, data in sorted(files.items())
        },
    }


def new_build_path(argument: Path) -> Path:
    path = argument if argument.is_absolute() else REPOSITORY_ROOT / argument
    if path.is_symlink():
        raise PackageError(f"build output must not be a symlink: {path}")
    try:
        path = path.resolve()
    except (OSError, RuntimeError) as error:
        raise PackageError(
            f"cannot resolve new build output {path}: {error}"
        ) from error
    if path.exists():
        raise PackageError(f"refusing to overwrite existing build output: {path}")
    return path


def msbuild_path(path: Path) -> str:
    value = str(path)
    if any(character in value for character in ';,%"\r\n'):
        raise PackageError(
            f"path contains characters unsupported in an MSBuild property: {path}"
        )
    return value


def run_logged(command: list[str], source_root: Path, log: Path) -> int:
    print(f"Running {command[0]} {command[1]}; output: {log}", flush=True)
    try:
        with log.open("xb") as stream:
            # Inherit the caller's process group so its resource/time guard owns
            # this process and all build descendants. No persistent build servers.
            result = subprocess.run(
                command,
                cwd=source_root,
                stdout=stream,
                stderr=subprocess.STDOUT,
                check=False,
            )
    except OSError as error:
        raise PackageError(
            f"cannot execute build command; see {log}: {error}"
        ) from error
    return result.returncode


def game_reference_paths(source_root: Path, game_managed: Path) -> dict[str, Path]:
    project = source_root / "ShaderConversion.Unity/ShaderConversion.Unity.csproj"
    try:
        root = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as error:
        raise PackageError(f"cannot read adapter reference inputs: {error}") from error
    references: dict[str, Path] = {}
    pure_references: set[str] = set()
    for reference in root.iter("Reference"):
        name = reference.get("Include", "")
        hint = reference.findtext("HintPath", "")
        if name + ".dll" in LIBRARY_REFERENCES:
            if hint != "$(ShaderConversionReferenceDir)/" + name + ".dll":
                raise PackageError(
                    f"build producer cannot pin pure adapter reference {name}: {hint}"
                )
            pure_references.add(name + ".dll")
            continue
        prefix = "$(GameManagedDir)/"
        if not name or not hint.startswith(prefix):
            raise PackageError(
                f"build producer cannot resolve adapter reference {name}: {hint}"
            )
        references[name + ".dll"] = game_managed / hint[len(prefix) :]
    if pure_references != set(LIBRARY_REFERENCES):
        raise PackageError(
            "adapter project must explicitly reference the selected pure DLLs through ShaderConversionReferenceDir"
        )
    return references


def validate_runtime_project(source_root: Path) -> str:
    version = validate_project_contracts(source_root, True)
    project = source_root / "RuntimeMod/BeatShaderRuntime.csproj"
    try:
        root = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as error:
        raise PackageError(f"cannot read runtime project: {error}") from error
    if (
        package_version(project) != version
        or root.findtext(".//TargetFramework") != "net472"
        or root.findtext(".//AssemblyName") != "BeatShaderRuntime"
        or root.findtext(".//RootNamespace") != "BeatShaderRuntime"
    ):
        raise PackageError(
            "runtime project must retain its matching version, net472 target and BeatShaderRuntime identity"
        )
    manifest = read_json(source_root / "RuntimeMod/manifest.json")
    allowed = {"Libs/" + name for name in LIBRARY_OUTPUTS if name.endswith(".dll")}
    allowed.add("Libs/ShaderConversion.Unity.dll")
    declared = manifest.get("files")
    if (
        manifest.get("id") != "BeatShaderRuntime"
        or manifest.get("version") != version
        or not isinstance(declared, list)
        or any(not isinstance(name, str) for name in declared)
        or len(declared) != len(set(declared))
        or not set(declared) <= allowed
        or not {"Libs/" + name for name in RUNTIME_REFERENCES} <= set(declared)
    ):
        raise PackageError(
            "runtime manifest identity/version or declared library files do not match the package"
        )
    return version


def runtime_preparation(source_root: Path) -> dict[str, object]:
    return {
        "schema": RUNTIME_PREPARATION_SCHEMA,
        "version": validate_runtime_project(source_root),
        "include_unity": True,
        "include_runtime": True,
        "source": source_snapshot(source_root, True, True),
        "package_tool": identity(read_regular_file(Path(__file__).resolve())),
    }


def selected_preparation(
    source_root: Path,
    include_unity: bool,
    include_runtime: bool,
) -> dict[str, object]:
    return (
        runtime_preparation(source_root)
        if include_runtime
        else prepare_provenance(source_root, include_unity)
    )


def validate_selected_preparation(
    preparation: object,
    source_root: Path,
    include_unity: bool,
    include_runtime: bool,
) -> dict[str, object]:
    if not include_runtime:
        return validate_preparation(preparation, source_root, include_unity)
    if (
        not isinstance(preparation, dict)
        or preparation.get("schema") != RUNTIME_PREPARATION_SCHEMA
    ):
        raise PackageError(f"expected preparation schema {RUNTIME_PREPARATION_SCHEMA}")
    if preparation != runtime_preparation(source_root):
        raise PackageError(
            "source, runtime selection, documentation, version or packaging tool changed since preparation"
        )
    return preparation


def runtime_game_reference_paths(
    source_root: Path,
    game_managed: Path,
    game_libs: Path,
) -> dict[str, Path]:
    project = source_root / "RuntimeMod/BeatShaderRuntime.csproj"
    try:
        root = ET.parse(project).getroot()
    except (OSError, ET.ParseError) as error:
        raise PackageError(f"cannot read runtime reference inputs: {error}") from error
    references: dict[str, Path] = {}
    sdk_references: set[str] = set()
    for reference in root.iter("Reference"):
        name = reference.get("Include", "")
        hint = reference.findtext("HintPath", "")
        if name + ".dll" in RUNTIME_REFERENCES:
            if hint != "$(ShaderConversionReferenceDir)/" + name + ".dll":
                raise PackageError(
                    f"build producer cannot pin runtime SDK reference {name}: {hint}"
                )
            sdk_references.add(name + ".dll")
            continue
        for prefix, directory in (
            ("$(GameManagedDir)/", game_managed),
            ("$(GameLibsDir)/", game_libs),
        ):
            if hint.startswith(prefix):
                relative = Path(hint[len(prefix) :])
                if (
                    not name
                    or relative.is_absolute()
                    or ".." in relative.parts
                    or relative.name != name + ".dll"
                ):
                    raise PackageError(
                        f"build producer cannot resolve runtime reference {name}: {hint}"
                    )
                references[name + ".dll"] = directory / relative
                break
        else:
            raise PackageError(
                f"build producer cannot resolve runtime reference {name}: {hint}"
            )
    if sdk_references != set(RUNTIME_REFERENCES) or not references:
        raise PackageError(
            "runtime project must explicitly reference the selected converter/Core/Unity DLLs and target game inputs"
        )
    return references


def runtime_package_files(
    library_files: dict[str, bytes],
    runtime_source: Path,
    source_root: Path,
) -> dict[str, bytes]:
    files = {runtime_member_name(name): data for name, data in library_files.items()}
    files["Plugins/BeatShaderRuntime.dll"] = read_regular_file(
        runtime_source / "BeatShaderRuntime.dll"
    )
    guides = {
        "RuntimeMod/README.md": "README.md",
        "ShaderConversion/README.md": "CONVERSION-GUIDE.md",
        "ShaderConversion.Unity/README.md": "unity/README.md",
    }
    shipped = {
        path.relative_to(REPOSITORY_ROOT).as_posix(): name
        for name, path in OTHER_FILES.items()
    }
    shipped.update(
        {
            **guides,
            "ShaderConversion.Unity/Assets/PackRawDepthSlice.shader": "unity/Assets/PackRawDepthSlice.shader",
        }
    )
    for source_name, archive_name in guides.items():
        files[archive_name] = package_guide(
            read_regular_file(source_root / source_name),
            source_name,
            archive_name,
            shipped,
        )
    validate_package_links(files)
    return files


def runtime_member_name(name: str) -> str:
    return "Libs/" + Path(name).name if name.endswith((".dll", ".xml")) else name


def validate_runtime_evidence(
    evidence: object,
    preparation: dict[str, object],
    library_files: dict[str, bytes],
    runtime_files: dict[str, bytes],
    library_outputs: dict[str, bytes],
    source_root: Path,
) -> dict[str, object]:
    if (
        not isinstance(evidence, dict)
        or evidence.get("schema") != RUNTIME_EVIDENCE_SCHEMA
    ):
        raise PackageError(f"expected build evidence schema {RUNTIME_EVIDENCE_SCHEMA}")
    builds = evidence.get("builds")
    if not isinstance(builds, dict) or builds.keys() != {"library", "unity", "runtime"}:
        raise PackageError(
            "runtime evidence must contain exactly the library, adapter and runtime builds"
        )
    validate_build_evidence(
        {
            **evidence,
            "schema": EVIDENCE_SCHEMA,
            "builds": {name: builds[name] for name in ("library", "unity")},
        },
        preparation,
        library_files,
        library_outputs,
        source_root,
    )
    build = builds["runtime"]
    if not isinstance(build, dict):
        raise PackageError("invalid runtime build evidence")
    command = build.get("command")
    project = "RuntimeMod/BeatShaderRuntime.csproj"
    source = preparation["source"]
    if (
        type(build.get("exit_code")) is not int
        or build["exit_code"] != 0
        or not isinstance(command, list)
        or not command
        or any(not isinstance(arg, str) or not arg for arg in command)
        or not isinstance(build.get("toolchain"), str)
        or not build["toolchain"].strip()
        or build.get("project") != project
        or build.get("project_input") != source["files"][project]
        or any(
            build.get(name) != source["sha256"]
            for name in ("source_sha256_before", "source_sha256_after")
        )
    ):
        raise PackageError(
            "runtime build did not succeed against the prepared source/project/toolchain"
        )
    expected = {
        name: identity(
            library_files["unity/" + name]
            if name == "ShaderConversion.Unity.dll"
            else library_files[name]
        )
        for name in RUNTIME_REFERENCES
    }
    if (
        build.get("sdk_references_before") != expected
        or build.get("sdk_references_after") != expected
    ):
        raise PackageError(
            "runtime build reference inputs do not match the selected converter/Core/Unity DLLs"
        )
    if build.get("outputs") != {
        "BeatShaderRuntime.dll": identity(
            runtime_files["Plugins/BeatShaderRuntime.dll"]
        )
    }:
        raise PackageError("runtime build output does not match the selected plugin")
    game = build.get("game_references_before")
    names = runtime_game_reference_paths(source_root, Path(), Path()).keys()
    if (
        not isinstance(game, dict)
        or game.keys() != names
        or game != build.get("game_references_after")
        or any(
            not isinstance(value, dict)
            or value.keys() != {"sha256", "size"}
            or not isinstance(value["sha256"], str)
            or re.fullmatch(r"[0-9a-f]{64}", value["sha256"]) is None
            or type(value["size"]) is not int
            or value["size"] < 0
            for value in game.values()
        )
    ):
        raise PackageError(
            "runtime build must retain every declared target game reference identity"
        )
    return evidence


def runtime_manifest(
    preparation: dict[str, object],
    evidence: dict[str, object],
    library_files: dict[str, bytes],
    runtime_files: dict[str, bytes],
    library_outputs: dict[str, bytes],
    source_root: Path,
) -> dict[str, object]:
    validate_runtime_evidence(
        evidence,
        preparation,
        library_files,
        runtime_files,
        library_outputs,
        source_root,
    )
    return {
        "schema": RUNTIME_PROVENANCE_SCHEMA,
        "preparation": preparation,
        "build_evidence": evidence,
        "package_inputs": {
            layout: {name: identity(data) for name, data in sorted(files.items())}
            for layout, files in (
                ("library", library_files),
                ("runtime", runtime_files),
            )
        },
    }


def build_provenance(args: argparse.Namespace, source_root: Path) -> Path:
    """Run the selected known project builds and retain receipts/logs on failure."""
    if args.source_dir is None:
        raise PackageError("--build-provenance requires an explicit fresh --source-dir")
    if any(
        value is not None
        for value in (args.provenance, args.build_receipt, args.output)
    ):
        raise PackageError(
            "--build-provenance cannot be combined with --provenance, --build-receipt or --output"
        )
    include_unity = args.unity_source_dir is not None
    include_runtime = getattr(args, "runtime_source_dir", None) is not None
    if include_runtime and (not include_unity or args.game_libs_dir is None):
        raise PackageError(
            "a runtime provenance build requires --unity-source-dir and --game-libs-dir"
        )
    if include_unity != (args.game_managed_dir is not None):
        raise PackageError(
            "an adapter provenance build requires both --unity-source-dir and --game-managed-dir"
        )
    game_managed = (
        checked_source_directory(args.game_managed_dir) if include_unity else None
    )
    game_libs = (
        checked_source_directory(args.game_libs_dir) if include_runtime else None
    )
    manifest_path = new_build_path(args.build_provenance)
    artifacts = new_build_path(manifest_path.with_name(manifest_path.name + ".build"))
    pure = new_build_path(args.source_dir)
    unity = new_build_path(args.unity_source_dir) if include_unity else None
    runtime = new_build_path(args.runtime_source_dir) if include_runtime else None
    directories = (
        [artifacts, pure]
        + ([unity] if unity is not None else [])
        + ([runtime] if runtime is not None else [])
    )
    for index, directory in enumerate(directories):
        if is_within(manifest_path, directory):
            raise PackageError(
                "build manifest must be outside the output/log directories"
            )
        for other in directories[index + 1 :]:
            if is_within(directory, other) or is_within(other, directory):
                raise PackageError("build output/log directories must not overlap")
        projects = (
            "ShaderConversion",
            "ShaderConversion.Core",
            "ShaderConversion.Unity",
        ) + (("RuntimeMod",) if include_runtime else ())
        for project_name in projects:
            project_directory = source_root / project_name
            if is_within(directory, project_directory):
                relative = directory.relative_to(project_directory)
                if not any(part in ("bin", "obj") for part in relative.parts):
                    raise PackageError(
                        "build outputs/logs inside source projects must be under bin or obj"
                    )
    if unity is not None:
        msbuild_path(pure)
        msbuild_path(game_managed)
    if runtime is not None:
        msbuild_path(unity)
        msbuild_path(game_libs)
    for directory in directories:
        directory.mkdir(parents=True)
    preparation = selected_preparation(source_root, include_unity, include_runtime)
    write_new_json(artifacts / "preparation.json", preparation)
    references = (
        game_reference_paths(source_root, game_managed) if include_unity else {}
    )
    runtime_references = (
        runtime_game_reference_paths(source_root, game_managed, game_libs)
        if include_runtime
        else {}
    )
    for path in list(references.values()) + list(runtime_references.values()):
        read_regular_file(path)
    version_log = artifacts / "toolchain.log"
    if run_logged(["dotnet", "--version"], source_root, version_log) != 0:
        raise PackageError(f"cannot determine effective .NET SDK; see {version_log}")
    versions = [
        line.strip()
        for line in read_regular_file(version_log)
        .decode("utf-8", errors="replace")
        .splitlines()
        if re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?", line.strip())
    ]
    if not versions:
        raise PackageError(
            f"effective .NET SDK version was not recognized; see {version_log}"
        )
    toolchain = versions[-1]
    evidence = {
        "schema": RUNTIME_EVIDENCE_SCHEMA if include_runtime else EVIDENCE_SCHEMA,
        "preparation_sha256": sha256(json_bytes(preparation)),
        "builds": {},
    }
    components = [
        ("library", "ShaderConversion/ShaderConversion.csproj", pure, LIBRARY_OUTPUTS)
    ]
    if unity is not None:
        components.append(
            (
                "unity",
                "ShaderConversion.Unity/ShaderConversion.Unity.csproj",
                unity,
                UNITY_BUILD_OUTPUTS,
            )
        )
    if runtime is not None:
        components.append(
            ("runtime", "RuntimeMod/BeatShaderRuntime.csproj", runtime, RUNTIME_OUTPUTS)
        )
    for component, project, output, names in components:
        validate_selected_preparation(
            preparation, source_root, include_unity, include_runtime
        )
        command = [
            "dotnet",
            "build",
            str(source_root / project),
            "--configuration",
            "Release",
            "--no-incremental",
            "--disable-build-servers",
            "--output",
            str(output),
            "-m:1",
            "-p:BuildInParallel=false",
            "-p:UseSharedCompilation=false",
            "-nodeReuse:false",
            "-p:EnableTargetingPackDownload=false",
            "-p:NuGetAudit=false",
        ]
        if args.no_restore:
            command.append("--no-restore")
        else:
            command.append("--ignore-failed-sources")
        entry = {
            "command": command,
            "toolchain": toolchain,
            "project": project,
            "project_input": identity(read_regular_file(source_root / project)),
            "source_sha256_before": source_snapshot(
                source_root, include_unity, include_runtime
            )["sha256"],
        }
        if component == "unity":
            command.extend(
                [
                    "-p:ShaderConversionReferenceDir=" + msbuild_path(pure),
                    "-p:GameManagedDir=" + msbuild_path(game_managed),
                ]
            )
            entry["library_references_before"] = {
                name: identity(read_regular_file(pure / name))
                for name in LIBRARY_REFERENCES
            }
            entry["game_references_before"] = {
                name: identity(read_regular_file(path))
                for name, path in references.items()
            }
        if component == "runtime":
            command.extend(
                [
                    "-p:ShaderConversionReferenceDir=" + msbuild_path(unity),
                    "-p:GameManagedDir=" + msbuild_path(game_managed),
                    "-p:GameLibsDir=" + msbuild_path(game_libs),
                ]
            )
            entry["sdk_references_before"] = {
                name: identity(read_regular_file(unity / name))
                for name in RUNTIME_REFERENCES
            }
            expected = {
                name: identity(
                    read_regular_file(
                        (unity if name == "ShaderConversion.Unity.dll" else pure) / name
                    )
                )
                for name in RUNTIME_REFERENCES
            }
            if entry["sdk_references_before"] != expected:
                raise PackageError(
                    "adapter output must contain the exact selected converter/Core/Unity DLLs for the runtime build"
                )
            entry["game_references_before"] = {
                name: identity(read_regular_file(path))
                for name, path in runtime_references.items()
            }
        log = artifacts / (component + ".log")
        entry["exit_code"] = run_logged(command, source_root, log)
        entry["log"] = identity(read_regular_file(log))
        entry["source_sha256_after"] = source_snapshot(
            source_root, include_unity, include_runtime
        )["sha256"]
        entry["outputs"] = {
            name: identity(read_regular_file(output / name))
            for name in names
            if (output / name).exists()
        }
        if component == "unity":
            entry["library_references_after"] = {
                name: identity(read_regular_file(pure / name))
                for name in LIBRARY_REFERENCES
            }
            entry["game_references_after"] = {
                name: identity(read_regular_file(path))
                for name, path in references.items()
            }
        if component == "runtime":
            entry["sdk_references_after"] = {
                name: identity(read_regular_file(unity / name))
                for name in RUNTIME_REFERENCES
            }
            entry["game_references_after"] = {
                name: identity(read_regular_file(path))
                for name, path in runtime_references.items()
            }
        if entry["exit_code"] == 0 and component != "runtime":
            entry["dependency_inputs"] = record_dependency_inputs(
                source_root, component, entry["outputs"]
            )
        write_new_json(artifacts / (component + ".json"), entry)
        if entry["exit_code"] != 0:
            raise PackageError(
                f"{component} build failed with exit code {entry['exit_code']}; see {log}"
            )
        if (
            component == "unity"
            and entry["game_references_before"] != entry["game_references_after"]
        ):
            raise PackageError(
                "target game reference assemblies changed during adapter build"
            )
        if (
            component == "runtime"
            and entry["game_references_before"] != entry["game_references_after"]
        ):
            raise PackageError(
                "target game reference assemblies changed during runtime build"
            )
        validate_selected_preparation(
            preparation, source_root, include_unity, include_runtime
        )
        evidence["builds"][component] = entry
    write_new_json(artifacts / "build-evidence.json", evidence)
    library_outputs = {name: read_regular_file(pure / name) for name in LIBRARY_OUTPUTS}
    files = read_package_files(
        pure, unity, source_root, library_outputs=library_outputs
    )
    if runtime is not None:
        runtime_files = runtime_package_files(files, runtime, source_root)
        manifest = runtime_manifest(
            preparation, evidence, files, runtime_files, library_outputs, source_root
        )
    else:
        manifest = completed_manifest(
            preparation, evidence, files, library_outputs, source_root
        )
    write_new_json(manifest_path, manifest)
    return manifest_path


def public_provenance(manifest: dict[str, object], files: dict[str, bytes]) -> bytes:
    def public_build(build: dict[str, object]) -> dict[str, object]:
        result = {
            name: build[name]
            for name in (
                "exit_code",
                "toolchain",
                "project",
                "project_input",
                "source_sha256_before",
                "source_sha256_after",
                "outputs",
                "library_references_before",
                "library_references_after",
                "game_references_before",
                "game_references_after",
                "log",
                "sdk_references_before",
                "sdk_references_after",
            )
            if name in build
        }
        if "dependency_inputs" not in build:
            return result
        inputs = build["dependency_inputs"]
        result["dependency_inputs"] = {
            "target": inputs["target"],
            "assets_manifest": inputs["assets_manifest"],
            "dependencies": {
                name: {
                    "package": dependency["package"],
                    "compile": dependency["compile"]["identity"],
                    "runtime": dependency["runtime"]["identity"],
                }
                for name, dependency in inputs["dependencies"].items()
            },
        }
        return result

    preparation = manifest["preparation"]
    builds = manifest["build_evidence"]["builds"]
    return json_bytes(
        {
            "schema": PROVENANCE_SCHEMA,
            "version": preparation["version"],
            "distribution_status": "local-review-candidate",
            "api_stability": "exploratory; the package version does not declare a stable contract",
            "manifest_sha256": sha256(json_bytes(manifest)),
            "source": preparation["source"],
            "package_tool": preparation["package_tool"],
            "builds": {
                component: public_build(build) for component, build in builds.items()
            },
            "package_inputs": {
                name: identity(data) for name, data in sorted(files.items())
            },
            "assurance": "Trusted build-producer assertion and exact input identities; not producer authentication, runtime admission or rendering proof.",
        }
    )


def validate_output_path(argument: Path | None, version: str) -> Path:
    if argument is None:
        output = OUTPUT_DIRECTORY / f"ShaderConversion-{version}-review-candidate.zip"
    elif argument.is_absolute():
        output = Path(os.path.abspath(argument))
    else:
        output = Path(os.path.abspath(REPOSITORY_ROOT / argument))

    if output.parent != OUTPUT_DIRECTORY:
        raise PackageError(f"output must be a direct child of {OUTPUT_DIRECTORY}")
    if output.suffix.lower() != ".zip" or output.name in ("", ".", ".."):
        raise PackageError("output must have a .zip filename")

    # Do not allow a symlink in the output path to redirect package creation.
    for directory in (REPOSITORY_ROOT / "work", OUTPUT_DIRECTORY):
        if directory.is_symlink():
            raise PackageError(f"output directory must not be a symlink: {directory}")
    if output.exists() or output.is_symlink():
        raise PackageError(f"refusing to overwrite existing output: {output}")
    return output


def checked_source_directory(argument: Path) -> Path:
    source = argument if argument.is_absolute() else REPOSITORY_ROOT / argument
    if source.is_symlink():
        raise PackageError(f"source directory must not be a symlink: {source}")
    try:
        source = source.resolve(strict=True)
    except (OSError, RuntimeError) as error:
        raise PackageError(
            f"cannot resolve source directory {source}: {error}"
        ) from error
    if not source.is_dir():
        raise PackageError(f"source path is not a directory: {source}")
    return source


MARKDOWN_LINK = re.compile(r"(?<!!)\[([^\]\r\n]+)\]\(([^)\s]+)\)")


def map_markdown_links(data: bytes, replace) -> bytes:
    """Handle the guides' inline links without interpreting their code examples."""
    lines: list[str] = []
    fence: str | None = None
    for line in data.decode("utf-8").splitlines(keepends=True):
        marker = re.match(r"^ {0,3}(`{3,}|~{3,})", line)
        if marker is not None:
            value = marker.group(1)
            if fence is None:
                fence = value
            elif value[0] == fence[0] and len(value) >= len(fence):
                fence = None
            lines.append(line)
        elif fence is None:
            lines.append(MARKDOWN_LINK.sub(replace, line))
        else:
            lines.append(line)
    return "".join(lines).encode("utf-8")


def package_guide(
    data: bytes,
    source_name: str,
    archive_name: str,
    shipped_sources: dict[str, str],
) -> bytes:
    def replace(match: re.Match[str]) -> str:
        label, target = match.groups()
        link = urlsplit(target)
        if link.scheme or link.netloc or not link.path:
            return match.group(0)
        if link.query:
            raise PackageError(
                f"source guide has an unsupported local query link: {source_name}: {target}"
            )
        source_target = posixpath.normpath(
            posixpath.join(posixpath.dirname(source_name), unquote(link.path))
        )
        destination = shipped_sources.get(source_target)
        if destination is None:
            reference = source_target + ("#" + link.fragment if link.fragment else "")
            return f"{label} (source tree reference `{reference}`)"
        relative = posixpath.relpath(
            destination, posixpath.dirname(archive_name) or "."
        )
        return (
            f"[{label}]({relative}"
            + ("#" + link.fragment if link.fragment else "")
            + ")"
        )

    return map_markdown_links(data, replace)


def validate_package_links(files: dict[str, bytes]) -> None:
    for name, data in files.items():
        if not name.endswith(".md"):
            continue

        def validate(match: re.Match[str]) -> str:
            target = match.group(2)
            link = urlsplit(target)
            if not link.scheme and not link.netloc and link.path:
                destination = posixpath.normpath(
                    posixpath.join(posixpath.dirname(name), unquote(link.path))
                )
                if link.query or destination not in files:
                    raise PackageError(
                        f"package guide has an unshipped local link: {name}: {target}"
                    )
            return match.group(0)

        map_markdown_links(data, validate)


def consumer_guide(include_unity: bool) -> bytes:
    if include_unity:
        setup = """The [Unity adapter](unity/README.md) in `unity/` targets .NET Framework
4.7.2 and Beat Saber 1.47.0 with Unity 6000.3.19f1, URP 17.3 and Direct3D 11.
The dependency DLLs at the root are from the adapter build. Its depth-copy
utility is embedded. Use the installed game's own Unity assemblies."""
        runtime = """For [prepared groups](unity/README.md#prepared-compatibility-groups),
start with the original archive. Preparation already runs conversion.
Borrow an available runtime provider or supply the adapter services.
Retain each registration and its source objects until cleanup drains.
The installable Beat Shader Runtime plugin is packaged separately."""
    else:
        setup = """This portable package includes the .NET Standard 2.0 dependency builds."""
        runtime = """For a consuming mod that needs camera or lighting services, use the
separate SDK with the Unity adapter and provide the matching runtime host."""
    return (
        CONSUMER_GUIDE.replace("{{UNITY_SETUP}}", setup)
        .replace("{{UNITY_RUNTIME}}", runtime)
        .encode("utf-8")
    )


def read_package_files(
    source: Path,
    unity_source: Path | None = None,
    source_root: Path = REPOSITORY_ROOT,
    *,
    library_outputs: dict[str, bytes] | None = None,
) -> dict[str, bytes]:
    files = (
        dict(library_outputs)
        if library_outputs is not None
        else {name: read_regular_file(source / name) for name in LIBRARY_OUTPUTS}
    )
    paths = package_source_paths(source_root, unity_source is not None)
    if unity_source is not None:
        for name in DEPENDENCY_OUTPUTS:
            paths[name] = unity_source / name
        for name in UNITY_OUTPUTS:
            paths["unity/" + name] = unity_source / name

    for archive_name, path in paths.items():
        files[archive_name] = read_regular_file(path)

    shipped_sources = {
        path.relative_to(source_root).as_posix(): archive_name
        for archive_name, path in paths.items()
        if is_within(path, source_root)
    }
    for archive_name, path in paths.items():
        if archive_name.endswith(".md"):
            files[archive_name] = package_guide(
                files[archive_name],
                path.relative_to(source_root).as_posix(),
                archive_name,
                shipped_sources,
            )
    files["README.md"] = consumer_guide(unity_source is not None)
    validate_package_links(files)
    return files


def package_source_paths(source_root: Path, include_unity: bool) -> dict[str, Path]:
    paths = {
        name: source_root / path.relative_to(REPOSITORY_ROOT)
        for name, path in OTHER_FILES.items()
    }
    paths["CONVERSION-GUIDE.md"] = source_root / "ShaderConversion" / "README.md"
    if include_unity:
        paths["unity/README.md"] = source_root / "ShaderConversion.Unity" / "README.md"
        paths["unity/Assets/PackRawDepthSlice.shader"] = (
            source_root
            / "ShaderConversion.Unity"
            / "Assets"
            / "PackRawDepthSlice.shader"
        )

    return paths


def verify_archive(path: Path) -> None:
    with zipfile.ZipFile(path) as archive:
        members = archive.infolist()
        names = {member.filename for member in members}
        if len(names) != len(members) or "PROVENANCE.json" not in names:
            raise PackageError(
                "archive must contain one copy of each member and a provenance record"
            )
        provenance = read_json_object(
            archive.read("PROVENANCE.json"), "PROVENANCE.json"
        )
        schema = provenance.get("schema")
        layout = provenance.get("layout", "library")
        if (
            (schema == PROVENANCE_SCHEMA and layout != "library")
            or (
                schema == RUNTIME_PROVENANCE_SCHEMA
                and layout not in ("library", "runtime")
            )
            or schema not in (PROVENANCE_SCHEMA, RUNTIME_PROVENANCE_SCHEMA)
        ):
            raise PackageError("unknown package provenance schema or layout")
        builds = provenance.get("builds")
        if not isinstance(builds, dict) or set(builds) not in (
            {"library"},
            {"library", "unity"},
            {"library", "unity", "runtime"},
        ):
            raise PackageError("archive provenance has an invalid build set")
        if (schema == RUNTIME_PROVENANCE_SCHEMA) != ("runtime" in builds):
            raise PackageError("archive layout does not match its build set")

        include_unity = "unity" in builds
        expected = (
            set(LIBRARY_OUTPUTS)
            | package_source_paths(Path(), include_unity).keys()
            | {"README.md"}
        )
        if include_unity:
            expected.update("unity/" + name for name in UNITY_OUTPUTS)
        if layout == "runtime":
            expected = {runtime_member_name(name) for name in expected}
            expected.update("Plugins/" + name for name in RUNTIME_OUTPUTS)
        if names != expected | {"PROVENANCE.json"}:
            raise PackageError(
                "archive members do not match the selected package layout"
            )
        if any(
            stat.S_IFMT(member.external_attr >> 16) not in (0, stat.S_IFREG)
            for member in members
        ):
            raise PackageError("archive contains a non-regular file")

        identities = provenance.get("package_inputs")
        if not isinstance(identities, dict) or identities.keys() != expected:
            raise PackageError(
                "package input list does not match the selected package layout"
            )
        guides = dict.fromkeys(names, b"")
        for name in sorted(expected):
            data = archive.read(name)
            if identities[name] != identity(data):
                raise PackageError(
                    f"archive member does not match its recorded size and hash: {name}"
                )
            if name.endswith(".md"):
                guides[name] = data
        validate_package_links(guides)


def write_archive(output: Path, files: dict[str, bytes]) -> None:
    temporary_name: str | None = None
    try:
        file_descriptor, temporary_name = tempfile.mkstemp(
            prefix=f".{output.name}.", suffix=".tmp", dir=OUTPUT_DIRECTORY
        )
        with os.fdopen(file_descriptor, "w+b") as stream:
            with zipfile.ZipFile(stream, "w", allowZip64=True) as archive:
                archive.comment = b""
                for name in sorted(files):
                    info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                    # Stored entries avoid zlib-version differences in the ZIP bytes.
                    info.compress_type = zipfile.ZIP_STORED
                    info.create_system = 3
                    info.external_attr = (stat.S_IFREG | 0o644) << 16
                    info.internal_attr = 0
                    info.flag_bits = 0
                    info.extra = b""
                    info.comment = b""
                    archive.writestr(
                        info,
                        files[name],
                        compress_type=zipfile.ZIP_STORED,
                    )

        os.chmod(temporary_name, 0o644)
        # Linking the completed archive into place is atomic and cannot replace
        # a file another process created after the earlier validation.
        os.link(temporary_name, output)
    except FileExistsError as error:
        raise PackageError(
            f"refusing to overwrite existing output: {output}"
        ) from error
    except OSError as error:
        raise PackageError(f"cannot create output archive {output}: {error}") from error
    finally:
        if temporary_name is not None:
            try:
                os.unlink(temporary_name)
            except FileNotFoundError:
                pass


def runtime_public_provenance(
    manifest: dict[str, object],
    files: dict[str, bytes],
    layout: str,
) -> bytes:
    public = json.loads(public_provenance(manifest, files))
    public["schema"] = RUNTIME_PROVENANCE_SCHEMA
    public["layout"] = layout
    public["coherent_package_inputs"] = manifest["package_inputs"]
    return json_bytes(public)


def runtime_main(args: argparse.Namespace, source_root: Path) -> int:
    if args.unity_source_dir is None:
        raise PackageError("the runtime component requires --unity-source-dir")
    if args.build_provenance is not None:
        manifest_path = build_provenance(args, source_root)
        print(f"Built and recorded {manifest_path}; no archive created")
        return 0
    if (
        args.game_managed_dir is not None
        or args.game_libs_dir is not None
        or args.no_restore
    ):
        raise PackageError(
            "--game-managed-dir, --game-libs-dir and --no-restore require --build-provenance"
        )
    if args.prepare_provenance is not None:
        if any(
            value is not None
            for value in (args.provenance, args.build_receipt, args.output)
        ):
            raise PackageError(
                "preparation cannot be combined with --provenance, --build-receipt or --output"
            )
        write_new_json(args.prepare_provenance, runtime_preparation(source_root))
        print(
            f"Prepared {args.prepare_provenance}; record actual builds before completing provenance"
        )
        return 0
    if args.provenance is None:
        raise PackageError(
            "--provenance is required; prepare and record successful builds before packaging"
        )
    if args.complete_provenance is None and args.build_receipt is not None:
        raise PackageError("--build-receipt requires --complete-provenance")
    if args.complete_provenance is not None and (
        args.build_receipt is None or args.output is not None
    ):
        raise PackageError(
            "completion requires --build-receipt and cannot be combined with --output"
        )
    source = checked_source_directory(
        args.source_dir
        if args.source_dir is not None
        else REPOSITORY_ROOT / "ShaderConversion/bin/Release/netstandard2.0"
    )
    unity = checked_source_directory(args.unity_source_dir)
    runtime = checked_source_directory(args.runtime_source_dir)
    library_outputs = {
        name: read_regular_file(source / name) for name in LIBRARY_OUTPUTS
    }
    library_files = read_package_files(
        source, unity, source_root, library_outputs=library_outputs
    )
    runtime_files = runtime_package_files(library_files, runtime, source_root)
    if args.complete_provenance is not None:
        preparation = validate_selected_preparation(
            read_json(args.complete_provenance), source_root, True, True
        )
        manifest = runtime_manifest(
            preparation,
            read_json(args.build_receipt),
            library_files,
            runtime_files,
            library_outputs,
            source_root,
        )
        write_new_json(args.provenance, manifest)
        print(f"Completed {args.provenance}; no archive created")
        return 0
    manifest = read_json(args.provenance)
    if manifest.get("schema") != RUNTIME_PROVENANCE_SCHEMA:
        raise PackageError(f"expected provenance schema {RUNTIME_PROVENANCE_SCHEMA}")
    preparation = validate_selected_preparation(
        manifest.get("preparation"), source_root, True, True
    )
    expected = runtime_manifest(
        preparation,
        manifest.get("build_evidence"),
        library_files,
        runtime_files,
        library_outputs,
        source_root,
    )
    if manifest != expected:
        raise PackageError(
            "package inputs do not match the completed coherent runtime build manifest"
        )
    selected = args.output
    if selected is None and args.layout == "runtime":
        selected = (
            OUTPUT_DIRECTORY
            / f"BeatShaderRuntime-{preparation['version']}-review-candidate.zip"
        )
    output = validate_output_path(selected, preparation["version"])
    if any(is_within(output, directory) for directory in (source, unity, runtime)):
        raise PackageError("output archive cannot be inside a source directory")
    files = dict(library_files if args.layout == "library" else runtime_files)
    files["PROVENANCE.json"] = runtime_public_provenance(manifest, files, args.layout)
    OUTPUT_DIRECTORY.mkdir(parents=True, exist_ok=True)
    write_archive(output, files)
    print(f"Created {output}")
    print(f"SHA256 {sha256(output.read_bytes())}  {output.name}")
    for name in sorted(files):
        print(f"SHA256 {sha256(files[name])}  {name}")
    return 0


def main() -> int:
    args = parse_arguments()
    try:
        if args.verify_archive is not None:
            if (
                any(
                    value is not None
                    for value in (
                        args.source_dir,
                        args.unity_source_dir,
                        args.provenance,
                        args.runtime_source_dir,
                        args.game_managed_dir,
                        args.game_libs_dir,
                        args.build_receipt,
                        args.output,
                    )
                )
                or args.no_restore
                or args.layout != "library"
                or args.source_root != REPOSITORY_ROOT
            ):
                raise PackageError(
                    "--verify-archive accepts an archive path without build or package options"
                )
            try:
                verify_archive(args.verify_archive)
            except (
                zipfile.BadZipFile,
                NotImplementedError,
                RuntimeError,
                UnicodeError,
            ) as error:
                raise PackageError(f"cannot verify archive: {error}") from error
            print(f"Verified {args.verify_archive}")
            return 0
        include_unity = args.unity_source_dir is not None
        source_root = checked_source_directory(args.source_root)
        if args.game_libs_dir is not None and args.runtime_source_dir is None:
            raise PackageError("--game-libs-dir requires the runtime component")
        if args.layout == "runtime" and args.runtime_source_dir is None:
            raise PackageError("the runtime layout requires --runtime-source-dir")
        if args.runtime_source_dir is not None:
            return runtime_main(args, source_root)
        if args.build_provenance is not None:
            manifest_path = build_provenance(args, source_root)
            print(f"Built and recorded {manifest_path}; no archive created")
            return 0
        if args.game_managed_dir is not None or args.no_restore:
            raise PackageError(
                "--game-managed-dir and --no-restore require --build-provenance"
            )
        if args.prepare_provenance is not None:
            if any(
                value is not None
                for value in (args.provenance, args.build_receipt, args.output)
            ):
                raise PackageError(
                    "preparation cannot be combined with --provenance, --build-receipt or --output"
                )
            write_new_json(
                args.prepare_provenance, prepare_provenance(source_root, include_unity)
            )
            print(
                f"Prepared {args.prepare_provenance}; record actual builds before completing provenance"
            )
            return 0
        if args.provenance is None:
            raise PackageError(
                "--provenance is required; prepare and record successful builds before packaging"
            )
        if args.complete_provenance is None and args.build_receipt is not None:
            raise PackageError("--build-receipt requires --complete-provenance")
        if args.complete_provenance is not None and (
            args.build_receipt is None or args.output is not None
        ):
            raise PackageError(
                "completion requires --build-receipt and cannot be combined with --output"
            )
        source = checked_source_directory(
            args.source_dir
            if args.source_dir is not None
            else REPOSITORY_ROOT / "ShaderConversion/bin/Release/netstandard2.0"
        )
        unity_source = (
            checked_source_directory(args.unity_source_dir)
            if args.unity_source_dir is not None
            else None
        )
        library_outputs = {
            name: read_regular_file(source / name) for name in LIBRARY_OUTPUTS
        }
        files = read_package_files(
            source, unity_source, source_root, library_outputs=library_outputs
        )
        if args.complete_provenance is not None:
            preparation = validate_preparation(
                read_json(args.complete_provenance), source_root, include_unity
            )
            manifest = completed_manifest(
                preparation,
                read_json(args.build_receipt),
                files,
                library_outputs,
                source_root,
            )
            write_new_json(args.provenance, manifest)
            print(f"Completed {args.provenance}; no archive created")
            return 0
        manifest = read_json(args.provenance)
        if manifest.get("schema") != PROVENANCE_SCHEMA:
            raise PackageError(f"expected provenance schema {PROVENANCE_SCHEMA}")
        preparation = validate_preparation(
            manifest.get("preparation"), source_root, include_unity
        )
        validate_build_evidence(
            manifest.get("build_evidence"),
            preparation,
            files,
            library_outputs,
            source_root,
        )
        if manifest.get("package_inputs") != {
            name: identity(data) for name, data in sorted(files.items())
        }:
            raise PackageError(
                "package inputs do not match the completed build manifest"
            )
        output = validate_output_path(args.output, preparation["version"])
        if is_within(output, source) or (
            unity_source is not None and is_within(output, unity_source)
        ):
            raise PackageError("output archive cannot be inside a source directory")
        files["PROVENANCE.json"] = public_provenance(manifest, files)

        OUTPUT_DIRECTORY.mkdir(parents=True, exist_ok=True)
        write_archive(output, files)
    except PackageError as error:
        print(f"package_library.py: error: {error}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        print(
            "package_library.py: interrupted; any build outputs/logs were retained",
            file=sys.stderr,
        )
        return 130
    except OSError as error:
        print(
            f"package_library.py: error: cannot access input/output: {error}",
            file=sys.stderr,
        )
        return 2

    print(f"Created {output}")
    print(f"SHA256 {hashlib.sha256(output.read_bytes()).hexdigest()}  {output.name}")
    for name in sorted(files):
        print(f"SHA256 {hashlib.sha256(files[name]).hexdigest()}  {name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

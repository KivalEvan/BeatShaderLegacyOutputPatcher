"""Prepare an external-folder gallery for the separate development preview mod."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import uuid

import UnityPy

from preview_in_game import DEFAULT_GAME


def prepare(folders, game, activate=False, child=None):
    game = game.resolve(strict=True)
    if not (game / "Beat Saber.exe").is_file():
        raise ValueError("The game directory does not contain Beat Saber.exe")
    inputs = []
    for folder in folders:
        folder = folder.resolve(strict=True)
        for source in sorted(folder.iterdir()):
            if not source.is_file():
                continue
            with source.open("rb") as stream:
                if stream.read(8) == b"UnityFS\0":
                    inputs.append(source)
    if not 1 <= len(inputs) <= 32:
        raise ValueError(
            "Select folders containing 1–32 UnityFS bundles for one gallery"
        )
    prepared, cab_names = [], set()
    for source in inputs:
        environment = UnityPy.load(str(source))
        names = {obj.assets_file.name for obj in environment.objects}
        if names & cab_names:
            raise ValueError("Selected bundles share a CAB identity: " + source.name)
        cab_names.update(names)
        prefabs = []
        for obj in environment.objects:
            if obj.type.name != "AssetBundle":
                continue
            for address, entry in obj.read_typetree()["m_Container"]:
                pointer = entry["asset"]
                target = (
                    obj.assets_file.objects.get(pointer["m_PathID"])
                    if pointer["m_FileID"] == 0
                    else None
                )
                if target is not None and target.type.name == "GameObject":
                    prefabs.append((address, target))
        if len(prefabs) != 1:
            raise ValueError(
                "Expected one prefab address for folder preview: " + source.name
            )
        label = source.stem
        if len(label) > 100 or any(
            ord(character) < 32 or character in "<>" for character in label
        ):
            raise ValueError(
                "The filename cannot be used as a plain-text gallery label: "
                + source.name
            )
        address, prefab = prefabs[0]
        objects = prefab.assets_file.objects
        transforms = [
            objects[pointer["component"]["m_PathID"]]
            for pointer in prefab.read_typetree()["m_Component"]
            if pointer["component"]["m_FileID"] == 0
            and objects[pointer["component"]["m_PathID"]].type.name == "Transform"
        ]
        if len(transforms) != 1:
            raise ValueError("Expected one prefab root Transform: " + source.name)
        child_names = []
        for pointer in transforms[0].read_typetree()["m_Children"]:
            if pointer["m_FileID"] != 0:
                raise ValueError("Prefab child Transform is external: " + source.name)
            game_object = objects[pointer["m_PathID"]].read_typetree()["m_GameObject"]
            if game_object["m_FileID"] != 0:
                raise ValueError("Prefab child GameObject is external: " + source.name)
            child_names.append(
                objects[game_object["m_PathID"]].read_typetree()["m_Name"]
            )
        saber_pair = child is None and all(
            child_names.count(name) == 1 for name in ("LeftSaber", "RightSaber")
        )
        prepared.append((source, address, label, saber_pair))
    identifier = "folder_" + uuid.uuid4().hex
    state = game / "UserData/AssetBundlePreview"
    staged = state / "folder-bundles" / identifier
    staged.mkdir(parents=True, exist_ok=False)
    items, manifest = [], []
    for index, (source, address, label, saber_pair) in enumerate(prepared):
        destination = staged / f"{index:02d}.bundle"
        shutil.copyfile(source, destination)
        source_hash = hashlib.sha256(source.read_bytes()).hexdigest()
        if hashlib.sha256(destination.read_bytes()).hexdigest() != source_hash:
            raise ValueError("Staged bytes differ from the input: " + source.name)
        item = {
            "label": label,
            "status": "Original: SPI unconverted",
            "bundlePath": destination.relative_to(game).as_posix(),
            "assetAddress": address,
            "wholePrefab": child is None and not saber_pair,
            "convertShaders": True,
            "scale": 1,
        }
        if child is not None:
            item["childName"] = child
        if saber_pair:
            item["saberPair"] = True
            item["rotationEuler"] = [-90, 0, 0]
        items.append(item)
        manifest.append(
            {
                "source": str(source),
                "sha256": source_hash,
                "prefabAddress": address,
                "saberPair": saber_pair,
            }
        )
    configuration = {
        "id": identifier,
        "radius": 3.5,
        "spacingDegrees": 12.5,
        "size": 0.65,
        "items": items,
    }
    destination = state / ("gallery.json" if activate else "folder-gallery.json")
    if activate and destination.exists():
        backup = state / (identifier + ".previous-gallery.json")
        shutil.copyfile(destination, backup)
    temporary = state / (identifier + ".tmp")
    temporary.write_text(json.dumps(configuration, indent=2) + "\n", encoding="utf-8")
    os.replace(temporary, destination)
    return {
        "id": identifier,
        "configuration": str(destination),
        "active": activate,
        "items": manifest,
        "coloring": "Authored material colors are preserved; the converter has no coloring behavior.",
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folders", type=Path, nargs="+")
    parser.add_argument("--game-dir", type=Path, default=DEFAULT_GAME)
    parser.add_argument(
        "--activate",
        action="store_true",
        help="Replace the active gallery after saving a backup",
    )
    parser.add_argument(
        "--child",
        help="Select a direct prefab child; otherwise show separate saber roots when present, or the complete prefab",
    )
    arguments = parser.parse_args()
    try:
        result = prepare(
            arguments.folders, arguments.game_dir, arguments.activate, arguments.child
        )
    except (OSError, ValueError) as error:
        parser.exit(2, "Folder preview preparation failed: " + str(error) + "\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

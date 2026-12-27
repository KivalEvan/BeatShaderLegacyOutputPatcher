"""Read legacy note-color metadata without changing the bundle or its scripts."""

import math

import UnityPy


MAX_FLOAT32 = 3.4028234663852886e38


def preview_coloring(bundle, child_name, color=None):
    """Return runtime color targets and source metadata for one prefab child.

    Targets use child indices, so duplicate object names are not ambiguous.
    Missing runtime CustomNotes components do not erase their serialized markers.
    """
    environment = UnityPy.load(str(bundle))
    containers = [o for o in environment.objects if o.type.name == "AssetBundle"]
    if len(containers) != 1:
        raise ValueError("Color setup requires one AssetBundle container")
    container = containers[0]
    objects = container.assets_file.objects

    def local(pointer):
        if pointer["m_FileID"] != 0 or pointer["m_PathID"] not in objects:
            raise ValueError("Color setup cannot resolve an external or missing object")
        return objects[pointer["m_PathID"]]

    addresses = container.read_typetree()["m_Container"]
    matches = [
        entry["asset"]
        for address, entry in addresses
        if address == "assets/_customnote.prefab"
    ]
    if len(matches) != 1:
        raise ValueError("Color setup requires assets/_customnote.prefab")
    root = local(matches[0])

    def components(game_object):
        return [
            local(item["component"])
            for item in game_object.read_typetree()["m_Component"]
        ]

    def transform(game_object):
        matches = [o for o in components(game_object) if o.type.name == "Transform"]
        if len(matches) != 1:
            raise ValueError("Color setup requires a single Transform per GameObject")
        return matches[0].read_typetree()

    def scripts(game_object):
        result = {}
        for component in components(game_object):
            if component.type.name != "MonoBehaviour":
                continue
            tree = component.read_typetree()
            script = local(tree["m_Script"]).read_typetree()
            if script["m_Namespace"] == "CustomNotes":
                name = script["m_ClassName"]
                if name in result:
                    raise ValueError("Duplicate CustomNotes component: " + name)
                result[name] = tree
        return result

    descriptor = scripts(root).get("NoteDescriptor")
    if descriptor is None:
        raise ValueError(
            "Color setup requires the serialized CustomNotes.NoteDescriptor"
        )
    uses_color = descriptor.get("UsesNoteColor", False)
    strength = float(descriptor.get("NoteColorStrength", 1.0))
    if not math.isfinite(strength) or strength < 0:
        raise ValueError("NoteColorStrength must be a finite, nonnegative number")
    if color is None:
        color = (0.0, 0.6, 1.0, 1.0) if "Right" in child_name else (0.85, 0.0, 0.0, 1.0)
        if child_name == "NoteBomb":
            color = (0.6, 0.6, 0.6, 1.0)
    if len(color) != 4 or any(
        not math.isfinite(v) or not 0 <= v <= MAX_FLOAT32 for v in color
    ):
        raise ValueError(
            "Preview color requires four finite, nonnegative float32 RGBA values"
        )
    # CustomNotes Utils.ColorizeCustomNote scales the whole Color, including alpha.
    rgba = [v * strength for v in color]
    if any(not math.isfinite(v) or v > MAX_FLOAT32 for v in rgba):
        raise ValueError("NoteColorStrength makes the preview color exceed float32")
    selected = []
    for child in transform(root)["m_Children"]:
        game_object = local(local(child).read_typetree()["m_GameObject"])
        if game_object.read_typetree()["m_Name"] == child_name:
            selected.append(game_object)
    if len(selected) != 1:
        raise ValueError(
            "Color setup requires a unique direct prefab child: " + child_name
        )
    targets, preserved, visited = [], [], set()

    def visit(game_object, path):
        if game_object.path_id in visited:
            raise ValueError("Repeated GameObject in color-target hierarchy")
        visited.add(game_object.path_id)
        fixed = "DisableNoteColorOnGameobject" in scripts(game_object)
        if fixed:
            preserved.append(path)
        if (
            uses_color
            and not fixed
            and any(
                o.type.name
                in ("MeshRenderer", "SkinnedMeshRenderer", "ParticleSystemRenderer")
                for o in components(game_object)
            )
        ):
            targets.append(path)
        for index, child in enumerate(transform(game_object)["m_Children"]):
            visit(local(local(child).read_typetree()["m_GameObject"]), path + [index])

    visit(selected[0], [])
    return {
        "request": {"noteColor": rgba, "colorTargets": targets} if uses_color else {},
        "source": {
            "mode": "serialized-note-color-metadata",
            "usesNoteColor": bool(uses_color),
            "noteColorStrength": strength,
            "requestedColor": list(color),
            "appliedColor": rgba if uses_color else None,
            "colorTargets": targets,
            "preservedColorPaths": preserved,
            "colorSpace": "RGBA preview values; not the active game's color scheme",
        },
    }

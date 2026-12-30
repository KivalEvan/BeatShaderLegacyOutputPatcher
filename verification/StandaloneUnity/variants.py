"""Inventory stored D3D11 stereo selectors without loading the bundle in Unity."""
import argparse
from collections import Counter
import json
from pathlib import Path

import UnityPy

from build import digest

STAGES = ("progVertex", "progFragment", "progGeometry", "progHull", "progDomain")
STEREO = ("UNITY_SINGLE_PASS_STEREO", "STEREO_INSTANCING_ON", "STEREO_MULTIVIEW_ON",
          "STEREO_CUBEMAP_RENDER_ON")


def records(stage):
    yield from stage.get("m_SubPrograms", ())
    for group in stage.get("m_PlayerSubPrograms", ()):
        yield from group


def selectors(shader):
    # 2021+ player records reference shader-wide keyword names. In older
    # formats, keyword and local/global indices refer to the pass name table.
    names = dict(enumerate(shader.get("m_KeywordNames", ())))
    for sub_index, sub in enumerate(shader["m_SubShaders"]):
        for pass_index, render_pass in enumerate(sub["m_Passes"]):
            table = names or {i: name for name, i in render_pass.get("m_NameIndices", ())}
            stages = {}
            for key in STAGES:
                counts = Counter()
                for item in records(render_pass.get(key, {})):
                    if not 15 <= item["m_GpuProgramType"] <= 22:
                        continue
                    indices = [i for field in ("m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices")
                               for i in item.get(field, ())]
                    if any(i not in table for i in indices):
                        counts["unresolved index"] += 1
                        continue
                    keywords = {table[i] for i in indices}
                    label = "+".join(flag for flag in STEREO if flag in keywords)
                    counts[label or "no stereo selector"] += 1
                if counts:
                    stages[key] = counts
            yield dict(subshader=sub_index, index=pass_index, kind=render_pass["m_Type"],
                       name=render_pass.get("m_Name", ""), stages=stages)


def inventory(path):
    env = UnityPy.load(str(path))
    versions, types, totals, shaders = set(), Counter(), Counter(), []
    for obj in env.objects:
        versions.add(obj.assets_file.unity_version)
        types[obj.type.name] += 1
        if obj.class_id != 48:
            continue
        shader = obj.read_typetree()["m_ParsedForm"]
        passes = list(selectors(shader))
        for p in passes:
            for counts in p["stages"].values():
                totals.update(counts)
        shaders.append(dict(member=obj.assets_file.name, pathID=str(obj.path_id),
                            name=shader["m_Name"], passes=passes))
    if not versions:
        raise ValueError(f"No readable serialized objects in {path}")
    return dict(sha256=digest(path), serializedVersions=sorted(versions), types=types, d3d11StageRecords=totals,
                shaders=sorted(shaders, key=lambda x: (x["member"], x["pathID"])))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    args = parser.parse_args()
    print(json.dumps(inventory(args.bundle), indent=2))

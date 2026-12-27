#!/usr/bin/env python3
"""Expand opt-in immutable evidence in a preview diagnostic JSON report.

Usage: python tools/expand_preview_report.py INPUT OUTPUT

Reports without a top-level ``$diagnosticEvidence`` field are copied byte for
byte. Normalized reports use the AssetBundlePreview.ImmutableEvidence/1
manifest; only the listed RFC 6901 paths are expanded. Definition IDs are
writer-side SHA256 identities, not authenticity checks, so this reader does not
rehash parsed values. INPUT is parsed fully into memory; expanded JSON is
streamed so repeated definitions are not deep-copied in memory.
"""

import argparse
import json
import math
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import tempfile


EVIDENCE_FIELD = "$diagnosticEvidence"
REFERENCE_FIELD = "$diagnosticReference"
EVIDENCE_FORMAT = "AssetBundlePreview.ImmutableEvidence/1"
ID_PATTERN = re.compile(r"[0-9a-f]{64}\Z")


class ReportError(ValueError):
    """The input report or immutable-evidence manifest is invalid."""


class JsonNumber(str):
    """A parsed number token whose spelling must survive report expansion."""


class JsonObject(dict):
    """Parsed object that remembers duplicate member names for schema checks."""

    def __init__(self, pairs):
        super().__init__()
        self.duplicate_names = set()
        for name, value in pairs:
            if name in self:
                self.duplicate_names.add(name)
            self[name] = value


class PathNode:
    """One node in the small trie of manifest occurrence paths."""

    __slots__ = ("children", "definition_id")

    def __init__(self):
        self.children = {}
        self.definition_id = None


def _reject_constant(token):
    raise ReportError("Non-JSON numeric constant: " + token)


def load_report(path):
    """Load UTF-8 JSON while preserving number tokens and duplicate-name data."""
    with Path(path).open("r", encoding="utf-8") as source:
        try:
            return json.load(
                source,
                parse_int=JsonNumber,
                parse_float=JsonNumber,
                parse_constant=_reject_constant,
                object_pairs_hook=JsonObject,
            )
        except json.JSONDecodeError as error:
            raise ReportError("Invalid JSON: " + str(error)) from error


def _check_unique_names(value):
    if isinstance(value, JsonObject):
        if value.duplicate_names:
            duplicate = sorted(value.duplicate_names)[0]
            raise ReportError("Duplicate JSON object member: " + duplicate)
        for child in value.values():
            _check_unique_names(child)
    elif isinstance(value, list):
        for child in value:
            _check_unique_names(child)


def _decode_pointer(pointer):
    if not isinstance(pointer, str) or not pointer.startswith("/"):
        raise ReportError("Occurrence path must be a non-root RFC 6901 pointer")
    tokens = []
    for encoded in pointer[1:].split("/"):
        decoded = []
        index = 0
        while index < len(encoded):
            char = encoded[index]
            if char != "~":
                decoded.append(char)
                index += 1
                continue
            if index + 1 >= len(encoded) or encoded[index + 1] not in "01":
                raise ReportError("Malformed RFC 6901 escape in path: " + pointer)
            decoded.append("~" if encoded[index + 1] == "0" else "/")
            index += 2
        tokens.append("".join(decoded))
    if tokens[0] == EVIDENCE_FIELD:
        raise ReportError("Occurrence paths cannot point into diagnostic metadata")
    return tuple(tokens)


def _lookup_pointer(root, tokens, pointer):
    current = root
    for token in tokens:
        if isinstance(current, dict):
            if token not in current:
                raise ReportError("Unknown occurrence path: " + pointer)
            current = current[token]
        elif isinstance(current, list):
            if (
                not token
                or (token != "0" and token.startswith("0"))
                or not token.isascii()
                or not token.isdecimal()
            ):
                raise ReportError("Invalid array index in occurrence path: " + pointer)
            try:
                index = int(token)
            except ValueError as error:
                raise ReportError("Invalid array index in occurrence path: " + pointer) from error
            if index >= len(current):
                raise ReportError("Unknown occurrence path: " + pointer)
            current = current[index]
        else:
            raise ReportError("Unknown occurrence path: " + pointer)
    return current


def validate_report(report):
    """Validate a normalized report and return its expansion plan, or None.

    The parsed input is never modified. Reports without opt-in evidence need no
    expansion and return None. Manifest paths are unique, non-overlapping,
    resolve against the original report, and must point to their exact marker.
    """
    if not isinstance(report, dict) or EVIDENCE_FIELD not in report:
        return None
    _check_unique_names(report)
    evidence = report[EVIDENCE_FIELD]
    if not isinstance(evidence, dict) or set(evidence) != {
        "format",
        "definitions",
        "occurrences",
    }:
        raise ReportError("Invalid diagnostic evidence schema")
    if evidence["format"] != EVIDENCE_FORMAT:
        raise ReportError("Unsupported diagnostic evidence format")

    definitions = evidence["definitions"]
    if not isinstance(definitions, dict):
        raise ReportError("Diagnostic definitions must be an object")
    for definition_id in definitions:
        if not isinstance(definition_id, str) or ID_PATTERN.fullmatch(definition_id) is None:
            raise ReportError("Invalid diagnostic definition id")

    occurrences = evidence["occurrences"]
    if not isinstance(occurrences, list):
        raise ReportError("Diagnostic occurrences must be an array")
    parsed = []
    paths = set()
    for occurrence in occurrences:
        if not isinstance(occurrence, dict) or set(occurrence) != {"path", "definition"}:
            raise ReportError("Invalid diagnostic occurrence schema")
        pointer = occurrence["path"]
        definition_id = occurrence["definition"]
        if type(definition_id) is not str or definition_id not in definitions:
            raise ReportError("Occurrence references a missing definition")
        tokens = _decode_pointer(pointer)
        if tokens in paths:
            raise ReportError("Duplicate diagnostic occurrence path: " + pointer)
        paths.add(tokens)
        parsed.append((pointer, tokens, definition_id))

    for pointer, tokens, _ in parsed:
        for prefix_length in range(1, len(tokens)):
            if tokens[:prefix_length] in paths:
                raise ReportError("Overlapping diagnostic occurrence paths: " + pointer)

    path_root = PathNode()
    for pointer, tokens, definition_id in parsed:
        marker = _lookup_pointer(report, tokens, pointer)
        if (
            not isinstance(marker, dict)
            or set(marker) != {REFERENCE_FIELD}
            or type(marker[REFERENCE_FIELD]) is not str
            or marker[REFERENCE_FIELD] != definition_id
        ):
            raise ReportError("Occurrence marker does not match manifest path: " + pointer)
        node = path_root
        for token in tokens:
            node = node.children.setdefault(token, PathNode())
        node.definition_id = definition_id
    return {"definitions": definitions, "path_root": path_root}


def _string_json(value):
    return json.dumps(value, ensure_ascii=True, separators=(",", ":"))


def write_expanded_report(report, destination):
    """Validate and stream compact JSON to a text stream; return whether expanded.

    Immutable definitions are emitted directly from the parsed tree without
    cloning. Nested reference-looking values inside definitions stay literal.
    """
    plan = validate_report(report)
    _stream_report(report, destination, plan)
    return plan is not None


def _stream_report(report, destination, plan):
    """Write a parsed report using an optional, previously validated plan."""
    definitions = plan["definitions"] if plan else {}
    path_root = plan["path_root"] if plan else None
    strip_metadata = plan is not None
    stack = [("value", report, path_root, strip_metadata, True)]
    while stack:
        task = stack.pop()
        kind = task[0]
        if kind == "string":
            destination.write(_string_json(task[1]))
            continue
        if kind == "object_next":
            _, members, node, strip, is_root, first = task
            for key, child in members:
                if strip and is_root and key == EVIDENCE_FIELD:
                    continue
                if not isinstance(key, str):
                    raise ReportError("JSON object member names must be strings")
                if not first:
                    destination.write(",")
                destination.write(_string_json(key))
                destination.write(":")
                child_node = node.children.get(key) if node is not None else None
                stack.append(("object_next", members, node, strip, is_root, False))
                stack.append(("value", child, child_node, strip, False))
                break
            else:
                destination.write("}")
            continue
        if kind == "array_next":
            _, values, node, strip, first = task
            try:
                index, child = next(values)
            except StopIteration:
                destination.write("]")
                continue
            if not first:
                destination.write(",")
            child_node = node.children.get(str(index)) if node is not None else None
            stack.append(("array_next", values, node, strip, False))
            stack.append(("value", child, child_node, strip, False))
            continue
        _, value, node, strip, is_root = task
        if node is not None and node.definition_id is not None:
            stack.append(("value", definitions[node.definition_id], None, strip, False))
            continue
        if value is None:
            destination.write("null")
        elif value is True:
            destination.write("true")
        elif value is False:
            destination.write("false")
        elif isinstance(value, JsonNumber):
            destination.write(value)
        elif isinstance(value, str):
            destination.write(_string_json(value))
        elif isinstance(value, int):
            destination.write(str(value))
        elif isinstance(value, float):
            if not math.isfinite(value):
                raise ReportError("Non-finite numbers cannot be written as JSON")
            destination.write(json.dumps(value, allow_nan=False, separators=(",", ":")))
        elif isinstance(value, dict):
            destination.write("{")
            stack.append(("object_next", iter(value.items()), node, strip, is_root, True))
        elif isinstance(value, list):
            destination.write("[")
            stack.append(("array_next", enumerate(value), node, strip, True))
        else:
            raise ReportError("Unsupported value in parsed JSON report")
    destination.write("\n")


def _same_path(input_path, output_path):
    return input_path.resolve(strict=True) == output_path.resolve(strict=False)


def expand_file(input_path, output_path):
    """Validate and atomically publish a new output file without replacing one."""
    source = Path(input_path)
    output = Path(output_path)
    if not source.is_file() or not stat.S_ISREG(source.stat().st_mode):
        raise ReportError("INPUT must name a regular local file")
    if _same_path(source, output):
        raise ReportError("INPUT and OUTPUT must be different files")
    if os.path.lexists(output):
        raise ReportError("OUTPUT already exists")
    if not output.parent.is_dir():
        raise ReportError("OUTPUT parent directory must already exist")

    descriptor, temporary_name = tempfile.mkstemp(
        prefix="." + output.name + ".", suffix=".pending", dir=output.parent
    )
    temporary = Path(temporary_name)
    published = False
    try:
        with os.fdopen(descriptor, "wb") as pending, source.open("rb") as original:
            shutil.copyfileobj(original, pending, length=1024 * 1024)
            pending.flush()
            os.fsync(pending.fileno())

        report = load_report(temporary)
        plan = validate_report(report)
        if plan is not None:
            with temporary.open("w", encoding="utf-8", newline="\n") as pending:
                # validate_report ran before the temporary output was rewritten.
                # Reusing the parsed tree keeps added memory bounded while writing.
                _stream_report(report, pending, plan)
                pending.flush()
                os.fsync(pending.fileno())

        # A hard link is an atomic create on the same filesystem and refuses a
        # racing writer; the destination never exposes an incomplete temp file.
        os.link(temporary, output)
        published = True
        temporary.unlink()
        return plan is not None
    except Exception:
        if published:
            try:
                output.unlink()
            except OSError:
                pass
        raise
    finally:
        try:
            temporary.unlink()
        except FileNotFoundError:
            pass


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="local preview diagnostic JSON")
    parser.add_argument("output", type=Path, help="new output path (must not exist)")
    arguments = parser.parse_args(argv)
    try:
        expanded = expand_file(arguments.input, arguments.output)
    except (OSError, ReportError, UnicodeError, ValueError) as error:
        print("Preview report expansion failed: " + str(error), file=sys.stderr)
        return 2
    action = "Expanded" if expanded else "Copied"
    print(action + " preview report to " + str(arguments.output))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

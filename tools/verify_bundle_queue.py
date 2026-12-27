#!/usr/bin/env python3
"""Sequential offline bundle verification. Linux; Python standard library only.

Only a strict complete CLI result can pass. Native load/unload and both-eye
comparison remain unverified. Reviewed imports are explicit per-bundle trust
decisions, not automatic claims of semantic equivalence between converter builds.
"""

import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import uuid

CONTRACT = "bundle-queue-strict-preservation-v1"


class Problem(Exception):
    pass


class ExpectationProblem(Problem):
    """The pinned integration result is unavailable or differs from the result."""


def require(condition, message):
    if not condition:
        raise Problem(message)


def digest(path):
    h = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def key(value):
    return hashlib.sha256(
        json.dumps(value, sort_keys=True, separators=(",", ":")).encode()
    ).hexdigest()


def read(path):
    with Path(path).open(encoding="utf-8") as stream:
        return json.load(stream)


def atomic_json(path, value, replace=False):
    """Publish a complete, fsynced JSON file; only the index may be replaced."""
    path = Path(path)
    fd, temporary = tempfile.mkstemp(prefix=".pending-", dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            json.dump(value, stream, indent=2, sort_keys=True)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
        if replace:
            os.replace(temporary, path)
        else:
            os.link(temporary, path)  # Atomic create, never replace a receipt.
            os.unlink(temporary)
        directory = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def pin(path):
    path = Path(path).resolve()
    return {"path": str(path), "sha256": digest(path)}


def check_pin(value, memo=None):
    require(
        isinstance(value, dict) and set(value) == {"path", "sha256"}, "Invalid file pin"
    )
    require(Path(value["path"]).is_absolute(), "Pinned paths must be absolute")
    pair = (value["path"], value["sha256"])
    if memo is None or pair not in memo:
        require(
            digest(value["path"]) == value["sha256"],
            "Changed evidence/input: " + value["path"],
        )
        if memo is not None:
            memo.add(pair)


def expected_results(config, pinned):
    """Validate optional input SHA256 -> {report: pin, output: pin} expectations.

    Both files must occur in configuration pins. Hashes compare exact file bytes,
    not normalized JSON. Omitting the map preserves ordinary strict verification.
    """
    try:
        expected = config.get("expectedResults", {})
        require(isinstance(expected, dict), "expectedResults must be an object")
        for source_hash, result in expected.items():
            require(
                isinstance(source_hash, str)
                and len(source_hash) == 64
                and all(c in "0123456789abcdef" for c in source_hash),
                "Invalid expected input SHA256",
            )
            require(
                isinstance(result, dict) and set(result) == {"report", "output"},
                "Expected result requires report and output pins",
            )
            for value in result.values():
                check_pin(value)
                require(
                    pinned.get(value["path"]) == value["sha256"],
                    "Expected result file must occur in configuration pins",
                )
    except (Problem, OSError, ValueError, KeyError, TypeError) as error:
        raise ExpectationProblem("Integration expectation: " + str(error)) from error


def check_expected(source_hash, report, output, config):
    """Enforce configured integration expectations before accepting or reusing a pass."""
    expected = config.get("expectedResults", {}).get(source_hash)
    if expected is None:
        return
    try:
        for name, actual in [("report", report), ("output", output)]:
            check_pin(expected[name])
            check_pin(actual)
            require(
                actual["sha256"] == expected[name]["sha256"],
                "Expected " + name + " SHA256 mismatch for " + source_hash,
            )
    except (Problem, OSError, ValueError, KeyError, TypeError) as error:
        raise ExpectationProblem("Integration expectation: " + str(error)) from error


def context(config_path):
    config = read(config_path)
    require(config.get("schema") == 1, "Unsupported configuration schema")
    require(
        config.get("options") in ({"addUrpTags": False}, {"addUrpTags": True}),
        "Only strict addUrpTags options are supported",
    )
    require(type(config["options"]["addUrpTags"]) is bool, "addUrpTags must be boolean")
    command = config.get("command")
    require(
        isinstance(command, list)
        and command
        and all(isinstance(s, str) for s in command),
        "Invalid CLI command",
    )
    require(Path(command[0]).is_absolute(), "CLI executable must be absolute")
    require(
        not any(s in command for s in ["--allow-partial", "--add-urp-tags"]),
        "CLI flags belong to strict runner options",
    )
    require(
        isinstance(config.get("target"), str) and config["target"],
        "Expected CLI target is required",
    )
    require(
        config.get("preservationContract") == "BundleConverter.Convert/Verify",
        "Explicit converter preservation contract required",
    )
    pins = config.get("pins")
    require(
        isinstance(pins, list) and pins,
        "Actual converter/toolchain/source pins are required",
    )
    require(len({p["path"] for p in pins}) == len(pins), "Duplicate configuration pin")
    pinned = {p["path"]: p["sha256"] for p in pins}
    expected_results(config, pinned)
    for p in pins:
        check_pin(p)
    for argument in command:
        if Path(argument).is_absolute():
            require(
                str(Path(argument).resolve()) in pinned,
                "Unpinned command input: " + argument,
            )
    require(
        isinstance(config.get("environment", {}), dict), "Invalid environment overrides"
    )
    require(
        all(
            isinstance(k, str) and isinstance(v, str)
            for k, v in config.get("environment", {}).items()
        ),
        "Environment overrides must be strings",
    )
    assemblies = config.get("loadedAssemblies", {})
    require(isinstance(assemblies, dict), "Invalid assembly receipt contract")
    if assemblies:
        hook = config.get("startupHook")
        require(hook in pinned, "Startup hook must be pinned")
        for p in assemblies.values():
            require(
                pinned.get(p["path"]) == p["sha256"],
                "Assembly must occur in configuration pins",
            )
    identity = key(
        {
            "config": config,
            "contract": CONTRACT,
            "verifier": pin(Path(__file__)),
            "python": pin(Path(sys.executable)),
            "pythonVersion": sys.version,
        }
    )
    return config, identity


def queue_file(path):
    queue = read(path)
    require(
        queue.get("schema") == 1 and isinstance(queue.get("bundles"), list),
        "Invalid queue schema",
    )
    hashes = set()
    for row in queue["bundles"]:
        require(
            set(row) == {"path", "sha256"} and Path(row["path"]).is_absolute(),
            "Invalid queue input",
        )
        h = row["sha256"]
        require(
            isinstance(h, str)
            and len(h) == 64
            and all(c in "0123456789abcdef" for c in h),
            "Invalid input SHA256",
        )
        require(h not in hashes, "Duplicate input SHA256 in queue")
        hashes.add(h)
    for p in queue.get("provenance", []):
        check_pin(p)
    return queue, digest(path)


def complete_report(report, source_hash, output, config, reviewed=False):
    require(isinstance(report, dict), "CLI report is not an object")
    require(report.get("Success") is True, "CLI did not report complete success")
    require(report.get("SourceSha256") == source_hash, "CLI source SHA256 mismatch")
    require(report.get("Target") == config["target"], "CLI target mismatch")
    require(
        report.get("IsPartial", False) is False
        and report.get("HasOutput", True) is True,
        "Partial or missing output",
    )
    require(
        type(report.get("PreservedUnconvertedShaders", 0)) is int
        and report.get("PreservedUnconvertedShaders", 0) == 0,
        "Unconverted Shader owners remain",
    )
    require(report.get("Diagnostics") == [], "CLI returned diagnostics")
    if not reviewed:
        require(
            report.get("AllowPartialConversion", False) is False,
            "Strict run returned a partial-mode report",
        )
    if "AddUrpTags" in report:
        require(
            report["AddUrpTags"] is config["options"]["addUrpTags"],
            "Report options mismatch",
        )
    require(
        type(report.get("PreservedNonShaderObjects")) is int
        and report["PreservedNonShaderObjects"] >= 0,
        "Invalid preservation count",
    )
    shaders = report.get("Shaders")
    require(
        isinstance(shaders, list) and shaders,
        "Complete report has no converted Shader owners",
    )
    seen = set()
    for shader in shaders:
        require(isinstance(shader, dict), "Invalid Shader report")
        member, path_id = shader.get("SerializedFile"), shader.get("ShaderPathId")
        require(
            isinstance(member, str)
            and member
            and type(path_id) is int
            and -(1 << 63) <= path_id < (1 << 63),
            "Invalid Shader identity",
        )
        require((member, path_id) not in seen, "Duplicate Shader owner in report")
        seen.add((member, path_id))
        original, converted = (
            shader.get("OriginalProgramCount"),
            shader.get("OutputProgramCount"),
        )
        require(
            type(original) is int
            and original > 0
            and type(converted) is int
            and converted >= original,
            "Invalid Shader program counts",
        )
    check_pin(output)
    require(
        report.get("OutputSha256") == output["sha256"], "CLI output SHA256 mismatch"
    )


def pass_key(receipt):
    return key(
        {
            k: receipt[k]
            for k in [
                "inputSha256",
                "verificationIdentity",
                "options",
                "report",
                "output",
                "proofs",
            ]
        }
    )


def check_pass(receipt_pin, source_hash, config, identity, memo):
    check_pin(receipt_pin)
    receipt = read(receipt_pin["path"])
    require(
        receipt.get("state") == "passed" and receipt.get("inputSha256") == source_hash,
        "Cached receipt is not this input's pass",
    )
    require(receipt.get("cacheKey") == pass_key(receipt), "Cache key mismatch")
    require(receipt.get("exitCode") == 0, "Cached pass has no successful exit")
    check_pin(receipt["report"])
    for p in receipt["proofs"]:
        check_pin(p, memo)
    # A different build/options/verifier never hits. Immutable output and report
    # corruption still blocks, rather than being hidden by a code change.
    historical_config = {"target": receipt["target"], "options": receipt["options"]}
    complete_report(
        read(receipt["report"]["path"]),
        source_hash,
        receipt["output"],
        historical_config,
        receipt["kind"] == "reviewed-pass",
    )
    current = (
        receipt["verificationIdentity"] == identity
        and receipt["options"] == config["options"]
    )
    if current:
        check_expected(source_hash, receipt["report"], receipt["output"], config)
    return current


def save_index(ledger, index):
    atomic_json(ledger / "index.json", index, replace=True)


def import_passes(manifest_path, ledger, index, queue, config, identity):
    manifest_pin = pin(manifest_path)
    manifest = read(manifest_path)
    require(
        manifest.get("schema") == 1 and isinstance(manifest.get("entries"), list),
        "Invalid reviewed-pass manifest",
    )
    known = {b["sha256"]: b for b in queue["bundles"]}
    entries = manifest["entries"]
    require(
        len({e["inputSha256"] for e in entries}) == len(entries),
        "Duplicate imported pass",
    )
    memo = set()
    prepared = []
    for entry in entries:
        h = entry["inputSha256"]
        require(
            h in known and entry["verificationIdentity"] == identity,
            "Import needs this input and exact current verification identity",
        )
        require(
            entry["options"] == config["options"] and entry.get("exitCode") == 0,
            "Import options/exit mismatch",
        )
        check_pin(known[h])
        proof = entry.get("reviewedEquivalence")
        require(
            proof is not None, "A per-bundle reviewed equivalence receipt is required"
        )
        check_pin(proof, memo)
        equivalence = read(proof["path"])
        require(
            all(
                equivalence.get(k) == entry[k]
                for k in [
                    "inputSha256",
                    "verificationIdentity",
                    "options",
                    "report",
                    "output",
                ]
            )
            and isinstance(equivalence.get("reviewBasis"), str)
            and equivalence["reviewBasis"].strip()
            and entry.get("proofs"),
            "Reviewed equivalence must name this bundle, options, binding and retained evidence",
        )
        proofs = [manifest_pin, proof, *entry.get("proofs", [])]
        for p in proofs:
            check_pin(p, memo)
        check_expected(h, entry["report"], entry["output"], config)
        check_pin(entry["report"])
        complete_report(
            read(entry["report"]["path"]), h, entry["output"], config, reviewed=True
        )
        receipt = {
            "kind": "reviewed-pass",
            "state": "passed",
            "inputSha256": h,
            "verificationIdentity": identity,
            "options": config["options"],
            "target": config["target"],
            "exitCode": 0,
            "report": entry["report"],
            "output": entry["output"],
            "proofs": proofs,
            "nativeLoadUnload": "unverified",
            "bothEyeComparison": "unverified",
        }
        receipt["cacheKey"] = pass_key(receipt)
        prepared.append((h, receipt))
    # No partial import if a later entry lacks evidence.
    folder = ledger / "acceptances"
    folder.mkdir(exist_ok=True)
    for h, receipt in prepared:
        existing = index["records"].get(h, {})
        if existing.get("importManifest") == manifest_pin and existing.get("pass"):
            require(
                check_pass(existing["pass"], h, config, identity, memo),
                "Stale repeated import",
            )
            continue
        path = folder / (uuid.uuid4().hex + ".json")
        atomic_json(path, receipt)
        index["records"][h] = {
            "state": "passed",
            "pass": pin(path),
            "importManifest": manifest_pin,
            "verificationIdentity": identity,
        }
    save_index(ledger, index)
    return len(prepared)


def environment(config, loaded_path):
    # Do not let inherited .NET injection/roll-forward or loader settings silently
    # change a pinned command. Explicit configuration overrides are fingerprinted.
    env = {
        k: v
        for k, v in os.environ.items()
        if not k.startswith(("DOTNET_", "COMPlus_", "CORECLR_", "COREHOST_"))
        and k not in {"LD_PRELOAD", "LD_LIBRARY_PATH", "PYTHONPATH", "PYTHONHOME"}
    }
    env.update(config.get("environment", {}))
    if config.get("loadedAssemblies"):
        env["DOTNET_STARTUP_HOOKS"] = config["startupHook"]
        env["LIVE_ASSEMBLY_RECEIPT"] = str(loaded_path)
    return env


def stop_child(child):
    if child.poll() is None:
        os.killpg(child.pid, signal.SIGTERM)
        try:
            child.wait(timeout=5)
        except subprocess.TimeoutExpired:
            os.killpg(child.pid, signal.SIGKILL)
            child.wait()


def attempt(bundle, config_path, config, identity, ledger, index, lock_fd, timeout):
    h = bundle["sha256"]
    folder = ledger / "attempts" / uuid.uuid4().hex
    folder.mkdir(parents=True)
    output, report_path = folder / "output.bundle", folder / "report.json"
    error_path, loaded_path = folder / "stderr.txt", folder / "loaded-assemblies.json"
    command = (
        config["command"]
        + [bundle["path"], str(output)]
        + (["--add-urp-tags"] if config["options"]["addUrpTags"] else [])
    )
    intent = {
        "input": bundle,
        "verificationIdentity": identity,
        "options": config["options"],
        "command": command,
        "binding": pin(ledger / "identities" / (identity + ".json")),
        "previous": index["records"].get(h),
        "state": "running",
    }
    atomic_json(folder / "intent.json", intent)
    index["records"][h] = {
        "state": "running",
        "attempt": str(folder),
        "intent": pin(folder / "intent.json"),
    }
    save_index(ledger, index)
    child, exit_code, failure, report = None, None, None, None
    try:
        with report_path.open("xb") as stdout, error_path.open("xb") as stderr:
            # Inherit the flock so SIGKILL of this runner cannot allow a second
            # writer while its original CLI is still executing.
            child = subprocess.Popen(
                command,
                stdout=stdout,
                stderr=stderr,
                env=environment(config, loaded_path),
                start_new_session=True,
                pass_fds=(lock_fd,),
            )
            atomic_json(
                folder / "process.json",
                {"pid": child.pid, "parentPid": os.getpid(), "command": command},
            )
            try:
                exit_code = child.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                failure = {
                    "kind": "timeout",
                    "message": "CLI exceeded the per-bundle timeout",
                }
            except KeyboardInterrupt:
                failure = {
                    "kind": "interrupted",
                    "message": "Runner interrupted; output is not a pass",
                }
            finally:
                stop_child(child)
                exit_code = child.returncode
            stdout.flush()
            stderr.flush()
            os.fsync(stdout.fileno())
            os.fsync(stderr.fileno())
        if failure is None:
            report = read(report_path)
            require(isinstance(report, dict), "Invalid CLI report")
            require(report.get("SourceSha256") == h, "CLI source SHA256 mismatch")
            if config.get("loadedAssemblies"):
                loaded = read(loaded_path)
                expected = config["loadedAssemblies"]
                require(
                    len(loaded) == len(expected)
                    and {r["Name"] for r in loaded} == set(expected),
                    "Actual loaded assembly set mismatch",
                )
                for row in loaded:
                    require(
                        {"path": row["Path"], "sha256": row["Sha256"]}
                        == expected[row["Name"]],
                        "Actual loaded assembly binding mismatch",
                    )
                    check_pin(expected[row["Name"]])
            require(exit_code == 0, "CLI exited " + str(exit_code))
            complete_report(report, h, pin(output), config)
            check_expected(h, pin(report_path), pin(output), config)
            check_pin(bundle)
            require(
                context(config_path)[1] == identity,
                "Verification inputs changed during execution",
            )
    except (Problem, OSError, ValueError, KeyError, TypeError) as error:
        failure = {
            "kind": "integration"
            if h in config.get("expectedResults", {})
            else "verification",
            "message": str(error),
        }
    finally:
        if child is not None:
            stop_child(child)
    if report is None and report_path.exists():
        try:
            report = read(report_path)
        except (OSError, ValueError):
            pass
    result = {
        "kind": "strict-cli",
        "state": "failed" if failure else "passed",
        "inputSha256": h,
        "verificationIdentity": identity,
        "options": config["options"],
        "target": config["target"],
        "exitCode": exit_code,
        "failure": failure,
        "diagnostics": report.get("Diagnostics", [])
        if isinstance(report, dict)
        else [],
        "report": pin(report_path) if report_path.exists() else None,
        "output": pin(output) if output.exists() else None,
        "proofs": [pin(folder / "intent.json"), intent["binding"]],
        "nativeLoadUnload": "unverified",
        "bothEyeComparison": "unverified",
    }
    for path in [error_path, loaded_path, folder / "process.json"]:
        if path.exists():
            result["proofs"].append(pin(path))
    if not failure:
        with output.open("rb") as stream:
            os.fsync(stream.fileno())
        result["cacheKey"] = pass_key(result)
    atomic_json(folder / "result.json", result)
    entry = {
        "state": result["state"],
        "receipt": pin(folder / "result.json"),
        "verificationIdentity": identity,
    }
    if not failure:
        entry["pass"] = entry["receipt"]
    index["records"][h] = entry
    save_index(ledger, index)
    return result


def summary(queue, index, identity, skipped, executed, imported, blocker=None):
    passed = sum(r["state"] == "passed" for r in index["records"].values())
    stale = sum(
        r["state"] == "passed" and r.get("verificationIdentity") != identity
        for r in index["records"].values()
    )
    touched = sum(r["state"] != "passed" for r in index["records"].values())
    return {
        "verificationIdentity": identity,
        "queueBundles": len(queue["bundles"]),
        "importedValid": imported,
        "skippedValidThisRun": skipped,
        "executedThisRun": executed,
        "recordedOfflinePasses": passed,
        "recordedPassesForCurrentIdentity": passed - stale,
        "staleRecordedPasses": stale,
        "countNote": "Recorded passes not visited this invocation are not freshly revalidated.",
        "unresolvedTouched": touched,
        "pendingUntouched": len(queue["bundles"]) - passed - touched,
        "nativeLoadUnloadUnverified": len(queue["bundles"]),
        "bothEyeComparisonUnverified": len(queue["bundles"]),
        "firstBlocker": blocker,
    }


def run_queue(args):
    ledger = Path(args.ledger).resolve()
    ledger.mkdir(parents=True, exist_ok=True)
    with (ledger / ".lock").open("a+b") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            print(
                json.dumps(
                    {"error": "Queue is locked by a runner or its still-running CLI"}
                )
            )
            return 3
        config, identity = context(args.config)
        identities = ledger / "identities"
        identities.mkdir(exist_ok=True)
        binding = {
            "verificationIdentity": identity,
            "config": config,
            "contract": CONTRACT,
            "verifier": pin(Path(__file__)),
            "python": pin(Path(sys.executable)),
            "pythonVersion": sys.version,
        }
        binding_path = identities / (identity + ".json")
        if binding_path.exists():
            require(read(binding_path) == binding, "Saved verification binding changed")
        else:
            atomic_json(binding_path, binding)
        queue, queue_hash = queue_file(args.queue)
        if not set(config.get("expectedResults", {})) <= {
            b["sha256"] for b in queue["bundles"]
        }:
            raise ExpectationProblem(
                "Integration expectation input is absent from the queue"
            )
        index_path = ledger / "index.json"
        index = (
            read(index_path)
            if index_path.exists()
            else {"schema": 1, "queueSha256": queue_hash, "records": {}}
        )
        require(
            index.get("schema") == 1 and index.get("queueSha256") == queue_hash,
            "Queue changed; use a new ledger and explicit reviewed imports",
        )
        require(
            set(index["records"]) <= {b["sha256"] for b in queue["bundles"]},
            "Ledger contains foreign inputs",
        )
        for h, entry in list(index["records"].items()):
            if entry["state"] == "running":
                folder = Path(entry["attempt"])
                recovery = folder / ("interrupted-" + uuid.uuid4().hex + ".json")
                atomic_json(
                    recovery,
                    {
                        "state": "interrupted",
                        "inputSha256": h,
                        "intent": entry["intent"],
                        "message": "No committed result in the index; never promote an abandoned output",
                    },
                )
                index["records"][h] = {"state": "interrupted", "receipt": pin(recovery)}
        save_index(ledger, index)
        imported = (
            import_passes(
                Path(args.accept).resolve(), ledger, index, queue, config, identity
            )
            if args.accept
            else 0
        )
        skipped, executed, memo = 0, 0, set()
        for bundle in queue["bundles"]:
            h = bundle["sha256"]
            entry = index["records"].get(h, {})
            try:
                check_pin(bundle)
                if entry.get("pass") and check_pass(
                    entry["pass"], h, config, identity, memo
                ):
                    if entry["state"] != "passed":
                        entry["state"] = "passed"
                        save_index(ledger, index)
                    skipped += 1
                    continue
                require(
                    context(args.config)[1] == identity,
                    "Verification inputs changed before execution",
                )
            except (Problem, OSError, ValueError, KeyError, TypeError) as error:
                problem = {
                    "input": bundle,
                    "state": "blocked-evidence",
                    "failure": str(error),
                    "previous": entry,
                }
                if h in config.get("expectedResults", {}):
                    problem["kind"] = "integration"
                folder = ledger / "problems"
                folder.mkdir(exist_ok=True)
                path = folder / (uuid.uuid4().hex + ".json")
                atomic_json(path, problem)
                index["records"][h] = {
                    **entry,
                    "state": "blocked-evidence",
                    "receipt": pin(path),
                }
                save_index(ledger, index)
                print(
                    json.dumps(
                        summary(
                            queue, index, identity, skipped, executed, imported, problem
                        ),
                        indent=2,
                    )
                )
                return 1
            result = attempt(
                bundle,
                args.config,
                config,
                identity,
                ledger,
                index,
                lock.fileno(),
                args.timeout,
            )
            executed += 1
            if result["state"] != "passed":
                print(
                    json.dumps(
                        summary(
                            queue, index, identity, skipped, executed, imported, result
                        ),
                        indent=2,
                    )
                )
                return 130 if result["failure"]["kind"] == "interrupted" else 1
        print(
            json.dumps(
                summary(queue, index, identity, skipped, executed, imported), indent=2
            )
        )
        return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    identity = commands.add_parser(
        "identity",
        help="Validate configuration pins and print the current verification identity",
    )
    identity.add_argument("--config", required=True)
    run = commands.add_parser(
        "run",
        help="Skip verified passes; run strict CLI sequentially and stop on the first problem",
    )
    run.add_argument(
        "--queue", required=True, help="Immutable schema-1 queue in recorded order"
    )
    run.add_argument(
        "--config",
        required=True,
        help="Pinned command, source/toolchain, target and strict options",
    )
    run.add_argument(
        "--ledger",
        required=True,
        help="Owned state directory; immutable attempts plus atomic index",
    )
    run.add_argument(
        "--accept",
        help="Explicit reviewed per-bundle seed/carry-forward manifest for the current identity",
    )
    run.add_argument(
        "--timeout",
        type=float,
        default=120,
        help="Seconds per CLI; timeout stops the queue (default: 120)",
    )
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, lambda *_: (_ for _ in ()).throw(KeyboardInterrupt()))
    try:
        if args.action == "identity":
            print(
                json.dumps(
                    {
                        "verificationIdentity": context(args.config)[1],
                        "contract": CONTRACT,
                    }
                )
            )
            return 0
        require(args.timeout > 0, "Timeout must be positive")
        return run_queue(args)
    except KeyboardInterrupt:
        print(json.dumps({"error": "Interrupted; no incomplete work is accepted"}))
        return 130
    except (Problem, OSError, ValueError, KeyError, TypeError) as error:
        result = {"error": str(error)}
        if isinstance(error, ExpectationProblem):
            result["kind"] = "integration"
        print(json.dumps(result))
        return 2


if __name__ == "__main__":
    sys.exit(main())

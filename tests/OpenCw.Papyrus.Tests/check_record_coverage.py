#!/usr/bin/env python3
"""Fail when a coverage list uses a package procedure, package type or script event Garden's source never handles."""
import json
import re
import sys
from pathlib import Path

FOLDER = Path(__file__).resolve().parent
ROOT = FOLDER.parents[1]
KINDS = ("event", "procedure", "location", "target")


def read(path):
    return path.read_text(encoding="utf-8-sig")


def main():
    packages = "\n".join(read(path) for path in (ROOT / "opencw/scripts/Actors/Packages").glob("*.cs"))
    source = "\n".join(read(path) for folder in ("OpenCw.Papyrus", "Services", "scripts")
                       for path in (ROOT / "opencw" / folder).rglob("*.cs")
                       if path.name != "PapyrusEventContract.cs")
    leaf_tests = re.findall(r"bool Is(?:Supported|Passive)(?:Leaf)?\([^)]*\)\s*=>([^;]+);", packages)
    leaf_tests += re.findall(r"IReadOnlySet<PackageProcedure>\s+(?:Supported|Passive)\s*=\s*new\s+HashSet<PackageProcedure>\s*\{([^}]+)\}", packages)
    leaves = set(re.findall(r'"(\w+)"', "".join(leaf_tests)))
    leaves |= set(re.findall(r"\bPackageProcedure\.(\w+)\b", "".join(leaf_tests)))
    lists = sorted(FOLDER.glob("*.coverage.json"))
    failed = not lists
    for path in lists:
        uses = json.loads(read(path))
        unhandled = {f"event {name}" for name in uses["scriptEvents"] if f'"{name}"' not in source}
        unhandled |= {f"procedure {name}" for name in uses["packageProcedures"] if name not in leaves}
        for kind, enum, key in (("location", "PackageLocationType", "packageLocationTypes"),
                                ("target", "PackageTargetType", "packageTargetTypes")):
            unhandled |= {f"{kind} {name}" for name in uses[key] if not re.search(rf"\b{enum}\.{name}\b", packages)}
        known = {gap for gap in uses["knownGaps"] if gap.split()[0] in KINDS}
        for item in sorted(unhandled - known):
            print(f"error: {path.name} uses {item} and nothing handles it")
        for item in sorted(known - unhandled):
            print(f"error: {item} is handled now, so remove it from knownGaps in {path.name}")
        unknown = [gap for gap in uses["knownGaps"] if gap.split()[0] not in (*KINDS, "condition", "scene")]
        for item in unknown:
            print(f"error: {path.name} has a known gap neither check reads: {item}")
        failed |= unhandled != known or bool(unknown)
        print(f"{path.name}: {len(unhandled)} unhandled packages and events, {len(known)} known")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())

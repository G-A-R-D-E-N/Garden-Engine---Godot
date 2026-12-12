#!/usr/bin/env python3
"""List what a game's quest and package records use, into a coverage list the tests check.

scan_record_coverage.py DATA_FOLDER OUT.coverage.json [--quest PATTERN]...
No --quest means the whole master file. PATTERN is a quest editor ID with * wildcards.
"""
import argparse
import fnmatch
import json
import mmap
import re
import struct
import zlib
from pathlib import Path

# Invariant: names and order match Radicle's PackageLocationType and PackageTargetType.
LOCATIONS = ("NearReference InCell NearPackageStart NearEditorLocation SearchResult4 SearchResult5 "
             "NearLinkedReference PackageLocation7 QuestAlias LocationHandle NamedSpecialReference "
             "DataInputIdMatch NearSelf EditorLocationCell AliasCollectionItem").split()
TARGETS = ("SpecificReference ObjectId ObjectType LinkedReference QuestReferenceAlias SpecialReference "
           "Self Keyword AliasCollectionItem").split()
QUEST_CHILDREN = 10
COMPRESSED = 0x40000


def records(data, start, end, quest=None):
    while start < end:
        signature, size = data[start:start + 4], struct.unpack_from("<I", data, start + 4)[0]
        if signature == b"GRUP":
            label, kind = struct.unpack_from("<Ii", data, start + 8)
            yield from records(data, start + 24, start + size, label if kind == QUEST_CHILDREN else quest)
            start += size
        else:
            flags, form = struct.unpack_from("<II", data, start + 8)
            yield signature.decode(), form, quest, flags, data[start + 24:start + 24 + size]
            start += 24 + size


def subrecords(flags, body):
    if flags & COMPRESSED:
        body = zlib.decompress(body[4:])
    at, long_size = 0, None
    while at < len(body):
        signature, size = body[at:at + 4].decode("latin-1"), struct.unpack_from("<H", body, at + 4)[0]
        at += 6
        if long_size is not None:
            size, long_size = long_size, None
        if signature == "XXXX":
            long_size = struct.unpack_from("<I", body, at)[0]
        else:
            yield signature, body[at:at + size]
        at += size


def text(value):
    return value.split(b"\0")[0].decode("latin-1")


def first(subs, signature):
    return next((value for name, value in subs if name == signature), None)


def form_in(value, offset=0):
    return struct.unpack_from("<I", value, offset)[0] if value and len(value) >= offset + 4 else None


def load(master):
    with open(master, "rb") as handle, mmap.mmap(handle.fileno(), 0, access=mmap.ACCESS_READ) as data:
        at = 24 + struct.unpack_from("<I", data, 4)[0]
        found = []
        while at < len(data):
            size, label = struct.unpack_from("<I", data, at + 4)[0], data[at + 8:at + 12]
            if label in (b"QUST", b"PACK"):
                found += [(sig, form, quest, list(subrecords(flags, body)))
                          for sig, form, quest, flags, body in records(data, at + 24, at + size)]
            at += size
        return found


def script_sources(folder):
    sources = {}
    for root in sorted(folder.iterdir(), key=lambda path: path.name != "Base"):
        if root.is_dir() and root.name != "User":
            for path in root.rglob("*.psc"):
                sources.setdefault(":".join(path.relative_to(root).with_suffix("").parts).lower(), path)
    return sources


def attached_scripts(vmad, sources):
    for at in range(len(vmad) - 2):
        size = vmad[at] | vmad[at + 1] << 8
        if 2 < size <= len(vmad) - at - 2:
            name = vmad[at + 2:at + 2 + size].decode("latin-1").lower()
            if name in sources:
                yield name


def events_of(names, sources):
    events, seen, queue = set(), set(), list(names)
    while queue:
        name = queue.pop()
        if name in seen or name not in sources:
            continue
        seen.add(name)
        code = sources[name].read_text(encoding="utf-8", errors="replace")
        header = re.search(r"(?im)^\s*scriptname\s+\S+(?:\s+extends\s+(\S+))?([^\r\n;]*)", code)
        if header and "native" in header.group(2).lower():
            continue
        events |= set(re.findall(r"(?im)^[ \t]*event\s+(?:[\w:]+\.)?(On\w+)\s*\(", code))
        if header and header.group(1):
            queue.append(header.group(1).lower())
    return events


def scan(found, patterns, sources):
    names = {form: text(first(subs, "EDID") or b"") for sig, form, _, subs in found if sig == "QUST"}
    packages = {form: subs for sig, form, _, subs in found if sig == "PACK"}

    def matches(name):
        return any(fnmatch.fnmatch(name.lower(), pattern.lower()) for pattern in patterns)

    quests = {form for form, name in names.items() if not patterns or matches(name)}
    conditions, actions, procedures, locations, targets, scripts = {}, {}, {}, {}, {}, set()

    for sig, form, parent, subs in found:
        if sig == "PACK":
            owner = form_in(first(subs, "QNAM"))
            wanted = not patterns or owner in quests or matches(text(first(subs, "EDID") or b""))
        else:
            wanted = (form if sig == "QUST" else parent) in quests
        if not wanted:
            continue
        example = f"{form:06X}"
        parts = [subs]
        if sig == "PACK":
            template = packages.get(form_in(first(subs, "PKCU"), 4))
            if template is not None and template is not subs:
                parts.append(template)
            for signature, table, out in (("PLDT", LOCATIONS, locations), ("PTDA", TARGETS, targets)):
                for kind in (struct.unpack_from("<i", value)[0] for name, value in subs if name == signature):
                    out.setdefault(table[kind] if 0 <= kind < len(table) else str(kind), example)
        for part in parts:
            procedure_next = False
            for name, value in part:
                if name == "CTDA":
                    conditions.setdefault(struct.unpack_from("<H", value, 8)[0], example)
                elif name == "ANAM" and sig == "SCEN" and len(value) == 2:
                    actions.setdefault(struct.unpack_from("<H", value)[0], example)
                elif name == "ANAM" and sig == "PACK":
                    procedure_next = text(value) == "Procedure"
                elif name == "PNAM" and procedure_next:
                    procedures.setdefault(text(value), example)
                    procedure_next = False
                elif name == "VMAD":
                    scripts.update(attached_scripts(value, sources))

    return {
        "conditionFunctions": {str(key): conditions[key] for key in sorted(conditions)},
        "sceneActionTypes": {str(key): actions[key] for key in sorted(actions)},
        "packageProcedures": dict(sorted(procedures.items())),
        "packageLocationTypes": dict(sorted(locations.items())),
        "packageTargetTypes": dict(sorted(targets.items())),
        "scriptEvents": sorted(events_of(scripts, sources)),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("data", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--quest", action="append", default=[])
    args = parser.parse_args()
    uses = scan(load(args.data / "Fallout4.esm"), args.quest, script_sources(args.data / "Scripts/Source"))
    old = json.loads(args.out.read_text(encoding="utf-8")) if args.out.exists() else {}
    listing = {"quests": args.quest, **uses, "knownGaps": old.get("knownGaps", [])}
    args.out.write_text(json.dumps(listing, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(", ".join(f"{len(value)} {key}" for key, value in uses.items()))


if __name__ == "__main__":
    main()

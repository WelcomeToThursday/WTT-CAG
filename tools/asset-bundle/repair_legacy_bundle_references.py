"""Copy legacy CAG bundles with references updated for the SPT 5.0 game archives."""

import argparse
from collections import Counter
import json
from pathlib import Path
import re
from struct import Struct
from tempfile import NamedTemporaryFile

import UnityPy
from UnityPy.streams import EndianBinaryReader


UNITY_VERSION = "6000.5.7f1"
STOCK_REFERENCES = {
    "shaders": (
        "CAB-56d919bd5479d38f741da52a6beef92f",
        "Shader",
        {
            6014991791773097075: "p0/Reflective/Bumped Specular SMap",
            6719469288405062119: "EFT/Glass",
            8707602837007464315: "CW FX/OpticSight",
            -9032217959805226132: "CW FX/BackLens",
            6460779701002745770: "Transparent/DepthZwrite",
            -9198708976800390661: "Transparent/DepthZwriteDithered",
        },
    ),
    "cubemaps": (
        "CAB-4d8a4131cf377709ee7c7e960f65d349",
        "Cubemap",
        {
            5714332088526563640: "patron_cubemap_metall_matte",
            -6042237392288980436: "factory_ceh_DXT1",
            -2064706391146893937: "patron_cubemap_metall",
        },
    ),
}


def read_stock_archive(stock_root, filename, archive):
    bundle = UnityPy.load(str(stock_root / filename)).file
    if bundle.version_engine != UNITY_VERSION or archive not in bundle.files:
        raise ValueError(f"Expected the {filename} archive from Unity {UNITY_VERSION}")
    return bundle.files[archive]


def read_stock_references(stock_root):
    refs = {}
    for filename, (archive, kind, names) in STOCK_REFERENCES.items():
        serialized = read_stock_archive(stock_root, filename, archive)
        targets = {}
        for obj in serialized.objects.values():
            if obj.type.name != kind:
                continue
            if kind == "Shader":
                name = obj.read_typetree()["m_ParsedForm"]["m_Name"]
            else:
                name = obj.read().m_Name
            if name in names.values():
                if name in targets:
                    raise ValueError(f"Multiple {kind} objects named {name}")
                targets[name] = obj.path_id

        refs[archive.lower()] = {old: targets[name] for old, name in names.items()}

    material_map = Path(__file__).with_name("stock_material_references.json")
    for entry in json.loads(material_map.read_text(encoding="utf-8")):
        archive = entry["archive"]
        stock = read_stock_archive(stock_root, entry["bundle"], archive)
        archive_refs = refs.setdefault(archive.lower(), {})
        for old, new, name in entry["materials"]:
            obj = stock.objects.get(new)
            if obj is None or obj.type.name != "Material" or obj.read().m_Name != name:
                raise ValueError(f"Expected stock material {name} in {entry['bundle']}")
            if old in archive_refs and archive_refs[old] != new:
                raise ValueError(f"Conflicting replacement for {archive}/{old}")
            archive_refs[old] = new
    return refs


def repair_bundle(source, target, stock_refs):
    bundle = UnityPy.load(str(source)).file
    changes = {}
    counts = Counter()
    for archive, serialized in list(bundle.files.items()):
        if not hasattr(serialized, "externals"):
            continue
        pointers = {}
        pp = Struct(f"{serialized.header.endian}iq")
        for index, dependency in enumerate(serialized.externals, start=1):
            for old, new in stock_refs.get(dependency.name.lower(), {}).items():
                pointers[pp.pack(index, old)] = (pp.pack(index, new), old)
        if not pointers:
            continue

        raw = serialized.reader.bytes
        changed = bytearray(raw)
        pattern = re.compile(b"|".join(re.escape(pointer) for pointer in pointers))
        for obj in serialized.objects.values():
            # AssetBundle objects carry the preload table. Update its pointers
            # alongside the renderer, material, and script references.
            kind = obj.type.name
            if kind not in {"Material", "AssetBundle", "MonoBehaviour"} and not kind.endswith("Renderer"):
                continue
            start = obj.byte_start
            for match in pattern.finditer(raw, start, start + obj.byte_size):
                replacement, old = pointers[match.group()]
                changed[match.start():match.end()] = replacement
                counts[old] += 1
        if changed != raw:
            replacement = EndianBinaryReader(bytes(changed))
            replacement.flags = serialized.flags
            bundle.files[archive] = replacement
            changes[archive] = replacement.bytes
    if not changes:
        return counts

    data = bundle.save(packer="lz4")
    restored = UnityPy.load(data).file
    for archive, expected in changes.items():
        if restored.files[archive].reader.bytes != expected:
            raise ValueError(f"Could not verify serialized member {archive} in {source}")
    target.parent.mkdir(parents=True, exist_ok=True)
    stream = NamedTemporaryFile(dir=target.parent, suffix=".tmp", delete=False)
    pending = Path(stream.name)
    try:
        with stream:
            stream.write(data)
        pending.replace(target)
    finally:
        pending.unlink(missing_ok=True)
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stock", type=Path, help="SPT EscapeFromTarkov_Data/StreamingAssets/Windows directory")
    parser.add_argument("source", type=Path, help="CAG Resources/bundles directory")
    parser.add_argument("output", type=Path, help="Separate output directory for changed bundles")
    parser.add_argument("paths", nargs="*", type=Path, help="Bundle paths relative to source (default: all)")
    args = parser.parse_args()
    source = args.source.resolve(strict=True)
    output = args.output.resolve()
    if source == output or source in output.parents or output in source.parents:
        parser.error("Choose an output directory separate from the source bundles.")
    stock_refs = read_stock_references(args.stock)
    paths = args.paths or sorted(p.relative_to(source) for p in source.rglob("*.bundle"))
    total = Counter()
    changed_bundles = 0
    for path in paths:
        original = (source / path).resolve(strict=True)
        relative = original.relative_to(source)
        if original.suffix.lower() != ".bundle":
            parser.error(f"Expected a .bundle file: {original}")
        counts = repair_bundle(original, output / relative, stock_refs)
        if counts:
            changed_bundles += 1
            total.update(counts)
    print(f"Updated {changed_bundles} of {len(paths)} bundles.")
    for old, count in total.most_common():
        print(f"{old}: {count} references updated")


if __name__ == "__main__":
    main()

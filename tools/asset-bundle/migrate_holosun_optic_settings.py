from argparse import ArgumentParser
from bisect import bisect_left
from copy import deepcopy
from pathlib import Path

import UnityPy


MODES = {"mode_000", "mode_001", "mode_002", "mode_003"}
RED_DOT_MODE = "mode_003"
IDENTITY_FIELDS = ("m_GameObject", "m_Enabled", "m_Script", "m_Name")
SIGHT_FIELDS = ("LensRenderer", "ScopeTransform", "DistanceToCamera", "IsThermalSightAvailableAt45Degrees")


def script_for(obj):
    return obj.read().m_Script.deref()


def script_name(obj):
    return script_for(obj).read().m_ClassName


def mono_components(bundle, name):
    return {
        obj.read().m_GameObject.read().m_Name: obj
        for obj in bundle.objects
        if obj.type.name == "MonoBehaviour" and script_name(obj) == name
    }


def follow(obj, ptr):
    if ptr["m_FileID"] != 0:
        raise ValueError(f"Expected a local Holosun reference in object {obj.path_id}")
    return obj.assets_file.objects[ptr["m_PathID"]]


def decompose_camera(obj, node):
    camera = follow(obj, node["m_GameObject"])
    return {
        script_name(component): component
        for pair in camera.read_typetree()["m_Component"]
        if (component := follow(camera, pair["component"])).type.name == "MonoBehaviour"
    }


def update_calibration(modern, camera, thermal, effects, red_dot):
    camera_settings = modern["_camera"]
    camera_fields = {
        "_nearClipPlane": "NearClipPlane",
        "_farClipPlane": "FarClipPlane",
        "_opticCullingMask": "OpticCullingMask",
        "_opticCullingMaskScale": "OpticCullingMaskScale",
        "_cameraLodBiasController": "CameraLodBiasController",
        "_lodBiasFactor": "LodBiasFactor",
    }
    for destination, source in camera_fields.items():
        camera_settings[destination] = camera[source]
    camera_settings["_discrete"]["_fieldOfView"] = camera["FieldOfView"]

    vision = modern["_thermalVision"]
    utilities = thermal["ThermalVisionUtilities"]
    vision.update(
        _isEnabled=int(bool(thermal["ThermalVision"]) and not red_dot),
        _rampPalette=utilities["CurrentRampPalette"],
        _depthFade=utilities["DepthFade"],
        _isNoisy=thermal["ThermalVisionIsNoisy"],
        _noiseIntensity=utilities["NoiseParameters"]["NoiseIntensity"],
        _isFpsStuck=thermal["ThermalVisionIsFpsStuck"],
        _isGlitch=thermal["ThermalVisionIsGlitch"],
        _isMotionBlurred=thermal["ThermalVisionIsMotionBlurred"],
        _isPixelated=thermal["ThermalVisionIsPixelated"],
        _pixelationBlockCount=int(thermal["PixelationUtilities"]["BlockCount"]),
        _pixelationAlpha=thermal["PixelationUtilities"]["Alpha"],
    )
    for name in ("MainTexColorCoef", "MinimumTemperatureValue", "RampShift"):
        vision["_" + name[0].lower() + name[1:]] = utilities["ValuesCoefs"][name]
    vision["_rampPaletteSettings"]["_connectors"] = utilities["RampTexPalletteConnectors"]
    for dest, source in (("_stuckFpsSettings", "StuckFPSUtilities"), ("_glitchSettings", "GlitchUtilities"), ("_motionBlurSettings", "MotionBlurUtilities")):
        for key in vision[dest]:
            old = key[1].upper() + key[2:]
            vision[dest][key] = thermal[source][old]
    vision["_unsharpSettings"]["_radiusBlur"] = thermal["UnsharpRadiusBlur"]
    vision["_unsharpSettings"]["_bias"] = thermal["UnsharpBias"]

    post = modern["_postEffects"]
    post["_chromaticAberrationSettings"].update(
        _isEnabled=effects["ChromaticAberration"],
        _aniso=effects["ChromaticAberrationAniso"],
        _shift=effects["ChromaticAberrationShift"],
    )
    post["_fastBloomSettings"].update(
        _isEnabled=effects["BloomOptimized"],
        _intensity=effects["BloomOptimizedIntensity"],
        _threshold=effects["BloomOptimizedThreshold"],
        _blurSize=effects["BloomOptimizedBlurSize"],
    )
    for modern_name, legacy_name in (
        ("_ultimateBloomSettings", "UltimateBloom"),
        ("_fastVignetteSettings", "FastVignette"),
        ("_fisheyeSettings", "Fisheye"),
        ("_tonemappingSettings", "Tonemapping"),
    ):
        post[modern_name]["_isEnabled"] = effects[legacy_name]
    tonemap = post["_tonemappingSettings"]
    for name in ("White", "AdaptionSpeed", "ExposureAdjustment", "MiddleGrey", "AdaptiveTextureSize", "Type"):
        tonemap["_" + name[0].lower() + name[1:]] = effects[name]


LEGACY_CAMERA_COMPONENTS = {"ScopeCameraData", "ScopeThermalVisionData", "ScopeEffectsData"}


def local_references(value, field=None):
    if isinstance(value, dict):
        if "m_FileID" in value and "m_PathID" in value:
            if value["m_FileID"] == 0:
                yield value["m_PathID"], field
        else:
            for name, child in value.items():
                yield from local_references(child, field or name)
    elif isinstance(value, (list, tuple)):
        for child in value:
            yield from local_references(child, field)


def prune_legacy_camera_components(asset):
    member = mono_components(asset, "OpticSight")["mode_000"].assets_file
    old = {
        obj.path_id: script_for(obj).path_id
        for obj in member.objects.values()
        if obj.type.name == "MonoBehaviour" and script_name(obj) in LEGACY_CAMERA_COMPONENTS
    }
    if len(old) != len(MODES) * len(LEGACY_CAMERA_COMPONENTS):
        raise ValueError("Expected three obsolete camera behaviours for each Holosun mode.")
    outdated = set(old) | set(old.values())
    modified = set()
    for obj in member.objects.values():
        data = obj.read_typetree()
        contacts = [(path_id, field) for path_id, field in local_references(data) if path_id in outdated]
        if not contacts:
            continue
        if obj.path_id in old and contacts == [(old[obj.path_id], "m_Script")]:
            continue
        if obj.type.name == "GameObject" and all(path_id in old and field == "m_Component" for path_id, field in contacts):
            if len(contacts) != len(LEGACY_CAMERA_COMPONENTS) or obj.read().m_Name != "optic_camera":
                raise ValueError(f"Unexpected obsolete camera components on {obj.path_id}")
            data["m_Component"] = [pair for pair in data["m_Component"]
                                  if pair["component"]["m_FileID"] != 0 or pair["component"]["m_PathID"] not in old]
        elif obj.type.name == "AssetBundle" and all(field == "m_PreloadTable" for _, field in contacts):
            preload = data["m_PreloadTable"]
            dropped = [i for i, ptr in enumerate(preload)
                       if ptr["m_FileID"] == 0 and ptr["m_PathID"] in outdated]
            for entry in [data["m_MainAsset"], *(info for _, info in data["m_Container"])]:
                start = entry["preloadIndex"]
                stop = start + entry["preloadSize"]
                if not 0 <= start <= stop <= len(preload):
                    raise ValueError("Invalid Holosun preload range.")
                new_start = start - bisect_left(dropped, start)
                new_stop = stop - bisect_left(dropped, stop)
                entry["preloadIndex"] = new_start
                entry["preloadSize"] = new_stop - new_start
            data["m_PreloadTable"] = [ptr for ptr in preload if ptr["m_FileID"] != 0 or ptr["m_PathID"] not in outdated]
        else:
            raise ValueError(f"Obsolete Holosun camera data is still needed by object {obj.path_id}.")
        obj.save_typetree(data)
        modified.add(obj.path_id)
    if len(modified) != len(MODES) + 1:
        raise ValueError("Expected four optic_camera GameObjects and one AssetBundle preload table.")
    for path_id in old:
        del member.objects[path_id]
    return modified, set(old), outdated


def convert(source, donor, output):
    asset = UnityPy.load(str(source))
    reference = UnityPy.load(str(donor))
    if str(asset.file.version_engine) != "2022.3.43f1":
        raise ValueError("Expected the legacy Holosun Unity 2022.3.43f1 bundle.")
    if str(reference.file.version_engine) != "6000.5.7f1":
        raise ValueError("Expected the stock REAP-IR from Unity 6000.5.7f1.")
    modes = mono_components(asset, "OpticSight")
    if set(modes) != MODES:
        raise ValueError("Expected all four unique Holosun optic modes.")
    stock_sight = mono_components(reference, "OpticSight")["mode_000"]
    stock_sight_tree = stock_sight.read_typetree()
    stock_settings = follow(stock_sight, stock_sight_tree["_opticSettings"])
    stock_settings_tree = stock_settings.read_typetree()
    if script_name(stock_settings) != "OpticSettings":
        raise ValueError("Stock REAP-IR must use OpticSettings.")
    stock_settings_script = script_for(stock_settings)
    stock_sight_script = script_for(stock_sight)

    payloads = []
    for name, sight in sorted(modes.items()):
        old_sight = sight.read_typetree()
        old_settings_obj = follow(sight, old_sight["ScopeData"])
        old_settings = old_settings_obj.read_typetree()
        siblings = decompose_camera(old_settings_obj, old_settings)
        camera = siblings["ScopeCameraData"].read_typetree()
        thermal = follow(old_settings_obj, old_settings["ThermalVisionData"]).read_typetree()
        effects = follow(old_settings_obj, old_settings["PostEffectsData"]).read_typetree()

        settings = deepcopy(stock_settings_tree)
        for field in IDENTITY_FIELDS:
            settings[field] = old_settings[field]
        update_calibration(settings, camera, thermal, effects, name == RED_DOT_MODE)

        sight_data = deepcopy(stock_sight_tree)
        for field in IDENTITY_FIELDS + SIGHT_FIELDS:
            sight_data[field] = old_sight[field]
        sight_data["_opticSettings"] = old_sight["ScopeData"]
        payloads.append((name, sight, old_settings_obj, sight_data, settings))

    archived = modes["mode_000"].assets_file
    original_raw = {o.path_id: o.get_raw_data() for o in archived.objects.values()}
    converted_ids = set()
    def modernize_type(target, stock):
        target_type = target.serialized_type
        stock_type = stock.serialized_type
        if target_type.class_id != stock_type.class_id:
            raise ValueError("Mismatched MonoBehaviour class definitions.")
        # The local script table remains valid because its MonoScript IDs are preserved.
        target_type.script_id = stock_type.script_id
        target_type.old_type_hash = stock_type.old_type_hash
        target_type.node = stock_type.node

    settings_obj = payloads[0][2]
    settings_script = script_for(settings_obj)
    sight_script = script_for(payloads[0][1])
    settings_script.save_typetree(stock_settings_script.read_typetree())
    sight_script.save_typetree(stock_sight_script.read_typetree())
    converted_ids.update((settings_script.path_id, sight_script.path_id))
    modernize_type(payloads[0][1], stock_sight)
    modernize_type(settings_obj, stock_settings)
    for name, sight, old_settings_obj, sight_data, settings in payloads:
        sight.save_typetree(sight_data)
        old_settings_obj.save_typetree(settings)
        converted_ids.update((sight.path_id, old_settings_obj.path_id))

    modernized = UnityPy.load(asset.file.save(packer="lz4"))
    cleaned, removed, outdated = prune_legacy_camera_components(modernized)
    converted_ids.update(cleaned)
    result = modernized.file.save(packer="lz4")
    reloaded = UnityPy.load(result)
    modes = mono_components(reloaded, "OpticSight")
    if set(modes) != MODES:
        raise ValueError("Output lost a Holosun optic mode.")
    for name, sight in sorted(modes.items()):
        migrated = next(item for item in payloads if item[0] == name)
        sight_data = sight.read_typetree()
        settings_obj = follow(sight, sight_data["_opticSettings"])
        settings = settings_obj.read_typetree()
        new_camera = decompose_camera(settings_obj, settings)
        old_mode_go = follow(sight, sight_data["m_GameObject"])
        if (
            script_name(settings_obj) != "OpticSettings"
            or new_camera["OpticSettings"].path_id != settings_obj.path_id
            or sight.path_id != migrated[1].path_id
            or settings_obj.path_id != migrated[2].path_id
            or sight_data != migrated[3]
            or settings != migrated[4]
        ):
            raise ValueError(f"Mode migration did not round-trip exactly for {name}")
        for connector in settings["_thermalVision"]["_rampPaletteSettings"]["_connectors"]:
            if follow(settings_obj, connector["Texture"]).type.name != "Texture2D":
                raise ValueError(f"Missing Holosun thermal ramp texture in {name}")
        print(f"{old_mode_go.read().m_Name}: camera FOV {settings['_camera']['_discrete']['_fieldOfView']}, thermal {settings['_thermalVision']['_isEnabled']}")

    written = {o.path_id: o.get_raw_data() for o in modes["mode_000"].assets_file.objects.values()}
    if written.keys() != original_raw.keys() - removed or any(
        written[k] != v for k, v in original_raw.items() if k not in converted_ids | removed
    ):
        raise ValueError("Unrelated Holosun components, meshes, materials or textures changed.")
    for obj in reloaded.objects:
        if any(pid in outdated for pid, _ in local_references(obj.read_typetree())):
            raise ValueError(f"Obsolete Holosun camera reference remains on {obj.path_id}.")
    for name, member in asset.file.files.items():
        if name != archived.name and reloaded.file.files[name].bytes != member.bytes:
            raise ValueError(f"Unrelated resource stream changed: {name}")
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(result)
    print(f"Removed {len(removed)} obsolete camera behaviours and adjusted {len(cleaned)} component/preload objects.")
    print(f"Verified {len(written) - len(converted_ids)} byte-identical other objects.")


def main():
    parser = ArgumentParser(description="Convert the four Holosun optic modes to the SPT 5.0 OpticSettings schema.")
    parser.add_argument("source", type=Path)
    parser.add_argument("stock_reap", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.source.resolve() == args.output.resolve():
        parser.error("Choose a separate output file for validation.")
    convert(args.source, args.stock_reap, args.output)


if __name__ == "__main__":
    main()

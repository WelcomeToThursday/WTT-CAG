using System.Collections.Generic;
using UnityEngine;

namespace WTT_CAG.Client.Core;

// What the heat passes need to know about a renderer, worked out once when it is first seen.
internal static class WarmMesh
{
    private static readonly List<Material> Materials = new();

    // Meshes only - not particles, trails, muzzle jets or other additive effects.
    public static bool Is(Renderer? renderer)
    {
        if (!renderer || renderer is not (MeshRenderer or SkinnedMeshRenderer)) { return false; }

        var material = renderer!.sharedMaterial;
        var shader = material && material!.shader ? material.shader.name : "";

        return !shader.Contains("Additive") && !shader.Contains("Particles");
    }

    public static Mesh? MeshOf(Renderer renderer) => renderer switch
    {
        SkinnedMeshRenderer skinned => skinned.sharedMesh,
        _ => renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null
    };

    // Submeshes that have a material to be drawn with.
    public static int SubMeshes(Renderer renderer)
    {
        var mesh = MeshOf(renderer);

        if (!mesh) { return 0; }

        renderer.GetSharedMaterials(Materials);

        return Mathf.Min(Materials.Count, mesh!.subMeshCount);
    }
}

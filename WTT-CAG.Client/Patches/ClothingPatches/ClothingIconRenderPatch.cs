using System.Reflection;
using System.Threading.Tasks;
using Diz.Jobs;
using EFT;
using EFT.Customization;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;
using WTT_CAG.Client.Core;
using RenderModelResult = IconCreatorBase<EFT.Customization.CustomizationClothing, EFT.Customization.ClothingIcon>.RenderModelResult;
using SpriteFactory = IconCreatorBase<EFT.Customization.CustomizationClothing, EFT.Customization.ClothingIcon>.SpriteFactory;

// Harmony injects __instance and __result by name, so they can't follow the naming rule.
// ReSharper disable InconsistentNaming

namespace WTT_CAG.Client.Patches.ClothingPatches;

/// <summary>
/// Replaces ClothingIconCreator.RenderModel with a version that can't jam.
///
/// The vanilla method shares one preview object ("Preview GO") between every
/// clothing icon render and guards it with a _containerIsBusy flag. Renders
/// queue up behind that flag, and End() (closing the clothing screen) destroys
/// the preview object and nulls its MeshFilter while they wait. The next render
/// then hits a null MeshFilter (the NRE in set_sharedMesh). That exception
/// leaves _containerIsBusy stuck on true, so every icon after it waits forever
/// and no clothing icons load for the rest of the session.
///
/// Custom clothing makes this likely because none of it has a cached icon on
/// disk yet, so a whole batch of renders queues up at once.
///
/// This version does the same work, but rebuilds the preview object if it's
/// gone and always releases the busy flag.
/// </summary>
public class ClothingIconRenderPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ClothingIconCreator), nameof(ClothingIconCreator.RenderModel));
    }

    [PatchPrefix]
    public static bool Prefix(ClothingIconCreator __instance, CustomizationClothing clothing,
                              SpriteFactory spriteFactory, ref Task<RenderModelResult> __result)
    {
        __result = RenderModelSafe(__instance, clothing, spriteFactory);
        return false;
    }

    private static async Task<RenderModelResult> RenderModelSafe(ClothingIconCreator creator,
                                                                 CustomizationClothing clothing,
                                                                 SpriteFactory spriteFactory)
    {
        var asset = creator._easyAssets.GetAsset<GameObject>(clothing.Prefab.path, clothing.Prefab.rcid);
        var skin = asset != null ? asset.GetComponentInChildren<SkinnedMeshRenderer>() : null;

        if (skin == null)
        {
            return default;
        }

        while (creator._containerIsBusy)
        {
            await JobScheduler.Yield();
        }

        creator._containerIsBusy = true;

        try
        {
            // Checked after the wait, not before: End() can run while we're queued.
            EnsurePreviewObject(creator);

            if (!creator._clothingMeshContainer.activeSelf)
            {
                creator._clothingMeshContainer.SetActive(true);
            }

            creator._filter.sharedMesh = skin.sharedMesh;
            creator._renderer.sharedMaterial = skin.sharedMaterial;

            var sprite = await spriteFactory(creator._clothingMeshContainer, asset!.GetComponent<PreviewPivot>());

            return new RenderModelResult { sprite = sprite, zeroMipWasLoaded = true };
        }
        finally
        {
            creator._containerIsBusy = false;
        }
    }

    private static void EnsurePreviewObject(ClothingIconCreator creator)
    {
        if (creator._clothingMeshContainer != null && creator._filter != null && creator._renderer != null)
        {
            return;
        }

        CagLog.Debug("[WTT-CAG] Clothing icon preview object was gone - rebuilding it.");

        if (creator._clothingMeshContainer != null)
        {
            Object.Destroy(creator._clothingMeshContainer);
        }

        // Same setup as vanilla. The next End() cleans it up as usual.
        creator.Begin();
    }
}
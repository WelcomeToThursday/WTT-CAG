using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace WTT_CAG.Client.Patches.HelmetAccessoryPatches;

// The server gives every night vision helmet slots for a counterweight, a strobe and a light, but no helmet model has a
// place for them. The game looks for a child named after the slot, so each is added where such a part goes.
// The accessory editor moves it from there.
public class HelmetSlotBonePatch : ModulePatch
{
    private const string Counterweight = "mod_counterweight";
    private const string Strobe = "mod_strobe";
    private const string Light = "mod_flashlight";

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ObjectsFactory), nameof(ObjectsFactory.AttachMods));
    }

    [PatchPrefix]
    public static void Prefix(ContainerCollection containerCollection, ContainerCollectionView collectionView)
    {
        if (containerCollection is not Item item || !collectionView.GameObject) { return; }

        Transform? root = null;
        var shell = default(Bounds);

        foreach (var container in containerCollection.Containers)
        {
            if (container is not Slot { ID: Counterweight or Strobe or Light } slot) { continue; }

            // A weapon part with a light slot of its own has a bone for it.
            if (slot.ID == Light && item is not Headwear) { continue; }

            // Pooled models keep theirs.
            if (collectionView.GameObject.transform.Find(slot.ID)) { continue; }

            if (!root)
            {
                root = collectionView.GameObject.transform;
                shell = ShellOf(root);
            }

            AddBone(root!, slot.ID, PlaceFor(slot.ID, root!, shell));
        }
    }

    // Helmet models have y up and z to the front, and their slot bones are turned -90 degrees about x.
    private static void AddBone(Transform root, string name, Vector3 position)
    {
        var bone = new GameObject(name).transform;

        bone.SetParent(root, false);
        bone.localPosition = position;
        bone.localRotation = Quaternion.Euler(-90f, 0f, 0f);
    }

    private static Vector3 PlaceFor(string slot, Transform root, Bounds shell)
    {
        switch (slot)
        {
            case Counterweight: return new Vector3(0f, shell.center.y, shell.min.z);
            case Strobe: return new Vector3(0f, shell.max.y, shell.center.z);
        }

        // The light: the left rail, where helmets with a rail mount have a bone of their own.
        var rail = root.Find("mod_mount");

        if (rail && rail.localPosition.x < -0.08f) { return rail.localPosition; }

        return new Vector3(shell.min.x + 0.008f, Mathf.Lerp(shell.min.y, shell.max.y, 0.68f), 0f);
    }

    private static Bounds ShellOf(Transform root)
    {
        var bounds = default(Bounds);
        var any = false;

        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (!filter.sharedMesh) { continue; }

            var mesh = filter.sharedMesh.bounds;
            var toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;

            for (var corner = 0; corner < 8; corner++)
            {
                var sign = new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f);
                var point = toRoot.MultiplyPoint3x4(mesh.center + Vector3.Scale(mesh.extents, sign));

                if (any) { bounds.Encapsulate(point); }
                else { bounds = new Bounds(point, Vector3.zero); }

                any = true;
            }
        }

        return any ? bounds : new Bounds(new Vector3(0f, 0.06f, 0.03f), new Vector3(0.24f, 0.28f, 0.28f));
    }
}

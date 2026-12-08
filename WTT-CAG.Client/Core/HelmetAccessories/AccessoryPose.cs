using UnityEngine;

namespace WTT_CAG.Client.Core.HelmetAccessories;

// A pose delta in the accessory root's parent-slot local space, applied on top of the vanilla
// local pose captured at insert time:
//   position = basePosition + PositionDelta
//   rotation = RotationDelta * baseRotation
// Scale, parent and the instance graph are never touched.
public readonly struct AccessoryPose(Vector3 positionDelta, Quaternion rotationDelta)
{
    public readonly Vector3 PositionDelta = positionDelta;
    public readonly Quaternion RotationDelta = rotationDelta;

    public static readonly AccessoryPose Identity = new(Vector3.zero, Quaternion.identity);

    public Vector3 ApplyPosition(Vector3 basePosition) => basePosition + PositionDelta;

    public Quaternion ApplyRotation(Quaternion baseRotation) => RotationDelta * baseRotation;

    public bool IsIdentity => PositionDelta.sqrMagnitude < 1e-12f && Quaternion.Dot(RotationDelta, Quaternion.identity) > 0.9999999f;

    // Builds a validated pose from raw components. Returns false (with a reason) for non-finite
    // values or a zero quaternion; otherwise the rotation is normalised and sign-canonicalised (w >= 0)
    // so q and -q round-trip to identical JSON.
    public static bool TryCreate(float px, float py, float pz, float qx, float qy, float qz, float qw, out AccessoryPose pose, out string? error)
    {
        pose = Identity;
        error = null;

        if (!Finite(px) || !Finite(py) || !Finite(pz))
        {
            error = "position delta has a non-finite component";
            return false;
        }

        if (!Finite(qx) || !Finite(qy) || !Finite(qz) || !Finite(qw))
        {
            error = "rotation delta has a non-finite component";
            return false;
        }

        var lengthSq = (double)qx * qx + (double)qy * qy + (double)qz * qz + (double)qw * qw;

        if (lengthSq < 1e-12)
        {
            error = "rotation delta is a zero quaternion";
            return false;
        }

        var inv = 1.0 / System.Math.Sqrt(lengthSq);

        if (qw < 0f) { inv = -inv; }

        pose = new AccessoryPose(
            new Vector3(px, py, pz),
            new Quaternion((float)(qx * inv), (float)(qy * inv), (float)(qz * inv), (float)(qw * inv)));

        return true;
    }

    public static bool TryCreate(Vector3 position, Quaternion rotation, out AccessoryPose pose, out string? error)
    {
        return TryCreate(position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w, out pose, out error);
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}

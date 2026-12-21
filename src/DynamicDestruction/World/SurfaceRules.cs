using UnityEngine;

namespace DynamicDestruction.World;

// Which scene colliders count as breakable structure.
internal sealed class SurfaceRules
{
    public const int SurfaceLayers = (1 << 12) | (1 << 18) | (1 << 11) | (1 << 30) | 1;
    public const int ProbeLayers = SurfaceLayers | (1 << 9) | (1 << 22);

    public VehicleFilter Vehicles { get; } = new();

    public static bool SupportedShape(Collider shape) => shape is MeshCollider mesh
        ? mesh.sharedMesh != null
        : shape is BoxCollider or SphereCollider or CapsuleCollider;

    public bool StaticTarget(Collider shape) => shape != null && shape.enabled && !shape.isTrigger &&
        shape.attachedRigidbody == null && (SurfaceLayers & (1 << shape.gameObject.layer)) != 0 &&
        shape.gameObject.scene.buildIndex >= 0 && shape.GetComponentInParent<EFT.Interactive.InteractableObject>() == null &&
        shape.GetComponentInParent<CharacterController>() == null && shape.GetComponentInParent<EFT.Player>() == null &&
        !Vehicles.Contains(shape, (shape as MeshCollider)?.sharedMesh);

    // Door leaves take blast damage through the same anchored patch as the hand tools.
    public bool BlastTarget(Collider shape) => SupportedShape(shape) && (StaticTarget(shape) || DoorOwner(shape) != null);

    public static EFT.Interactive.Door? DoorOwner(Collider shape)
    {
        if (shape == null || !shape.enabled || shape.isTrigger ||
            shape.attachedRigidbody != null && !shape.attachedRigidbody.isKinematic) return null;
        return shape.GetComponentInParent<EFT.Interactive.InteractableObject>() as EFT.Interactive.Door;
    }
}

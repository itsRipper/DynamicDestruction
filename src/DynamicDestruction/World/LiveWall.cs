using System.Collections;
using System.Collections.Generic;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.World;

internal enum WallStatus
{
    Dormant,
    Preparing,
    Ready,
    Failed,
}

// One unique mesh of the scene's shells (per mesh and shell object) and every component that uses it, shared
// by every wall whose shells include it: a rebuild cuts it with the holes of all those walls. Replacement is
// in place, so renderers, materials, layers, LOD groups, BallisticCollider settings and Perfect Culling
// references stay the game's own.
internal sealed class MeshSlot
{
    public MeshSlot(Mesh original, UnityMeshes.Fingerprint fingerprint, PartRole role, Transform shell, Affine localToWorld)
    {
        Original = original;
        Fingerprint = fingerprint;
        Role = role;
        ShellTransform = shell;
        LocalToWorld = localToWorld;
    }

    public (int, string, bool) Address { get; set; }
    public Mesh Original { get; }
    public UnityMeshes.Fingerprint Fingerprint { get; }
    public PartRole Role { get; set; }
    public List<PartRole> Uses { get; } = new List<PartRole>();
    public Transform ShellTransform { get; }
    public string ShellKey { get; set; } = "";
    public Affine LocalToWorld { get; }
    public List<MeshFilter> Filters { get; } = new List<MeshFilter>();
    public List<MeshCollider> Colliders { get; } = new List<MeshCollider>();
    public List<string> Objects { get; } = new List<string>();
    public List<GameObject> Owners { get; } = new List<GameObject>();
    public string? Ballistic { get; set; }
    public string? VisualMaterial { get; set; }
    public bool Unloadable { get; set; }
    public List<LiveWall> Walls { get; } = new List<LiveWall>();
    public SurgeryPart? Part { get; set; }
    public bool Busy { get; set; }

    // Read again from the game files if a wall near it loads later. A primitive's geometry has no file.
    public void Release()
    {
        if (Primitive != null) return;
        foreach (var wall in Walls)
            if (wall.Status is WallStatus.Ready or WallStatus.Preparing) return;
        Part = null;
    }

    public Mesh? Replacement { get; private set; }
    public PrimitiveSurface? Primitive { get; set; }
    private bool _empty;
    public bool UsesCollider(Collider collider) => Primitive?.Source == collider ||
        Primitive?.Replacement == collider || collider is MeshCollider mesh && Colliders.Contains(mesh);

    private readonly Dictionary<Renderer, Material[]> _surfaces = new();

    public void SetRim(CutResult cut, Material? brick)
    {
        RestoreSurfaces();
        var lists = cut.Mesh.SubMeshes;
        var last = lists.Count - 1;
        if (last != Original.subMeshCount) return;
        var face = cut.DominantSubMesh;
        if (brick != null && Filters.Count > 0)
        {
            foreach (var filter in Filters)
            {
                if (filter == null) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                if (materials.Length != last || materials[face] == null ||
                    WallMaterials.FromVisual(materials[face].name) != WallMaterials.Brick)
                {
                    _surfaces.Clear();
                    break;
                }
                _surfaces[renderer] = materials;
            }
            if (_surfaces.Count > 0)
            {
                foreach (var pair in _surfaces)
                {
                    var extended = new Material[last + 1];
                    pair.Value.CopyTo(extended, 0);
                    extended[last] = brick;
                    pair.Key.sharedMaterials = extended;
                }
                return;
            }
        }
        lists[face].AddRange(lists[last]);
        lists.RemoveAt(last);
    }

    private void RestoreSurfaces()
    {
        foreach (var pair in _surfaces)
            if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
        _surfaces.Clear();
    }

    public int SwapVersion { get; private set; }

    public void Show(Mesh? replacement)
    {
        SwapVersion++;
        var previous = Replacement;
        var shown = Shown;
        Replacement = replacement;
        _empty = replacement == null;
        if (Primitive != null) Primitive.Show(replacement);
        else Assign(shown, replacement);
        if (previous != null) Object.Destroy(previous);
    }

    public void Restore()
    {
        SwapVersion++;
        RestoreSurfaces();
        if (Replacement == null && !_empty) return;
        if (Primitive != null) Primitive.Restore();
        else Assign(Shown, Original);
        if (Replacement != null) Object.Destroy(Replacement);
        Replacement = null;
        _empty = false;
    }

    private readonly StaticMeshSwap _swap = new();

    private Mesh? Shown => _empty ? null : Replacement ?? Original;

    // A component that no longer shows our mesh was changed by someone else (another mod): leave it to them.
    private void Assign(Mesh? shown, Mesh? mesh)
    {
        foreach (var filter in Filters)
            if (filter != null && filter.sharedMesh == shown) filter.sharedMesh = mesh;
        foreach (var collider in Colliders)
            if (collider != null && collider.sharedMesh == shown) _swap.Assign(collider, Original, mesh);
    }
}

internal sealed class LiveWall
{
    public SurfacePlan? PublishedPlan { get; set; }
    public int Ordinal { get; set; }
    public bool Unpaired { get; set; }
    public LiveWall(WallDefinition definition)
    {
        Definition = definition;
        State = NewState(definition);
        Frame = definition.Frame();
        Box = WallIndex.Bounds(definition);
    }

    public WallDefinition Definition { get; private set; }
    public WallState State { get; private set; }
    public WallFrame Frame { get; private set; }
    // Impacts that reached the wall before it was loaded: applied once its material and slab are known (a
    // dormant wall's definition is a guess; applying early would use the wrong hardness).
    public List<WallImpact> Pending { get; } = new List<WallImpact>();
    public List<Transform> PropShells { get; } = new List<Transform>();
    public bool CandidatesAdded { get; set; }
    // The search for them, while it runs ahead of an impact.
    public IEnumerator? Candidates { get; set; }
    public MeshSlot? ContactSlot { get; set; }
    // The hit a contact patch was made from: a co-op peer rebuilds the same patch from it.
    public Vector3? ContactPoint { get; set; }
    public Vector3 ContactNormal { get; set; }
    public ContactShape ContactShape { get; set; }
    public bool Protected { get; set; }
    public string? Fit { get; set; }

    // Only before the first rebuild (nothing is shown yet).
    public void Refit(WallDefinition fitted)
    {
        Definition = fitted;
        Frame = fitted.Frame();
        State = NewState(fitted);
    }

    public System.Action<LiveWall>? Damaged { get; set; }

    private WallState NewState(WallDefinition definition) => new(definition) { Changed = () => Damaged?.Invoke(this) };

    public int ApplyPending()
    {
        var changed = 0;
        foreach (var impact in Pending)
            if (WallEventLog.Apply(State, impact)) changed++;
        Pending.Clear();
        return changed;
    }

    // A co-op client's own guess at a contact patch gives way to the host's. The object stays the same, so tools
    // working on it, its index entry and its mesh slots remain valid; it loads again with the new outline.
    public void Reshape(WallDefinition definition, ContactShape shape)
    {
        Refit(definition);
        Box = WallIndex.Bounds(definition);
        ContactShape = shape;
        Unpaired = shape.Unpaired;
        Shells.Clear();
        Renderers.Clear();
        Props = null;
        Fit = null;
        Protected = false;
        Load = null;
        Status = WallStatus.Dormant;
    }

    public (Vec3 Min, Vec3 Max) Box { get; private set; }
    // The preparation whose result this wall takes; any other is out of date.
    public WallLoad? Load { get; set; }
    public List<Transform?> Shells { get; } = new();
    public List<MeshSlot> Slots { get; } = new List<MeshSlot>();
    public List<Renderer> Renderers { get; } = new List<Renderer>();
    public WallStatus Status { get; set; } = WallStatus.Preparing;
    public Transform? DoorAnchor { get; set; }
    // The door leaf was blown off whole: its cut patch throws no debris of its own.
    public bool Blown { get; set; }
    public Matrix4x4 InitialPose { get; set; }
    public Vector3 OriginalPoint(Vector3 point) => DoorAnchor == null ? point :
        InitialPose.MultiplyPoint3x4(DoorAnchor.InverseTransformPoint(point));

    public bool Owns(Collider collider)
    {
        foreach (var slot in Slots)
            if (slot.UsesCollider(collider)) return true;
        return false;
    }

    public int AppliedRevision { get; set; }

    // Already cut there, but the colliders still show the wall as it was before the running rebuild.
    public bool OpenSoon(Point2 point) =>
        Status == WallStatus.Ready && State.Revision != AppliedRevision && State.IsOpenAt(point);

    // How far off a wall's faces a tool hit still counts as on it (m).
    public const double ContactDepth = 0.15;

    // Whether a hit another machine reported on this wall lies on material that is still there.
    public bool Takes(Vector3 position)
    {
        if (Status == WallStatus.Failed || Protected || Collapsed) return false;
        var world = UnityMeshes.Vec(OriginalPoint(position));
        var depth = Frame.Depth(world);
        var point = Frame.Project(world);
        return depth >= -ContactDepth && depth <= Definition.Thickness + ContactDepth && State.Core.Contains(point) && !State.IsOpenAt(point);
    }

    public int NextImpact { get; set; } = 1;
    public List<ConvexPolygon2> ShownHoles { get; } = new List<ConvexPolygon2>();
    public IReadOnlyList<ConvexPolygon2> ShownOpenings { get; set; } = System.Array.Empty<ConvexPolygon2>();
    public HashSet<long> ShownCells { get; } = new HashSet<long>();
    public int ShownReleased { get; set; }
    public double BlastAt { get; set; }
    public Vector3? LastBlast { get; set; }
    public double LastStrength { get; set; } = 1.0;
    public Material? DebrisMaterial { get; set; }
    public AttachedPropSet? Props { get; set; }
    public bool Collapsed { get; set; }
    public bool CollapseSlabsShown { get; set; }
    public string Id => Definition.WallId;
    public bool IsBusy
    {
        get
        {
            foreach (var slot in Slots)
                if (slot.Busy) return true;
            return false;
        }
    }
    public bool IsOpen => Status == WallStatus.Ready && ShownHoles.Count != 0;

    public int ShellOf(MeshSlot slot) => Slots.Contains(slot) ? Shells.IndexOf(slot.ShellTransform) : -1;
}

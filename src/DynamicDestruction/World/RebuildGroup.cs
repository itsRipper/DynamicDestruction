using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.World;

// Dirty walls form the rebuild group; unchanged neighbours only contribute their existing cuts.
internal sealed class RebuildGroup
{
    public readonly List<WallSnapshot> Walls = new();
    public readonly List<MeshSlot> Slots = new();
    public readonly List<LiveWall> Jobs = new();
    public readonly List<SurfaceJob> Surfaces = new();
    public readonly List<List<ConvexPolygon2>> Holes = new();

    public bool Contains(LiveWall wall) => IndexOf(wall) >= 0;

    public int IndexOf(LiveWall wall)
    {
        for (var index = 0; index < Walls.Count; index++)
            if (Walls[index].Wall == wall) return index;
        return -1;
    }

    // Null while a rebuild on one of the shared meshes is in flight.
    public static RebuildGroup? Of(LiveWall seed)
    {
        var group = new RebuildGroup();
        var walls = new HashSet<LiveWall> { seed };
        var order = new List<LiveWall> { seed };
        var slots = new HashSet<MeshSlot>();
        var queue = new Queue<LiveWall>();
        queue.Enqueue(seed);
        while (queue.Count > 0)
        {
            var wall = queue.Dequeue();
            foreach (var slot in wall.Slots)
            {
                if (!slots.Add(slot)) continue;
                if (slot.Busy) return null;
                group.Slots.Add(slot);
                foreach (var other in slot.Walls)
                {
                    if (walls.Contains(other) || other.Status != WallStatus.Ready ||
                        other.State.Revision == other.AppliedRevision) continue;
                    walls.Add(other);
                    order.Add(other);
                    queue.Enqueue(other);
                }
            }
        }
        foreach (var wall in order)
            group.Walls.Add(new WallSnapshot(wall, wall.State) { BlastAt = wall.BlastAt });
        // Preserve cuts on shared meshes, without pulling every unchanged neighbour's
        // other meshes into this rebuild.
        var included = new HashSet<LiveWall>();
        foreach (var slot in group.Slots)
        foreach (var wall in slot.Walls)
        {
            if (wall.Status != WallStatus.Ready || !wall.State.HasHoles || !included.Add(wall)) continue;
            group.Jobs.Add(wall);
            group.Holes.Add(new List<ConvexPolygon2>(wall.State.Holes));
        }
        return group;
    }
}

// What a rebuild publishes for one wall, taken when the rebuild starts. The state keeps changing while the
// cut runs, and an intermediate result must show the debris of its own revision, not of the latest.
internal sealed class WallSnapshot
{
    public WallSnapshot(LiveWall wall, WallState state) : this(wall, state, state.Revision, state.ResetEpoch) { }

    // A charge preview cuts a predicted state that the wall reaches with its next revision.
    public WallSnapshot(LiveWall wall, WallState state, int revision, int epoch)
    {
        Wall = wall;
        Revision = revision;
        Epoch = epoch;
        Openings = state.Openings;
        Broken = new List<KeyValuePair<long, FractureCell>>(state.Broken);
        Released = state.Released.Count;
        var events = state.Impacts;
        Explosive = events.Count > 0 && events[events.Count - 1].Source.Blast();
        Tracing = events.Count > 0 && events[events.Count - 1].Source.Cutting();
    }

    public LiveWall Wall { get; }
    public int Revision { get; }
    public int Epoch { get; }
    public IReadOnlyList<ConvexPolygon2> Openings { get; }
    public List<KeyValuePair<long, FractureCell>> Broken { get; }
    // The released pieces of the state are only appended to until a reset, so a count is a snapshot.
    public int Released { get; }
    public bool Explosive { get; }
    public bool Tracing { get; }
    public double BlastAt { get; set; }
}

// Speculative geometry is private CPU data. No renderer, collider or wall state
// changes until the fuse expires. An intervening swap invalidates the snapshot.
internal sealed class ChargePreview
{
    public ChargePreview(LiveWall target, int sequence, RebuildGroup group)
    {
        Target = target;
        Sequence = sequence;
        Group = group;
        foreach (var slot in group.Slots) Versions.Add(slot.SwapVersion);
    }

    public LiveWall Target { get; }
    public int Sequence { get; }
    public RebuildGroup Group { get; }
    public List<int> Versions { get; } = new();
    public List<MeshSlot>? Slots { get; set; }
    public List<SurgeryOutput>? Outputs { get; set; }
    public double WorkerMs { get; set; }

    public bool Matches(LiveWall wall, int sequence)
    {
        var snapshot = Group.Walls[0];
        if (Target != wall || Sequence != sequence || snapshot.Epoch != wall.State.ResetEpoch || snapshot.Revision != wall.State.Revision)
            return false;
        for (var i = 0; i < Group.Slots.Count; i++)
            if (Group.Slots[i].SwapVersion != Versions[i]) return false;
        return true;
    }
}

internal sealed class PendingBake
{
    public PendingBake(RebuildGroup group, List<MeshSlot> slots, List<SurgeryOutput> outputs, Mesh?[] built, Task work,
        double workerMs, double uploadMs)
    {
        Group = group;
        Slots = slots;
        Outputs = outputs;
        Built = built;
        Work = work;
        WorkerMs = workerMs;
        UploadMs = uploadMs;
        Wait = Stopwatch.StartNew();
    }

    public RebuildGroup Group { get; }
    public List<MeshSlot> Slots { get; }
    public List<SurgeryOutput> Outputs { get; }
    public Mesh?[] Built { get; }
    public Task Work { get; }
    public double WorkerMs { get; }
    public double UploadMs { get; }
    public Stopwatch Wait { get; }
}

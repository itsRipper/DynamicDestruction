using System.Collections.Generic;
using System.Threading.Tasks;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace DynamicDestruction.World;

internal sealed class ColliderBake
{
    private readonly List<(ulong Id, MeshColliderCookingOptions Options)> _jobs = new();

    public void Add(Mesh mesh, MeshCollider collider)
    {
        // Static convex sources also receive an open, nonconvex replacement.
        if (mesh.vertexCount == 0) return;
        var job = (EntityId.ToULong(mesh.GetEntityId()), collider.cookingOptions);
        if (!_jobs.Contains(job)) _jobs.Add(job);
    }

    public Task Start() => _jobs.Count == 0 ? Task.CompletedTask : Task.Run(Bake);

    private void Bake()
    {
        using var scope = MainThread.AttachToIl2Cpp();
        // No object access on the worker. Shared users of a mesh must cook serially.
        foreach (var job in _jobs) Physics.BakeMesh(EntityId.FromULong(job.Id), false, job.Options);
    }
}

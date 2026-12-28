using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Random = System.Random;

namespace DynamicDestruction.World;

// Pooled cosmetic debris. Chunks are rigid bodies on layer 20 ("Shells", ejected casings): in
// EFT's collision matrix it hits the static world (High/LowPolyCollider, Terrain, Transparent, doors) but never
// players, loot or other debris, and it is not in the bullet hit mask, so debris neither blocks movement nor
// stops bullets. A fixed slot budget bounds the physics cost; the oldest chunk is recycled when it is full.
// Chunks use the wall's own material (box-projected UVs, 1 unit = 1 m).
internal sealed class DebrisPool
{
    // "Shells" in EFT's layer table.
    public const int Layer = 20;
    private const float FadeSeconds = 0.8f;
    // Static world a blast cannot push chunks through (LowPoly, Terrain, DoorLowPoly colliders).
    private const int BlockingMask = (1 << 18) | (1 << 11) | (1 << 9);
    private const float MaxPushSpeed = 10f;
    // Everything layer 20 collides with (EFT collision matrix): what a resting chunk can lie on.
    private const int SupportMask = (1 << 9) | (1 << 11) | (1 << 12) | (1 << 18) | (1 << 21) | (1 << 23) | (1 << 30);
    private const int SupportChecks = 6;
    // A physics step: nothing moves in between.
    private const float SupportInterval = 0.02f;
    private const int SpawnFrames = 8;
    private const double SpawnMs = 2;
    // The shadow of a smaller crumb is not worth a draw call.
    private const float ShadowSize = 0.12f;
    // Debris that came to rest stays until the budget recycles it;
    // what is still moving keeps the configured lifetime, so nothing lost keeps simulating.
    private const double SettledSeconds = 1800;
    public const float SoundSpeed = 1.8f;
    // A big masonry or wood piece hitting this hard breaks up; metal bends instead.
    private const float BreakSpeed = 6.5f;
    private const float BreakSize = 0.35f;
    private const float SoundCooldown = 0.18f;

    private readonly ManualLogSource _log;
    private readonly float _lifetime;
    private readonly DebrisSlots _slots;
    private readonly Chunk?[] _chunks;
    private readonly Dictionary<(int, int), Mesh> _meshes = new();
    private readonly Dictionary<DebrisMaterial, PhysicsMaterial> _physics = new();
    private readonly List<int> _expired = new();
    private readonly Random _rotation = new(5);
    private GameObject? _root;
    private readonly Queue<Pending> _spawns = new();
    private int _spawnsPerFrame;
    private float _nextSupport;
    private int _spawned;
    private int _supportCursor;
    private int _unsupported;
    private readonly Il2CppReferenceArray<Collider> _overlaps = new(32);
    // A piece leaves its wall through the cut it was part of. Its own wall's colliders are ignored for
    // this long: a slab fits its hole within a centimetre and jammed in the rim or between the faces,
    // hanging in place until it expired.
    private const float ClearWallSeconds = 0.6f;
    private readonly DestructionAudio? _audio;
    private readonly bool _breakUp;
    private readonly (int Slot, float Speed, Vector3 Point)[] _contacts = new (int, float, Vector3)[32];
    private int _contactCount;
    private readonly List<DebrisPiece> _split = new(5);
    private int _breakups, _hits;
    private float _hardest;

    public event Action<Vector3, DebrisMaterial>? Landed;

    private readonly struct Pending
    {
        public Pending(SlabPiece? slab, DebrisPiece piece, DebrisProfile profile, Material? material, int generation, Predicate<Collider>? wall) =>
            (Slab, Piece, Profile, Material, Generation, Wall) = (slab, piece, profile, material, generation, wall);

        public SlabPiece? Slab { get; }
        public DebrisPiece Piece { get; }
        public DebrisProfile Profile { get; }
        public Material? Material { get; }
        public int Generation { get; }
        public Predicate<Collider>? Wall { get; }
    }

    private sealed class Chunk
    {
        public Chunk(GameObject gameObject)
        {
            GameObject = gameObject;
            Filter = gameObject.AddComponent<MeshFilter>();
            Renderer = gameObject.AddComponent<MeshRenderer>();
            Renderer.shadowCastingMode = ShadowCastingMode.On;
            // Convex mesh collider of the drawn hull (ChunkShape): it rests exactly where it is drawn.
            Collider = gameObject.AddComponent<MeshCollider>();
            Collider.convex = true;
            Body = gameObject.AddComponent<Rigidbody>();
            // Small fast chunks tunnel through thin walls and floors with discrete detection, and stutter
            // without interpolation (physics 50 Hz, render 120 Hz).
            Body.interpolation = RigidbodyInterpolation.Interpolate;
            Body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            Body.maxDepenetrationVelocity = 1f;
            Body.angularDrag = 0.5f;
            Body.maxAngularVelocity = 25f;
        }

        public void Wake()
        {
            Fading = false;
            Settled = false;
            Rest();
            Restore();
            Body.useGravity = true;
            Collider.enabled = true;
            Body.isKinematic = false;
            Body.interpolation = RigidbodyInterpolation.Interpolate;
        }

        // Starts the fade: the chunk stops being simulated and sinks into what it rests on while it shrinks
        // (shrinking a resting collider made chunks hover).
        public void BeginFade()
        {
            Fading = true;
            Rest();
            FadeFrom = GameObject.transform.position;
            Body.interpolation = RigidbodyInterpolation.None;
            Body.isKinematic = true;
            Collider.enabled = false;
        }

        public GameObject GameObject { get; }
        public MeshFilter Filter { get; }
        public MeshRenderer Renderer { get; }
        public MeshCollider Collider { get; }
        public Rigidbody Body { get; }
        public float Size { get; set; }
        public float Sink { get; set; }
        public List<Collider> Ignored { get; } = new List<Collider>();
        public float ClearAt { get; set; }

        public bool Simulated { get; private set; }

        // EFT steps physics itself (Physics.simulationMode = Script) and only while a registered
        // rigidbody is active: grenades, EFT's breakable doors and loose parts register. Unregistered
        // debris froze where it spawned and moved only while a grenade happened to be in flight.
        // Registration ends when the object deactivates.
        public void Simulate()
        {
            if (Simulated) return;
            PhysicsExtensions.UpdateController.SupportRigidbody(Body, 1f, null);
            Simulated = true;
        }

        public void Rest()
        {
            if (!Simulated) return;
            PhysicsExtensions.UpdateController.UnsupportRigidbody(Body);
            Simulated = false;
        }

        public void Restore()
        {
            foreach (var other in Ignored)
                if (other != null) UnityEngine.Physics.IgnoreCollision(Collider, other, false);
            Ignored.Clear();
        }
        public Mesh? Own { get; set; }
        public bool Fading { get; private set; }
        public bool Settled { get; set; }
        public Vector3 FadeFrom { get; private set; }
        public DebrisProfile? Profile { get; set; }
        public int Generation { get; set; }
        public float LastSound { get; set; }
    }

    public DebrisPool(ManualLogSource log, int capacity, float lifetime, DestructionAudio? audio = null, bool breakUp = true)
    {
        _breakUp = breakUp;
        _log = log;
        _audio = audio;
        _lifetime = Mathf.Max(1f, lifetime);
        _slots = new DebrisSlots(Math.Max(0, capacity));
        _chunks = new Chunk?[_slots.Capacity];
    }

    public int Live => _slots.LiveCount;

    // Everything first use would otherwise build in the frame of an explosion.
    public IEnumerator Warm()
    {
        foreach (var material in (DebrisMaterial[])Enum.GetValues(typeof(DebrisMaterial)))
        {
            var profile = DebrisProfile.For(material);
            Physics(profile);
            for (var variant = 0; variant < DebrisPlanner.ShapeVariants; variant++)
            {
                Shape(variant, profile);
                yield return null;
            }
        }
        for (var slot = 0; slot < _chunks.Length; slot++)
        {
            _chunks[slot] ??= Create(slot);
            yield return null;
        }
    }

    public void Spawn(IReadOnlyList<DebrisPiece> pieces, DebrisProfile profile, Material? material, int generation = 0, Predicate<Collider>? wall = null)
    {
        foreach (var piece in pieces) _spawns.Enqueue(new Pending(null, piece, profile, material, generation, wall));
        Spread();
    }

    // Spawns pieces of the wall itself (CellDebris): each slab gets its own mesh (the cell outline extruded
    // through the wall) with the wall's material, planar texture coordinates in metres on the faces and a
    // convex collider of the same mesh. Starts exactly where the wall was.
    public void SpawnSlabs(IReadOnlyList<SlabPiece> pieces, DebrisProfile profile, Material? material, Predicate<Collider> wall)
    {
        foreach (var piece in pieces) _spawns.Enqueue(new Pending(piece, default, profile, material, 0, wall));
        Spread();
    }

    // Each piece costs a collider cook and an overlap test. One blast's pieces appear over a few frames instead of
    // stopping one, and never later than SpawnFrames.
    private void Spread() => _spawnsPerFrame = Math.Max(_spawnsPerFrame, (_spawns.Count + SpawnFrames - 1) / SpawnFrames);

    private void SpawnPending(float now)
    {
        var timer = Stopwatch.StartNew();
        for (var done = 0; _spawns.Count != 0 && (done < _spawnsPerFrame || timer.Elapsed.TotalMilliseconds < SpawnMs); done++)
        {
            var pending = _spawns.Dequeue();
            if (_slots.Capacity == 0) continue;
            if (pending.Slab != null) SpawnSlab(pending.Slab, pending, now);
            else SpawnPiece(pending.Piece, pending, now);
        }
        if (_spawns.Count == 0) _spawnsPerFrame = 0;
    }

    private void SpawnPiece(DebrisPiece piece, Pending pending, float now)
    {
        var profile = pending.Profile;
        var slot = _slots.Acquire(now, _lifetime * (0.8f + 0.4f * (float)_rotation.NextDouble()));
        if (slot < 0) return;
        var chunk = _chunks[slot] ??= Create(slot);
        var go = chunk.GameObject;
        go.SetActive(false);
        chunk.Wake();
        var position = UnityMeshes.Vector(piece.Position);
        go.transform.SetPositionAndRotation(position,
            Quaternion.Euler((float)_rotation.NextDouble() * 360f, (float)_rotation.NextDouble() * 360f, (float)_rotation.NextDouble() * 360f));
        chunk.Size = (float)piece.Size;
        chunk.Sink = chunk.Size * 0.45f;
        chunk.Profile = profile;
        chunk.Generation = pending.Generation;
        go.transform.localScale = UnityMeshes.Uniform(chunk.Size);
        var shape = Shape(piece.Shape, profile);
        chunk.Filter.sharedMesh = shape;
        if (pending.Material != null) chunk.Renderer.sharedMaterial = pending.Material;
        chunk.Renderer.shadowCastingMode = chunk.Size < ShadowSize ? ShadowCastingMode.Off : ShadowCastingMode.On;
        if (chunk.Collider.sharedMesh != shape) chunk.Collider.sharedMesh = shape;
        chunk.Collider.sharedMaterial = Physics(profile);
        chunk.Body.mass = Mathf.Max(0.05f, (float)piece.Mass);
        chunk.Body.drag = (float)profile.Drag;
        go.SetActive(true);
        chunk.Simulate();
        if (pending.Wall != null) IgnoreWall(chunk, position, UnityMeshes.Uniform(chunk.Size * 0.5f + 0.05f), pending.Wall, now);
        chunk.Body.velocity = UnityMeshes.Vector(piece.Velocity);
        chunk.Body.angularVelocity = UnityMeshes.Vector(piece.AngularVelocity);
        _spawned++;
    }

    private void SpawnSlab(SlabPiece piece, Pending pending, float now)
    {
        // Slabs live longer than crumbs: they are the wall.
        var slot = _slots.Acquire(now, _lifetime * (1.4f + 0.4f * (float)_rotation.NextDouble()));
        if (slot < 0) return;
        var chunk = _chunks[slot] ??= Create(slot);
        var go = chunk.GameObject;
        go.SetActive(false);
        chunk.Wake();
        go.transform.SetPositionAndRotation(UnityMeshes.Vector(piece.Centre), Quaternion.identity);
        chunk.Size = 1f;
        chunk.Sink = (float)Math.Min(0.3, piece.Radius * 0.5);
        chunk.Profile = pending.Profile;
        chunk.Generation = 0;
        go.transform.localScale = UnityMeshes.Uniform(1);
        var mesh = chunk.Own ??= new Mesh { name = "DD_Slab_" + slot };
        UnityMeshes.Fill(mesh, ShapeMesh.Slab(piece));
        chunk.Filter.sharedMesh = mesh;
        if (pending.Material != null) chunk.Renderer.sharedMaterial = pending.Material;
        chunk.Renderer.shadowCastingMode = ShadowCastingMode.On;
        // Re-assigning makes PhysX cook the changed mesh (a few dozen vertices).
        chunk.Collider.sharedMesh = null;
        chunk.Collider.sharedMesh = mesh;
        chunk.Collider.sharedMaterial = Physics(pending.Profile);
        chunk.Body.mass = Mathf.Max(0.2f, (float)piece.Mass);
        chunk.Body.drag = 0.05f;
        go.SetActive(true);
        chunk.Simulate();
        var bounds = mesh.bounds;
        var margin = new Vec3(0.05, 0.05, 0.05);
        IgnoreWall(chunk, UnityMeshes.Vector(piece.Centre + UnityMeshes.Vec(bounds.center)), UnityMeshes.Vector(UnityMeshes.Vec(bounds.extents) + margin), pending.Wall!, now);
        // Falls at once; at least the exit speed out of the wall plane.
        var velocity = piece.Velocity;
        var exit = piece.ExitVelocity.Length;
        var outward = piece.ExitVelocity.Normalized();
        if (velocity.Dot(outward) < exit) velocity += outward * (exit - velocity.Dot(outward));
        chunk.Body.velocity = UnityMeshes.Vector(velocity);
        chunk.Body.angularVelocity = UnityMeshes.Vector(piece.AngularVelocity);
        _spawned++;
    }

    private void IgnoreWall(Chunk chunk, Vector3 centre, Vector3 reach, Predicate<Collider> wall, float now)
    {
        var count = UnityEngine.Physics.OverlapBoxNonAlloc(centre, reach, _overlaps, Quaternion.identity,
            SupportMask, QueryTriggerInteraction.Ignore);
        for (var i = 0; i < count; i++)
        {
            var other = _overlaps[i];
            if (!wall(other)) continue;
            UnityEngine.Physics.IgnoreCollision(chunk.Collider, other, true);
            chunk.Ignored.Add(other);
        }
        chunk.ClearAt = now + ClearWallSeconds;
    }

    // Pushes live chunks near an explosion (velocity change, falls off with distance). Chunks behind static
    // world (a wall, a floor) are not pushed, and the result is capped.
    public void Impulse(Vector3 position, double strength)
    {
        if (_slots.LiveCount == 0) return;
        var radius = 4f * Mathf.Sqrt((float)Math.Max(0.1, strength));
        var speed = 5f * Mathf.Sqrt((float)Math.Max(0.1, strength));
        for (var slot = 0; slot < _chunks.Length; slot++)
        {
            var chunk = _chunks[slot];
            if (chunk == null || !_slots.IsLive(slot) || chunk.Fading) continue;
            var at = chunk.Body.position;
            if ((at - position).sqrMagnitude > radius * radius) continue;
            if (UnityEngine.Physics.Linecast(position, at, BlockingMask, QueryTriggerInteraction.Ignore)) continue;
            chunk.Body.AddExplosionForce(speed, position, radius, 0.2f, ForceMode.VelocityChange);
            if (chunk.Body.velocity.sqrMagnitude > MaxPushSpeed * MaxPushSpeed) chunk.Body.velocity = chunk.Body.velocity.normalized * MaxPushSpeed;
        }
    }

    // Wakes resting chunks inside the box: PhysX does not wake bodies when a mesh collider's mesh is swapped
    // or a collider disappears, so they would hang in the air.
    public void WakeNear(Bounds box)
    {
        if (_slots.LiveCount == 0) return;
        for (var slot = 0; slot < _chunks.Length; slot++)
        {
            var chunk = _chunks[slot];
            if (chunk == null || !_slots.IsLive(slot) || chunk.Fading) continue;
            if (!box.Contains(chunk.Body.position)) continue;
            chunk.Settled = false;
            chunk.Simulate();
            chunk.Body.WakeUp();
        }
    }

    public void Tick() => Tick(Time.time);

    public void Tick(float now)
    {
        if (_slots.LiveCount == 0 && _spawns.Count == 0) return;
        if (_contactCount > 0) Contacts(now);
        SpawnPending(now);
        for (var slot = 0; slot < _chunks.Length; slot++)
        {
            var chunk = _chunks[slot];
            if (chunk == null || !_slots.IsLive(slot)) continue;
            if (chunk.Ignored.Count > 0 && now >= chunk.ClearAt) chunk.Restore();
            var left = (float)_slots.Expires(slot) - now;
            if (left >= FadeSeconds || left <= 0) continue;
            // Debris lying on the ground stays (until the budget recycles it); only lost pieces fade.
            if (!chunk.Fading && Resting(chunk))
            {
                chunk.Settled = true;
                chunk.Rest();
                _slots.Extend(slot, now + SettledSeconds);
                continue;
            }
            if (!chunk.Fading) chunk.BeginFade();
            var k = left / FadeSeconds;
            chunk.GameObject.transform.localScale = UnityMeshes.Uniform(chunk.Size * k);
            chunk.GameObject.transform.position = chunk.FadeFrom - Vector3.up * (chunk.Sink * (1 - k));
        }
        if (now >= _nextSupport)
        {
            _nextSupport = now + SupportInterval;
            CheckSupport();
        }
        _expired.Clear();
        _slots.Expired(now, _expired);
        foreach (var slot in _expired)
        {
            _chunks[slot]?.GameObject.SetActive(false);
            _slots.Release(slot);
        }
    }

    public void Contact(int slot, float speed, Vector3 point)
    {
        if (_contactCount < _contacts.Length) _contacts[_contactCount++] = (slot, speed, point);
    }

    private void Contacts(float now)
    {
        for (var i = 0; i < _contactCount; i++)
        {
            var (slot, speed, point) = _contacts[i];
            _hits++;
            _hardest = Mathf.Max(_hardest, speed);
            var chunk = _chunks[slot];
            if (chunk == null || !_slots.IsLive(slot) || chunk.Fading || chunk.Profile == null) continue;
            var material = chunk.Profile.Material;
            var size = chunk.Renderer.bounds.size;
            var extent = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            var large = extent >= BreakSize;
            // Only into free slots: breaking must not recycle rubble that came to rest.
            if (_breakUp && chunk.Generation == 0 && large && speed >= BreakSpeed && material != DebrisMaterial.Metal
                && _slots.LiveCount + 4 <= _slots.Capacity)
            {
                BreakUp(slot, chunk, extent);
                _audio?.Impact(material, true, point, 1);
                Landed?.Invoke(point, material);
                continue;
            }
            if (now - chunk.LastSound < SoundCooldown) continue;
            chunk.LastSound = now;
            _audio?.Impact(material, large, point, (speed - SoundSpeed) / 6f);
            if (large && speed > 4) Landed?.Invoke(point, material);
        }
        _contactCount = 0;
    }

    private void BreakUp(int slot, Chunk chunk, float extent)
    {
        var profile = chunk.Profile!;
        var material = chunk.Renderer.sharedMaterial;
        var centre = chunk.Renderer.bounds.center;
        var velocity = chunk.Body.velocity;
        var count = extent > 0.8f ? 5 : extent > 0.5f ? 4 : 3;
        var mass = chunk.Body.mass / count;
        _split.Clear();
        for (var n = 0; n < count; n++)
        {
            var offset = UnityEngine.Random.insideUnitSphere * extent * 0.25f + Vector3.up * extent * 0.2f;
            var throwOut = velocity * 0.35f + UnityEngine.Random.insideUnitSphere * 2.5f + Vector3.up * 1.2f;
            _split.Add(new DebrisPiece(UnityMeshes.Vec(centre + offset), UnityMeshes.Vec(throwOut), UnityMeshes.Vec(UnityEngine.Random.insideUnitSphere * 8),
                extent * UnityEngine.Random.Range(0.32f, 0.5f), UnityEngine.Random.Range(0, DebrisPlanner.ShapeVariants), mass));
        }
        chunk.GameObject.SetActive(false);
        _slots.Release(slot);
        Spawn(_split, profile, material, 1);
        _breakups++;
    }

    // A still chunk with nothing under it hangs in the air (what it lay on was cut, hidden or swapped without
    // PhysX waking it). A few still chunks at a time are checked for support (Underneath); unsupported ones
    // are woken and nudged down.
    private void CheckSupport()
    {
        if (_chunks.Length == 0) return;
        for (var step = 0; step < SupportChecks; step++)
        {
            _supportCursor = (_supportCursor + 1) % _chunks.Length;
            var chunk = _chunks[_supportCursor];
            if (chunk == null || !_slots.IsLive(_supportCursor) || chunk.Fading || !Still(chunk)) continue;
            if (Underneath(chunk))
            {
                if (chunk.Settled) continue;
                chunk.Settled = true;
                chunk.Rest();
                _slots.Extend(_supportCursor, Time.time + SettledSeconds);
                continue;
            }
            if (chunk.Settled)
            {
                chunk.Settled = false;
                _slots.Extend(_supportCursor, Time.time + _lifetime);
            }
            chunk.Simulate();
            chunk.Body.WakeUp();
            chunk.Body.velocity = new Vector3(0, -0.5f, 0);
            _unsupported++;
        }
    }

    // Asleep, or jammed: PhysX keeps a wedged body awake with tiny velocities.
    private static bool Still(Chunk chunk) => chunk.Body.IsSleeping() || chunk.Body.velocity.sqrMagnitude < 0.0025f;

    private static bool Resting(Chunk chunk) => Still(chunk) && Underneath(chunk);

    // Something it can lie on right below its lowest point. Only below: a slab touching the side of its
    // hole or a wall beside it is not held up by it.
    private static bool Underneath(Chunk chunk)
    {
        var bounds = chunk.Collider.bounds;
        var extents = bounds.extents;
        var below = new Vector3(bounds.center.x, bounds.min.y - 0.02f, bounds.center.z);
        return UnityEngine.Physics.CheckBox(below, new Vector3(extents.x * 0.8f + 0.02f, 0.05f, extents.z * 0.8f + 0.02f), Quaternion.identity,
            SupportMask, QueryTriggerInteraction.Ignore);
    }

    public string Stats() => "live=" + _slots.LiveCount + " spawned=" + _spawned + " recycled=" + _slots.Recycled + " capacity=" + _slots.Capacity + " unsupportedWoken=" + _unsupported + " contacts=" + _hits + " hardest=" + _hardest.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " brokeUp=" + _breakups;

    public void Destroy()
    {
        if (_root != null) UnityEngine.Object.Destroy(_root);
        _root = null;
        foreach (var mesh in _meshes.Values)
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
        _meshes.Clear();
        foreach (var chunk in _chunks)
            if (chunk?.Own != null) UnityEngine.Object.Destroy(chunk.Own);
        foreach (var material in _physics.Values)
            if (material != null) UnityEngine.Object.Destroy(material);
        _physics.Clear();
        Array.Clear(_chunks, 0, _chunks.Length);
        _spawns.Clear();
    }

    private Chunk Create(int slot)
    {
        if (_root == null) _root = new GameObject("DynamicDestruction_Debris");
        var go = new GameObject("Debris_" + slot) { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        go.SetActive(false);
        var contact = go.AddComponent<DebrisContact>();
        contact.Pool = this;
        contact.Slot = slot;
        return new Chunk(go);
    }

    private Mesh Shape(int variant, DebrisProfile profile)
    {
        var flatness = Math.Clamp((float)profile.Flatness, 0.05f, 1f);
        var key = (variant, (int)Math.Round(flatness * 20));
        if (_meshes.TryGetValue(key, out var mesh) && mesh != null) return mesh;
        var (positions, normals, uvs) = ChunkShape.Generate(variant, flatness);
        var shape = new ShapeMesh();
        for (var index = 0; index < positions.Length; index++)
        {
            shape.Positions.Add(positions[index]);
            shape.Normals.Add(normals[index]);
            shape.Uvs.Add(uvs[index]);
            shape.Colours.Add((1, 1, 1, 1));
            shape.Triangles.Add(index);
        }
        mesh = new Mesh { name = "DD_Chunk_" + key.variant + "_" + key.Item2 };
        UnityMeshes.Fill(mesh, shape);
        // Stays readable: the convex collider is cooked from it (once, here, not per spawn).
        mesh.UploadMeshData(false);
        UnityEngine.Physics.BakeMesh(mesh.GetEntityId(), true);
        _meshes[key] = mesh;
        return mesh;
    }

    private PhysicsMaterial Physics(DebrisProfile profile)
    {
        if (_physics.TryGetValue(profile.Material, out var material) && material != null) return material;
        material = new PhysicsMaterial("DD_Debris_" + profile.Material)
        {
            bounciness = (float)profile.Bounciness,
            dynamicFriction = (float)profile.Friction,
            staticFriction = (float)profile.Friction,
            bounceCombine = PhysicsMaterialCombine.Minimum,
            frictionCombine = PhysicsMaterialCombine.Average,
        };
        _physics[profile.Material] = material;
        return material;
    }
}

internal sealed class DebrisContact : MonoBehaviour
{
    public DebrisContact(System.IntPtr pointer) : base(pointer) { }

    public DebrisPool? Pool;
    public int Slot;

    private void OnCollisionEnter(Collision collision)
    {
        var speed = collision.relativeVelocity.magnitude;
        if (speed < DebrisPool.SoundSpeed || Pool == null || collision.contactCount == 0) return;
        Pool.Contact(Slot, speed, collision.GetContact(0).point);
    }
}

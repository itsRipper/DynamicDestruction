using System;
using System.Collections.Generic;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Walls;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DynamicDestruction.World;

// Where explosions, tools and contacts land: the wall under a hit, contact patches for surfaces discovery did
// not cover, and the impact applied to the wall's state.
internal sealed partial class WallSession
{
    private readonly Il2CppStructArray<RaycastHit> _groundHits = new(32);
    private readonly Queue<BlastScan> _scans = new();
    private readonly BlownDoors _doors = new();

    private void OnExplosion(Vector3 position, ImpactSource source, float blastRadius)
    {
        if (!_work.Active || !_settings.ExplosionsBreakWalls.Value) return;
        var strength = (source == ImpactSource.Rocket ? _settings.RocketStrength.Value : ExplosiveStrength.FromBlastRadius(blastRadius))
            * _settings.ExplosionStrength.Value;
        try { _effects?.Impulse(position, strength); }
        catch (Exception exception) { _log.LogError(TraceLine.Format("DD_DEBRIS_FAILED", ("stage", "impulse"), ("error", exception.Message))); }
        // A co-op client sees the same explosion, but only the host decides what it breaks.
        if (_role == NetRole.Client) return;
        try { ImpactAt(position, source, strength); }
        catch (Exception exception) { _log.LogError(TraceLine.Format("DD_IMPACT_FAILED", ("error", exception.Message))); }
    }

    // Resolve exposed faces before any of this blast's collider swaps can reveal
    // other objects. The queued work only retries pending loads using saved hits.
    private void ImpactAt(Vector3 position, ImpactSource source, double strength)
    {
        if (strength <= 0) return;
        var scan = new BlastScan(position, source, strength);
        if (!scan.Step(this)) _scans.Enqueue(scan);
    }

    internal LiveWall? Contact(Vector3 position, Vector3 normal, Collider collider, bool allowDoor = false, ImpactSource? charge = null, bool blast = false)
    {
        if (!SurfaceRules.SupportedShape(collider)) return null;
        if (!_rules.StaticTarget(collider))
        {
            var door = allowDoor ? SurfaceRules.DoorOwner(collider) : null;
            if (door == null) return null;
            if (_slots.TryGet(collider, out var linked))
                foreach (var panel in linked.Walls)
                    if (panel.DoorAnchor != null &&
                        panel.State.Core.Contains(panel.Frame.Project(UnityMeshes.Vec(panel.OriginalPoint(position)))))
                        return panel.Status == WallStatus.Failed ? null : panel;
            return CreateContact(position, normal, collider, door);
        }
        var world = UnityMeshes.Vec(position);
        _index.Query(world, 0.18, _query);
        LiveWall? best = null;
        LiveWall? loading = null;
        LiveWall? clipped = null;
        LiveWall? beside = null;
        var nearest = LiveWall.ContactDepth;
        foreach (var id in _query)
        {
            var wall = _walls[id];
            if (wall.DoorAnchor != null || wall.Collapsed || Math.Abs(wall.Frame.Normal.Dot(UnityMeshes.Vec(normal))) < 0.85) continue;
            if (wall.ContactSlot != null && !wall.ContactSlot.UsesCollider(collider)) continue;
            var depth = wall.Frame.Depth(world);
            var distance = Math.Min(Math.Abs(depth), Math.Abs(depth - wall.Definition.Thickness));
            var point = wall.Frame.Project(world);
            if (distance > LiveWall.ContactDepth) continue;
            if (!wall.State.Core.Contains(point))
            {
                // Discovered cores stop 10 cm short of their last cell, so a hit between two panels lies in neither.
                if (blast && wall.ContactSlot == null && wall.Status != WallStatus.Failed && wall.State.Core.Contains(point, 0.101) &&
                    !wall.State.IsOpenAt(point) && wall.Owns(collider)) beside ??= wall;
                continue;
            }
            // A patch started here would be anchored in a hole, where no co-op client can find its surface.
            if (wall.OpenSoon(point) && wall.Owns(collider)) return null;
            if (distance > nearest || wall.State.IsOpenAt(point)) continue;
            if (charge != null && wall.ContactSlot != null && wall.Status != WallStatus.Failed && ContactPatch.CutsShort(wall.Definition, point, charge.Value))
            {
                clipped = wall;
                continue;
            }
            if (wall.Status == WallStatus.Failed)
            {
                if (wall.Protected || wall.ContactSlot != null && point.U * point.U + point.V * point.V < 0.01) return null;
                continue;
            }
            if (wall.Status != WallStatus.Ready)
            {
                _loader.Request(wall);
                foreach (var slot in wall.Slots)
                    if (slot.UsesCollider(collider)) { loading ??= wall; break; }
                continue;
            }
            foreach (var slot in wall.Slots)
            {
                if (!slot.UsesCollider(collider)) continue;
                best = wall;
                nearest = distance;
                break;
            }
        }
        if (best == null && loading == null && beside != null)
        {
            if (beside.Status != WallStatus.Ready) _loader.Request(beside);
            return beside;
        }
        return best ?? loading ?? CreateContact(position, normal, collider) ?? clipped;
    }

    internal void Prioritize(LiveWall wall) => _loader.Prioritize(wall);

    // A remote impact was already checked by the host, whose ground may differ for a moment while a rebuild is pending.
    internal bool ApplyImpact(LiveWall wall, WallImpact impact, Vector3 position, double at = 0, bool remote = false,
        Vector3 normal = default, BreachCue cue = BreachCue.None, int origin = 0)
    {
        var point = impact.Point;
        var distance = impact.PlaneDistance;
        var strength = impact.Strength;
        var source = impact.Source;
        if (at == 0) at = Time.realtimeSinceStartupAsDouble;
        if (!remote && (source.Blast() || source == ImpactSource.Aimed) && !SupportedOpening(wall, point, source))
        {
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_BOUNDARY", ("wall", wall.Id), ("source", source), ("reason", "no-ground")));
            return false;
        }
        if (wall.Status == WallStatus.Preparing)
        {
            _loader.Prioritize(wall);
            wall.BlastAt = at;
            wall.Pending.Add(impact);
            wall.NextImpact++;
            wall.LastBlast = position;
            wall.LastStrength = strength;
            // Other blasts are judged once the wall has loaded (OnWallReady): only then is it known whether they opened it.
            if (source.Placed()) BlowDoor(wall, position, strength, source);
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_EVENT", ("wall", wall.Id), ("event", WallEventLog.Format(impact))));
            if (_role == NetRole.Host) Publish(wall, impact, position, normal, cue, origin);
            return true;
        }
        var changed = wall.State.Apply(impact);
        if (changed) wall.BlastAt = at;
        // A placed charge takes a door off its hinges even where its leaf is too hard to hole.
        // A leaf cut or smashed open, or with large pieces cut out of it, no longer hangs on its hinges and lock:
        // it drops out of the frame.
        var blast = source.Blast() && (changed || source.Placed());
        var leaf = wall.DoorAnchor == null ? 0 : wall.Definition.RegionPolygon().Area;
        var cutFree = changed && !blast && leaf > 0 &&
            (wall.State.OpenArea >= 0.3 * leaf || wall.State.ReleasedArea >= 0.15 * leaf);
        if (blast || cutFree) BlowDoor(wall, position, blast ? strength : 0, source);
        var outcome = wall.State.LastOutcome;
        var recorded = outcome != ImpactOutcome.Missed && outcome != ImpactOutcome.Duplicate && outcome != ImpactOutcome.Resisted;
        // Every sequence is used once, whatever the outcome (a reused one is a duplicate for good).
        wall.NextImpact++;
        if (recorded)
        {
            wall.LastBlast = position;
            wall.LastStrength = strength;
        }
        // Misses are logged only close by (near-miss tuning), not for every wall in range.
        if (recorded || distance < 6)
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_IMPACT", ("wall", wall.Id), ("status", wall.Status), ("source", source), ("u", point.U), ("v", point.V),
                ("planeDistance", distance), ("strength", strength), ("outcome", outcome), ("energy", recorded ? wall.State.LastEnergy : 0), ("changed", changed),
                ("revision", wall.State.Revision), ("holes", wall.State.Holes.Count), ("openArea", wall.State.OpenArea)));
        if (recorded) DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_EVENT", ("wall", wall.Id), ("event", WallEventLog.Format(impact))));
        if (changed) _work.Wake = true;
        // Also misses and resisted hits: they weaken the wall and use up a sequence number.
        if (_role == NetRole.Host) Publish(wall, impact, position, normal, cue, origin);
        return recorded;
    }

    private void BlowDoor(LiveWall wall, Vector3 position, double strength, ImpactSource? source)
    {
        if (wall.Blown || wall.DoorAnchor == null ||
            wall.DoorAnchor.GetComponentInParent<EFT.Interactive.InteractableObject>() is not EFT.Interactive.Door door ||
            !_doors.Blow(door, position, strength)) return;
        wall.Blown = true;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_DOOR_BLOWN", ("wall", wall.Id), ("door", door.name), ("source", source?.ToString() ?? "pending")));
    }

    private WallImpact PlacedImpact(LiveWall wall, Vector3 position, bool pack) =>
        new(wall.Frame.Project(UnityMeshes.Vec(wall.OriginalPoint(position))), 0, wall.NextImpact,
            pack ? ImpactSource.Pack : ImpactSource.Charge, (pack ? 4.0 : 2.4) * _settings.ExplosionStrength.Value);

    internal bool CanPlace(LiveWall wall, Vector3 position, bool pack)
    {
        var hit = PlacedImpact(wall, position, pack);
        return !WallMaterials.Fortified(wall.Definition) && SupportedOpening(wall, hit.Point, hit.Source);
    }

    internal void PreviewCharge(LiveWall wall, Vector3 position, bool pack) => _rebuilds?.Preview(wall, PlacedImpact(wall, position, pack));

    internal void Detonate(LiveWall wall, Vector3 position, Vector3 normal, bool pack, int origin = 0)
    {
        if (_role == NetRole.Client)
        {
            // The host's name for the wall, from its answer when the charge went on.
            Request(pack ? ImpactSource.Pack : ImpactSource.Charge, position, normal, _question.WallId);
            return;
        }
        // The preview is of this machine's own placed charge, never of a client's.
        var preview = origin == 0 ? _rebuilds?.TakePreview() : null;
        var impact = PlacedImpact(wall, position, pack);
        var before = wall.State.Revision;
        if (!ApplyImpact(wall, impact, position, normal: normal, cue: BreachCue.Charge, origin: origin)) return;
        if (wall.State.Revision != before)
        {
            var prepared = _rebuilds != null && _rebuilds.Publish(preview, wall, impact.Sequence);
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_DETONATE", ("wall", wall.Id), ("source", impact.Source),
                ("prepared", prepared), ("frame", Time.frameCount)));
        }
        Spill(wall, impact, position, normal, origin);
    }

    // Discovery splits one surface into panels: a charge near a border also opens the panels beside it, or its hole
    // would end there in a straight line.
    private void Spill(LiveWall wall, WallImpact impact, Vector3 position, Vector3 normal, int origin)
    {
        if (wall.DoorAnchor != null) return;
        var near = new List<int>();
        _index.Query(UnityMeshes.Vec(position), 2.5, near);
        foreach (var id in near)
        {
            var other = _walls[id];
            if (other == wall || other.DoorAnchor != null || other.ContactSlot != null || other.Collapsed || other.Protected || other.Status == WallStatus.Failed) continue;
            if (SharedSlab.Continue(wall.Definition, impact.Point, impact.Source, other.Definition) is not { } point) continue;
            _loader.Request(other);
            if (other.Status == WallStatus.Dormant) continue;
            ApplyImpact(other, new WallImpact(point, 0, other.NextImpact, impact.Source, impact.Strength), position, normal: normal, origin: origin);
        }
    }

    private bool Supported(Vector3 origin)
    {
        var count = Physics.RaycastNonAlloc(origin, Vector3.down, _groundHits, (float)Enclosure.MaxDrop,
            Physics.AllLayers, QueryTriggerInteraction.Ignore);
        for (var i = 0; i < count; i++)
        {
            var hit = _groundHits[i];
            if (hit.normal.y > 0.5f && (hit.collider is TerrainCollider ||
                hit.collider.gameObject.layer == 18 && hit.collider.attachedRigidbody == null)) return true;
        }
        return false;
    }

    // The local volume handles static props and surfaces without a paired slab.
    private LiveWall? CreateContact(Vector3 point, Vector3 normal, Collider mesh, EFT.Interactive.Door? door = null)
    {
        if (_loader.Library == null || door == null && !_rules.StaticTarget(mesh) || normal.sqrMagnitude < 0.9f) return null;
        return MeasureContact(point, normal, mesh, out var shape) ? BuildContact(point, normal, mesh, door, shape) : null;
    }

    private bool MeasureContact(Vector3 point, Vector3 normal, Collider mesh, out ContactShape shape)
    {
        shape = default;
        var horizontal = Mathf.Abs(normal.y) > 0.7f;
        if (horizontal && !_settings.DiscoverFloors.Value) return false;
        normal.Normalize();
        // Look back at the same collider so an unrelated object cannot supply the back face.
        var back = new Ray(point - normal * 1.05f, normal);
        var thickness = 0.12f;
        var unpaired = false;
        if (mesh.Raycast(back, out var rear, 1.05f) && Vector3.Dot(normal, rear.normal) < -0.3f)
            thickness = Mathf.Max(0.025f, 1.05f - rear.distance);
        else
        {
            var size = mesh.bounds.size;
            var projected = Mathf.Abs(normal.x) * size.x + Mathf.Abs(normal.y) * size.y + Mathf.Abs(normal.z) * size.z;
            if (projected < 1.05f) thickness = Mathf.Max(0.025f, projected);
            else unpaired = true;
        }
        if (thickness > 1) return false;
        if (horizontal && !unpaired) thickness = StackDepth(point, normal, thickness);
        var front = point + normal * 0.5f;
        var behind = point - normal * (thickness + 0.5f);
        if (horizontal ? !Supported(front.y < behind.y ? front : behind) : !Supported(front) || !Supported(behind))
            return false;
        var frame = ContactPatch.Create(_location, UnityMeshes.Vec(point), -UnityMeshes.Vec(normal), thickness).Frame();
        var u = UnityMeshes.Vector(frame.U);
        var v = UnityMeshes.Vector(frame.V);
        // 8 cm out, clear of corrugation ridges on the face itself.
        var start = point + normal * 0.08f;
        shape = new ContactShape
        {
            Thickness = thickness, Unpaired = unpaired,
            Left = Across(start, -u), Right = Across(start, u), Down = Across(start, -v), Up = Across(start, v),
        };
        return true;
    }

    private WallDefinition ContactDefinition(Vector3 point, Vector3 hitNormal, ContactShape shape)
    {
        var definition = ContactPatch.Create(_location, UnityMeshes.Vec(point), -UnityMeshes.Vec(hitNormal.normalized), shape.Thickness);
        ContactPatch.Bound(definition, shape.Left, shape.Right, shape.Down, shape.Up);
        return definition;
    }

    // hitNormal is the raw hit normal: the patch id is formatted from it, so peers must build from the same value.
    private LiveWall? BuildContact(Vector3 point, Vector3 hitNormal, Collider mesh, EFT.Interactive.Door? door, ContactShape shape)
    {
        var wall = new LiveWall(ContactDefinition(point, hitNormal, shape))
        {
            Status = WallStatus.Dormant, Unpaired = shape.Unpaired, ContactPoint = point, ContactNormal = hitNormal, ContactShape = shape,
        };
        if (door != null)
        {
            wall.DoorAnchor = mesh.transform;
            wall.InitialPose = mesh.transform.localToWorldMatrix;
        }
        _slots.AddCandidates(wall, Scene(), door);
        _lastContactSlots = wall.Slots.Count;
        if (!_slots.TryGet(mesh, out var target) || !wall.Slots.Contains(target))
        {
            foreach (var slot in wall.Slots) slot.Walls.Remove(wall);
            return null;
        }
        wall.ContactSlot = target;
        Add(wall);
        _loader.Request(wall);
        return wall;
    }

    // A floor covering often lies on its own slab: the admin office's 6 cm boards cover the shower
    // room's concrete ceiling, whose underside is the floor's real bottom.
    private const float MaxStack = 0.6f;

    private float StackDepth(Vector3 point, Vector3 normal, float covering)
    {
        var below = point - normal * MaxStack;
        var count = Physics.RaycastNonAlloc(below, normal, _groundHits, MaxStack, SurfaceRules.SurfaceLayers, QueryTriggerInteraction.Ignore);
        var depth = covering;
        var nearest = float.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var hit = _groundHits[i];
            var under = MaxStack - hit.distance;
            if (under <= covering + 0.01f || under >= nearest || Vector3.Dot(hit.normal, normal) > -0.7f || !_rules.StaticTarget(hit.collider)) continue;
            var size = hit.collider.bounds.size;
            if (Mathf.Max(size.x, size.z) < 2f) continue;
            nearest = under;
            depth = under;
        }
        return depth;
    }

    // Distance to a structural surface crossing the patch plane (props are too small to count).
    private float Across(Vector3 start, Vector3 direction)
    {
        var reach = (float)ContactPatch.Reach;
        if (!Physics.Raycast(start, direction, out var hit, reach, SurfaceRules.SurfaceLayers, QueryTriggerInteraction.Ignore)) return reach;
        var size = hit.collider.bounds.size;
        return Mathf.Max(size.x, Mathf.Max(size.y, size.z)) >= 2f ? hit.distance : reach;
    }

    private static Point2 IntoCore(LiveWall wall, Point2 point)
    {
        var (min, max) = wall.State.Core.Bounds();
        return new Point2(Math.Max(min.U, Math.Min(max.U, point.U)), Math.Max(min.V, Math.Min(max.V, point.V)));
    }

    // The discovery pass tests a whole panel. Recheck the actual exit and
    // shoulders against the current raid geometry, especially after floor damage.
    private bool SupportedOpening(LiveWall wall, Point2 point, ImpactSource source)
    {
        var frame = wall.Frame;
        var floor = Math.Abs(frame.Normal.Y) > 0.7;
        var radius = source == ImpactSource.Pack ? 0.9 : source == ImpactSource.Charge ? 0.5 :
            Math.Min(0.9, wall.Definition.Damage.HoleRadius);
        var bounds = wall.State.Core.Bounds();
        // A charge on the neighbouring panel lies outside this one: check where its hole enters.
        if (source.Placed()) point = IntoCore(wall, point);
        if (!floor && point.V < bounds.Min.V + 0.45)
            point = new Point2(point.U, Math.Min(bounds.Max.V, bounds.Min.V + 0.45));
        for (var i = 0; i < (floor ? 9 : 3); i++)
        {
            var p = i == 0 ? point : floor
                ? point + new Point2(Math.Cos(i * Math.PI / 4), Math.Sin(i * Math.PI / 4)) * radius
                : point + new Point2(i == 1 ? -radius : radius, 0);
            if (!wall.State.Core.Contains(p)) continue;
            var a = UnityMeshes.Vector(frame.World(p, -0.38));
            var b = UnityMeshes.Vector(frame.World(p, wall.Definition.Thickness + 0.38));
            if (floor ? !Supported(a.y < b.y ? a : b) : !Supported(a) || !Supported(b)) return false;
        }
        return wall.State.Core.Contains(point);
    }

    private sealed class BlastScan
    {
        private readonly double _at = Time.realtimeSinceStartupAsDouble;
        private readonly Vector3 _origin;
        private readonly ImpactSource _source;
        private readonly double _strength;
        private readonly float _reach;
        private readonly List<RaycastHit> _hits = new(26);
        private readonly HashSet<LiveWall> _handled = new();
        private readonly List<(LiveWall Wall, RaycastHit Hit)> _waiting = new();
        private bool _collected;

        public BlastScan(Vector3 origin, ImpactSource source, double strength)
        {
            _origin = origin;
            _source = source;
            _strength = strength;
            _reach = Mathf.Clamp(2.2f * Mathf.Sqrt((float)strength), 0.6f, 4f);
        }

        private void Resolve(WallSession session, RaycastHit hit, bool retry)
        {
            if (hit.collider == null) return;
            var wall = session.Contact(hit.point, hit.normal, hit.collider, allowDoor: true, blast: true);
            if (wall == null || !_handled.Add(wall)) return;
            if (wall.Status == WallStatus.Preparing && wall.ContactSlot == null && !retry)
            {
                session.Prioritize(wall);
                _waiting.Add((wall, hit));
                return;
            }
            Apply(session, wall, hit);
        }

        private void Apply(WallSession session, LiveWall wall, RaycastHit hit)
        {
            var contact = wall.Frame.Project(UnityMeshes.Vec(wall.OriginalPoint(hit.point)));
            if (wall.ContactSlot == null) contact = IntoCore(wall, contact);
            var impact = new WallImpact(contact, hit.distance, wall.NextImpact, _source, _strength);
            if (wall.State.InReach(impact)) session.ApplyImpact(wall, impact, _origin, _at);
        }

        public bool Step(WallSession session)
        {
            if (!_collected)
            {
                BlastExposure.Sample(_origin, _reach, SurfaceRules.ProbeLayers, session._rules.BlastTarget, _hits);
                _collected = true;
            }
            if (session._loader.Library == null) return false;
            if (_hits.Count != 0)
            {
                foreach (var hit in _hits) Resolve(session, hit, false);
                DetailLog.Source?.LogInfo(TraceLine.Format("DD_IMPACT_QUERY", ("source", _source), ("exposed", _hits.Count),
                    ("resolved", _handled.Count), ("frame", Time.frameCount)));
                _hits.Clear();
            }
            for (var i = _waiting.Count - 1; i >= 0; i--)
            {
                var (wall, hit) = _waiting[i];
                if (wall.Status == WallStatus.Preparing) continue;
                _waiting.RemoveAt(i);
                if (wall.Protected || hit.collider == null) continue;
                if (wall.Status == WallStatus.Ready && wall.Owns(hit.collider)) Apply(session, wall, hit);
                else Resolve(session, hit, true);
            }
            return _waiting.Count == 0;
        }
    }
}

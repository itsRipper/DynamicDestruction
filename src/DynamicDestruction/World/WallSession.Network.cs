using System;
using System.Collections.Generic;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Walls;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DynamicDestruction.World;

// Co-op (Fika): the host applies every impact and publishes it; a client sends its tool hits to the host and
// replays the host's events in order. Sequence numbers per wall are the host's, so an event
// sent again is skipped.
internal sealed partial class WallSession
{
    private const float RemoteRetrySeconds = 0.25f;
    private const int LoggedDrops = 5;
    private const float ParkedRetrySeconds = 1f;
    // Shorter than a client waits (BreachingTools.WaitSeconds).
    private const float AnswerSeconds = 1.5f;

    private sealed class AskedPlacement
    {
        public AskedPlacement(StrikeRequest request, float until)
        {
            Request = request;
            Until = until;
        }

        public StrikeRequest Request { get; }
        public float Until { get; }
        public LiveWall? Wall { get; set; }
    }

    private readonly List<WallEvent> _remote = new();
    private readonly Il2CppStructArray<RaycastHit> _probeHits = new(8);
    // Contact patches whose surface is missing here, with their events in host order, so that they do not hold up
    // the other walls. Tried again regularly.
    private readonly Dictionary<string, List<WallEvent>> _parked = new();
    private readonly List<string> _unparked = new();
    private float _parkedRetryAt;
    private readonly PlacementQuestion _question = new();
    private readonly List<AskedPlacement> _asked = new();
    private string _contactFailure = "";
    private int _lastContactSlots;
    private float _remoteRetryAt;
    private int _published, _requested, _applied, _skipped, _dropped, _handled, _unresolved, _refused;

    internal void Strike(LiveWall wall, Vector3 position, Vector3 normal, ImpactSource source, BreachCue cue = BreachCue.None)
    {
        if (_role == NetRole.Client)
        {
            Request(source, position, normal, wall.Id);
            return;
        }
        var point = wall.Frame.Project(UnityMeshes.Vec(wall.OriginalPoint(position)));
        ApplyImpact(wall, new WallImpact(point, 0, wall.NextImpact, source, source == ImpactSource.Aimed ? 1 : source.ToolStrength()), position, normal: normal, cue: cue);
    }

    private void Request(ImpactSource source, Vector3 position, Vector3 normal, string wallId)
    {
        _requested++;
        DestructionNetwork.Request(new StrikeRequest { Source = source, Position = position, Normal = normal, WallId = wallId });
    }

    // Before a charge goes on: on a co-op client only the host knows whether it can blow this surface up.
    internal PlacementState Placement(LiveWall wall, Vector3 position, Vector3 normal, bool pack)
    {
        if (_role != NetRole.Client) return PlacementState.Granted;
        if (_question.Number == 0)
            DestructionNetwork.Request(new StrikeRequest
            {
                Question = _question.Ask(), Source = pack ? ImpactSource.Pack : ImpactSource.Charge,
                Position = position, Normal = normal, WallId = wall.Id,
            });
        return _question.Collect();
    }

    internal void ForgetPlacement() => _question.Forget();

    private void Publish(LiveWall wall, WallImpact impact, Vector3 position, Vector3 normal, BreachCue cue, int origin)
    {
        _published++;
        DestructionNetwork.Publish(new WallEvent
        {
            WallId = wall.Id, Impact = impact, Position = position, Normal = normal,
            HasContact = wall.ContactPoint.HasValue, ContactPoint = wall.ContactPoint ?? default, ContactNormal = wall.ContactNormal,
            Shape = wall.ContactShape, Cue = cue, Origin = origin,
        });
    }

    private void DrainNetwork()
    {
        foreach (var answer in DestructionNetwork.Answers) _question.Take(answer);
        DestructionNetwork.Answers.Clear();
        for (var i = _asked.Count - 1; i >= 0; i--)
            if (Answer(_asked[i])) _asked.RemoveAt(i);
        var requests = DestructionNetwork.Requests;
        if (requests.Count != 0)
        {
            if (_role == NetRole.Host)
                foreach (var request in requests)
                {
                    if (request.Question == 0) HandleRequest(request);
                    else _asked.Add(new AskedPlacement(request, Time.unscaledTime + AnswerSeconds));
                }
            requests.Clear();
        }
        var events = DestructionNetwork.Events;
        if (events.Count != 0)
        {
            if (_role == NetRole.Client) _remote.AddRange(events);
            events.Clear();
            _remoteRetryAt = 0;
        }
        if (_parked.Count != 0 && Time.unscaledTime >= _parkedRetryAt) RetryParked();
        if (_remote.Count == 0 || Time.unscaledTime < _remoteRetryAt) return;
        var done = 0;
        while (done < _remote.Count && ApplyRemote(_remote[done])) done++;
        _remote.RemoveRange(0, done);
        if (_remote.Count != 0) _remoteRetryAt = Time.unscaledTime + RemoteRetrySeconds;
    }

    private void HandleRequest(StrikeRequest request)
    {
        try
        {
            // A detonation names the wall the host granted.
            var wall = request.Source.Placed() ? Known(request.WallId) : Resolve(request);
            // The host's walls near a client may still be loading: the impact then waits in Pending.
            if (wall == null || request.Source.Placed() && wall.Collapsed)
            {
                _unresolved++;
                return;
            }
            _handled++;
            if (request.Source.Placed())
            {
                _tools?.Cue(wall, BreachCue.Charge, request.Position, request.Normal);
                Detonate(wall, request.Position, request.Normal, request.Source == ImpactSource.Pack, request.Origin);
                return;
            }
            var cue = request.Source == ImpactSource.Hammer ? BreachCue.Blow : request.Source.Cutting() ? BreachCue.Torch : BreachCue.None;
            _tools?.Cue(wall, cue, request.Position, request.Normal);
            var point = wall.Frame.Project(UnityMeshes.Vec(wall.OriginalPoint(request.Position)));
            ApplyImpact(wall, new WallImpact(point, 0, wall.NextImpact, request.Source, request.Source.ToolStrength()), request.Position,
                normal: request.Normal, cue: cue, origin: request.Origin);
        }
        catch (Exception exception)
        {
            _unresolved++;
            _log.LogWarning(TraceLine.Format("DD_NET_REQUEST_FAILED", ("source", request.Source), ("error", exception.Message)));
        }
    }

    // The surface in front of the hit, or the client's wall where EFT has switched its colliders off because the
    // host is far away (DisablerCullingObject follows the local player only; Interchange).
    private LiveWall? Resolve(StrikeRequest request)
    {
        if (HitWall(request.Position, request.Normal, out var collider) &&
            Contact(request.Position, request.Normal, collider!, allowDoor: true, charge: request.Source.Placed() ? request.Source : null) is { } hit) return hit;
        return Known(request.WallId) is { } known && known.Takes(request.Position) ? known : null;
    }

    private LiveWall? Known(string id)
    {
        if (!_byId.TryGetValue(id, out var wall)) return null;
        // A dormant wall's state is replaced when it loads: an impact has to wait in Pending.
        if (wall.Status == WallStatus.Dormant) _loader.Request(wall);
        return wall.Status == WallStatus.Dormant ? null : wall;
    }

    // False: the wall is still loading here.
    private bool Answer(AskedPlacement asked)
    {
        var request = asked.Request;
        var granted = "";
        try
        {
            var wall = asked.Wall ??= Resolve(request);
            var loading = wall == null ? !_discoveryDone || _loader.Library == null : wall.Status is WallStatus.Dormant or WallStatus.Preparing;
            if (loading && Time.unscaledTime < asked.Until)
            {
                if (wall != null) _loader.Prioritize(wall);
                return false;
            }
            if (wall is { Status: WallStatus.Ready, Collapsed: false } && CanPlace(wall, request.Position, request.Source == ImpactSource.Pack))
                granted = wall.Id;
        }
        catch (Exception exception)
        {
            _log.LogWarning(TraceLine.Format("DD_NET_REQUEST_FAILED", ("source", request.Source), ("error", exception.Message)));
        }
        if (granted.Length == 0) _refused++;
        DestructionNetwork.Answer(new PlacementAnswer { Question = request.Question, WallId = granted, Origin = request.Origin });
        return true;
    }

    // False: not yet (discovery or the game files are still loading); this event and every later one wait.
    private bool ApplyRemote(WallEvent remote)
    {
        try
        {
            if (!_byId.TryGetValue(remote.WallId, out var wall))
            {
                if (!_discoveryDone) return false;
                if (!remote.HasContact) return Drop(remote, "unknown-wall");
                if (_loader.Library == null) return Drop(remote, "no-game-files");
                if (_parked.TryGetValue(remote.WallId, out var waiting))
                {
                    waiting.Add(remote);
                    return true;
                }
                wall = RemoteContact(remote);
                if (wall == null)
                {
                    if (_parked.Count < LoggedDrops)
                        _log.LogInfo(TraceLine.Format("DD_NET_PARKED", ("wall", remote.WallId), ("reason", _contactFailure),
                            ("openIn", OpenWallAt(remote.ContactPoint)?.Id ?? "none")));
                    _parked.Add(remote.WallId, new List<WallEvent> { remote });
                    return true;
                }
            }
            if (remote.Impact.Sequence < wall.NextImpact)
            {
                _skipped++;
                return true;
            }
            // A patch this player's tool made keeps its own measurements only until the host's arrive.
            if (remote.HasContact && wall.ContactPoint.HasValue && !wall.ContactShape.Same(remote.Shape) && remote.Impact.Sequence == 1)
                Reshape(wall, remote);
            if (wall.Status == WallStatus.Failed) return Drop(remote, "failed");
            // The host's events arrive complete and in order, so an earlier one of this wall could not be applied here.
            if (remote.Impact.Sequence > wall.NextImpact) return Drop(remote, "gap");
            if (wall.Status == WallStatus.Dormant)
            {
                // A dormant wall's state is replaced when it loads: the impact has to wait in Pending.
                if (_loader.Library == null) return _discoveryDone ? Drop(remote, "no-game-files") : false;
                _loader.Request(wall);
            }
            if (remote.Impact.Source == ImpactSource.Collapse) Collapse(wall);
            else ApplyImpact(wall, remote.Impact, remote.Position, remote: true);
            if (remote.Cue != BreachCue.None) _tools?.Cue(wall, remote.Cue, remote.Position, remote.Normal);
            _applied++;
            return true;
        }
        catch (Exception exception)
        {
            _log.LogWarning(TraceLine.Format("DD_NET_EVENT_FAILED", ("wall", remote.WallId), ("error", exception.Message)));
            _dropped++;
            return true;
        }
    }

    // Such a patch has no cuts yet, so nothing shown depends on it. Its slots stay linked (they may be shared with
    // cut neighbours) and the candidates of the new outline are added; the fit then drops what lies outside.
    private void Reshape(LiveWall wall, WallEvent remote)
    {
        wall.Props?.RestoreAll();
        _breach?.Forget(wall);
        wall.Reshape(ContactDefinition(remote.ContactPoint, remote.ContactNormal, remote.Shape), remote.Shape);
        _index.Move(wall.Ordinal, wall.Box.Min, wall.Box.Max);
        _slots.AddCandidates(wall, Scene(), wall.DoorAnchor == null ? null : wall.DoorAnchor.GetComponentInParent<EFT.Interactive.Door>());
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_NET_RESHAPED", ("wall", wall.Id), ("thickness", remote.Shape.Thickness), ("slots", wall.Slots.Count)));
    }

    // Overlapping colliders share a surface (movement and ballistic layers), so the first one this probe meets
    // need not be the one the host hit: try them nearest first until one carries the patch. The id comes from the
    // host's hit, so the patch gets the host's id.
    private LiveWall? RemoteContact(WallEvent remote)
    {
        var normal = remote.ContactNormal.normalized;
        var count = Physics.RaycastNonAlloc(remote.ContactPoint + normal * 0.1f, -normal, _probeHits, 0.3f,
            SurfaceRules.ProbeLayers, QueryTriggerInteraction.Ignore);
        Array.Sort(_probeHits, 0, count, ProbeOrder);
        _contactFailure = "contact-probe-miss";
        for (var i = 0; i < count; i++)
        {
            var collider = _probeHits[i].collider;
            var door = _rules.StaticTarget(collider) ? null : SurfaceRules.DoorOwner(collider);
            if (!SurfaceRules.SupportedShape(collider) || door == null && !_rules.StaticTarget(collider))
            {
                if (_contactFailure == "contact-probe-miss") _contactFailure = "contact-no-target:" + Describe(collider, _probeHits[i].distance);
                continue;
            }
            var wall = BuildContact(remote.ContactPoint, remote.ContactNormal, collider, door, remote.Shape);
            if (wall != null) return wall;
            _contactFailure = (_slots.TryGet(collider, out _) ? "contact-outside-patch:" : "contact-no-slot:") +
                Describe(collider, _probeHits[i].distance) + "/slots=" + _lastContactSlots;
        }
        return null;
    }

    private LiveWall? OpenWallAt(Vector3 position)
    {
        var world = UnityMeshes.Vec(position);
        _index.Query(world, 0.18, _query);
        foreach (var id in _query)
            if (_walls[id].State.IsOpenAt(_walls[id].Frame.Project(world))) return _walls[id];
        return null;
    }

    private static string Describe(Collider collider, float distance) =>
        collider.name + "@L" + collider.gameObject.layer + "@" + distance.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly IComparer<RaycastHit> ProbeOrder = Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

    // The collider under a hit another machine reported, from just in front of the surface.
    private static bool HitWall(Vector3 point, Vector3 normal, out Collider? collider)
    {
        collider = null;
        if (normal.sqrMagnitude < 0.5f) return false;
        normal.Normalize();
        if (!Physics.Raycast(point + normal * 0.1f, -normal, out var hit, 0.3f, SurfaceRules.ProbeLayers, QueryTriggerInteraction.Ignore)) return false;
        collider = hit.collider;
        return true;
    }

    private void RetryParked()
    {
        _parkedRetryAt = Time.unscaledTime + ParkedRetrySeconds;
        foreach (var entry in _parked)
            if (RemoteContact(entry.Value[0]) != null) _unparked.Add(entry.Key);
        foreach (var id in _unparked)
        {
            var waiting = _parked[id];
            _parked.Remove(id);
            foreach (var remote in waiting) ApplyRemote(remote);
        }
        _unparked.Clear();
    }

    private int ParkedEvents()
    {
        var count = 0;
        foreach (var waiting in _parked.Values) count += waiting.Count;
        return count;
    }

    private bool Drop(WallEvent remote, string reason)
    {
        if (_dropped++ < LoggedDrops)
            _log.LogWarning(TraceLine.Format("DD_NET_DROPPED", ("wall", remote.WallId), ("sequence", remote.Impact.Sequence), ("reason", reason)));
        return true;
    }

    private void LogNetwork()
    {
        _log.LogInfo(TraceLine.Format("DD_NET_SESSION", ("role", _role), ("published", _published), ("requested", _requested),
            ("handled", _handled), ("unresolved", _unresolved), ("refusedCharges", _refused), ("applied", _applied), ("skipped", _skipped), ("dropped", _dropped),
            ("waiting", _remote.Count), ("parkedWalls", _parked.Count), ("parkedEvents", ParkedEvents())));
        DestructionNetwork.Reset();
    }
}

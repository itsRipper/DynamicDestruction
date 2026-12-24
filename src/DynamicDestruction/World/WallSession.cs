using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using BepInEx.Logging;
using Comfort.Common;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Assets;
using DynamicDestruction.Pure.Structure;
using DynamicDestruction.Pure.Walls;
using EFT;
using UnityEngine;

namespace DynamicDestruction.World;

// Destructible walls and floors of one raid. At raid start a snapshot of the structural colliders feeds
// SurfaceCatalog, and a background worker discovers the slabs map-wide; discovered walls start dormant. A wall
// loads on its first impact or when the player comes near (PrewarmRadius).
internal sealed partial class WallSession
{
    private const float PrewarmSeconds = 1f;

    private readonly ManualLogSource _log;
    private readonly Settings _settings;
    private readonly string _location;
    private readonly RaidWork _work;
    private readonly SurfaceRules _rules = new();
    private readonly MeshSlotRegistry _slots;
    private readonly WallLoader _loader;
    private readonly List<LiveWall> _walls = new();
    private readonly Dictionary<string, LiveWall> _byId = new();
    private readonly WallIndex _index = new();
    private readonly List<int> _query = new();
    private readonly Func<SceneIndex> _sceneSource;
    private readonly Action<LiveWall> _collapseWall;
    private readonly NetRole _role;
    private bool _discoveryDone;
    private float _nextPrewarm;
    private float _lastCollapseSound = -10;
    private OpeningEffects? _effects;
    private RebuildPipeline? _rebuilds;
    private BreachingTools? _tools;
    private BreachVisibility? _breach;
    private SceneIndex? _scene;
    private SurfaceCatalog? _catalog;
    private CollapseDirector? _collapse;

    public WallSession(ManualLogSource log, Settings settings, string location, NetRole role)
    {
        _role = role;
        _log = log;
        _settings = settings;
        _location = location;
        _work = new RaidWork(log);
        _slots = new MeshSlotRegistry(log, _rules);
        _sceneSource = Scene;
        _collapseWall = Collapse;
        _loader = new WallLoader(log, _work, _slots, _sceneSource, OnWallReady);
    }

    public IReadOnlyList<LiveWall> Walls => _walls;

    // No player on a Fika headless host: it only resolves impacts, its clients hold the tools.
    public void Start(Player? player)
    {
        Explosions.Exploded += OnExplosion;
        var effects = _effects = new OpeningEffects(_log, _settings, _sceneSource);
        _rebuilds = new RebuildPipeline(_log, _work, _slots, effects, () => _collapse?.MarkDirty());
        if (player != null)
        {
            _tools = new BreachingTools(player, this, _settings, _log, effects.Breach, effects.Audio);
            HammerHits.Hit = HammerSlam.Hit = _tools.Hammer;
            HammerSlam.Thud = _tools.Thud;
            HammerSlam.Whoosh = _tools.Swing;
            HammerSlam.Begin(player);
        }
        _scene = new SceneIndex(effects.RubbleCandidate);
        if (_settings.BreachVisibility.Value)
        {
            _breach = new BreachVisibility(_log, _settings.BreachVisibilityBake.Value);
            _breach.Activate();
        }
        StartDiscovery();
    }

    private void StartDiscovery()
    {
        var files = new List<string>();
        try
        {
            _catalog = new SurfaceCatalog();
            _catalog.CaptureScene(Application.dataPath, _rules.Vehicles);
            files.AddRange(_catalog.Files);
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_DISCOVERY_CAPTURE", ("location", _location), ("colliders", _catalog.ColliderCount),
                ("files", _catalog.Files.Count), ("ms", _catalog.CaptureMs)));
        }
        catch (Exception exception)
        {
            _catalog = null;
            _log.LogError(TraceLine.Format("DD_DISCOVERY_FAILED", ("stage", "capture"), ("error", exception.Message)));
        }
        var unityVersion = Application.unityVersion;
        var dataDirectory = Application.dataPath;
        var catalog = _catalog;
        var location = _location;
        var floors = _settings.DiscoverFloors.Value;
        // A client never decides a collapse: the host's collapse events arrive like any other impact.
        var structural = _settings.StructuralCollapse.Value && _role != NetRole.Client;
        var work = _work;
        var cancel = work.Cancellation;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            GameMeshLibrary library;
            try
            {
                var timer = Stopwatch.StartNew();
                library = GameMeshLibrary.Open(dataDirectory, files, unityVersion);
                var indexMs = timer.Elapsed.TotalMilliseconds;
                work.Post(() =>
                {
                    _loader.Library = library;
                    DetailLog.Source?.LogInfo(TraceLine.Format("DD_GAME_FILES", ("files", library.Files.Count), ("meshes", library.MeshCount), ("ms", indexMs)));
                });
            }
            catch (Exception exception)
            {
                work.Post(() =>
                {
                    _discoveryDone = true;
                    _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("stage", "open-game-files"), ("error", exception.Message)));
                });
                return;
            }
            if (catalog == null)
            {
                work.Post(() => _discoveryDone = true);
                return;
            }
            try
            {
                var anchors = new List<WallDefinition>();
                var definitions = catalog.Discover(library, location, floors, anchors, cancel, out var summary);
                StructureGraph? graph = null;
                var graphMs = 0.0;
                var elements = new List<WallDefinition>();
                if (structural)
                {
                    cancel.ThrowIfCancellationRequested();
                    var graphTimer = Stopwatch.StartNew();
                    elements.AddRange(definitions);
                    var destructible = new List<bool>(elements.Count);
                    for (var count = 0; count < elements.Count; count++) destructible.Add(true);
                    elements.AddRange(anchors);
                    for (var count = 0; count < anchors.Count; count++) destructible.Add(false);
                    graph = StructureGraph.Build(elements, destructible);
                    graphMs = graphTimer.Elapsed.TotalMilliseconds;
                }
                work.Post(() =>
                {
                    var outdoor = catalog.IncludeOutdoor(definitions);
                    AddDiscovered(catalog, definitions, summary + " terrainAdded=" + outdoor);
                    if (graph != null) StartStructure(graph, elements, anchors.Count, graphMs);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                work.Post(() =>
                {
                    _discoveryDone = true;
                    _log.LogError(TraceLine.Format("DD_DISCOVERY_FAILED", ("stage", "discover"), ("error", exception.ToString())));
                });
            }
        });
    }

    private void Add(LiveWall wall)
    {
        wall.Ordinal = _walls.Count;
        _walls.Add(wall);
        _byId[wall.Id] = wall;
        _index.Add(wall.Box.Min, wall.Box.Max);
    }

    private void AddDiscovered(SurfaceCatalog catalog, List<WallDefinition> definitions, string summary)
    {
        var timer = Stopwatch.StartNew();
        var added = 0;
        var floors = 0;
        foreach (var definition in definitions)
        {
            var wall = new LiveWall(definition) { Status = WallStatus.Dormant };
            try
            {
                if (!_slots.Resolve(wall, catalog.Shell)) continue;
            }
            catch (Exception exception)
            {
                _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("wall", definition.WallId), ("stage", "resolve"), ("error", exception.Message)));
                continue;
            }
            Add(wall);
            added++;
            if (Math.Abs(wall.Frame.Normal.Y) >= 0.7) floors++;
        }
        _discoveryDone = true;
        _log.LogInfo(TraceLine.Format("DD_DISCOVERY", ("walls", added), ("floors", floors), ("slots", _slots.Count), ("resolveMs", timer.Elapsed.TotalMilliseconds), ("result", summary)));
    }

    private void StartStructure(StructureGraph graph, List<WallDefinition> elements, int anchors, double graphMs)
    {
        var byId = new Dictionary<string, LiveWall>();
        foreach (var wall in _walls) byId[wall.Id] = wall;
        var walls = new LiveWall?[elements.Count];
        var mapped = 0;
        for (var index = 0; index < elements.Count; index++)
            if (graph.Elements[index].Destructible && byId.TryGetValue(elements[index].WallId, out var wall))
            {
                walls[index] = wall;
                mapped++;
            }
        var links = 0;
        foreach (var element in graph.Elements) links += element.Dependents.Count;
        _collapse = new CollapseDirector(_log, graph, walls);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_STRUCTURE", ("elements", elements.Count), ("destructible", mapped), ("anchors", anchors), ("links", links), ("ms", graphMs)));
    }

    private void Collapse(LiveWall wall)
    {
        if (wall.Status != WallStatus.Preparing && WallMaterials.Fortified(wall.Definition)) return;
        var core = wall.Definition.CoreRegionPolygon();
        var centre = WallState.Centre(core);
        var impact = new WallImpact(centre, 0, wall.NextImpact++, ImpactSource.Collapse, 0.6);
        wall.Collapsed = true;
        // Collapses come in waves of walls: one rumble covers a wave.
        if (Time.time - _lastCollapseSound > 2.5f)
        {
            _lastCollapseSound = Time.time;
            _effects!.Audio?.Collapse(UnityMeshes.Vector(wall.Frame.World(centre, wall.Definition.Thickness / 2)));
        }
        wall.LastBlast = UnityMeshes.Vector(wall.Frame.World(centre, wall.Definition.Thickness / 2));
        wall.LastStrength = 0.6;
        // A co-op client can get the collapse while the wall still loads, which replaces its state.
        if (wall.Status == WallStatus.Preparing) wall.Pending.Add(impact);
        else WallEventLog.Apply(wall.State, impact);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_EVENT", ("wall", wall.Id), ("event", WallEventLog.Format(impact))));
        if (_role == NetRole.Host) Publish(wall, impact, wall.LastBlast.Value, Vector3.zero, BreachCue.None, 0);
        HitchNotes.Note("collapse:" + wall.Id);
        _work.Wake = true;
    }

    public void PoseTools() => _tools?.Pose();

    public void Tick()
    {
        if (!_work.Active || _effects == null || _rebuilds == null) return;
        if (Time.unscaledTime >= _nextPrewarm) Prewarm();
        if (_breach != null) UpdateBreach();
        _doors.Tick();
        if (_scene != null && !_scene.Done && _scene.Step(2)) SceneReady();
        _effects.Tick();
        _tools?.Tick();
        _effects.Breach.Tick();
        if (_role != NetRole.Local) DrainNetwork();
        if (_scans.Count != 0 && _loader.Library != null)
        {
            var scan = _scans.Dequeue();
            try { if (!scan.Step(this)) _scans.Enqueue(scan); }
            catch (Exception error)
            {
                _log.LogWarning(TraceLine.Format("DD_CONTACT_FAILED", ("error", error.Message)));
            }
        }
        if (_collapse != null)
        {
            try
            {
                if (_collapse.Tick(_sceneSource, _collapseWall)) _work.Wake = true;
            }
            catch (Exception exception)
            {
                _log.LogError(TraceLine.Format("DD_STRUCTURE_FAILED", ("error", exception.ToString())));
                _collapse = null;
            }
        }
        // Idle (no work in flight, nothing changed): one bool check per frame.
        if (!_work.Wake && !_work.HasPosted) return;
        _work.RunPosted();
        _rebuilds.PollBakes();
        var busy = _rebuilds.Baking;
        foreach (var wall in _walls)
        {
            if (wall.State.Revision == wall.AppliedRevision) continue;
            switch (wall.Status)
            {
                case WallStatus.Dormant:
                    _loader.Request(wall);
                    busy = true;
                    continue;
                case WallStatus.Preparing:
                    busy = true;
                    continue;
                case WallStatus.Failed:
                    continue;
            }
            if (wall.IsBusy || _rebuilds.Schedule(wall)) busy = true;
        }
        _work.Wake = busy || _loader.Busy;
    }

    private void Prewarm()
    {
        _nextPrewarm = Time.unscaledTime + PrewarmSeconds;
        var radius = _settings.PrewarmRadius.Value;
        if (radius <= 0 || _loader.Library == null || _loader.Queued > 4) return;
        var requested = 0;
        var camera = Camera.main;
        if (camera != null) requested = PrewarmAround(camera.transform.position, radius, requested);
        // The host resolves its clients' tool hits and charge placements with its own walls, and a headless host
        // has no camera at all.
        if (_role != NetRole.Host || !Singleton<GameWorld>.Instantiated) return;
        foreach (var player in Singleton<GameWorld>.Instance.AllAlivePlayersList)
            if (requested < 4 && player != null && !player.IsAI) requested = PrewarmAround(player.Position, radius, requested);
    }

    private int PrewarmAround(Vector3 position, double radius, int requested)
    {
        _index.Query(UnityMeshes.Vec(position), radius, _query);
        foreach (var id in _query)
        {
            if (requested >= 4) break;
            if (_walls[id].Status != WallStatus.Dormant) continue;
            _loader.Request(_walls[id]);
            requested++;
        }
        return requested;
    }

    private void UpdateBreach()
    {
        _breach!.Poll();
        var open = false;
        foreach (var wall in _walls)
            if (wall.IsOpen) { open = true; break; }
        if (!open)
        {
            if (_breach!.ForcedCount > 0) _breach.ReleaseAll();
            return;
        }
        var camera = Camera.main;
        if (camera == null) return;
        try { _breach!.Update(_walls, camera); }
        catch (Exception exception)
        {
            _log.LogError(TraceLine.Format("DD_BREACH_VIS_FAILED", ("error", exception.ToString())));
            _breach!.Shutdown();
            _breach = null;
        }
    }

    private void OnWallReady(LiveWall wall, int loaded, double ms)
    {
        _collapse?.MarkDirty();
        // A blast that arrived while the door loaded (a co-op client gets the host's events for patches it has not
        // built yet) opened it only now; a leaf with a hole in it does not stay on its hinges.
        if (wall.DoorAnchor != null && wall.LastBlast.HasValue && (wall.State.OpenArea > 0 || wall.State.ReleasedArea > 0))
            BlowDoor(wall, wall.LastBlast.Value, wall.LastStrength, null);
        if (_settings.HideAttachedProps.Value && wall.DoorAnchor == null)
        {
            try
            {
                wall.Props = new AttachedPropSet(wall, _rules.Vehicles);
                wall.Props.Scan(Scene(), _log);
            }
            catch (Exception exception)
            {
                wall.Props = null;
                _log.LogError(TraceLine.Format("DD_PROPS_FAILED", ("wall", wall.Id), ("stage", "scan"), ("error", exception.Message)));
            }
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_READY", ("wall", wall.Id), ("meshes", wall.Slots.Count), ("loaded", loaded),
            ("renderers", wall.Renderers.Count), ("ms", ms)));
        if (_breach != null)
        {
            try { _breach.Prepare(new[] { wall }); }
            catch (Exception exception)
            {
                _log.LogError(TraceLine.Format("DD_BREACH_VIS_FAILED", ("stage", "prepare"), ("error", exception.ToString())));
                _breach.Shutdown();
                _breach = null;
            }
        }
        _work.Wake = true;
    }

    private SceneIndex Scene()
    {
        if (!_scene!.Done)
        {
            _scene.Step(double.MaxValue);
            HitchNotes.Note("scene-index");
            SceneReady();
        }
        return _scene;
    }

    private void SceneReady()
    {
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_SCENE_INDEX", ("items", _scene!.Count), ("ms", _scene.BuildMs), ("frame", Time.frameCount)));
        _effects!.SceneIndexed();
    }

    public void Dump()
    {
        int dormant = 0, ready = 0, failed = 0, open = 0;
        foreach (var wall in _walls)
        {
            switch (wall.Status)
            {
                case WallStatus.Dormant: dormant++; continue;
                case WallStatus.Ready: ready++; break;
                case WallStatus.Failed: failed++; break;
            }
            if (!wall.State.HasHoles) continue;
            open++;
            var replaced = 0;
            foreach (var slot in wall.Slots) if (slot.Replacement != null) replaced++;
            _log.LogInfo(TraceLine.Format("DD_WALL_STATE", ("wall", wall.Id), ("status", wall.Status), ("revision", wall.State.Revision),
                ("applied", wall.AppliedRevision), ("impacts", wall.State.Impacts.Count), ("holes", wall.State.Holes.Count), ("openArea", wall.State.OpenArea),
                ("slots", wall.Slots.Count), ("replaced", replaced)));
            foreach (var renderer in wall.Renderers)
            {
                if (renderer == null) continue;
                var filter = renderer.GetComponent<MeshFilter>();
                _log.LogInfo(TraceLine.Format("DD_CULL", ("wall", wall.Id), ("renderer", renderer.name), ("active", renderer.gameObject.activeInHierarchy),
                    ("enabled", renderer.enabled), ("forceOff", renderer.forceRenderingOff), ("visible", renderer.isVisible),
                    ("replaced", filter != null && filter.sharedMesh != null && !ReferenceEquals(filter.sharedMesh, Original(wall, filter)))));
            }
        }
        _log.LogInfo(TraceLine.Format("DD_WALLS_STATE", ("walls", _walls.Count), ("dormant", dormant), ("ready", ready), ("failed", failed), ("withHoles", open),
            ("slots", _slots.Count)));
    }

    private static Mesh? Original(LiveWall wall, MeshFilter filter)
    {
        foreach (var slot in wall.Slots)
            if (slot.Filters.Contains(filter)) return slot.Original;
        return null;
    }

    public void End()
    {
        // Stop new work and invalidate everything queued before any cleanup can throw.
        _work.End();
        _loader.Clear();
        Explosions.Exploded -= OnExplosion;
        if (_role != NetRole.Local) LogNetwork();
        if (_tools != null)
        {
            HammerHits.Hit = HammerSlam.Hit = null;
            HammerSlam.Thud = null;
            HammerSlam.Whoosh = null;
            Cleanup("hammer", HammerSlam.End);
            Cleanup("tools", _tools.End);
        }
        _effects?.End(Cleanup);
        _rebuilds?.End(Cleanup);
        Cleanup("culling", () => _breach?.Shutdown());
        Cleanup("doors", _doors.Restore);
        foreach (var wall in _walls) Cleanup("props", () => wall.Props?.RestoreAll());
        foreach (var slot in _slots.All)
            Cleanup("restore", () =>
            {
                slot.Restore();
                if (slot.Primitive == null) return;
                slot.Primitive.Dispose();
                UnityEngine.Object.Destroy(slot.Original);
            });
    }

    // Objects destroyed with the scene throw here; that must not stop the rest of the teardown.
    private void Cleanup(string stage, Action action)
    {
        try { action(); }
        catch (Exception exception)
        {
            _log.LogWarning(TraceLine.Format("DD_RAID_END", ("stage", stage), ("error", exception.Message)));
        }
    }
}

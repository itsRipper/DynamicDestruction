using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DynamicDestruction.World;

// Fika's headless client destroys every scene renderer and its materials once a scene has loaded
// (Fika.Headless LoadScenePatch; names with "door" or "glass" survive). Its host still decides every opening that
// its clients replay, so it must fit walls from the same facts they read from their renderers: they are kept here
// from sceneLoaded, which Unity raises during activation, before that patch sees the load as done.
internal static class SceneRenderers
{
    internal readonly struct Facts
    {
        public Facts(Bounds bounds, bool enabled, bool shadowsOnly, string? material)
        {
            Bounds = bounds;
            Enabled = enabled;
            ShadowsOnly = shadowsOnly;
            Material = material;
        }

        public Bounds Bounds { get; }
        public bool Enabled { get; }
        public bool ShadowsOnly { get; }
        public string? Material { get; }
    }

    private const string HeadlessAssembly = "Fika.Headless";
    private static readonly Dictionary<MeshFilter, Facts> Kept = new();
    private static readonly List<MeshFilter> Gone = new();

    public static bool Stripped { get; private set; }
    public static int Count => Kept.Count;

    // From Start, when every plugin is loaded. Not from BepInEx's plugin list: Fika.Headless 2.0.0 throws in the last line
    // of its Load on SPT 5.0 (PlayerPrefs), is dropped from that list and runs all the same.
    public static void Install()
    {
        if (Stripped || !Array.Exists(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == HeadlessAssembly)) return;
        Stripped = true;
        SceneManager.sceneLoaded += Keep;
        SceneManager.sceneUnloaded += Forget;
    }

    public static void Uninstall()
    {
        if (!Stripped) return;
        SceneManager.sceneLoaded -= Keep;
        SceneManager.sceneUnloaded -= Forget;
        Kept.Clear();
        Stripped = false;
    }

    // The live renderer while it exists, otherwise what it was when its scene loaded.
    public static bool TryGet(MeshFilter filter, out Facts facts)
    {
        var renderer = filter.GetComponent<MeshRenderer>();
        if (renderer != null)
        {
            facts = Describe(renderer);
            return true;
        }
        return Kept.TryGetValue(filter, out facts);
    }

    public static bool WasKept(MeshFilter filter) => Kept.ContainsKey(filter);

    // Where a mesh whose renderer is gone is now: a door leaf may have swung since its scene loaded.
    public static Bounds CurrentBounds(MeshFilter filter)
    {
        var local = filter.sharedMesh.bounds;
        var world = filter.transform.localToWorldMatrix;
        var bounds = new Bounds(world.MultiplyPoint3x4(local.min), Vector3.zero);
        for (var corner = 1; corner < 8; corner++)
            bounds.Encapsulate(world.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1))));
        return bounds;
    }

    private static Facts Describe(MeshRenderer renderer)
    {
        var material = renderer.sharedMaterial;
        return new Facts(renderer.bounds, renderer.enabled, renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly,
            material != null ? material.name : null);
    }

    private static void Keep(Scene scene, LoadSceneMode mode)
    {
        foreach (var root in scene.GetRootGameObjects())
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
                if (renderer.GetComponent<MeshFilter>() is { } filter && filter != null) Kept[filter] = Describe(renderer);
    }

    private static void Forget(Scene scene)
    {
        foreach (var filter in Kept.Keys)
            if (!filter) Gone.Add(filter);
        foreach (var filter in Gone) Kept.Remove(filter);
        Gone.Clear();
    }
}

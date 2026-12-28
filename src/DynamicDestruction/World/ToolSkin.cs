using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using System.Runtime.CompilerServices;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

// Keep the melee rig, animation bindings, hit geometry and pool hierarchy intact.
// Only replace the render meshes of a borrowed melee instance (S-9 on the Utility Axe, BT-43 on the ER Bayonet).
internal sealed class ToolSkin : IDisposable
{
    private readonly string _meshPrefix;
    private readonly Mesh _mesh;
    private readonly Texture2D[] _maps = new Texture2D[3];
    private readonly Dictionary<GameObject, List<(MeshFilter Filter, Mesh Original, Renderer Renderer, Material Surface)>> _borrowed = new();
    private Material? _surface;

    // 512 = AggressiveOptimization, a name older APIs lack: .NET would otherwise compile the long loop again halfway.
    [MethodImpl((MethodImplOptions)512)]
    public ToolSkin(string path, string meshPrefix)
    {
        _meshPrefix = meshPrefix;
        var name = Path.GetFileNameWithoutExtension(path);
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(new GZipStream(file, CompressionMode.Decompress));
        if (reader.ReadInt32() != 0x31484444) throw new InvalidDataException("Bad " + name + " header");
        var count = reader.ReadInt32();
        var length = reader.ReadInt32();
        if (count <= 0 || count > 65535 || length <= 0 || length > 300000 || length % 3 != 0)
            throw new InvalidDataException("Bad " + name + " geometry");
        var vertices = new Vector3[count];
        var normals = new Vector3[count];
        var uv = new Vector2[count];
        var indices = new int[length];
        for (var i = 0; i < count; i++)
        {
            vertices[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            uv[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        }
        for (var i = 0; i < length; i++)
        {
            indices[i] = reader.ReadUInt16();
            if (indices[i] >= count) throw new InvalidDataException("Bad " + name + " index");
        }
        _mesh = new Mesh { name = "DD_" + name, vertices = vertices, normals = normals, uv = uv, triangles = indices };
        try
        {
            _mesh.RecalculateTangents();
            _mesh.RecalculateBounds();
            for (var i = 0; i < _maps.Length; i++)
            {
                var bytes = reader.ReadInt32();
                if (bytes <= 0 || bytes > 4194304) throw new InvalidDataException("Bad " + name + " texture");
                // Only the normal map is linear; the game's gloss maps are sRGB like the diffuse.
                var texture = _maps[i] = new Texture2D(2, 2, TextureFormat.RGBA32, true, i == 1);
                if (!ImageConversion.LoadImage(texture, reader.ReadBytes(bytes), true))
                    throw new InvalidDataException("Failed " + name + " texture decode");
            }
        }
        catch { Dispose(); throw; }
    }

    public int Apply(GameObject root)
    {
        Restore(root);
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var original = filter.sharedMesh;
            if (original == null || !original.name.StartsWith(_meshPrefix, StringComparison.Ordinal)) continue;
            var renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null || renderer.sharedMaterial == null) continue;
            if (_surface == null)
            {
                _surface = new Material(renderer.sharedMaterial) { name = _mesh.name };
                if (!_surface.HasProperty("_BumpMap")) UseBumpedSpecular(_surface);
                _surface.mainTexture = _maps[0];
                if (_surface.HasProperty("_BumpMap")) _surface.SetTexture("_BumpMap", _maps[1]);
                if (_surface.HasProperty("_SpecMap")) _surface.SetTexture("_SpecMap", _maps[2]);
                if (_surface.HasProperty("_Color")) _surface.color = Color.white;
            }
            if (!_borrowed.TryGetValue(root, out var parts)) _borrowed[root] = parts = new();
            parts.Add((filter, original, renderer, renderer.sharedMaterial));
            filter.sharedMesh = _mesh;
            renderer.sharedMaterial = _surface;
        }
        return _borrowed.TryGetValue(root, out var applied) ? applied.Count : 0;
    }

    // The ER Bayonet uses p0/Reflective/Specular: no normal or gloss map, and it reads the diffuse
    // alpha as a reflection mask, which washed the torch out grey. The axe and Dead Blow use the
    // SMap shader; its defaults are wrong (_Specularness 0.078), so take the Dead Blow's values.
    private static void UseBumpedSpecular(Material surface)
    {
        var shader = Shader.Find("p0/Reflective/Bumped Specular SMap");
        if (shader == null) return;
        surface.shader = shader;
        surface.SetColor("_SpecColor", new Color(0.906f, 0.906f, 0.906f, 1f));
        surface.SetColor("_ReflectColor", new Color(0.509f, 0.509f, 0.509f, 1f));
        surface.SetFloat("_Specularness", 1f);
        surface.SetFloat("_Glossness", 1f);
        surface.SetVector("_SpecVals", new Vector4(1, 1, 0, 0));
        surface.SetVector("_DefVals", new Vector4(1, 1, 0, 0));
        surface.SetFloat("_BumpTiling", 1f);
        surface.SetFloat("_NormalIntensity", 1f);
        surface.SetFloat("_NormalUVMultiplier", 1f);
    }

    public Transform? Dressed(GameObject root)
    {
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
            if (filter.sharedMesh == _mesh) return filter.transform;
        return null;
    }

    public void Restore(GameObject root)
    {
        if (!_borrowed.TryGetValue(root, out var parts)) return;
        foreach (var part in parts)
        {
            if (part.Filter != null && part.Filter.sharedMesh == _mesh) part.Filter.sharedMesh = part.Original;
            if (part.Renderer != null && part.Renderer.sharedMaterial == _surface) part.Renderer.sharedMaterial = part.Surface;
        }
        _borrowed.Remove(root);
    }

    private static void Release(Object value)
    {
        if (Application.isPlaying) Object.Destroy(value);
        else Object.DestroyImmediate(value);
    }

    public void Dispose()
    {
        foreach (var root in new List<GameObject>(_borrowed.Keys)) Restore(root);
        if (_mesh != null) Release(_mesh);
        if (_surface != null) Release(_surface);
        foreach (var texture in _maps) if (texture != null) Release(texture);
    }
}

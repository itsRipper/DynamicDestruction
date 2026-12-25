using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Assets;

// Fixed Unity 6000.5 player field order (no type tree), taken from the type tree the 6000.5.7f1 editor writes and
// checked by the game-data tests: every byte of the object must be consumed.
public static class MeshAssetReader
{
    private const int ChannelCount = 14;

    public static string? TryReadName(byte[] prefix)
    {
        if (prefix.Length < 4) return null;
        var length = prefix[0] | prefix[1] << 8 | prefix[2] << 16 | prefix[3] << 24;
        if (length < 0 || length > prefix.Length - 4) return null;
        return System.Text.Encoding.UTF8.GetString(prefix, 4, length);
    }

    public static MeshAsset Read(byte[] data)
    {
        var r = new ByteReader(data);
        var name = r.AlignedString();

        var subMeshCount = r.Count(48);
        var subMeshes = new List<SubMeshInfo>(subMeshCount);
        for (var index = 0; index < subMeshCount; index++)
        {
            var subMesh = new SubMeshInfo(r.U32(), r.U32(), r.I32(), r.U32(), r.U32(), r.U32());
            r.Skip(24); // local AABB
            subMeshes.Add(subMesh);
        }
        r.Align4();

        // m_Shapes (BlendShapeData)
        var shapeVertices = r.Count(40);
        r.Skip(shapeVertices * 40);
        r.Align4();
        var shapes = r.Count(10);
        for (var index = 0; index < shapes; index++)
        {
            r.Skip(10);
            r.Align4();
        }
        r.Align4();
        var channels = r.Count(16);
        for (var index = 0; index < channels; index++)
        {
            r.AlignedString();
            r.Skip(12);
        }
        r.Align4();
        var fullWeights = r.Count(4);
        r.Skip(fullWeights * 4);
        r.Align4();

        SkipArray(r, 64); // m_BindPose
        SkipArray(r, 4); // m_BoneNameHashes
        r.U32(); // m_RootBoneNameHash
        SkipArray(r, 24); // m_BonesAABB
        SkipArray(r, 4); // m_VariableBoneCountWeights.m_Data

        var compression = r.U8();
        r.Bool(); // m_IsReadable
        r.Bool(); // m_KeepVertices
        r.Bool(); // m_KeepIndices
        r.Align4();
        if (compression > 3) throw new NotSupportedException("Unknown compression in " + name);

        var indexFormat = r.I32();
        if (indexFormat != 0 && indexFormat != 1) throw new FormatException("Bad index format " + indexFormat + " in " + name + ".");
        var indexBuffer = r.AlignedBytes();

        var vertexCount = (int)r.U32();
        var channelEntries = r.Count(4);
        if (channelEntries != ChannelCount) throw new FormatException("Mesh " + name + " has " + channelEntries + " vertex channels (expected 14).");
        var vertexChannels = new List<ChannelInfo>(ChannelCount);
        for (var index = 0; index < ChannelCount; index++)
            vertexChannels.Add(new ChannelInfo(r.U8(), r.U8(), r.U8(), r.U8()));
        r.Align4();
        var inlineVertexData = r.AlignedBytes();
        r.Align4();

        PackedMesh? packed = null;
        if (compression != 0) packed = new PackedMesh(r);
        else
        {
            SkipPackedBitVector(r, true); // m_Vertices
            SkipPackedBitVector(r, true); // m_UV
            SkipPackedBitVector(r, true); // m_Normals
            SkipPackedBitVector(r, true); // m_Tangents
            SkipPackedBitVector(r, false); // m_Weights
            SkipPackedBitVector(r, false); // m_NormalSigns
            SkipPackedBitVector(r, false); // m_TangentSigns
            SkipPackedBitVector(r, true); // m_FloatColors
            SkipPackedBitVector(r, false); // m_BoneIndices
            SkipPackedBitVector(r, false); // m_Triangles
            r.U32(); // m_UVInfo
        }

        var bounds = new float[6];
        for (var index = 0; index < 6; index++) bounds[index] = r.F32();
        r.I32(); // m_MeshUsageFlags
        r.I32(); // m_CookingOptions
        r.AlignedBytes(); // m_BakedConvexCollisionMesh
        r.AlignedBytes(); // m_BakedTriangleCollisionMesh
        r.F32();
        r.F32(); // m_MeshMetrics
        r.Align4();

        var streamOffset = r.U64();
        var streamSize = r.U32();
        var streamPath = r.AlignedString();

        r.F32();
        r.F32(); // m_LodSelectionCurve
        var lodLevels = r.I32();
        var lodSubMeshes = r.Count(4);
        for (var index = 0; index < lodSubMeshes; index++) SkipArray(r, 8);
        if (r.Position != data.Length)
            throw new FormatException("Mesh " + name + " layout mismatch: read " + r.Position + " of " + data.Length + " bytes (not a Unity 6000.5 Mesh?).");

        if (lodLevels > 1) throw new NotSupportedException("Mesh " + name + " stores " + lodLevels + " LOD levels in one index buffer.");
        foreach (var subMesh in subMeshes)
            if (subMesh.Topology != 0) throw new NotSupportedException("Mesh " + name + " has a non-triangle sub-mesh (topology " + subMesh.Topology + ").");

        if (packed != null) return packed.Decode(name, subMeshes, indexFormat, bounds);
        return new MeshAsset(name, subMeshes, indexFormat, indexBuffer, vertexCount, vertexChannels, inlineVertexData, bounds,
            streamPath, streamOffset, streamSize);
    }

    private static void SkipArray(ByteReader r, int elementSize)
    {
        var count = r.Count(elementSize);
        r.Skip(count * elementSize);
        r.Align4();
    }

    private static void SkipPackedBitVector(ByteReader r, bool hasRange)
    {
        r.U32(); // m_NumItems
        if (hasRange)
        {
            r.F32();
            r.F32();
        }
        r.AlignedBytes();
        r.U8(); // m_BitSize
        r.Align4();
    }
}

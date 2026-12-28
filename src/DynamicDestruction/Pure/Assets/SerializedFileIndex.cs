using System;
using System.Collections.Generic;
using System.IO;

namespace DynamicDestruction.Pure.Assets;

public readonly struct SerializedObjectInfo
{
    public SerializedObjectInfo(long pathId, long byteStart, uint byteSize, int classId)
    {
        PathId = pathId;
        ByteStart = byteStart;
        ByteSize = byteSize;
        ClassId = classId;
    }

    public long PathId { get; }
    // Absolute offset (data offset already added).
    public long ByteStart { get; }
    public uint ByteSize { get; }
    public int ClassId { get; }
}

// Format version 23 (Unity 6000.5). EFT's player files have no type trees, so object layouts are fixed
// per Unity version; see MeshAssetReader.
public sealed class SerializedFileIndex
{
    public const int ClassMesh = 43;
    private const int HeaderSize = 48;

    private SerializedFileIndex(string path, int version, string unityVersion, List<SerializedObjectInfo> objects)
    {
        Path = path;
        FormatVersion = version;
        UnityVersion = unityVersion;
        Objects = objects;
    }

    public string Path { get; }
    public int FormatVersion { get; }
    public string UnityVersion { get; }
    public IReadOnlyList<SerializedObjectInfo> Objects { get; }
    public IReadOnlyList<string> Externals { get; private set; } = Array.Empty<string>();

    public static SerializedFileIndex Read(string path)
    {
        using var stream = OpenShared(path);
        var head = ReadExactly(stream, 0, HeaderSize);
        var header = new ByteReader(head, 0, bigEndian: true);
        header.U32(); // legacy metadata size
        header.U32(); // legacy file size
        var version = (int)header.U32();
        header.U32(); // legacy data offset
        if (version != 23)
            throw new NotSupportedException("Serialized file format " + version + " in " + path + " (supported: 23, Unity 6000.5).");
        var bigEndian = header.Bool();
        header.Skip(3);
        var metadataSize = header.U32();
        var fileSize = header.I64();
        var dataOffset = header.I64();
        if (fileSize != stream.Length) throw new FormatException("File size mismatch in " + path + ": header " + fileSize + ", actual " + stream.Length + ".");
        if (metadataSize == 0 || HeaderSize + (long)metadataSize > stream.Length) throw new FormatException("Bad metadata size in " + path + ".");

        // Metadata follows the header; alignment inside it is relative to the file start, and the
        // header length (48) is a multiple of 4, so aligning relative to the block is equivalent.
        var metadata = new ByteReader(ReadExactly(stream, HeaderSize, (int)metadataSize), 0, bigEndian);
        var unityVersion = metadata.CString();
        metadata.I32(); // target platform
        var hasTypeTree = metadata.Bool();
        if (hasTypeTree) throw new NotSupportedException("Serialized file with type trees: " + path + ".");
        var typeCount = metadata.Count(1);
        var classIds = new int[typeCount];
        for (var index = 0; index < typeCount; index++)
        {
            var classId = metadata.I32();
            metadata.Bool(); // stripped
            metadata.I16(); // script type index
            if (classId == 114) metadata.Skip(16); // script id
            metadata.Skip(16); // old type hash
            classIds[index] = classId;
        }

        var objectCount = metadata.Count(1);
        var objects = new List<SerializedObjectInfo>(objectCount);
        for (var index = 0; index < objectCount; index++)
        {
            metadata.Align4();
            var pathId = metadata.I64();
            var byteStart = metadata.I64() + dataOffset;
            var byteSize = metadata.U32();
            var typeIndex = metadata.I32();
            if (typeIndex < 0 || typeIndex >= typeCount) throw new FormatException("Bad type index " + typeIndex + " in " + path + ".");
            if (byteStart < 0 || byteStart + byteSize > stream.Length) throw new FormatException("Object " + pathId + " outside " + path + ".");
            objects.Add(new SerializedObjectInfo(pathId, byteStart, byteSize, classIds[typeIndex]));
        }
        var scripts = metadata.Count(12);
        for (var i = 0; i < scripts; i++)
        {
            metadata.Skip(4);
            metadata.Align4();
            metadata.Skip(8);
        }
        var externals = new string[metadata.Count(22)];
        for (var i = 0; i < externals.Length; i++)
        {
            metadata.CString();
            metadata.Skip(20); // GUID and reference type
            externals[i] = metadata.CString();
        }
        return new SerializedFileIndex(path, version, unityVersion, objects) { Externals = externals };
    }

    public byte[] ReadObject(SerializedObjectInfo info)
    {
        using var stream = OpenShared(Path);
        return ReadExactly(stream, info.ByteStart, checked((int)info.ByteSize));
    }

    public byte[] ReadObjectPrefix(Stream stream, SerializedObjectInfo info, int count) =>
        ReadExactly(stream, info.ByteStart, (int)Math.Min(count, info.ByteSize));

    // buffer 1 (none) for whole objects: the buffer itself would be the larger part of what loading a mesh allocates.
    public static FileStream OpenShared(string path, int buffer = 1 << 16) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, buffer, FileOptions.RandomAccess);

    public static byte[] ReadExactly(Stream stream, long offset, int count)
    {
        var buffer = new byte[count];
        stream.Position = offset;
        var done = 0;
        while (done < count)
        {
            var read = stream.Read(buffer, done, count - done);
            if (read <= 0) throw new EndOfStreamException("Unexpected end of file at " + (offset + done) + ".");
            done += read;
        }
        return buffer;
    }
}

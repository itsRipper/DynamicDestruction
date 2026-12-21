using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Culling;

public sealed class ForcedSet
{
    private readonly bool[] _current;
    private readonly bool[] _next;
    private int[] _members;
    private int _memberCount;
    private int[] _marked;
    private int _markedCount;

    public ForcedSet(int capacity)
    {
        _current = new bool[capacity];
        _next = new bool[capacity];
        _members = new int[capacity];
        _marked = new int[capacity];
    }

    public int Capacity => _current.Length;
    public int Count => _memberCount;
    public bool Contains(int id) => _current[id];

    public void Begin()
    {
        for (var index = 0; index < _markedCount; index++) _next[_marked[index]] = false;
        _markedCount = 0;
    }

    public void Mark(int id)
    {
        if (_next[id]) return;
        _next[id] = true;
        _marked[_markedCount++] = id;
    }

    public void Commit(List<int> added, List<int> removed)
    {
        added.Clear();
        removed.Clear();
        for (var index = 0; index < _memberCount; index++)
        {
            var id = _members[index];
            if (_next[id]) continue;
            _current[id] = false;
            removed.Add(id);
        }
        for (var index = 0; index < _markedCount; index++)
        {
            var id = _marked[index];
            if (_current[id]) continue;
            _current[id] = true;
            added.Add(id);
        }
        // The marked ids are the new members; keep the marks so the next Begin can clear them.
        Array.Copy(_marked, _members, _markedCount);
        _memberCount = _markedCount;
    }

    public void Clear(List<int> removed)
    {
        Begin();
        Commit(_scratch, removed);
    }

    private readonly List<int> _scratch = new();
}

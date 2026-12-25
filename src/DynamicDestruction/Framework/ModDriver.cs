using System;
using UnityEngine;

namespace DynamicDestruction.Framework;

// Unity's messages for the plugin, which is not a component on IL2CPP.
public sealed class ModDriver : MonoBehaviour
{
    internal ModPlugin? Plugin;

    public ModDriver(IntPtr pointer) : base(pointer) { }

    private void Start() => Plugin?.Start();

    private void Update() => Plugin?.Update();

    private void LateUpdate() => Plugin?.LateUpdate();

    private void OnDestroy() => Plugin?.Shutdown();
}

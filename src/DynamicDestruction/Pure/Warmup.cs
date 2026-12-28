using System.Reflection;
using System.Runtime.CompilerServices;

namespace DynamicDestruction.Pure;

public static class Warmup
{
    // .NET compiles a method on its first call, which for most of this code is the first explosion. Only Unity-free
    // code: compiling the rest may touch the game from the wrong thread.
    public static void Run()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var type in typeof(Warmup).Assembly.GetTypes())
        {
            if (type.Namespace?.StartsWith(typeof(Warmup).Namespace!) != true || type.ContainsGenericParameters) continue;
            foreach (var method in type.GetMethods(all))
                if (!method.IsAbstract && !method.ContainsGenericParameters) RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
    }
}

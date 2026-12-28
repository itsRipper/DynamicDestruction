using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime.InteropTypes;

namespace DynamicDestruction.Framework;

// .NET compiles a method on its first call: the first grenade and the first charge of a session stopped the game for up
// to 60 ms. Warmup does the Unity-free code on a worker; this is the rest, on the main thread in small steps, because
// compiling code that uses a game class may initialise that class.
internal static class Precompile
{
    private static readonly HashSet<Type> Wrappers = new();

    public static IEnumerator Steps()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var assembly = typeof(Precompile).Assembly;
        foreach (var type in assembly.GetTypes())
        {
            if (type.Namespace?.StartsWith(typeof(Pure.Warmup).Namespace!) == true) continue;
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all & ~BindingFlags.Static)))
            {
                Prepare(method);
                yield return null;
            }
        }
        // The Unity and game wrappers this mod calls, and generic methods with its own types.
        foreach (var (table, count) in References(assembly))
            for (var row = 1; row <= count; row++)
            {
                if (Resolve(assembly.ManifestModule, MetadataTokens.GetToken(MetadataTokens.EntityHandle(table, row))) is { } method)
                {
                    Prepare(method);
                    AddWrapper(method.DeclaringType);
                    if (method is MethodInfo { ReturnType: var result }) AddWrapper(result);
                }
                yield return null;
            }
    }

    // The first object of a game class costs about a millisecond: its member table is read and a constructor is generated.
    // Placing a charge meets forty new classes at once. Only in a raid, where the game has set these classes up itself.
    public static IEnumerator WrapperSteps()
    {
        // Internal to Il2CppInterop; without it the classes are set up on first use as before.
        var store = typeof(Il2CppObjectBase).GetNestedType("InitializerStore`1", BindingFlags.NonPublic);
        foreach (var type in Wrappers)
        {
            try
            {
                RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                store?.MakeGenericType(type).GetProperty("Initializer")?.GetValue(null);
            }
            catch (Exception error) when (error is TypeInitializationException or TargetInvocationException) { }
            yield return null;
        }
        Wrappers.Clear();
    }

    private static void AddWrapper(Type? type)
    {
        if (type != null && !type.ContainsGenericParameters && !type.IsAbstract && typeof(Il2CppObjectBase).IsAssignableFrom(type)) Wrappers.Add(type);
    }

    private static unsafe (TableIndex Table, int Count)[] References(Assembly assembly)
    {
        if (!assembly.TryGetRawMetadata(out var blob, out var length)) return Array.Empty<(TableIndex, int)>();
        var reader = new MetadataReader(blob, length);
        return new[] { TableIndex.MemberRef, TableIndex.MethodSpec }.Select(table => (table, reader.GetTableRowCount(table))).ToArray();
    }

    private static MethodBase? Resolve(Module module, int token)
    {
        try { return module.ResolveMember(token) as MethodBase; }
        // A member of an open generic type has no meaning without its context.
        catch (Exception error) when (error is ArgumentException or BadImageFormatException or MissingMemberException or TypeLoadException) { return null; }
    }

    private static void Prepare(MethodBase method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters || method.DeclaringType is not { ContainsGenericParameters: false } type) return;
        var arguments = type.GetGenericArguments().Concat(method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes)
            .Select(argument => argument.TypeHandle).ToArray();
        try { RuntimeHelpers.PrepareMethod(method.MethodHandle, arguments); }
        // Only an optimisation: whatever cannot be compiled now is compiled, or fails, where it is called.
        catch (Exception) { }
    }
}

using Contract.Runtime;
using ObjectRT.Runtime.Reflection;
using ObjektRT.Core.Model;
using RtMethodInfo = ObjectRT.Runtime.Reflection.MethodInfo;

namespace V12.Bindings;

/// <summary>
/// How a Contract module enters execution as a gamepak, resolved from the
/// loaded module itself. Two shapes, mirroring the two worlds a bundle can
/// come from:
///
///   * <b>Lifecycle</b> — a contract implementing the facade
///     <c>IV12Gamepack</c> interface, driven like a .NET gamepak: an instance
///     is allocated once, <c>Initialize()</c> runs in phase 1 and
///     <c>OnStart()</c> in phase 2 (<c>on_awake</c> is accepted as the
///     Initialize alias, <c>on_start</c> as the OnStart alias).
///   * <b>Static Main</b> — the exe-bundle convention: a static
///     <c>Main()</c> on any contract, called with no instance.
///
/// Lifecycle wins when both exist: a type that declares the interface is
/// making the .NET-shaped promise, and its <c>Main</c>-named statics (if
/// any) are helpers, not the entry.
/// </summary>
public sealed class GamepakEntry
{
    /// <summary>The entry type's module name.</summary>
    public required string TypeName { get; init; }

    /// <summary>Phase-1 hook (<c>Initialize</c>/<c>on_awake</c>), or null.</summary>
    public RtMethodInfo? InitializeHook { get; init; }

    /// <summary>Phase-2 hook (<c>OnStart</c>/<c>on_start</c>), or null.</summary>
    public RtMethodInfo? StartHook { get; init; }

    /// <summary>Static entry qualified name (<c>Type.Main</c>), when not lifecycle.</summary>
    public string? StaticMain { get; init; }

    public bool IsLifecycle => StaticMain == null;

    /// <summary>Short human-readable form for logs ("GamePak.Initialize/OnStart", "GamePak.Main").</summary>
    public string Describe()
        => IsLifecycle
            ? TypeName + "." + (InitializeHook != null || StartHook != null ? "Initialize/OnStart" : "(lifecycle)")
            : StaticMain ?? TypeName + ".Main";
}

public static class GamepakEntryResolver
{
    public static GamepakEntry? Resolve(ContractRuntime runtime)
    {
        var reflector = runtime.Reflector;
        if (reflector == null) return null;

        GamepakEntry? singleHookFallback = null;
        foreach (var type in reflector.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract) continue;
            if (HasClrImportAttribute(reflector.Module, type)) continue;

            var init = FirstMethod(type, "Initialize", "on_awake", "Awake");
            var start = FirstMethod(type, "OnStart", "on_start");
            if (init == null && start == null) continue;

            // Qualification: declared interface match, OR the lifecycle shape
            // (both hooks present). The shape fallback exists because
            // `: IV12GamePack` compiles to an unindexed external base — the
            // binary module carries no interface list to match against.
            // A lone exact-name Initialize/OnStart is remembered as a weaker
            // fallback (used only if nothing stronger qualifies anywhere).
            bool shapeMatches = init != null && start != null;
            if (shapeMatches || ImplementsGamepackInterface(reflector.Module, type))
            {
                return new GamepakEntry
                {
                    TypeName = type.Name,
                    InitializeHook = init,
                    StartHook = start,
                };
            }

            if (singleHookFallback == null
                && (type.GetMethod("Initialize") != null || type.GetMethod("OnStart") != null))
            {
                singleHookFallback = new GamepakEntry
                {
                    TypeName = type.Name,
                    InitializeHook = init,
                    StartHook = start,
                };
            }
        }

        if (singleHookFallback != null) return singleHookFallback;

        var main = ContractRuntime.FindEntry(reflector.Module);
        if (main != null)
        {
            return new GamepakEntry
            {
                TypeName = main[..^".Main".Length],
                StaticMain = main,
            };
        }

        return null;
    }

    /// <summary>Allocates (and roots) the lifecycle entry instance, running its constructor.</summary>
    public static object AllocateInstance(ContractRuntime runtime, GamepakEntry entry)
    {
        var handle = runtime.Inner.AllocateObject(entry.TypeName)
            ?? throw new InvalidOperationException(
                $"Gamepak entry type '{entry.TypeName}' could not be allocated (no matching VM type in the loaded module).");

        runtime.PinHandle(handle);

        var type = runtime.Reflector?.GetTypes().FirstOrDefault(t => t.Name == entry.TypeName);
        var ctor = type?.GetMethod(".ctor");
        if (ctor != null)
            runtime.CallMethod<object?>(ctor.QualifiedName, handle);

        return handle;
    }

    /// <summary>Calls a lifecycle hook on the entry instance (or statically when declared static).</summary>
    public static void CallHook(ContractRuntime runtime, RtMethodInfo hook, object? instance)
    {
        if (hook.IsStatic)
            runtime.CallMethod<object?>(hook.QualifiedName);
        else
            runtime.CallMethod<object?>(hook.QualifiedName, instance);
    }

    private static RtMethodInfo? FirstMethod(TypeInfo type, params string[] names)
    {
        foreach (var name in names)
        {
            var method = type.GetMethod(name);
            if (method != null) return method;
        }
        return null;
    }

    private static bool HasClrImportAttribute(ORBTModule module, TypeInfo type)
    {
        foreach (var attr in type.Record.Attributes)
        {
            if (module.Resolve(attr.NameIndex).Equals("ClrImport", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ImplementsGamepackInterface(ORBTModule module, TypeInfo type)
    {
        // Match on the raw interface strings: source spelling
        // (`: IV12GamePack`) often stays short/case-shifted vs the facade
        // type's full name (`V12.IV12Gamepack`), so resolved TypeInfo
        // lookup by that string can miss entirely.
        for (var t = type; t != null; t = t.BaseType)
        {
            foreach (var idx in t.Record.InterfaceIndices)
            {
                if (module.Resolve(idx).EndsWith("IV12Gamepack", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }
}

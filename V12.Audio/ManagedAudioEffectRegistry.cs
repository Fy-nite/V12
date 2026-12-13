using System.Collections.Concurrent;
using System.Reflection;

namespace V12.Audio;

/// <summary>
/// Registry of managed effect factories. Built-in effects are registered once; game
/// code and project scripts can register their own by id.
///
/// Registration probes the factory once to read its display name and parameter
/// schema, then disposes the probe. Factories must not allocate large DSP state in
/// the constructor; that belongs in <see cref="IManagedEffect.Initialize"/>.
/// </summary>
public static class ManagedAudioEffectRegistry
{
    private sealed record Entry(
        string Id,
        string DisplayName,
        Func<IManagedEffect> Factory,
        IReadOnlyList<ManagedAudioParameterInfo> Parameters);

    private static readonly ConcurrentDictionary<string, Entry> Entries =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<Assembly, byte> ScannedAssemblies = new();

    static ManagedAudioEffectRegistry()
    {
        RegisterBuiltIns();
    }

    /// <summary>Registers or replaces an effect under a stable id.</summary>
    public static void Register(string id, Func<IManagedEffect> factory, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(factory);

        IManagedEffect probe;
        try
        {
            probe = factory();
        }
        catch
        {
            throw new ArgumentException($"Managed effect factory '{id}' threw on creation.", nameof(factory));
        }

        var control = probe as IManagedAudioEffectControl;
        string name = string.IsNullOrWhiteSpace(displayName)
            ? control?.DisplayName ?? id
            : displayName!;
        var parameters = control?.Parameters ?? Array.Empty<ManagedAudioParameterInfo>();

        try { probe.Dispose(); } catch { }

        Entries[id.Trim()] = new Entry(id.Trim(), name, factory, parameters);
    }

    /// <summary>Creates an effect by id. The caller owns the instance.</summary>
    public static bool TryCreate(string id, out IManagedEffect effect)
    {
        effect = null!;
        if (string.IsNullOrWhiteSpace(id))
            return false;

        DiscoverLoadedAssemblies();

        if (!Entries.TryGetValue(id.Trim(), out var entry))
            return false;

        try
        {
            effect = entry.Factory();
            return effect is not null;
        }
        catch
        {
            return false;
        }
    }

    public static string GetDisplayName(string id)
    {
        DiscoverLoadedAssemblies();
        return !string.IsNullOrWhiteSpace(id) && Entries.TryGetValue(id.Trim(), out var entry)
            ? entry.DisplayName
            : id;
    }

    public static IReadOnlyList<ManagedAudioParameterInfo> GetParameters(string id)
    {
        DiscoverLoadedAssemblies();
        return !string.IsNullOrWhiteSpace(id) && Entries.TryGetValue(id.Trim(), out var entry)
            ? entry.Parameters
            : Array.Empty<ManagedAudioParameterInfo>();
    }

    public static bool Contains(string id)
    {
        DiscoverLoadedAssemblies();
        return !string.IsNullOrWhiteSpace(id) && Entries.ContainsKey(id.Trim());
    }

    public static IReadOnlyList<string> Ids
    {
        get
        {
            DiscoverLoadedAssemblies();
            return Entries.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    /// <summary>
    /// Scans loaded assemblies for [ManagedAudioEffect] classes and registers them.
    /// Safe to call repeatedly; each assembly is scanned once. Project scripts can
    /// simply annotate their class and it becomes available to effect components.
    /// </summary>
    public static IReadOnlyList<string> DiscoverLoadedAssemblies()
    {
        List<string>? discovered = null;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || ScannedAssemblies.ContainsKey(assembly))
                continue;
            if (!ScannedAssemblies.TryAdd(assembly, 0))
                continue;

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
            }
            catch { continue; }

            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
                    continue;
                if (!typeof(IManagedEffect).IsAssignableFrom(type))
                    continue;

                var attribute = type.GetCustomAttribute<ManagedAudioEffectAttribute>();
                if (attribute == null || string.IsNullOrWhiteSpace(attribute.Id))
                    continue;
                if (type.GetConstructor(Type.EmptyTypes) == null)
                    continue;

                try
                {
                    Type captured = type;
                    Register(attribute.Id, () => (IManagedEffect)Activator.CreateInstance(captured)!,
                        attribute.DisplayName ?? type.Name);
                    (discovered ??= new List<string>()).Add(attribute.Id);
                }
                catch
                {
                    // A bad user effect must not break discovery for the rest.
                }
            }
        }

        return (IReadOnlyList<string>?)discovered ?? Array.Empty<string>();
    }

    /// <summary>
    /// Registers the engine's built-in managed effects. Idempotent; the static
    /// constructor already runs it, and tests can call it explicitly.
    /// </summary>
    public static void RegisterBuiltIns()
    {
        Register("gain", () => new ManagedGainEffect());
        Register("tremolo", () => new ManagedTremoloEffect());
        Register("lowpass", () => new ManagedLowPassEffect());
        Register("delay", () => new ManagedDelayEffect());
        Register("reverb", () => new ManagedReverbEffect());
    }
}

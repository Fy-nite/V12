using V12.Core;
using V12.Core.Diagnostics;
using V12.Core.Rendering;
using V12.Pak;

namespace V12.Hosting;

/// <summary>
/// Renderer-agnostic game host. It decides which pak runs (via
/// <see cref="V12PakResolver"/>), loads it, registers its shaders, starts its
/// gamepaks, selects a world and initializes the root.
///
/// A shell (a Godot app, a MonoGame app, a libgodot embedder, a console) owns the
/// process, the frame pump and presentation, and assigns a
/// <see cref="IRenderFramePipeline"/> to the root before calling
/// <see cref="Start"/>. With no pipeline the root simulates without drawing.
/// A shell that already owns a root can hand it over with
/// <c>new V12Host(root, options)</c>.
///
/// Only one host is expected per process, because <see cref="GameRoot.Instance"/>
/// is a singleton and gamepaks reach for it.
/// </summary>
public sealed class V12Host : IDisposable
{
    private readonly V12HostOptions _options;
    private bool _started;
    private bool _disposed;

    public V12Host(V12HostOptions? options = null)
        : this(new GameRoot(), options ?? new V12HostOptions())
    {
    }

    /// <summary>
    /// Hosts an existing root. Use this when the shell registered its services
    /// (frame pipeline, audio, UI) before content load.
    /// </summary>
    public V12Host(GameRoot root, V12HostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        _options = options ?? new V12HostOptions();

        if (_options.ConfigureLogging && !GameRoot.LoggingConfigured)
            GameRoot.ConfigureLogging();

        Root = root;
    }

    /// <summary>The root this host drives.</summary>
    public GameRoot Root { get; }

    /// <summary>What was loaded, or null when no pak was found.</summary>
    public V12PakLoadResult? Pak { get; private set; }

    /// <summary>Which pak was chosen and why.</summary>
    public V12PakSource? Source { get; private set; }

    /// <summary>
    /// Actionable problems from the load. Warnings mean the pak still started
    /// without the skipped part; a shell should print these after <see cref="Start"/>.
    /// </summary>
    public IReadOnlyList<V12PakDiagnostic> Diagnostics
        => Pak is null ? Array.Empty<V12PakDiagnostic>() : Pak.Diagnostics;

    /// <summary>Set when the load failed outright.</summary>
    public V12PakDiagnostic? Failure { get; private set; }

    /// <summary>The descriptor that named the pak, when one did.</summary>
    public V12GameDescriptor? Descriptor => Source?.Descriptor;

    /// <summary>True when no frame pipeline is attached to the root.</summary>
    public bool IsHeadless => Root.RenderPipeline is null;

    public bool IsRunning => _started && !_disposed;

    /// <summary>
    /// Resolve, load and start. Safe to call once. A missing pak is not an
    /// error: the root initializes empty so a shell can show its own UI.
    /// </summary>
    public V12Host Start()
    {
        using var _zone = V12Profiler.BeginZone("Host.Start", V12Profiler.Colors.Engine);

        ThrowIfDisposed();
        if (_started)
            throw new InvalidOperationException("V12Host already started.");

        _started = true;

        // Publish the host's writable user directory. Gamepaks cannot query
        // V12HostOptions (the host supplies the pak), but an editor still
        // needs a real path for projects on Android where MyDocuments and
        // LocalApplicationData can be empty.
        string userDirectory = string.IsNullOrWhiteSpace(_options.UserDirectory)
            ? V12PakResolver.DefaultUserDirectory()
            : _options.UserDirectory!;
        if (!string.IsNullOrWhiteSpace(userDirectory))
        {
            try { Root.Registry.RegisterOrReplace("UserDirectory", userDirectory); }
            catch { }
        }

        ApplyHostHooks();
        RegisterLooseShaders();

        Source = _options.Source ?? V12PakResolver.Resolve(_options);
        if (Source is not null)
        {
            LogInfo("Running pak '{Pak}' (source: {Origin})", Source.Path, Source.Origin);

            if (Source.IsSplit && _options.VerifyParts)
                VerifyParts(Source);

            try
            {
                Pak = Load(Source);
            }
            catch (Exception ex) when (ex is not V12PakLoadException)
            {
                Failure = new V12PakDiagnostic(
                    V12DiagnosticSeverity.Error,
                    "V12PAK001",
                    $"Failed to load pak '{Path.GetFileName(Source.Path)}'.",
                    ex.Message,
                    "Check that the archive is complete, that it was built for this engine version, " +
                    "and that its declared dependencies exist.");

                LogDiagnostic(Failure);
                throw new V12PakLoadException(Failure, ex);
            }

            foreach (var diagnostic in Pak.Diagnostics)
                LogDiagnostic(diagnostic);

            RegisterPakShaders(Pak);
            SelectWorld();

            if (_options.StartGamepaks && Root.Gamepaks.Gamepaks.Count > 0)
            {
                Root.Gamepaks.InitializeAll();
                Root.Gamepaks.StartAll();
            }
        }
        else
        {
            LogInfo("No pak found; starting an empty root.");
        }

        if (_options.InitializeRoot)
            Root.Initialize();

        return this;
    }

    private V12PakLoadResult Load(V12PakSource source)
    {
        using var _zone = V12Profiler.BeginZone("Host.LoadPak", V12Profiler.Colors.Pak, text: Path.GetFileName(source.Path));

        if (source.OpenStream is not null)
            return V12PakLoader.LoadFromStream(source.Path, source.OpenStream, _options.PakOptions, Root);

        if (source.IsSplit)
            return V12PakLoader.LoadParts(source.Files, _options.PakOptions, Root);

        return V12PakLoader.Load(source.Path, _options.PakOptions, Root);
    }

    private void ApplyHostHooks()
    {
        if (_options.AssemblyLoader is not null)
            V12PakLoader.AssemblyLoader = _options.AssemblyLoader;

        if (_options.AssemblyFinder is not null)
            V12PakLoader.AssemblyFinder = _options.AssemblyFinder;

        if (!string.IsNullOrWhiteSpace(_options.PakCacheDirectory) &&
            string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable("V12_PAK_CACHE")))
        {
            V12PakCache.RootDirectory = _options.PakCacheDirectory!;
        }
    }

    private void RegisterLooseShaders()
    {
        if (string.IsNullOrWhiteSpace(_options.ShaderDirectory))
            return;

        int loaded = ShaderAssetLoader.LoadDirectory(_options.ShaderDirectory);
        if (loaded > 0)
            LogInfo("Registered {Count} shader(s) from '{Directory}'", loaded, _options.ShaderDirectory);
    }

    /// <summary>
    /// Registers the <c>.v12shader</c> manifests a pak ships. They have to be
    /// known before the first frame so a <c>shader://</c> material resolves
    /// during the first capture.
    /// </summary>
    private void RegisterPakShaders(V12PakLoadResult pak)
    {
        var files = new List<string>();
        foreach (string key in pak.Manifest.Assets.Keys)
        {
            if (!key.EndsWith(ShaderAssetLoader.Extension, StringComparison.OrdinalIgnoreCase))
                continue;

            string resolved = pak.Resolver.Resolve("v12://" + key.TrimStart('/'));
            if (File.Exists(resolved))
                files.Add(resolved);
        }

        if (files.Count == 0)
            return;

        int loaded = ShaderAssetLoader.LoadFiles(files);
        if (loaded > 0)
            LogInfo("Registered {Count} shader(s) from pak '{Pak}'", loaded, Path.GetFileName(pak.PakPath));
    }

    private static void LogDiagnostic(V12PakDiagnostic diagnostic)
    {
        if (!GameRoot.LoggingConfigured) return;

        switch (diagnostic.Severity)
        {
            case V12DiagnosticSeverity.Error:
                GameRoot.Log.Error("{Diagnostic}", diagnostic.Format());
                break;
            case V12DiagnosticSeverity.Warning:
                GameRoot.Log.Warning("{Diagnostic}", diagnostic.Format());
                break;
            default:
                GameRoot.Log.Information("{Diagnostic}", diagnostic.Format());
                break;
        }
    }

    private static void VerifyParts(V12PakSource source)
    {
        if (source.Descriptor?.PartInfo is not { Count: > 0 } partInfo)
        {
            LogWarning(
                "VerifyParts is enabled, but '{Pak}' has no recorded part hashes; skipping verification.",
                Path.GetFileName(source.Path));
            return;
        }

        V12PakParts.Verify(source.Files, partInfo);
    }

    private void SelectWorld()
    {
        if (Pak is null || Pak.LoadedWorlds.Count == 0)
            return;

        // The game descriptor wins, then the pak's own declared entry world.
        // Without either, the first packed world stays the default.
        string? requested = Descriptor?.World;
        if (string.IsNullOrWhiteSpace(requested))
            requested = Pak.Manifest.EntryWorld;

        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (Pak.LoadedWorlds.FirstOrDefault(w =>
                    string.Equals(w.WorldName, requested, StringComparison.OrdinalIgnoreCase)) is { } named)
            {
                Root.SelectWorld(named);
                LogInfo("Selected entry world '{World}'", named.WorldName);
                return;
            }

            LogWarning(
                "Entry world '{World}' is not in the pak; falling back to '{Fallback}'.",
                requested,
                Pak.LoadedWorlds[0].WorldName);
        }

        var fallbackWorld = Pak.LoadedWorlds[0];
        Root.SelectWorld(fallbackWorld);
    }

    /// <summary>
    /// Unload the pak and stop the root. Called by <see cref="Dispose"/>; a shell
    /// restarting the game calls it first.
    /// </summary>
    public void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;

        try { Pak?.Unload(); }
        catch (Exception ex) { LogWarning("Pak unload failed: {Message}", ex.Message); }

        Pak = null;

        try { Root.Shutdown(); }
        catch (Exception ex) { LogWarning("Root shutdown failed: {Message}", ex.Message); }
    }

    public void Dispose() => Shutdown();

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(V12Host));
    }

    private static void LogInfo(string message, params object?[] args)
    {
        if (GameRoot.LoggingConfigured) GameRoot.Log.Information(message, args);
    }

    private static void LogWarning(string message, params object?[] args)
    {
        if (GameRoot.LoggingConfigured) GameRoot.Log.Warning(message, args);
    }
}

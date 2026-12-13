using V12.Core;
using V12.Headless;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The headless shell is the renderer-free half of the host: it must parse its
/// own options, forward gameplay flags untouched, load a pak and tick with no
/// render pipeline.
/// </summary>
public sealed class HeadlessHostTests : IDisposable
{
    private readonly string _root;

    public HeadlessHostTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "v12headless-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    private string NewDirectory(string name)
    {
        string directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string BuildPak(string directory, string pakName, string worldName)
    {
        string worlds = Path.Combine(directory, "worlds", worldName);
        Directory.CreateDirectory(worlds);
        File.WriteAllText(
            Path.Combine(worlds, "world.xml"),
            $"""
             <?xml version="1.0" encoding="utf-8"?>
             <World name="{worldName}">
               <Element name="Marker" />
             </World>
             """);

        string pak = Path.Combine(directory, pakName);
        V12.Pak.V12PakBuilder.Build(directory, pak);
        return pak;
    }

    [Fact]
    public void GameplayFlagsAreForwardedAndHostOptionsAreConsumed()
    {
        var options = HeadlessOptions.Parse(new[]
        {
            "--host", "--port", "7777",
            "--fps", "30", "--ticks", "5",
            "--pak", Path.Combine("games", "My Game.v12pak"),
        });

        Assert.Equal(Path.Combine("games", "My Game.v12pak"), options.PakPath);
        Assert.Equal(30, options.TickRate);
        Assert.Equal(5, options.Ticks);
        Assert.Equal(1f / 30f, options.FixedDelta, 5);

        Assert.True(options.LaunchArguments.GetBool("host"));
        Assert.Equal(7777, options.LaunchArguments.GetInt("port"));
        Assert.False(options.LaunchArguments.Has("fps"));
        Assert.False(options.LaunchArguments.Has("pak"));
    }

    [Fact]
    public void InlineAndBarePakFormsBothWork()
    {
        var inline = HeadlessOptions.Parse(new[] { "--pak=MyGame.v12pak", "--fps=24" });
        Assert.Equal("MyGame.v12pak", inline.PakPath);
        Assert.Equal(24, inline.TickRate);

        var bare = HeadlessOptions.Parse(new[] { "MyGame.v12pak", "--join", "127.0.0.1" });
        Assert.Equal("MyGame.v12pak", bare.PakPath);
        Assert.Equal("127.0.0.1", bare.LaunchArguments.Get("join"));
    }

    [Fact]
    public void XrOnIsRejectedWithAnActionableMessage()
    {
        var ex = Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--xr", "on" }));
        Assert.Contains("XR", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NovaV2", ex.Message, StringComparison.OrdinalIgnoreCase);

        // `--xr off` is accepted so a shared launcher can pass it everywhere.
        var options = HeadlessOptions.Parse(new[] { "--xr", "off" });
        Assert.False(options.LaunchArguments.Has("xr"));
    }

    [Fact]
    public void HelpAndBadValuesAreHandled()
    {
        Assert.True(HeadlessOptions.Parse(new[] { "--help" }).HelpRequested);
        Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--fps", "0" }));
        Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--fps", "fast" }));
        Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--ticks", "-1" }));
        Assert.Throws<ArgumentException>(() => HeadlessOptions.Parse(new[] { "--pak" }));
    }

    [Fact]
    public void PakStartsWithoutARenderPipeline()
    {
        string content = NewDirectory("content");
        string pak = BuildPak(content, "Headless.v12pak", "HeadlessWorld");

        var options = HeadlessOptions.Parse(new[] { "--pak", pak, "--ticks", "5", "--silent" });
        using var game = new HeadlessGame(options).Start();

        Assert.NotNull(game.Host);
        Assert.NotNull(game.Host!.Source);
        Assert.True(game.Host.IsHeadless);
        Assert.Null(game.Root.RenderPipeline);
        Assert.Equal("HeadlessWorld", game.Root.SelectedWorld?.WorldName);

        long before = game.Root.SimulationTick;
        Assert.Equal(0, game.Run());
        Assert.True(
            game.Root.SimulationTick >= before + 4,
            $"expected five fixed steps, got {game.Root.SimulationTick - before}");
    }

    [Fact]
    public void UnknownWorldFailsWithTheLoadedNames()
    {
        string content = NewDirectory("content");
        string pak = BuildPak(content, "Headless.v12pak", "HeadlessWorld");

        var options = HeadlessOptions.Parse(new[]
        {
            "--pak", pak, "--world", "Nope", "--ticks", "1", "--silent",
        });

        using var game = new HeadlessGame(options);
        var ex = Assert.Throws<InvalidOperationException>(() => game.Start());
        Assert.Contains("Nope", ex.Message);
        Assert.Contains("HeadlessWorld", ex.Message);
    }

    [Fact]
    public void TicksLimitRunsUnpaced()
    {
        string content = NewDirectory("content");
        string pak = BuildPak(content, "Headless.v12pak", "HeadlessWorld");

        // 120 ticks at 30 Hz would take four seconds if it were paced. The
        // tick limit must run immediately, which is what CI depends on.
        var options = HeadlessOptions.Parse(new[]
        {
            "--pak", pak, "--fps", "30", "--ticks", "120", "--silent",
        });

        using var game = new HeadlessGame(options).Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(0, game.Run());
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3),
            $"a tick-limited run took {clock.Elapsed.TotalSeconds:F1}s; it should not pace");
    }

    public void Dispose()
    {
        V12.Pak.V12PakCache.Purge();

        try { Directory.Delete(_root, true); }
        catch
        {
            // Best effort; the OS temp directory is disposable.
        }
    }
}

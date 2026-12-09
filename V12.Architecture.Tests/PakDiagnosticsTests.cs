using System;
using System.IO;
using V12.Core;
using V12.Hosting;
using V12.Pak;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// A failed DLL or dependency should say what failed and what to check, not just
/// write a Serilog line. These cover the non-fatal diagnostics and the wrapped
/// fatal load.
/// </summary>
public sealed class PakDiagnosticsTests : IDisposable
{
    private readonly string _root;

    public PakDiagnosticsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "v12pak-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    private string NewDirectory(string name)
    {
        string directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string WriteWorld(string input, string worldName = "DiagWorld")
    {
        string worlds = Path.Combine(input, "worlds", worldName);
        Directory.CreateDirectory(worlds);
        string entry = Path.Combine(worlds, "world.xml");
        File.WriteAllText(
            entry,
            $"""
             <?xml version="1.0" encoding="utf-8"?>
             <World name="{worldName}">
               <Element name="Marker" />
             </World>
             """);
        return $"worlds/{worldName}/world.xml";
    }

    private static V12PakOptions ContentOnly => new()
    {
        LoadDlls = false,
        LoadContractScripts = false,
        LoadCSharpScripts = false,
    };

    [Fact]
    public void MissingDependencyIsReported()
    {
        string input = NewDirectory("input");
        string entry = WriteWorld(input);

        var manifest = new V12PakManifest();
        manifest.Worlds.Add(new V12PakWorldEntry { Name = "DiagWorld", Entry = entry });
        manifest.Dependencies.Add("missing.v12pak");

        string pak = Path.Combine(NewDirectory("out"), "Diag.v12pak");
        V12PakBuilder.Build(input, pak, manifest);

        var root = new GameRoot();
        var result = V12PakLoader.Load(pak, ContentOnly, root);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "V12PAK105");
        Assert.Contains("missing.v12pak", diagnostic.Message);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Suggestion));
        Assert.Contains("dependencies/", diagnostic.Suggestion);

        result.Unload();
    }

    [Fact]
    public void BrokenPakDllIsReported()
    {
        string input = NewDirectory("input-dll");
        string entry = WriteWorld(input, "DllWorld");

        Directory.CreateDirectory(Path.Combine(input, "paks"));
        File.WriteAllText(Path.Combine(input, "paks", "broken.dll"), "not a managed assembly");

        var manifest = new V12PakManifest();
        manifest.Worlds.Add(new V12PakWorldEntry { Name = "DllWorld", Entry = entry });
        manifest.Paks.Add("paks/broken.dll");

        string pak = Path.Combine(NewDirectory("out-dll"), "DiagDll.v12pak");
        V12PakBuilder.Build(input, pak, manifest);

        var root = new GameRoot();
        var result = V12PakLoader.Load(pak, new V12PakOptions
        {
            LoadDlls = true,
            LoadContractScripts = false,
            LoadCSharpScripts = false,
        }, root);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "V12PAK102");
        Assert.Equal(V12DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("broken.dll", diagnostic.Message);
        Assert.Contains("paks/", diagnostic.Suggestion);

        result.Unload();
    }

    [Fact]
    public void HostExposesNonFatalDiagnostics()
    {
        string input = NewDirectory("input-host");
        string entry = WriteWorld(input, "HostDiagWorld");

        var manifest = new V12PakManifest();
        manifest.Worlds.Add(new V12PakWorldEntry { Name = "HostDiagWorld", Entry = entry });
        manifest.Dependencies.Add("missing.v12pak");

        string pak = Path.Combine(NewDirectory("out-host"), "HostDiag.v12pak");
        V12PakBuilder.Build(input, pak, manifest);

        var options = new V12HostOptions
        {
            ContentDirectory = Path.GetDirectoryName(pak)!,
            UserDirectory = NewDirectory("user"),
            PakPath = pak,
            InitializeRoot = false,
            UseExecutableNameFallback = false,
            PakOptions = ContentOnly,
        };

        using var host = new V12Host(options).Start();

        Assert.NotNull(host.Pak);
        Assert.Contains(host.Diagnostics, d => d.Code == "V12PAK105");
    }

    [Fact]
    public void FatalLoadIsWrappedWithAFix()
    {
        string directory = NewDirectory("bad");
        string pak = Path.Combine(directory, "Broken.v12pak");
        File.WriteAllText(pak, "this is not a pak");

        var options = new V12HostOptions
        {
            ContentDirectory = directory,
            UserDirectory = NewDirectory("user-bad"),
            PakPath = pak,
            InitializeRoot = false,
            UseExecutableNameFallback = false,
        };

        using var host = new V12Host(options);

        var exception = Assert.Throws<V12PakLoadException>(() => host.Start());

        Assert.Equal("V12PAK001", exception.Diagnostic.Code);
        Assert.False(string.IsNullOrWhiteSpace(exception.Diagnostic.Suggestion));
        Assert.Contains("V12PAK001", exception.Message);
        Assert.Contains("Fix:", exception.Message);
    }

    public void Dispose()
    {
        V12PakCache.Purge();

        try { Directory.Delete(_root, true); }
        catch
        {
            // Best effort; the OS temp directory is disposable.
        }
    }
}

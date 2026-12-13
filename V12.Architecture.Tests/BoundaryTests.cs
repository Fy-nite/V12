using System.Reflection;
using NetArchTest.Rules;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Boundary guardrails for the V12 split.
///
/// These tests are intentionally written against the assemblies and project files,
/// not against namespaces. A project/package reference is the thing that actually
/// breaks the boundary and ships in the build, so that is what we assert.
///
/// Rules that are temporarily skipped describe the target state and are enabled as
/// each extraction phase lands (see Docs/BOUNDARY_REFACTOR_PLAN.md).
/// </summary>
public sealed class BoundaryTests
{
    private static readonly Assembly Engine = typeof(V12.Core.GameRoot).Assembly;
    private static readonly Assembly Basic = typeof(V12.Basic.BasicRegistry).Assembly;
    private static readonly Assembly Physics = typeof(V12.Physics.PhysicsService).Assembly;
    private static readonly Assembly Gravity = typeof(V12.Gravity.GravityField).Assembly;
    private static readonly Assembly Voxel = typeof(V12.Voxel.VoxelTerrain).Assembly;
    private static readonly Assembly VoxelPhysics = typeof(V12.Voxel.Physics.VoxelColliderComponent).Assembly;
    private static readonly Assembly Vehicle = typeof(V12.Vehicle.VehicleComponent).Assembly;
    private static readonly Assembly Pak = typeof(V12.Pak.V12PakLoader).Assembly;
    private static readonly Assembly Editor = typeof(V12.Editor.IViewportInteraction).Assembly;
    private static readonly Assembly Bindings = typeof(V12.Bindings.V12LinkedAssemblies).Assembly;

    private static readonly string[] RendererAndToolDependencies =
    {
        "Godot",
        "GodotSharp",
        "MonoGame.Framework",
        "Nova",
        "V12TwoDog",
        "V12Studio",
        "V12StudioPak",
    };

    [Fact]
    public void Engine_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Engine, RendererAndToolDependencies);

    [Fact]
    public void Basic_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Basic, RendererAndToolDependencies);

    [Fact]
    public void Physics_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Physics, RendererAndToolDependencies);

    [Fact]
    public void Gravity_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Gravity, RendererAndToolDependencies);

    [Fact]
    public void Voxel_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Voxel, RendererAndToolDependencies);

    [Fact]
    public void Vehicle_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Vehicle, RendererAndToolDependencies);

    [Fact]
    public void Vehicle_ProjectFile_ShouldReference_EnginePhysicsAndBasicOnly()
    {
        var csproj = ReadRepoFile("V12.Vehicle", "V12.Vehicle.csproj");

        Assert.Contains("V12EngineProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("V12PhysicsProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("V12BasicProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12GravityProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Godot", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MonoGame", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Voxel_ShouldNotDependOn_PhysicsOrGameplayLayer()
        => AssertNoDependency(Voxel, "V12.Physics", "V12.Gravity", "V12.Basic",
            "BepuPhysics", "BepuUtilities");

    [Fact]
    public void VoxelPhysics_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(VoxelPhysics, RendererAndToolDependencies);

    /// <summary>
    /// The collision bridge talks to the backend through the engine contract.
    /// Referencing Bepu, the physics package or the gameplay layer would make the
    /// optional adapter mandatory and drag Bepu into every voxel client.
    /// </summary>
    [Fact]
    public void VoxelPhysics_ShouldNotDependOn_BackendOrGameplayLayer()
        => AssertNoDependency(VoxelPhysics, "V12.Physics", "V12.Gravity", "V12.Basic",
            "BepuPhysics", "BepuUtilities");

    [Fact]
    public void Physics_ShouldNotDependOn_GameplayLayer()
        => AssertNoDependency(Physics, "V12.Basic");

    [Fact]
    public void Gravity_ShouldNotDependOn_PhysicsOrGameplayLayer()
        => AssertNoDependency(Gravity, "V12.Physics", "V12.Basic");

    [Fact]
    public void Engine_ShouldNotDependOn_BepuOrPhysicsPackages()
        => AssertNoDependency(Engine, "BepuPhysics", "BepuUtilities", "V12.Physics", "V12.Gravity");

    [Fact]
    public void Pak_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Pak, RendererAndToolDependencies);

    [Fact]
    public void Editor_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(Editor, RendererAndToolDependencies);

    [Fact]
    public void Bindings_ShouldNotDependOn_AuthoringTools()
        => AssertNoDependency(Bindings, "V12Studio", "V12StudioPak", "Nova", "V12TwoDog", "Godot", "GodotSharp", "MonoGame.Framework");

    [Fact]
    public void Engine_ProjectFile_ShouldNotReference_RenderersOrTools()
    {
        var csproj = ReadRepoFile("V12-Engine", "V12.csproj");

        foreach (var forbidden in RendererAndToolDependencies)
        {
            Assert.DoesNotContain(forbidden, csproj, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Engine_ProjectFile_ShouldNotReference_BepuOrPhysicsPackages()
    {
        var csproj = ReadRepoFile("V12-Engine", "V12.csproj");

        Assert.DoesNotContain("BepuPhysics", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BepuUtilities", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Physics", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Gravity", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Physics_ProjectFile_ShouldReference_Bepu()
    {
        var csproj = ReadRepoFile("V12.Physics", "V12.Physics.csproj");

        Assert.Contains("BepuPhysics", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Gravity_ProjectFile_ShouldNotReference_BepuOrPhysics()
    {
        var csproj = ReadRepoFile("V12.Gravity", "V12.Gravity.csproj");

        Assert.DoesNotContain("BepuPhysics", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Physics", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Voxel_ProjectFile_ShouldReference_EngineOnly()
    {
        var csproj = ReadRepoFile("V12.Voxel", "V12.Voxel.csproj");

        Assert.Contains("V12EngineProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Physics", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Gravity", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Godot", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MonoGame", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Bindings_Source_ShouldNotHardcode_AuthoringToolNames()
    {
        var source = ReadRepoFile("V12.Basic", "libs", "V12.Bindings", "CSharpScriptCompiler.cs");

        Assert.DoesNotContain("V12Studio", source, StringComparison.Ordinal);
        Assert.DoesNotContain("V12StudioPak", source, StringComparison.Ordinal);
    }

    [Fact(Skip = "Engine still references Prowl until the V12.Paper extraction (Phase 3).")]
    public void Engine_ShouldNotDependOn_Prowl()
        => AssertNoDependency(Engine, "Prowl", "Prowl.Paper", "Prowl.Origami", "Prowl.Quill", "Prowl.Vector");

    [Fact]
    public void Engine_ShouldNotDependOn_EditorAssembly()
        => AssertNoDependency(Engine, "V12.Editor");

    [Fact]
    public void NovaV2_ShouldNotReference_EditorAssembly()
    {
        var csproj = ReadRepoFile("NovaV2", "NovaV2.Shared", "NovaV2.Shared.csproj");

        Assert.DoesNotContain("V12EditorProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("V12.Editor", csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Skeletal_ShouldNotDependOn_RendererOrToolAssemblies()
        => AssertNoDependency(typeof(V12.Skeletal.ISkeletalAnimator).Assembly, RendererAndToolDependencies);

    [Fact]
    public void NovaV2RendererProject_ShouldReference_OnlyEngineAndRendering()
    {
        var csproj = ReadRepoFile("NovaV2", "NovaV2.Shared", "NovaV2.Shared.csproj");

        Assert.Contains("V12EngineProject", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("V12RenderingProject", csproj, StringComparison.OrdinalIgnoreCase);

        // The renderer realizes poses; it does not own animation, IK, gameplay
        // modules, pak loading or UI. A direct reference to any of these is how
        // the boundary regresses.
        string[] forbidden =
        {
            "V12SkeletalProject",
            "V12PaperProject",
            "V12PakProject",
            "V12AudioOwnAudioProject",
            "V12BasicProject",
            "V12BindingsProject",
            "V12VoxelProject",
            "V12HostProject",
        };

        foreach (string reference in forbidden)
            Assert.DoesNotContain(reference, csproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RendererContract_ShouldNotDependOn_EngineGameplayTypes()
        => AssertNoDependency(typeof(V12.Rendering.IRenderer).Assembly, "V12.Core", "V12.Components");

    [Fact]
    public void RendererTextureLoaders_ShouldNotReachForGameRoot()
    {
        string[] files =
        {
            Path.Combine("NovaV2", "NovaV2.Shared", "GodotTextureLoader.cs"),
            Path.Combine("Rockstar", "RaylibTextureLoader.cs"),
            Path.Combine("Rockstar", "R3DRenderer.cs"),
        };

        foreach (string relative in files)
        {
            string text = ReadRepoFile(relative);
            Assert.DoesNotContain("GameRoot", text, StringComparison.Ordinal);
            Assert.DoesNotContain("IAssetResolver", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RendererScaffold_ShouldNotTeachGameRootPipelines()
    {
        string text = ReadRepoFile("V12-Sdk", "Commands", "RendererProjectScaffolder.cs");
        Assert.DoesNotContain("Render(GameRoot", text, StringComparison.Ordinal);
        Assert.DoesNotContain("HostPipeline", text, StringComparison.Ordinal);
        Assert.Contains("IRenderAssetSource", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ModuleScaffold_ShouldTeachLiveRootButtonExample()
    {
        string scaffolder = ReadRepoFile("V12-Sdk", "Commands", "ModuleProjectScaffolder.cs");
        Assert.Contains("IV12Module", scaffolder, StringComparison.Ordinal);
        Assert.Contains("Finite.V12", scaffolder, StringComparison.Ordinal);

        string example = ReadRepoFile("V12-Sdk", "templates", "module", "{class-name}.cs");
        Assert.Contains(": IV12Module", example, StringComparison.Ordinal);
        Assert.Contains("ScreenSpace = true", example, StringComparison.Ordinal);
        Assert.Contains("V12.Components.UI", example, StringComparison.Ordinal);
        Assert.Contains("PersistentWorld.AddElement", example, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedWorld.AddElement", example, StringComparison.Ordinal);
    }

    private static void AssertNoDependency(Assembly assembly, params string[] forbidden)
    {
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(result.IsSuccessful, BuildFailureMessage(assembly, result));
    }

    private static string BuildFailureMessage(Assembly assembly, TestResult result)
    {
        var failing = result.FailingTypes is null
            ? "<unknown>"
            : string.Join(Environment.NewLine, result.FailingTypes.Select(t => "  " + t.FullName));

        return $"{assembly.GetName().Name} has forbidden dependencies:{Environment.NewLine}{failing}";
    }

    private static string ReadRepoFile(params string[] relativeParts)
    {
        var root = FindMonorepoRoot();
        var path = Path.Combine(new[] { root }.Concat(relativeParts).ToArray());
        Assert.True(File.Exists(path), $"Expected repository file at '{path}'.");
        return File.ReadAllText(path);
    }

    private static string FindMonorepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "V12-Monorepo.slnx")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find V12-Monorepo.slnx above '{AppContext.BaseDirectory}'.");
    }
}

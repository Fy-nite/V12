using V12.Core.Rendering;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class ShaderAssetRegistryTests
{
    [Fact]
    public void Registry_ParsesManifestReflectionAndSource()
    {
        const string json = """
        {
          "name": "test",
          "version": 3,
          "parameters": [
            { "name": "brushType", "index": 0, "kind": "Int" },
            { "name": "brushColor", "index": 1, "kind": "Vector4" }
          ],
          "textures": [
            { "name": "tex0", "slot": 0 }
          ],
          "backends": {
            "godot_spatial": "shader_type spatial;"
          }
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://test/paper", json);

        Assert.True(registry.TryResolve("shader://test/paper", out var program, out long version));
        Assert.Equal(3, version);
        Assert.Equal(ShaderSourceLanguage.GodotSpatial, program.SourceLanguage);
        Assert.Equal("shader_type spatial;", program.Source);
        Assert.Equal("shader://test/paper", program.AssetUri);
        Assert.NotNull(program.Reflection);
        Assert.Equal(2, program.Reflection!.Parameters.Count);
        Assert.Equal(MaterialValueKind.Int, program.Reflection.Parameters[0].Kind);
        Assert.Single(program.Reflection.Textures);
    }

    [Fact]
    public void Registry_PrefersCanonicalGlslOverLegacyGodot()
    {
        const string json = """
        {
          "name": "both",
          "version": 1,
          "parameters": [],
          "textures": [],
          "backends": {
            "godot_spatial": "shader_type spatial;",
            "glsl": "void fragment() { ALBEDO = vec3(1.0); }"
          }
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://both", json);

        Assert.True(registry.TryResolve("shader://both", out var program, out _));
        Assert.Equal(ShaderSourceLanguage.Glsl, program.SourceLanguage);
        Assert.Contains("void fragment()", program.Source);
    }

    [Fact]
    public void Registry_ResolvesGlslPath_FromSuppliedSource()
    {
        const string json = """
        {
          "name": "path",
          "version": 1,
          "glsl": "path.glsl",
          "parameters": [],
          "textures": []
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://path", json, "void fragment() { ALBEDO = vec3(1.0); }");

        Assert.True(registry.TryResolve("shader://path", out var program, out _));
        Assert.Equal(ShaderSourceLanguage.Glsl, program.SourceLanguage);
        Assert.Contains("ALBEDO", program.Source);
    }

    private const string DerivedSource = """
        uniform vec4 tint = vec4(1.0, 0.0, 0.0, 1.0);
        uniform float gain, bias = 2.0;
        uniform int mode;
        uniform sampler2D albedoTex;
        uniform sampler2D noiseTex;
        // uniform float commentedOut;
        struct Surface { float inner; };
        void fragment() { ALBEDO = tint.rgb * gain + vec3(mode); }
        """;

    [Fact]
    public void Registry_DerivesReflectionFromGlslUniforms()
    {
        const string json = """
        {
          "name": "derived",
          "glsl": "derived.glsl"
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://derived", json, DerivedSource);

        Assert.True(registry.TryResolve("shader://derived", out var program, out long version));
        Assert.NotNull(program.Reflection);
        var parameters = program.Reflection!.Parameters;
        Assert.Equal(4, parameters.Count);
        Assert.Equal(new ShaderParameter("tint", 0, MaterialValueKind.Vector4), parameters[0]);
        Assert.Equal(new ShaderParameter("gain", 1, MaterialValueKind.Float), parameters[1]);
        Assert.Equal(new ShaderParameter("bias", 2, MaterialValueKind.Float), parameters[2]);
        Assert.Equal(new ShaderParameter("mode", 3, MaterialValueKind.Int), parameters[3]);

        var textures = program.Reflection.Textures;
        Assert.Equal(2, textures.Count);
        Assert.Equal(new ShaderTextureSlot("albedoTex", 0), textures[0]);
        Assert.Equal(new ShaderTextureSlot("noiseTex", 1), textures[1]);

        // Version is content-derived: same source hashes equally, edited source does not.
        var same = new ShaderAssetRegistry();
        same.RegisterJson("shader://derived2", json, DerivedSource);
        Assert.True(same.TryResolve("shader://derived2", out _, out long sameVersion));
        Assert.Equal(version, sameVersion);

        var edited = new ShaderAssetRegistry();
        edited.RegisterJson("shader://derived3", json, DerivedSource + "\n// tweak\n");
        Assert.True(edited.TryResolve("shader://derived3", out _, out long editedVersion));
        Assert.NotEqual(version, editedVersion);
    }

    [Fact]
    public void Registry_ManifestReflection_MatchingDerivation_IsAccepted()
    {
        const string json = """
        {
          "name": "matching",
          "glsl": "matching.glsl",
          "parameters": [
            { "name": "tint", "index": 0, "kind": "Vector4" },
            { "name": "gain", "index": 1, "kind": "Float" },
            { "name": "bias", "index": 2, "kind": "Float" },
            { "name": "mode", "index": 3, "kind": "Int" }
          ],
          "textures": [
            { "name": "albedoTex", "slot": 0 },
            { "name": "noiseTex", "slot": 1 }
          ]
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://matching", json, DerivedSource);

        Assert.True(registry.TryResolve("shader://matching", out var program, out _));
        Assert.Equal(4, program.Reflection!.Parameters.Count);
    }

    [Fact]
    public void Registry_ManifestReflection_MismatchingDerivation_Throws()
    {
        const string json = """
        {
          "name": "stale",
          "glsl": "stale.glsl",
          "parameters": [
            { "name": "tint", "index": 0, "kind": "Vector4" },
            { "name": "renamedGain", "index": 1, "kind": "Float" },
            { "name": "bias", "index": 2, "kind": "Float" },
            { "name": "mode", "index": 3, "kind": "Int" }
          ]
        }
        """;

        var registry = new ShaderAssetRegistry();
        var ex = Assert.Throws<InvalidDataException>(
            () => registry.RegisterJson("shader://stale", json, DerivedSource));
        Assert.Contains("parameter 1 is 'renamedGain'", ex.Message);
        Assert.Contains("GLSL declares 'gain'", ex.Message);
    }

    [Theory]
    [InlineData("uniform float values[4];\nvoid fragment() { }", "array")]
    [InlineData("uniform Params { float a; } params;\nvoid fragment() { }", "uniform blocks")]
    [InlineData("layout(location = 0) uniform float x;\nvoid fragment() { }", "layout")]
    [InlineData("uniform samplerCube sky;\nvoid fragment() { }", "samplerCube")]
    public void Registry_UnsupportedUniformForms_Throw(string source, string messagePart)
    {
        const string json = """
        {
          "name": "bad",
          "glsl": "bad.glsl"
        }
        """;

        var registry = new ShaderAssetRegistry();
        var ex = Assert.Throws<InvalidDataException>(
            () => registry.RegisterJson("shader://bad", json, source));
        Assert.Contains(messagePart, ex.Message);
    }

    [Fact]
    public void Registry_ParsesStructuredFraming()
    {
        const string json = """
        {
          "name": "framed",
          "glsl": "framed.glsl",
          "framing": {
            "blend": "PremultipliedAlpha",
            "cull": "None",
            "depthTest": false,
            "depthWrite": false,
            "lit": false
          }
        }
        """;

        var registry = new ShaderAssetRegistry();
        registry.RegisterJson("shader://framed", json, "void fragment() { ALBEDO = vec3(1.0); }");

        Assert.True(registry.TryResolve("shader://framed", out var program, out _));
        Assert.Equal(
            new ShaderFraming(
                Blend: BlendMode.PremultipliedAlpha,
                Cull: CullMode.None,
                DepthTest: false,
                DepthWrite: false,
                Lit: false),
            program.Framing);
    }

    [Fact]
    public void Registry_UnknownFramingValue_Throws()
    {
        const string json = """
        {
          "name": "badframing",
          "glsl": "badframing.glsl",
          "framing": { "blend": "sparkly" }
        }
        """;

        var registry = new ShaderAssetRegistry();
        var ex = Assert.Throws<InvalidDataException>(
            () => registry.RegisterJson("shader://badframing", json, "void fragment() { }"));
        Assert.Contains("framing", ex.Message);
    }

    [Fact]
    public void Registry_GlslPath_WithoutSuppliedSource_Throws()
    {
        const string json = """
        {
          "name": "path",
          "version": 1,
          "glsl": "path.glsl",
          "parameters": [],
          "textures": []
        }
        """;

        var registry = new ShaderAssetRegistry();
        var ex = Assert.Throws<InvalidDataException>(
            () => registry.RegisterJson("shader://path", json));
        Assert.Contains("path.glsl", ex.Message);
    }
}

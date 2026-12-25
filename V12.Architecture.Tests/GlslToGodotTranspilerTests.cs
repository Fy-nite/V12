using System.Text.Json;
using NovaV2.Rendering.Shaders;
using V12.Core.Rendering;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class GlslToGodotTranspilerTests
{
    private static string Translate(string source) => GlslToGodotTranspiler.Translate(source);

    [Fact]
    public void SpatialBuiltIns_AreRenamedToGodotNames()
    {
        string output = Translate("""
            // v12-render-mode: unshaded, cull_disabled
            uniform sampler2D albedoTex;
            uniform float u_level;
            varying vec3 vWorldNormal;

            void vertex() {
                POSITION.y += sin(TIME) * 0.1;
                NORMAL = normalize(MATRIX_NORMAL * NORMAL);
                vWorldNormal = MATRIX_MODEL * POSITION;
            }

            void fragment() {
                vec3 n = NORMAL;
                vec3 t = TANGENT;
                ALBEDO = texture(albedoTex, TEXCOORD).rgb * u_level;
                METALNESS = 0.25;
                OCCLUSION = 0.5;
                EMISSION = vec3(BITANGENT.x) + POSITION;
            }
            """);

        Assert.StartsWith("shader_type spatial;\nrender_mode unshaded, cull_disabled;\n", output);
        Assert.Contains("VERTEX.y += sin(TIME) * 0.1;", output);
        Assert.Contains("MODEL_NORMAL_MATRIX", output);
        Assert.Contains("vWorldNormal = MODEL_MATRIX * VERTEX;", output);
        Assert.Contains("METALLIC = 0.25;", output);
        Assert.Contains("AO = 0.5;", output);
        Assert.Contains("BINORMAL.x", output);
        Assert.Contains("(INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz", output);
        Assert.Contains("uniform sampler2D albedoTex : filter_linear, repeat_disable;", output);
        Assert.DoesNotContain("METALNESS", output);
        Assert.DoesNotContain("OCCLUSION", output);
        Assert.DoesNotContain("BITANGENT", output);
        Assert.DoesNotContain("TEXCOORD", output);
        Assert.DoesNotContain("v12-render-mode", output);
    }

    [Fact]
    public void CommentsMembersAndLongerIdentifiers_AreNotRenamed()
    {
        string output = Translate("""
            // POSITION and TEXCOORD in a comment stay put
            struct Surface { vec3 POSITION; };
            uniform float POSITIONBoost;

            void vertex() {
                Surface s;
                s.POSITION = POSITION;
            }

            void fragment() {
                ALBEDO = vec3(POSITIONBoost);
            }
            """);

        Assert.Contains("// POSITION and TEXCOORD in a comment stay put", output);
        Assert.Contains("s.POSITION = VERTEX;", output);
        Assert.Contains("POSITIONBoost", output);
    }

    [Fact]
    public void StructuredFraming_BecomesRenderModeLine()
    {
        string output = GlslToGodotTranspiler.Translate(
            "void fragment() { ALBEDO = vec3(1.0); }",
            new ShaderFraming(
                Blend: BlendMode.Additive,
                Cull: CullMode.Front,
                DepthTest: false,
                DepthWrite: true,
                Lit: true));

        Assert.StartsWith(
            "shader_type spatial;\nrender_mode blend_add, depth_test_disabled, cull_front;\n",
            output);
    }

    [Fact]
    public void StructuredFraming_AndLegacyComment_Conflict()
    {
        var ex = Assert.Throws<GlslToGodotTranspiler.TranspileException>(() => GlslToGodotTranspiler.Translate(
            "// v12-render-mode: unshaded\nvoid fragment() { ALBEDO = vec3(1.0); }",
            new ShaderFraming(Lit: false)));

        Assert.Contains("structured framing", ex.Message);
    }

    [Fact]
    public void R3dPragmas_AreDropped()
    {
        string output = Translate("""
            #pragma usage blend shadow
            #define R3D_SOMETHING 1

            void fragment() {
                ALBEDO = vec3(1.0);
            }
            """);

        Assert.DoesNotContain("#pragma", output);
        Assert.DoesNotContain("R3D_SOMETHING", output);
        Assert.Contains("void fragment()", output);
    }

    [Theory]
    [InlineData("void vertex() { gl_Position = vec4(POSITION, 1.0); }", "gl_Position")]
    [InlineData("void main() { }", "main()")]
    [InlineData("#version 330\nvoid fragment() { ALBEDO = vec3(1.0); }", "#version")]
    [InlineData("layout(location = 0) in vec3 p;\nvoid vertex() { POSITION = p; }", "layout")]
    [InlineData("in vec3 p;\nvoid vertex() { POSITION = p; }", "'in'")]
    [InlineData("void light() { }", "light()")]
    [InlineData("void vertex() { POSITION.x = TANGENT.w; }", "TANGENT.w")]
    [InlineData("void vertex() { POSITION = INSTANCE_POSITION; }", "INSTANCE_POSITION")]
    [InlineData("void fragment() { ALBEDO = COLOR.rgb; }", "fragment COLOR")]
    [InlineData("float f() { return POSITION.x; }\nvoid fragment() { ALBEDO = vec3(f()); }", "helper")]
    [InlineData("// v12-render-mode: sparkly\nvoid fragment() { ALBEDO = vec3(1.0); }", "sparkly")]
    [InlineData("vec3 tint() { return vec3(1.0); }", "neither")]
    public void UnsupportedConstructs_FailWithLine(string source, string messagePart)
    {
        var ex = Assert.Throws<GlslToGodotTranspiler.TranspileException>(() => Translate(source));
        Assert.Contains(messagePart, ex.Message);
        Assert.True(ex.Line >= 1);
    }

    [Fact]
    public void PaperShaders_AllMigrateAndTranspileToPreviousGodot()
    {
        string shaderDir = FindPaperShaderDir();

        foreach (string name in new[] { "paper", "text", "paper_world", "text_world", "world_flat" })
        {
            string json = File.ReadAllText(Path.Combine(shaderDir, name + ".v12shader"));
            using var manifest = JsonDocument.Parse(json);
            Assert.False(manifest.RootElement.TryGetProperty("backends", out _));
            string glslPath = manifest.RootElement.GetProperty("glsl").GetString()!;
            string glslText = File.ReadAllText(Path.Combine(shaderDir, glslPath));

            var registry = new ShaderAssetRegistry();
            registry.RegisterJson("shader://" + name, json, glslText);

            Assert.True(registry.TryResolve("shader://" + name, out var program, out _));
            Assert.Equal(ShaderSourceLanguage.Glsl, program.SourceLanguage);
            Assert.NotNull(program.Source);
            Assert.DoesNotContain("v12-render-mode", program.Source);
            Assert.NotNull(program.Framing);
            Assert.Equal(BlendMode.PremultipliedAlpha, program.Framing!.Value.Blend);
            Assert.Equal(CullMode.None, program.Framing.Value.Cull);
            Assert.False(program.Framing.Value.DepthTest);
            Assert.False(program.Framing.Value.DepthWrite);
            Assert.False(program.Framing.Value.Lit);

            string output = GlslToGodotTranspiler.Translate(program.Source!, program.Framing);

            Assert.StartsWith(
                "shader_type spatial;\nrender_mode blend_premul_alpha, depth_draw_never, depth_test_disabled, cull_disabled, unshaded;\n",
                output);
            Assert.Contains("uniform sampler2D tex0 : filter_linear, repeat_disable;", output);
            Assert.Contains("uniform sampler2D fontTex : filter_linear, repeat_disable;", output);
            Assert.Contains("vFragUV = UV;", output);
            Assert.Contains("vFragColor = COLOR;", output);
            Assert.DoesNotContain("POSITION", output);
            Assert.DoesNotContain("TEXCOORD", output);
            Assert.DoesNotContain("world_vertex_coords", output);
            Assert.DoesNotContain("inverse(MODEL_MATRIX)", output);
            Assert.DoesNotContain("shader_type spatial;\nshader_type", output);

            if (name is "paper" or "text" or "paper_world" or "text_world")
            {
                // The world variants used inverse(MODEL_MATRIX) * VERTEX under
                // world_vertex_coords; the canonical local-space form
                // transpiles to the same vertex math on NovaV2.
                Assert.Contains(
                    "vFragPos = vec2(VERTEX.x + canvasSize.x * 0.5, canvasSize.y * 0.5 - VERTEX.y);",
                    output);
            }
        }
    }

    private static string FindPaperShaderDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "V12.Paper", "Shaders");
            if (File.Exists(Path.Combine(candidate, "paper.v12shader")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("V12.Paper/Shaders not found above " + AppContext.BaseDirectory);
    }
}

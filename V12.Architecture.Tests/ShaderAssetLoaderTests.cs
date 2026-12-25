using V12.Core.Rendering;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class ShaderAssetLoaderTests
{
    [Fact]
    public void LoadFile_ResolvesSiblingGlslFile()
    {
        string name = "loader-test-" + Guid.NewGuid().ToString("N")[..8];
        string dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "toon.glsl"),
                "void fragment() { ALBEDO = vec3(1.0); }\n");
            string manifestPath = Path.Combine(dir, "toon.v12shader");
            File.WriteAllText(manifestPath, $$"""
                {
                  "name": "{{name}}",
                  "version": 1,
                  "glsl": "toon.glsl",
                  "parameters": [],
                  "textures": []
                }
                """);

            Assert.True(ShaderAssetLoader.LoadFile(manifestPath));
            Assert.True(ShaderAssetRegistry.Instance.TryResolve("shader://" + name, out var program, out _));
            Assert.Equal(ShaderSourceLanguage.Glsl, program.SourceLanguage);
            Assert.Contains("ALBEDO", program.Source);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LoadFile_MissingGlslFile_ReturnsFalse()
    {
        string name = "loader-test-missing-" + Guid.NewGuid().ToString("N")[..8];
        string dir = NewTempDir();
        try
        {
            string manifestPath = Path.Combine(dir, "gone.v12shader");
            File.WriteAllText(manifestPath, $$"""
                {
                  "name": "{{name}}",
                  "version": 1,
                  "glsl": "missing.glsl",
                  "parameters": [],
                  "textures": []
                }
                """);

            Assert.False(ShaderAssetLoader.LoadFile(manifestPath));
            Assert.False(ShaderAssetRegistry.Instance.TryResolve("shader://" + name, out _, out _));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "v12-shader-loader-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}

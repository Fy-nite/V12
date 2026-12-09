using V12.Rendering;
using V12.Runtime;

namespace NovaV2.Hosting;

/// <summary>
/// Godot's image decoder exposed to the renderer-agnostic host runtime. Paper
/// owns layout and meshes; this adapter only turns a path into pixels.
/// </summary>
public sealed class GodotUiImageSource : IUiImageSource
{
    private readonly IRenderAssetSource? _assets;

    public GodotUiImageSource(IRenderAssetSource? assets = null)
    {
        _assets = assets;
    }

    public TextureData? Load(string path) => GodotTextureLoader.Load(path, _assets);

    public TextureData? LoadTinted(string path, string? tint)
        => GodotTextureLoader.LoadTinted(path, tint, _assets);
}

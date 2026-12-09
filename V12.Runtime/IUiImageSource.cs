using V12.Rendering;

namespace V12.Runtime
{
    /// <summary>
    /// Host-supplied image decoder for Paper. The runtime owns UI layout and
    /// text; the platform owns decoding PNG/JPG/SVG from its asset system.
    /// A headless host can return null or use a file decoder.
    /// </summary>
    public interface IUiImageSource
    {
        TextureData? Load(string path);
        TextureData? LoadTinted(string path, string? tint);
    }
}

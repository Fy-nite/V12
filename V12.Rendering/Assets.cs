namespace V12.Rendering;

/// <summary>
/// The only asset access a renderer backend may use. Hosts implement this over
/// their pak/asset resolver and hand it to a backend's texture loader. A
/// renderer never reaches for <c>GameRoot</c>, the service registry or a pak
/// reader directly.
/// </summary>
public interface IRenderAssetSource
{
    /// <summary>
    /// Resolve a virtual path (<c>v12://...</c>, <c>res://...</c> or a relative
    /// path) to something the backend can open. Returns the input unchanged when
    /// it cannot resolve it.
    /// </summary>
    string Resolve(string path);

    /// <summary>
    /// Read an asset into memory. Returns false when the host cannot provide the
    /// bytes; the backend may then try the resolved path itself.
    /// </summary>
    bool TryReadAllBytes(string path, out byte[] bytes);
}

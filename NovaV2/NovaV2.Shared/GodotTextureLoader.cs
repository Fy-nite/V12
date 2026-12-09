using System.Collections.Concurrent;
using System.IO;
using Godot;
using V12.Core.Diagnostics;
using NovaV2.Rendering;
using V12.Rendering;

namespace NovaV2.Hosting;

/// <summary>
/// CPU-side texture loader for the V12 contract. It resolves v12:// and
/// res:// paths, decodes the image with Godot, and returns tightly packed
/// RGBA8 <see cref="TextureData"/>. The renderer owns the GPU texture.
/// </summary>
public static class GodotTextureLoader
{
    private static readonly ConcurrentDictionary<string, TextureData> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> Failed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A monochrome SVG rasterized once at 1x, kept as white RGB + alpha. Tinting
    /// then only costs a pixel pass instead of reading and re-rasterizing the SVG
    /// for every icon/colour pair. The editor's icon set is entirely monochrome,
    /// which is exactly the case this cache is for.
    /// </summary>
    private sealed class SvgMask
    {
        public int Width;
        public int Height;
        public byte[] Pixels = Array.Empty<byte>();
        public bool Valid => Width > 0 && Height > 0 && Pixels.Length >= Width * Height * 4;
    }

    private static readonly SvgMask InvalidSvgMask = new();
    private static readonly ConcurrentDictionary<string, SvgMask> SvgMasks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Vector icons ship a 16px viewBox. Rasterizing them at that size and then
    /// drawing them at 20-100 physical pixels (UI scale x dpi) is what made the
    /// editor icons soft. Supersample small SVGs once into a mask big enough to
    /// downscale cleanly, and keep the tint pass on that mask.
    /// </summary>
    private const int SvgVectorRasterSize = 128;

    private static Image? LoadSvg(byte[] bytes)
    {
        var probe = new Image();
        if (probe.LoadSvgFromBuffer(bytes, 1f) != Error.Ok)
            return null;

        int width = probe.GetWidth();
        if (width <= 0 || width >= SvgVectorRasterSize)
            return probe;

        float scale = MathF.Min(16f, (float)SvgVectorRasterSize / width);
        var hi = new Image();
        if (hi.LoadSvgFromBuffer(bytes, scale) == Error.Ok)
            return hi;
        return probe;
    }

    public static TextureData? Load(string path, IRenderAssetSource? assets = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (Cache.TryGetValue(path, out var cached))
            return cached;
        if (Failed.ContainsKey(path))
            return null;

        using var _zone = V12Profiler.BeginZone("NovaV2.Texture.Load", V12Profiler.Colors.Renderer, text: path);

        var data = LoadCore(path, assets);
        if (data is null)
        {
            Failed[path] = 0;
            GD.PushWarning($"[NovaV2] Could not load texture '{path}'.");
            return null;
        }

        Cache[path] = data;
        return data;
    }

    /// <summary>
    /// Rasterizes inline SVG content for a Sprite/SVG frame item. The producer
    /// supplies the target width; the height follows the element's aspect ratio.
    /// Returns tightly packed RGBA8 data like every other texture the renderer
    /// consumes.
    /// </summary>
    public static TextureData? LoadSvgContent(string content, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(content) || width <= 0 || height <= 0)
            return null;

        try
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
            var probe = new Image();
            if (probe.LoadSvgFromBuffer(bytes, 1f) != Error.Ok)
                return null;

            int sourceWidth = Math.Max(1, probe.GetWidth());
            float scale = Math.Clamp((float)width / sourceWidth, 0.05f, 8f);
            var image = new Image();
            if (image.LoadSvgFromBuffer(bytes, scale) != Error.Ok)
                image = probe;

            return ToTextureData(image);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[NovaV2] Inline SVG rasterization failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Load an image path as a Godot <see cref="Image"/>. Used for host chrome
    /// (window icon) without exposing the contract's TextureData to callers.
    /// </summary>
    public static Image? LoadImage(string path, IRenderAssetSource? assets = null)
    {
        var data = Load(path, assets);
        return data is null ? null : GodotInterop.ToImage(data);
    }

    private static TextureData? LoadCore(string path, IRenderAssetSource? assets)
    {
        string resolved = ResolvePath(path, assets);
        Image? image = null;

        // An exported project ships the imported texture (.ctex), not the
        // source PNG/JPG. Image.Load reads raw files and fails on device with
        // "Loaded resource as image file, this will not work on export", so a
        // res:// path goes through ResourceLoader first.
        if (path.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            image = LoadImported(path);

        if (image is null &&
            !path.StartsWith("res://", StringComparison.OrdinalIgnoreCase) &&
            assets is not null &&
            assets.TryReadAllBytes(path, out byte[] assetBytes) &&
            assetBytes.Length > 0)
        {
            image = Decode(resolved, assetBytes);
        }

        if (image is null && File.Exists(resolved))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(resolved);
                image = Decode(resolved, bytes);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[NovaV2] Texture '{resolved}' read failed: {ex.Message}");
            }
        }

        if (image is null &&
            path.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
        {
            var img = new Image();
            if (img.Load(path) == Error.Ok)
                image = img;
        }

        return ToTextureData(image);
    }

    /// <summary>
    /// Loads an image and recolours it. SVG sources have their fill/stroke
    /// literals rewritten before rasterising (so vector icons stay crisp);
    /// raster sources are multiplied channel-wise. A null/blank tint is a plain
    /// load. Results are cached per (path, tint).
    /// </summary>
    public static TextureData? LoadTinted(string path, string? tint, IRenderAssetSource? assets = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (string.IsNullOrWhiteSpace(tint) || !tint.StartsWith('#'))
            return Load(path, assets);

        string key = path + "|" + tint;
        if (Cache.TryGetValue(key, out var cached))
            return cached;
        if (Failed.ContainsKey(key))
            return null;

        var data = LoadTintedCore(path, tint, assets);
        if (data is null)
        {
            Failed[key] = 0;
            return null;
        }

        Cache[key] = data;
        return data;
    }

    private static TextureData? LoadTintedCore(string path, string tint, IRenderAssetSource? assets)
    {
        string resolved = ResolvePath(path, assets);
        if (!File.Exists(resolved))
            return null;

        if (Path.GetExtension(resolved).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var mask = GetSvgMask(resolved);
            if (!mask.Valid)
                return null;

            Color svgTint = new(tint);
            byte[] svgPixels = new byte[mask.Pixels.Length];
            Array.Copy(mask.Pixels, svgPixels, svgPixels.Length);

            // The cached mask is white RGB with the SVG's alpha. Replace RGB and
            // keep alpha so anti-aliased edges and fill-opacity survive.
            byte r = (byte)Math.Clamp((int)MathF.Round(svgTint.R * 255f), 0, 255);
            byte g = (byte)Math.Clamp((int)MathF.Round(svgTint.G * 255f), 0, 255);
            byte b = (byte)Math.Clamp((int)MathF.Round(svgTint.B * 255f), 0, 255);
            for (int i = 0; i + 3 < svgPixels.Length; i += 4)
            {
                if (svgPixels[i + 3] == 0) continue;
                svgPixels[i] = r;
                svgPixels[i + 1] = g;
                svgPixels[i + 2] = b;
            }

            var tintedSvg = Image.CreateFromData(mask.Width, mask.Height, false, Image.Format.Rgba8, svgPixels);
            return ToTextureData(tintedSvg);
        }

        byte[] bytes;
        if (assets is not null && assets.TryReadAllBytes(path, out byte[] assetBytes) &&
            assetBytes.Length > 0)
        {
            bytes = assetBytes;
        }
        else
        {
            try { bytes = File.ReadAllBytes(resolved); }
            catch (Exception ex)
            {
                GD.PushWarning($"[NovaV2] Tinted texture '{resolved}' read failed: {ex.Message}");
                return null;
            }
        }

        Image? image = Decode(resolved, bytes);
        if (image is null)
            return null;

        image.Convert(Image.Format.Rgba8);
        Color tintColor = new(tint);
        byte[] pixels = image.GetData();
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 0) continue;
            pixels[i] = (byte)(pixels[i] * tintColor.R);
            pixels[i + 1] = (byte)(pixels[i + 1] * tintColor.G);
            pixels[i + 2] = (byte)(pixels[i + 2] * tintColor.B);
        }

        var tinted = Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, pixels);
        return ToTextureData(tinted);
    }

    private static SvgMask GetSvgMask(string resolved)
    {
        if (SvgMasks.TryGetValue(resolved, out var cached))
            return cached;

        SvgMask mask = InvalidSvgMask;
        try
        {
            byte[] bytes = File.ReadAllBytes(resolved);
            string svg = System.Text.Encoding.UTF8.GetString(bytes);
            svg = RecolorSvg(svg, "#FFFFFF");
            bytes = System.Text.Encoding.UTF8.GetBytes(svg);

            var image = LoadSvg(bytes);
            if (image != null)
            {
                if (image.GetFormat() != Image.Format.Rgba8)
                    image.Convert(Image.Format.Rgba8);

                mask = new SvgMask
                {
                    Width = image.GetWidth(),
                    Height = image.GetHeight(),
                    Pixels = image.GetData(),
                };
            }
        }
        catch
        {
            // Cache the failure so a broken icon does not retry every build.
        }

        SvgMasks[resolved] = mask;
        return mask;
    }

    private static string RecolorSvg(string svg, string tint)
    {
        // Monochrome icon sets ship a single literal colour in fill/stroke.
        // Rewrite every literal hex (and rgb()) to the requested tint.
        return System.Text.RegularExpressions.Regex.Replace(
            svg,
            "(fill|stroke)\\s*=\\s*\"(#[0-9a-fA-F]{3,8}|rgb\\([^)]*\\))\"",
            m => $"{m.Groups[1].Value}=\"{tint}\"");
    }

    private static TextureData? ToTextureData(Image? image)
    {
        if (image is null)
            return null;

        if (image.IsCompressed())
            image.Decompress();
        if (image.GetFormat() != Image.Format.Rgba8)
            image.Convert(Image.Format.Rgba8);

        int width = image.GetWidth();
        int height = image.GetHeight();
        if (width <= 0 || height <= 0)
            return null;

        byte[] pixels = image.GetData();
        int rowPitch = width * 4;
        var subresource = new TextureSubresource(0, 0, rowPitch, rowPitch * height, pixels);

        return new TextureData(
            TextureDimension.Texture2D,
            width,
            height,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureColorSpace.Linear,
            TextureUsage.Sampled,
            new[] { subresource });
    }

    /// <summary>
    /// Loads a res:// texture through Godot's import pipeline and copies its
    /// pixels back to a CPU image. Returns null when the path is not an imported
    /// resource, so the caller can fall back to a raw-file decode.
    /// </summary>
    private static Image? LoadImported(string path)
    {
        try
        {
            if (!ResourceLoader.Exists(path))
                return null;

            return ResourceLoader.Load<Texture2D>(path)?.GetImage();
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[NovaV2] Imported texture '{path}' failed: {ex.Message}");
            return null;
        }
    }

    private static Image? Decode(string filePath, byte[] bytes)
    {
        string extension = Path.GetExtension(filePath).ToLowerInvariant();
        if (extension == ".svg")
            return LoadSvg(bytes);

        var image = new Image();
        Error error = extension switch
        {
            ".png" => image.LoadPngFromBuffer(bytes),
            ".jpg" or ".jpeg" => image.LoadJpgFromBuffer(bytes),
            ".webp" => image.LoadWebpFromBuffer(bytes),
            ".bmp" => image.LoadBmpFromBuffer(bytes),
            ".tga" => image.LoadTgaFromBuffer(bytes),
            ".ktx" => image.LoadKtxFromBuffer(bytes),
            ".dds" => image.LoadDdsFromBuffer(bytes),
            ".exr" => image.LoadExrFromBuffer(bytes),
            _ => image.Load(filePath),
        };

        return error == Error.Ok ? image : null;
    }

    private static string ResolvePath(string path, IRenderAssetSource? assets)
    {
        string resolved = assets?.Resolve(path) ?? path;
        if (!string.Equals(resolved, path, StringComparison.Ordinal))
            return resolved;

        if (path.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            return ProjectSettings.GlobalizePath(path);

        if (File.Exists(path))
            return path;

        string stripped = StripResPrefix(path);
        if (File.Exists(stripped))
            return stripped;

        return resolved;
    }

    private static string StripResPrefix(string path) =>
        path.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            ? path.Substring(6).TrimStart('/')
            : path;
}

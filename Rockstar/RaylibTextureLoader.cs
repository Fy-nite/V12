using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using V12.Core.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Raylib_cs;
using V12.Rendering;
using V12.Runtime;

namespace Rockstar
{
    /// <summary>Paper image decoder backed by Raylib's file decoders.</summary>
    internal sealed class RaylibUiImageSource : IUiImageSource
    {
        private readonly IRenderAssetSource? _assets;

        public RaylibUiImageSource(IRenderAssetSource? assets = null)
        {
            _assets = assets;
        }

        public TextureData? Load(string path) => RaylibTextureLoader.Load(path, _assets);

        public TextureData? LoadTinted(string path, string? tint) =>
            RaylibTextureLoader.LoadTinted(path, tint, _assets);
    }

    /// <summary>
    /// CPU-side texture loader for the backend-free render contract. It resolves
    /// the same v12:// and res:// paths the old packet renderer used, decodes the
    /// image with Raylib, and returns tightly packed RGBA8 <see cref="TextureData"/>.
    /// The renderer owns the GPU realization.
    /// </summary>
    internal static class RaylibTextureLoader
    {
        private static readonly ConcurrentDictionary<string, TextureData> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, byte> Failed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A monochrome SVG rasterized once at supersampled size, kept as a
        /// white mask. Tinting then only costs a pixel pass instead of
        /// re-reading and re-rasterizing the SVG for every icon/colour pair,
        /// mirroring the Godot loader's SVG mask in NovaV2. Raylib's image
        /// decoders (stb_image) cannot read SVG at all, so SVG never reaches
        /// them; the managed <see cref="SvgRasterizer"/> handles it instead.
        /// </summary>
        private sealed class SvgMask
        {
            public TextureData? Source;
            public byte[] Pixels = Array.Empty<byte>();
            public bool Valid => Source is not null && Pixels.Length >= Source.Width * Source.Height * 4;
        }

        private static readonly SvgMask InvalidSvgMask = new();
        private static readonly ConcurrentDictionary<string, SvgMask> SvgMasks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Rasterizes inline SVG content for a Sprite/SVG frame item, matching
        /// the delegate shape NovaV2 supplies from its Godot loader.
        /// </summary>
        public static TextureData? LoadSvgContent(string content, int width, int height)
            => SvgRasterizer.LoadSvgContent(content, width, height);

        public static TextureData? Load(string path, IRenderAssetSource? assets = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            if (Cache.TryGetValue(path, out var cached))
                return cached;
            if (Failed.ContainsKey(path))
                return null;

            using var _zone = V12Profiler.BeginZone("Rockstar.Texture.Load", V12Profiler.Colors.Renderer, text: path);

            var data = LoadCore(path, assets);
            if (data is null)
            {
                Failed[path] = 0;
                Console.Error.WriteLine($"[Rockstar] Could not load texture '{path}'.");
                return null;
            }

            Cache[path] = data;
            return data;
        }

        public static TextureData? LoadTinted(string path, string? tint, IRenderAssetSource? assets = null)
        {
            if (string.IsNullOrWhiteSpace(tint) || !tint.StartsWith('#'))
                return Load(path, assets);

            string key = path + "|" + tint;
            if (Cache.TryGetValue(key, out var cached))
                return cached;
            if (Failed.ContainsKey(key))
                return null;

            if (IsSvg(path))
            {
                var tintedSvg = LoadTintedSvg(path, tint, assets);
                if (tintedSvg is null)
                {
                    Failed[key] = 0;
                    return null;
                }

                Cache[key] = tintedSvg;
                return tintedSvg;
            }

            var data = Load(path, assets);
            if (data is null)
            {
                Failed[key] = 0;
                return null;
            }

            byte[] pixels = PackRgba8(data);
            if (pixels.Length != data.Width * data.Height * 4)
                return data;

            var tintColor = ParseHex(tint);
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;
                pixels[i] = (byte)(pixels[i] * tintColor.R / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * tintColor.G / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * tintColor.B / 255);
            }

            var tinted = WithPixels(data, pixels);
            Cache[key] = tinted;
            return tinted;
        }

        private static TextureData? LoadCore(string path, IRenderAssetSource? assets)
        {
            string resolved = ResolvePath(path, assets);

            if (IsSvg(path) || IsSvg(resolved))
            {
                // Raylib/stb_image rejects SVG ("Data format not supported"),
                // so rasterize managed instead of feeding it the markup.
                return TryReadSvgBytes(path, assets, out byte[] svgBytes)
                    ? SvgRasterizer.Rasterize(svgBytes)
                    : null;
            }

            Image image;
            try
            {
                if (!path.StartsWith("res://", StringComparison.OrdinalIgnoreCase) &&
                    assets is not null &&
                    assets.TryReadAllBytes(path, out byte[] bytes) &&
                    bytes.Length > 0)
                {
                    // Raylib matches the dotted form (".png"); the bare
                    // extension ("png") is rejected as an unsupported format.
                    string extension = Path.GetExtension(path).ToLowerInvariant();
                    image = Raylib.LoadImageFromMemory(extension, bytes);
                }
                else if (File.Exists(resolved))
                {
                    image = Raylib.LoadImage(resolved);
                }
                else
                {
                    return null;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Rockstar] Texture '{resolved}' decode failed: {ex.Message}");
                return null;
            }

            if (!Raylib.IsImageValid(image))
                return null;

            try
            {
                if (image.Format != PixelFormat.UncompressedR8G8B8A8)
                    Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);

                int width = image.Width;
                int height = image.Height;
                if (width <= 0 || height <= 0)
                    return null;

                int length = width * height * 4;
                var pixels = new byte[length];
                unsafe
                {
                    Marshal.Copy((IntPtr)image.Data, pixels, 0, length);
                }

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
            finally
            {
                Raylib.UnloadImage(image);
            }
        }

        private static bool IsSvg(string? path)
            => !string.IsNullOrEmpty(path) &&
               Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase);

        private static bool TryReadSvgBytes(string path, IRenderAssetSource? assets, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            try
            {
                if (!path.StartsWith("res://", StringComparison.OrdinalIgnoreCase) &&
                    assets is not null &&
                    assets.TryReadAllBytes(path, out byte[] assetBytes) &&
                    assetBytes.Length > 0)
                {
                    bytes = assetBytes;
                    return true;
                }

                string resolved = ResolvePath(path, assets);
                if (File.Exists(resolved))
                {
                    bytes = File.ReadAllBytes(resolved);
                    return bytes.Length > 0;
                }
            }
            catch
            {
                // Fall through: the caller reports the texture as failed.
            }

            return false;
        }

        private static TextureData? LoadTintedSvg(string path, string tint, IRenderAssetSource? assets)
        {
            var mask = GetSvgMask(path, assets);
            if (!mask.Valid)
                return null;

            byte[] pixels = new byte[mask.Pixels.Length];
            Array.Copy(mask.Pixels, pixels, pixels.Length);

            // The cached mask is white RGB with the SVG's alpha. Replace RGB
            // and keep alpha so anti-aliased edges and fill-opacity survive.
            var tintColor = ParseHex(tint);
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;
                pixels[i] = tintColor.R;
                pixels[i + 1] = tintColor.G;
                pixels[i + 2] = tintColor.B;
            }

            return WithPixels(mask.Source!, pixels);
        }

        private static SvgMask GetSvgMask(string path, IRenderAssetSource? assets)
        {
            if (SvgMasks.TryGetValue(path, out var cached))
                return cached;

            SvgMask mask = InvalidSvgMask;
            try
            {
                if (TryReadSvgBytes(path, assets, out byte[] bytes))
                {
                    string svg = Encoding.UTF8.GetString(bytes);
                    svg = RecolorSvg(svg, "#FFFFFF");
                    var data = SvgRasterizer.Rasterize(Encoding.UTF8.GetBytes(svg));
                    if (data is not null)
                    {
                        mask = new SvgMask
                        {
                            Source = data,
                            Pixels = PackRgba8(data),
                        };
                    }
                }
            }
            catch
            {
                // Cache the failure so a broken icon does not retry every build.
            }

            SvgMasks[path] = mask;
            return mask;
        }

        private static string RecolorSvg(string svg, string tint)
        {
            // Monochrome icon sets ship a single literal colour in fill/stroke.
            // Rewrite every literal hex (and rgb()) to the requested tint,
            // the same rewrite the Godot loader applies before rasterizing.
            svg = Regex.Replace(
                svg,
                "(fill|stroke)\\s*=\\s*\"(#[0-9a-fA-F]{3,8}|rgb\\([^)]*\\))\"",
                m => $"{m.Groups[1].Value}=\"{tint}\"");
            return Regex.Replace(
                svg,
                "(fill|stroke)\\s*=\\s*'(#[0-9a-fA-F]{3,8}|rgb\\([^)]*\\))'",
                m => $"{m.Groups[1].Value}='{tint}'");
        }

        internal static byte[] PackRgba8(in TextureData data)
        {
            int width = Math.Max(1, data.Width);
            int height = Math.Max(1, data.Height);
            int pixelCount = width * height;
            var packed = new byte[pixelCount * 4];

            if (data.Subresources.Length == 0)
                return packed;

            var subresource = data.Subresources.Span[0];
            var source = subresource.Bytes.Span;
            int rowPitch = subresource.RowPitch <= 0 ? width * 4 : subresource.RowPitch;

            switch (data.Format)
            {
                case TextureFormat.Rgba8Unorm:
                case TextureFormat.Rgba8Srgb:
                    for (int y = 0; y < height; y++)
                    {
                        int sourceRow = y * rowPitch;
                        int targetRow = y * width * 4;
                        if (sourceRow + width * 4 > source.Length)
                            break;
                        source.Slice(sourceRow, width * 4).CopyTo(packed.AsSpan(targetRow));
                    }
                    break;

                case TextureFormat.R8Unorm:
                    for (int y = 0; y < height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            int sourceIndex = y * rowPitch + x;
                            if (sourceIndex >= source.Length) break;
                            int target = (y * width + x) * 4;
                            byte value = source[sourceIndex];
                            packed[target + 0] = value;
                            packed[target + 1] = value;
                            packed[target + 2] = value;
                            packed[target + 3] = 255;
                        }
                    }
                    break;
            }

            return packed;
        }

        private static TextureData WithPixels(in TextureData source, byte[] pixels)
        {
            int width = Math.Max(1, source.Width);
            int height = Math.Max(1, source.Height);
            int rowPitch = width * 4;
            return source with
            {
                Format = TextureFormat.Rgba8Unorm,
                Subresources = new[]
                {
                    new TextureSubresource(0, 0, rowPitch, rowPitch * height, pixels),
                },
            };
        }

        private static Color ParseHex(string tint)
        {
            string hex = tint.TrimStart('#');
            if (hex.Length == 3)
                hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
            if (hex.Length < 6)
                return Color.White;

            byte r = Convert.ToByte(hex.Substring(0, 2), 16);
            byte g = Convert.ToByte(hex.Substring(2, 2), 16);
            byte b = Convert.ToByte(hex.Substring(4, 2), 16);
            byte a = hex.Length >= 8 ? Convert.ToByte(hex.Substring(6, 2), 16) : (byte)255;
            return new Color(r, g, b, a);
        }

        private static string ResolvePath(string path, IRenderAssetSource? assets)
        {
            string resolved = assets?.Resolve(path) ?? path;
            if (!string.Equals(resolved, path, StringComparison.Ordinal))
                return resolved;

            if (path.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
                path = path.Substring(6).TrimStart('/');

            if (File.Exists(path))
                return path;

            return resolved;
        }
    }
}

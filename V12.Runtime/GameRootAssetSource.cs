using System;
using System.IO;
using V12.Core;
using V12.Core.Interfaces;
using V12.Rendering;

namespace V12.Runtime;

/// <summary>
/// Host-side adapter that gives a renderer backend only the asset operations it
/// needs. The <see cref="GameRoot"/> stays in the host; the renderer receives
/// this interface and never sees the service registry.
/// </summary>
public sealed class GameRootAssetSource : IRenderAssetSource
{
    private readonly GameRoot _root;

    public GameRootAssetSource(GameRoot root)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
    }

    public string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        var resolver = _root.Registry.Get<IAssetResolver>();
        if (resolver is not null)
        {
            string resolved = resolver.Resolve(path);
            if (!string.Equals(resolved, path, StringComparison.Ordinal))
                return resolved;
        }

        // A pak may expose loose files from a world extraction directory even
        // when no explicit mount matches. Keep the old host-side fallback, but
        // do it here rather than in the renderer.
        string stripped = path.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            ? path.Substring(6).TrimStart('/')
            : path;
        string fileName = Path.GetFileName(stripped);
        if (!string.IsNullOrEmpty(fileName))
        {
            foreach (var world in _root.Worlds)
            {
                if (string.IsNullOrEmpty(world.ExtractPath) || !Directory.Exists(world.ExtractPath))
                    continue;

                foreach (var candidate in Directory.EnumerateFiles(
                             world.ExtractPath,
                             fileName,
                             SearchOption.AllDirectories))
                {
                    return candidate;
                }
            }
        }

        return path;
    }

    public bool TryReadAllBytes(string path, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var resolver = _root.Registry.Get<IAssetResolver>();
        if (resolver is not null)
        {
            try
            {
                using var stream = resolver.Open(path);
                if (stream is not null)
                {
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                    return bytes.Length > 0;
                }
            }
            catch
            {
                // Fall through to a resolved filesystem path.
            }
        }

        try
        {
            string resolved = Resolve(path);
            if (File.Exists(resolved))
            {
                bytes = File.ReadAllBytes(resolved);
                return bytes.Length > 0;
            }
        }
        catch
        {
            // A missing or unreadable asset is not fatal; the backend reports it.
        }

        return false;
    }
}

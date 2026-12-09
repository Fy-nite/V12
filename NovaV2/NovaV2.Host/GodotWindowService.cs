using Godot;
using V12.Core.Interfaces;
using NovaV2.Hosting;

namespace NovaV2.Host;

/// <summary>
/// Godot implementation of the renderer-neutral window chrome contract. A pak
/// can name its game and set its icon without referencing Godot; the icon path
/// resolves through the pak asset resolver, so it can ship inside the archive.
/// </summary>
public sealed class GodotWindowService : IWindowService
{
    private readonly Window _window;

    public GodotWindowService(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public string? Title => _window.Title;

    public int Width => _window.Size.X;

    public int Height => _window.Size.Y;

    public bool TrySetResolution(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return false;

        var size = new Vector2I(width, height);
        DisplayServer.WindowSetSize(size);
        // Keep the Window node's cached size in step with the display server so
        // the very next Tick reads the new size instead of the previous one.
        if (_window.Size != size)
            _window.Size = size;

        GD.Print($"[NovaV2] Window resolution -> {width}x{height}");
        return true;
    }

    public void SetTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        _window.Title = title;
        DisplayServer.WindowSetTitle(title);
        GD.Print($"[NovaV2] Window title -> '{title}'");
    }

    public void SetIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return;

        var image = GodotTextureLoader.LoadImage(iconPath);
        if (image is null)
        {
            GD.PushWarning($"[NovaV2] Window icon '{iconPath}' could not be loaded.");
            return;
        }

        DisplayServer.WindowSetIcon(image, 0);
        GD.Print($"[NovaV2] Window icon -> '{iconPath}'");
    }
}

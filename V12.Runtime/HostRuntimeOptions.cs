using V12.Audio;
using V12.Core.UI.Paper;

namespace V12.Runtime
{
    /// <summary>Composition options for <see cref="HostRuntime"/>.</summary>
    public sealed class HostRuntimeOptions
    {
        public int UiWidth { get; set; } = 1280;
        public int UiHeight { get; set; } = 720;

        /// <summary>
        /// UI zoom. Layout stays in <see cref="UiWidth"/> x <see cref="UiHeight"/>
        /// design units, but Paper rasterizes at this many physical pixels per
        /// unit (fonts included), so controls grow with crisp text instead of a
        /// stretched low-resolution surface.
        /// </summary>
        public float UiScale { get; set; } = 1f;

        /// <summary>Lay out Paper UI and route UI input. False runs headless with no UI.</summary>
        public bool EnableUi { get; set; } = true;

        /// <summary>Create the default audio engine when <see cref="Audio"/> is null.</summary>
        public bool EnableAudio { get; set; } = true;

        /// <summary>Optional audio engine supplied by the host or pak.</summary>
        public IAudioEngine? Audio { get; set; }

        public AudioEngineOptions? AudioOptions { get; set; }

        /// <summary>Optional platform image decoder for Paper images and icons.</summary>
        public IUiImageSource? UiImageSource { get; set; }

        /// <summary>Optional viewport-texture resolver for Paper viewport widgets.</summary>
        public Func<long, PaperTextureRef>? ViewportTextureProvider { get; set; }
    }
}

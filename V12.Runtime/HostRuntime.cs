using V12.Audio;
using V12.Audio.OwnAudio;
using V12.Core;
using V12.Core.Input;
using V12.Core.Rendering;
using V12.Core.UI.Paper;
using V12.Paper;

namespace V12.Runtime
{
    /// <summary>
    /// Renderer-agnostic host composition. It owns the services that are not the
    /// renderer's job: audio, Paper layout/input, UI capture and frame capture.
    /// It has no renderer, presentation or platform window dependency, so a
    /// headless host can run the same runtime with audio and UI and no frames.
    /// </summary>
    public sealed class HostRuntime : IDisposable
    {
        private readonly GameRoot _root;
        private readonly HostRuntimeOptions _options;
        private readonly InputService _input;
        private readonly IAudioEngine _audio;
        private readonly bool _ownsAudio;
        private readonly PaperUiSystem? _ui;
        private readonly PaperUiSource? _uiSource;

        private UIFrame _lastUi = new();
        private PaperFrame _lastPaper = new();
        private bool _disposed;

        public HostRuntime(GameRoot root, HostRuntimeOptions? options = null)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            _options = options ?? new HostRuntimeOptions();
            _input = root.Registry.Get<InputService>()
                     ?? throw new InvalidOperationException("InputService is not registered.");

            if (_options.Audio != null)
            {
                _audio = _options.Audio;
                _ownsAudio = false;
            }
            else if (_options.EnableAudio)
            {
                _audio = new OwnAudioEngine(_options.AudioOptions ?? new AudioEngineOptions());
                _ownsAudio = true;
            }
            else
            {
                _audio = new NullAudioEngine(_options.AudioOptions);
                _ownsAudio = true;
            }

            root.Registry.RegisterOrReplace("IAudioEngine", _audio);

            if (_options.EnableUi)
            {
                // NovaV2 owns the Paper layout. Remove the engine's legacy
                // default so no old IUIRenderer path can run.
                root.Registry.Unregister("IUIRenderer");

                UiWidth = Math.Max(1, _options.UiWidth);
                UiHeight = Math.Max(1, _options.UiHeight);
                _uiDpi = Math.Clamp(_options.UiScale, 0.25f, 8f);
                UiPixelWidth = Math.Max(1, (int)MathF.Round(UiWidth * _uiDpi));
                UiPixelHeight = Math.Max(1, (int)MathF.Round(UiHeight * _uiDpi));
                _ui = new PaperUiSystem(_input, UiWidth, UiHeight, _uiDpi);
                _ui.Paper.WorldCanvasesExternal = true;
                _ui.Paper.ViewportTextureProvider = _options.ViewportTextureProvider
                    ?? (viewId => new PaperTextureRef(viewId));

                if (_options.UiImageSource is { } images)
                {
                    _ui.Paper.ImageDataProvider = images.Load;
                    _ui.Paper.TintedImageDataProvider = images.LoadTinted;
                }

                _uiSource = new PaperUiSource();
                root.Registry.RegisterOrReplace("IUiSource", _uiSource);
            }
            else
            {
                UiWidth = Math.Max(1, _options.UiWidth);
                UiHeight = Math.Max(1, _options.UiHeight);
                _uiDpi = Math.Clamp(_options.UiScale, 0.25f, 8f);
                UiPixelWidth = Math.Max(1, (int)MathF.Round(UiWidth * _uiDpi));
                UiPixelHeight = Math.Max(1, (int)MathF.Round(UiHeight * _uiDpi));
            }
        }

        public GameRoot Root => _root;
        public IAudioEngine Audio => _audio;
        public PaperUiSystem? Ui => _ui;

        /// <summary>World-canvas UI source for the frame producer. Null when UI is off.</summary>
        public IUiSource? UiSource => _uiSource;

        public int UiWidth { get; private set; }
        public int UiHeight { get; private set; }

        /// <summary>Physical pixel size of the Paper surface (design size x dpi).</summary>
        public int UiPixelWidth { get; private set; }
        public int UiPixelHeight { get; private set; }

        private float _uiDpi = 1f;

        /// <summary>Run the Paper step when the UI model changed. Returns true when
        /// a fresh layout was produced.</summary>
        public bool CaptureUi(bool force, out UIFrame frame, out PaperFrame paperFrame)
        {
            if (_ui == null)
            {
                frame = _lastUi;
                paperFrame = _lastPaper;
                return false;
            }

            bool dirty = _root.ConsumeUiDirty() || force;
            if (dirty)
            {
                frame = _root.CaptureUI();
                _ui.Apply(frame);
                _lastUi = frame;
                _lastPaper = _ui.LastFrame;
                paperFrame = _lastPaper;
            }
            else
            {
                frame = _lastUi;
                paperFrame = _lastPaper;
            }

            return dirty;
        }

        /// <summary>
        /// Non-consuming peek at the UI-dirty flag (see
        /// <see cref="GameRoot.UiDirty"/>). Lets <see cref="FrameHost"/>
        /// defer a UI capture without losing the pending invalidation.
        /// </summary>
        public bool UiDirty => _root.UiDirty;

        /// <summary>The last captured UI frame, reused while a rebuild is deferred.</summary>
        public UIFrame LastUiFrame => _lastUi;

        /// <summary>The last laid-out Paper frame, reused while a rebuild is deferred.</summary>
        public PaperFrame LastPaperFrame => _lastPaper;

        public FrameSnapshot CaptureFrame() => _root.CaptureFrame();

        /// <summary>Resize the Paper surface. The UI is rebuilt at the new size by
        /// <see cref="PaperUiSystem"/> rather than stretched.</summary>
        public void ResizeUi(int width, int height, float dpi = 1f)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            dpi = Math.Clamp(dpi, 0.25f, 8f);
            int pixelWidth = Math.Max(1, (int)MathF.Round(width * dpi));
            int pixelHeight = Math.Max(1, (int)MathF.Round(height * dpi));
            if (width == UiWidth && height == UiHeight
                && MathF.Abs(dpi - _uiDpi) < 0.001f)
                return;

            UiWidth = width;
            UiHeight = height;
            _uiDpi = dpi;
            UiPixelWidth = pixelWidth;
            UiPixelHeight = pixelHeight;
            _ui?.Resize(width, height, dpi);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _ui?.Dispose();
            _uiSource?.Dispose();

            if (_uiSource != null && ReferenceEquals(_root.Registry.Get<IUiSource>("IUiSource"), _uiSource))
                _root.Registry.Unregister("IUiSource");
            if (ReferenceEquals(_root.Registry.Get<IAudioEngine>("IAudioEngine"), _audio))
                _root.Registry.Unregister("IAudioEngine");

            if (_ownsAudio)
                _audio.Dispose();
        }
    }
}

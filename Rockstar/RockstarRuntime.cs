using System;
using System.Collections.Generic;
using System.Numerics;
using Raylib_cs;
using V12.Core.Diagnostics;
using V12.Core;
using V12.Core.Input;
using V12InputEvent = V12.Core.Input.InputEvent;

namespace Rockstar
{
    /// <summary>
    /// Raylib input bridge and tick loop. Frame capture, environment mapping and
    /// submission belong to <c>V12.Runtime.FrameHost</c>, so this class only
    /// translates immediate-mode Raylib input into ordinary V12 input events.
    /// </summary>
    internal sealed class RockstarRuntime : IDisposable
    {
        private readonly GameRoot _root;
        private readonly RockstarInputBridge _input;
        private bool _disposed;

        public RockstarRuntime(GameRoot root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
            var inputService = root.Registry.Get<InputService>()
                               ?? throw new InvalidOperationException("InputService is not registered.");
            _input = new RockstarInputBridge(inputService, root);
        }

        public GameRoot Root => _root;

        /// <summary>Forward input, then run the engine loop.</summary>
        public void Tick(float deltaTime)
        {
            using var _zone = V12Profiler.BeginZone("Rockstar.Tick", V12Profiler.Colors.Renderer);

            ThrowIfDisposed();
            using (V12Profiler.BeginZone("Rockstar.Input.Poll", V12Profiler.Colors.Renderer))
                _input.Poll();
            _root.V12Tick(deltaTime);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RockstarRuntime));
        }
    }

    /// <summary>
    /// Translates Raylib's immediate-mode input state into ordinary V12 input
    /// events. Paper, gameplay bindings and world-canvas picking all consume the
    /// same event stream; the renderer is not involved.
    /// </summary>
    internal sealed class RockstarInputBridge
    {
        private static readonly (KeyboardKey Raylib, InputKey Engine)[] KeyMap = BuildKeyMap();

        private readonly InputService _input;
        private readonly GameRoot _root;
        private readonly HashSet<InputKey> _downKeys = new();
        private readonly HashSet<MouseButton> _downButtons = new();
        private Vector2 _lastPointer;
        private bool _hasPointer;

        public RockstarInputBridge(InputService input, GameRoot root)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        public void Poll()
        {
            var pointer = Raylib.GetMousePosition();
            if (!_hasPointer || pointer != _lastPointer)
            {
                Send(new V12InputEvent
                {
                    Type = InputEventType.PointerMove,
                    Pointer = pointer,
                });
                _lastPointer = pointer;
                _hasPointer = true;
            }

            PollButton(MouseButton.Left, PointerButton.Left, "mouse_left", pointer);
            PollButton(MouseButton.Right, PointerButton.Right, "mouse_right", pointer);
            PollButton(MouseButton.Middle, PointerButton.Middle, "mouse_middle", pointer);
            PollButton(MouseButton.Side, PointerButton.Button4, "mouse_button4", pointer);
            PollButton(MouseButton.Extra, PointerButton.Button5, "mouse_button5", pointer);

            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.0001f)
            {
                Send(new V12InputEvent
                {
                    Type = InputEventType.Axis,
                    Name = "ui_wheel",
                    Value = wheel,
                    Pointer = pointer,
                });
            }

            foreach (var (key, engineKey) in KeyMap)
            {
                bool down = Raylib.IsKeyDown(key);
                bool wasDown = _downKeys.Contains(engineKey);
                if (down == wasDown)
                    continue;

                if (down)
                    _downKeys.Add(engineKey);
                else
                    _downKeys.Remove(engineKey);

                Send(new V12InputEvent
                {
                    Type = down ? InputEventType.ButtonDown : InputEventType.ButtonUp,
                    Name = engineKey.ToString(),
                    Key = engineKey,
                    IsPressed = down,
                });
            }

            int codepoint;
            while ((codepoint = Raylib.GetCharPressed()) != 0)
            {
                if (codepoint < 32)
                    continue;

                Send(new V12InputEvent
                {
                    Type = InputEventType.Char,
                    Character = char.ConvertFromUtf32(codepoint)[0],
                });
            }
        }

        private void PollButton(MouseButton button, PointerButton engineButton, string name, Vector2 pointer)
        {
            bool down = Raylib.IsMouseButtonDown(button);
            bool wasDown = _downButtons.Contains(button);
            if (down == wasDown)
                return;

            if (down)
                _downButtons.Add(button);
            else
                _downButtons.Remove(button);

            Send(new V12InputEvent
            {
                Type = down ? InputEventType.ButtonDown : InputEventType.ButtonUp,
                Name = name,
                Button = engineButton,
                IsPressed = down,
                Pointer = pointer,
            });
        }

        private void Send(V12InputEvent evt)
        {
            _input.SendEvent(evt);
            _root.MarkRenderDirty();
        }

        private static (KeyboardKey Raylib, InputKey Engine)[] BuildKeyMap()
        {
            var map = new List<(KeyboardKey, InputKey)>();

            for (int i = 0; i < 26; i++)
                map.Add(((KeyboardKey)((int)KeyboardKey.A + i), (InputKey)((int)InputKey.A + i)));

            for (int i = 0; i < 10; i++)
                map.Add(((KeyboardKey)((int)KeyboardKey.Zero + i), (InputKey)((int)InputKey.D0 + i)));

            for (int i = 0; i < 12; i++)
                map.Add(((KeyboardKey)((int)KeyboardKey.F1 + i), (InputKey)((int)InputKey.F1 + i)));

            map.Add((KeyboardKey.Enter, InputKey.Enter));
            map.Add((KeyboardKey.Escape, InputKey.Escape));
            map.Add((KeyboardKey.Backspace, InputKey.Back));
            map.Add((KeyboardKey.Tab, InputKey.Tab));
            map.Add((KeyboardKey.Space, InputKey.Space));
            map.Add((KeyboardKey.Insert, InputKey.Insert));
            map.Add((KeyboardKey.Delete, InputKey.Delete));
            map.Add((KeyboardKey.Home, InputKey.Home));
            map.Add((KeyboardKey.End, InputKey.End));
            map.Add((KeyboardKey.PageUp, InputKey.PageUp));
            map.Add((KeyboardKey.PageDown, InputKey.PageDown));
            map.Add((KeyboardKey.Up, InputKey.Up));
            map.Add((KeyboardKey.Down, InputKey.Down));
            map.Add((KeyboardKey.Left, InputKey.Left));
            map.Add((KeyboardKey.Right, InputKey.Right));
            map.Add((KeyboardKey.LeftShift, InputKey.LeftShift));
            map.Add((KeyboardKey.RightShift, InputKey.RightShift));
            map.Add((KeyboardKey.LeftControl, InputKey.LeftControl));
            map.Add((KeyboardKey.RightControl, InputKey.RightControl));
            map.Add((KeyboardKey.LeftAlt, InputKey.LeftAlt));
            map.Add((KeyboardKey.RightAlt, InputKey.RightAlt));
            map.Add((KeyboardKey.LeftSuper, InputKey.LeftWindows));
            map.Add((KeyboardKey.RightSuper, InputKey.RightWindows));

            map.Add((KeyboardKey.Minus, InputKey.OemMinus));
            map.Add((KeyboardKey.Equal, InputKey.OemPlus));
            map.Add((KeyboardKey.LeftBracket, InputKey.OemOpenBrackets));
            map.Add((KeyboardKey.RightBracket, InputKey.OemCloseBrackets));
            map.Add((KeyboardKey.Backslash, InputKey.OemBackslash));
            map.Add((KeyboardKey.Semicolon, InputKey.OemSemicolon));
            map.Add((KeyboardKey.Apostrophe, InputKey.OemQuotes));
            map.Add((KeyboardKey.Grave, InputKey.OemTilde));
            map.Add((KeyboardKey.Comma, InputKey.OemComma));
            map.Add((KeyboardKey.Period, InputKey.OemPeriod));
            map.Add((KeyboardKey.Slash, InputKey.OemQuestion));

            return map.ToArray();
        }
    }
}

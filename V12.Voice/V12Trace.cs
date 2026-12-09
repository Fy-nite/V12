using System.Runtime.CompilerServices;
#if TRACY
using bottlenoselabs.C2CS.Runtime;
using Tracy;
#endif

namespace V12.Voice.Tracing;

/// <summary>
/// Minimal Tracy shim for this below-engine package. <c>V12.Voice</c> has
/// no engine dependency by design (it must stay usable from a console tool
/// or a game server), so it cannot use the engine's <c>V12Profiler</c>;
/// this mirrors its surface (named zones, plots, messages, thread names)
/// at zero cost unless the build defines <c>TRACY</c> (see <c>V12Tracy</c>
/// in the root <c>Directory.Build.props</c>). Source locations are cached
/// per call site exactly like the engine profiler, so a zone costs one
/// dictionary lookup per packet after the first.
/// </summary>
static class V12Trace
{
    public static class Colors
    {
        /// <summary>Matches <c>V12Profiler.Colors.Audio</c> in the engine.</summary>
        public const uint Audio = 0xFF9DA7;
    }

#if TRACY
    private readonly record struct SourceLocationKey(
        string FilePath, string MemberName, string Name, int LineNumber, uint Color);

    private static readonly Dictionary<SourceLocationKey, ulong> SourceLocations = new();
    private static readonly object SourceLocationsLock = new();

    private static ulong GetSourceLocation(in SourceLocationKey key)
    {
        lock (SourceLocationsLock)
        {
            if (SourceLocations.TryGetValue(key, out var cached))
                return cached;
        }

        ulong created;
        using (var cFile = CString.FromString(key.FilePath))
        using (var cMember = CString.FromString(key.MemberName))
        using (var cName = CString.FromString(key.Name))
        {
            created = PInvoke.TracyAllocSrclocName(
                (uint)key.LineNumber,
                cFile, (ulong)key.FilePath.Length,
                cMember, (ulong)key.MemberName.Length,
                cName, (ulong)key.Name.Length,
                key.Color);
        }

        lock (SourceLocationsLock)
        {
            if (SourceLocations.TryGetValue(key, out var existing))
                return existing;

            SourceLocations[key] = created;
            return created;
        }
    }
#endif

    public static bool IsEnabled
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
#if TRACY
            return true;
#else
            return false;
#endif
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetThreadName(string name)
    {
#if TRACY
        using var cName = CString.FromString(name);
        PInvoke.TracySetThreadName(cName);
#endif
    }

    public static void AppInfo(string info)
    {
#if TRACY
        using var cInfo = CString.FromString(info);
        PInvoke.TracyEmitMessageAppinfo(cInfo, (ulong)info.Length);
#endif
    }

    public static void Message(string text, uint color = 0)
    {
#if TRACY
        using var cText = CString.FromString(text);
        PInvoke.TracyEmitMessageC(cText, (ulong)text.Length, color, 0);
#endif
    }

    public static Zone BeginZone(
        string name,
        uint color = 0,
        string? text = null,
        [CallerFilePath] string filePath = "",
        [CallerMemberName] string memberName = "",
        [CallerLineNumber] int lineNumber = 0)
    {
#if TRACY
        var key = new SourceLocationKey(filePath, memberName, name, lineNumber, color);
        var context = PInvoke.TracyEmitZoneBeginAlloc(GetSourceLocation(key), 1);

        if (text != null)
        {
            using var cText = CString.FromString(text);
            PInvoke.TracyEmitZoneText(context, cText, (ulong)text.Length);
        }

        return new Zone(context);
#else
        return default;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FrameMark()
    {
#if TRACY
        PInvoke.TracyEmitFrameMark(default);
#endif
    }

    public static void Plot(string name, double value)
    {
#if TRACY
        CString cName;
        lock (PlotNamesLock)
        {
            if (!PlotNames.TryGetValue(name, out cName))
            {
                cName = CString.FromString(name);
                PlotNames[name] = cName;
            }
        }

        PInvoke.TracyEmitPlot(cName, value);
#endif
    }

#if TRACY
    private static readonly Dictionary<string, CString> PlotNames = new();
    private static readonly object PlotNamesLock = new();
#endif

    public readonly struct Zone : IDisposable
    {
#if TRACY
        private readonly PInvoke.TracyCZoneCtx _context;

        internal Zone(PInvoke.TracyCZoneCtx context)
        {
            _context = context;
        }

        public void SetText(string text)
        {
            using var cText = CString.FromString(text);
            PInvoke.TracyEmitZoneText(_context, cText, (ulong)text.Length);
        }

        public void SetName(string name)
        {
            using var cName = CString.FromString(name);
            PInvoke.TracyEmitZoneName(_context, cName, (ulong)name.Length);
        }

        public void SetColor(uint color)
        {
            PInvoke.TracyEmitZoneColor(_context, color);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            PInvoke.TracyEmitZoneEnd(_context);
        }
#else
        public void SetText(string text) { }
        public void SetName(string name) { }
        public void SetColor(uint color) { }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose() { }
#endif
    }
}

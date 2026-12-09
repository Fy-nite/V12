using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace V12.MCP.Tools;

/// <summary>
/// Inspector tools backed by <c>/v1/inspector/*</c>. These are the agent-facing
/// mirror of the mobile inspector API: screenshots, picking, watches, diffs,
/// waits, tweak sessions and bug bundles.
/// </summary>
[McpServerToolType]
public static class InspectorTools
{
    // ── Frame / picking / renderer state ────────────────────────────────────

    [McpServerTool(Name = "get_screenshot"), Description(
        "Capture the current presented frame as an MCP image content block (image/png). " +
        "The text block reports dimensions, byte size and a blank-frame warning. " +
        "Use format=raw for base64 RGBA8 when the client needs pixels rather than an image.")]
    public static async Task<CallToolResult> GetScreenshot(
        [Description("png (default) or raw/rgba8.")]
        string format = "png",
        [Description("Capture timeout in milliseconds.")]
        int timeoutMs = 5000,
        CancellationToken cancellationToken = default)
    {
        var result = await ProbeClient.Current.GetAsync(
            $"v1/inspector/screenshot?format={Uri.EscapeDataString(format)}&timeoutMs={Math.Clamp(timeoutMs, 500, 20000)}",
            cancellationToken);

        string actualFormat = result.TryGetProperty("format", out var formatElement)
            ? formatElement.GetString() ?? ""
            : "";

        if (string.Equals(actualFormat, "png", StringComparison.OrdinalIgnoreCase)
            && result.TryGetProperty("data", out var dataElement)
            && dataElement.ValueKind == JsonValueKind.String)
        {
            byte[] png = Convert.FromBase64String(dataElement.GetString() ?? "");
            int width = result.TryGetProperty("width", out var widthElement) ? widthElement.GetInt32() : 0;
            int height = result.TryGetProperty("height", out var heightElement) ? heightElement.GetInt32() : 0;
            bool blank = result.TryGetProperty("blank", out var blankElement)
                         && blankElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                         && blankElement.GetBoolean();

            var content = new List<ContentBlock>
            {
                ImageContentBlock.FromBytes(png, "image/png"),
                new TextContentBlock
                {
                    Text = $"PNG {width}x{height}, {png.Length} bytes" +
                           (blank
                               ? " — warning: the frame is uniform or fully transparent; check the present target/renderer."
                               : ""),
                },
            };

            return new CallToolResult { Content = content };
        }

        return new CallToolResult
        {
            Content = new List<ContentBlock>
            {
                new TextContentBlock { Text = Wire.Pretty(result) },
            },
        };
    }

    [McpServerTool(Name = "pick_element"), Description(
        "Tap-to-inspect: cast a ray through a viewport pixel and return the nearest mesh element. " +
        "The active camera's own player body is excluded by default; pass includePlayerBody=true to pick it. " +
        "Use the screenshot's pixel coordinates (or set screenWidth/screenHeight to scale).")]
    public static async Task<string> PickElement(
        [Description("Viewport-local X in pixels.")]
        double x,
        [Description("Viewport-local Y in pixels.")]
        double y,
        [Description("Viewport id. Omit to use the first camera viewport.")]
        long? viewportId = null,
        [Description("Source surface width, when it differs from the viewport. Used to scale x/y.")]
        double? screenWidth = null,
        [Description("Source surface height, when it differs from the viewport. Used to scale x/y.")]
        double? screenHeight = null,
        [Description("Allow picking the active camera's player body. Off by default.")]
        bool includePlayerBody = false,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/pick", new
        {
            x,
            y,
            viewportId,
            screenWidth,
            screenHeight,
            includePlayerBody,
        }, cancellationToken));

    [McpServerTool(Name = "get_render_state"), Description(
        "Show V12's element snapshot beside what the renderer actually applied: node path, " +
        "visibility, global transform, mesh, material, shader and selected material values. " +
        "NovaV2 implements this; other renderers may return renderer=null.")]
    public static async Task<string> GetRenderState(
        [Description("Element id.")]
        long elementId,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/renderstate/{elementId}",
            cancellationToken));

    // ── Performance / logs / timeline ───────────────────────────────────────

    [McpServerTool(Name = "get_performance"), Description(
        "Performance panel data: frame CPU/wall time, FPS, update and fixed-step time, physics time, " +
        "allocations, draw calls, objects, managed/video memory, plus min/average/worst over a rolling sample window. " +
        "GPU time is null when the renderer does not report it.")]
    public static async Task<string> GetPerformance(
        [Description("Number of background performance samples to include in the history window.")]
        int window = 120,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/performance?window={Math.Clamp(window, 1, 600)}",
            cancellationToken));

    [McpServerTool(Name = "get_logs"), Description(
        "Recent in-memory log entries with their simulation tick. Token values are redacted.")]
    public static async Task<string> GetLogs(
        [Description("Maximum entries.")]
        int take = 200,
        [Description("Minimum Serilog level: Verbose, Debug, Information, Warning, Error, Fatal.")]
        string level = "Debug",
        [Description("Only entries at or after this simulation tick. 0 means no filter.")]
        long sinceTick = 0,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/logs?take={Math.Clamp(take, 1, 1000)}" +
            $"&level={Uri.EscapeDataString(level)}&sinceTick={Math.Max(0, sinceTick)}",
            cancellationToken));

    [McpServerTool(Name = "get_timeline"), Description(
        "Logs, input events and applied scene commands merged by simulation tick. " +
        "Axis input is deadzoned and deduplicated by default; set rawInputs=true or inputs=false.")]
    public static async Task<string> GetTimeline(
        [Description("Maximum entries.")]
        int take = 200,
        [Description("Only entries at or after this simulation tick.")]
        long sinceTick = 0,
        [Description("Include filtered input events.")]
        bool includeInputs = true,
        [Description("Include raw axis samples instead of deadzoned/deduplicated input.")]
        bool rawInputs = false,
        [Description("Input deadzone for timeline filtering, 0..1.")]
        double inputDeadzone = 0.2,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/timeline?take={Math.Clamp(take, 1, 1000)}" +
            $"&sinceTick={Math.Max(0, sinceTick)}" +
            $"&inputs={(includeInputs ? "true" : "false")}" +
            $"&raw={(rawInputs ? "true" : "false")}" +
            $"&inputDeadzone={Math.Clamp(inputDeadzone, 0, 1).ToString(CultureInfo.InvariantCulture)}",
            cancellationToken));

    // ── Watches ─────────────────────────────────────────────────────────────

    [McpServerTool(Name = "watch_add"), Description(
        "Start sampling an element value over time. Use path for local.position.y/active, or " +
        "componentType + property for a component value such as PhysicsBodyComponent.LinearVelocity.")]
    public static async Task<string> WatchAdd(
        [Description("Element id.")]
        long elementId,
        [Description("Component type name, when sampling a component property.")]
        string? componentType = null,
        [Description("Component property name, when sampling a component property.")]
        string? property = null,
        [Description("Value path: active, name, local.position.x/y/z, local.rotation.x/y/z/w, local.scale.x/y/z, globalPosition.x/y/z/length.")]
        string? path = null,
        [Description("Watch id. Generated when omitted.")]
        string? id = null,
        [Description("Sampling interval in milliseconds.")]
        int intervalMs = 100,
        [Description("Sample ring-buffer capacity.")]
        int capacity = 600,
        [Description("Display label.")]
        string? label = null,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/watches", new
        {
            id,
            elementId,
            componentType,
            property,
            path,
            intervalMs,
            capacity,
            label,
        }, cancellationToken));

    [McpServerTool(Name = "watch_list"), Description("List active watches and their sample counts.")]
    public static async Task<string> WatchList(CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync("v1/inspector/watches", cancellationToken));

    [McpServerTool(Name = "watch_read"), Description(
        "Read a watch's samples. Each sample carries tick, time, compact value, a numeric helper " +
        "(vector magnitude for vectors) and a text helper.")]
    public static async Task<string> WatchRead(
        [Description("Watch id.")]
        string id,
        [Description("Maximum samples, newest last.")]
        int take = 200,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/watches/{Uri.EscapeDataString(id)}?take={Math.Clamp(take, 1, 5000)}",
            cancellationToken));

    [McpServerTool(Name = "watch_remove"), Description("Stop and remove a watch.")]
    public static async Task<string> WatchRemove(
        [Description("Watch id.")]
        string id,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync(
            $"v1/inspector/watches/{Uri.EscapeDataString(id)}/remove",
            new { },
            cancellationToken));

    // ── Snapshots / diff ────────────────────────────────────────────────────

    [McpServerTool(Name = "snapshot_capture"), Description(
        "Capture and name a snapshot for later comparison. The probe keeps the last 16.")]
    public static async Task<string> SnapshotCapture(
        [Description("Snapshot name, e.g. before or after.")]
        string name,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/snapshots", new { name }, cancellationToken));

    [McpServerTool(Name = "snapshot_list"), Description("List saved snapshots.")]
    public static async Task<string> SnapshotList(CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync("v1/inspector/snapshots", cancellationToken));

    [McpServerTool(Name = "snapshot_read"), Description("Read a saved snapshot as a compact scene.")]
    public static async Task<string> SnapshotRead(
        [Description("Snapshot name.")]
        string name,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/snapshots/{Uri.EscapeDataString(name)}",
            cancellationToken));

    [McpServerTool(Name = "snapshot_remove"), Description("Delete a saved snapshot.")]
    public static async Task<string> SnapshotRemove(
        [Description("Snapshot name.")]
        string name,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync(
            $"v1/inspector/snapshots/{Uri.EscapeDataString(name)}/remove",
            new { },
            cancellationToken));

    [McpServerTool(Name = "snapshot_diff"), Description(
        "Compare two saved snapshots: added/removed elements and changed transforms, active state, " +
        "components and properties.")]
    public static async Task<string> SnapshotDiff(
        [Description("Snapshot before the reproduction.")]
        string from,
        [Description("Snapshot after the reproduction.")]
        string to,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/diff?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}",
            cancellationToken));

    // ── Wait / step ─────────────────────────────────────────────────────────

    [McpServerTool(Name = "wait_for"), Description(
        "Wait until an element condition is true, with less polling. Supports property/path comparisons " +
        "('==', '!=', '>', '<', '>=', '<=', 'contains') and nearElementId + distance for 'crate enters bin'. " +
        "Returns matched=false on timeout.")]
    public static async Task<string> WaitFor(
        [Description("Element id to watch.")]
        long elementId,
        [Description("Component type name, when waiting on a component property.")]
        string? componentType = null,
        [Description("Component property name, when waiting on a component property.")]
        string? property = null,
        [Description("Value path, such as active, local.position.y or globalPosition.x.")]
        string? path = null,
        [Description("Comparison operator: ==, !=, >, <, >=, <=, contains.")]
        string op = "==",
        [Description("Expected value as text. Inferred as bool, number or string.")]
        string? value = null,
        [Description("Wait until the element's active flag equals this.")]
        bool? active = null,
        [Description("Wait until this other element is within distance.")]
        long? nearElementId = null,
        [Description("Distance for nearElementId, in world units.")]
        double? distance = null,
        [Description("Timeout in milliseconds, max 30000.")]
        int timeoutMs = 10000,
        [Description("Polling interval in milliseconds.")]
        int intervalMs = 100,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/wait", new
        {
            timeoutMs = Math.Clamp(timeoutMs, 100, 30000),
            intervalMs = Math.Clamp(intervalMs, 25, 1000),
            condition = new
            {
                elementId,
                componentType,
                property,
                path,
                op,
                value = ParseValue(value),
                active,
                nearElementId,
                distance,
            },
        }, cancellationToken));

    [McpServerTool(Name = "step_ticks"), Description(
        "Advance exactly N fixed simulation steps. Works while paused; the request is consumed on " +
        "the host thread, never stepped from the MCP process.")]
    public static async Task<string> StepTicks(
        [Description("Number of fixed steps, 1..10000.")]
        int ticks = 1,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/step", new
        {
            ticks = Math.Clamp(ticks, 1, 10000),
        }, cancellationToken));

    // ── Tweak sessions ──────────────────────────────────────────────────────

    [McpServerTool(Name = "undo_change"), Description(
        "Undo one journal command using its receipt's previous value/transform. Supports " +
        "set_transform, set_active, set_property, spawn and attach_component.")]
    public static async Task<string> UndoChange(
        [Description("Request id of the command to undo.")]
        string requestId,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/undo", new { requestId }, cancellationToken));

    [McpServerTool(Name = "revert_changes"), Description(
        "Revert every reversible command since the probe started (or since a tick) in reverse order. " +
        "Unsupported commands are reported individually.")]
    public static async Task<string> RevertChanges(
        [Description("Only revert commands applied at or after this tick. Omit for the whole session.")]
        long? sinceTick = null,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/revert", new
        {
            sinceTick,
        }, cancellationToken));

    [McpServerTool(Name = "export_changes"), Description(
        "Export the journal commands that produced the current state. Select specific request ids " +
        "or export everything since the probe started.")]
    public static async Task<string> ExportChanges(
        [Description("Only export commands at or after this tick.")]
        long? sinceTick = null,
        [Description("Comma-separated request ids to keep. Omit for all.")]
        string? requestIds = null,
        CancellationToken cancellationToken = default)
    {
        var query = new StringBuilder("v1/inspector/export");
        if (sinceTick is { } tick) query.Append("?sinceTick=").Append(tick);
        if (!string.IsNullOrWhiteSpace(requestIds))
            query.Append(query.ToString().Contains('?') ? "&" : "?")
                 .Append("requestIds=").Append(Uri.EscapeDataString(requestIds));

        return Wire.Pretty(await ProbeClient.Current.GetAsync(query.ToString(), cancellationToken));
    }

    // ── Bug report bundle ───────────────────────────────────────────────────

    [McpServerTool(Name = "create_bug_report"), Description(
        "Build a preview-first bug bundle: device details, performance, logs, inputs, journal, " +
        "scene snapshot and optional screenshot. Returns section sizes only; call download_bug_report " +
        "to fetch the redacted JSON.")]
    public static async Task<string> CreateBugReport(
        [Description("Short note for the report.")]
        string? note = null,
        [Description("Include a screenshot when the renderer supports capture.")]
        bool screenshot = true,
        [Description("Include recent logs.")]
        bool logs = true,
        [Description("Include filtered recent input events. Off by default because raw axes are noisy.")]
        bool inputs = false,
        [Description("Include the recent command journal.")]
        bool journal = true,
        [Description("Include the scene snapshot.")]
        bool snapshot = true,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.PostAsync("v1/inspector/bugreport", new
        {
            note,
            screenshot,
            logs,
            inputs,
            journal,
            snapshot,
        }, cancellationToken));

    [McpServerTool(Name = "get_bug_report"), Description("Read a bug report preview by id.")]
    public static async Task<string> GetBugReport(
        [Description("Bug report id.")]
        string id,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/bugreport/{Uri.EscapeDataString(id)}",
            cancellationToken));

    [McpServerTool(Name = "download_bug_report"), Description(
        "Download the redacted bug bundle JSON by id. Tokens are stripped before it is stored.")]
    public static async Task<string> DownloadBugReport(
        [Description("Bug report id.")]
        string id,
        CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync(
            $"v1/inspector/bugreport/{Uri.EscapeDataString(id)}/download",
            cancellationToken));

    [McpServerTool(Name = "list_bug_reports"), Description("List recent bug report previews.")]
    public static async Task<string> ListBugReports(CancellationToken cancellationToken = default)
        => Wire.Pretty(await ProbeClient.Current.GetAsync("v1/inspector/bugreport", cancellationToken));

    private static object? ParseValue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (bool.TryParse(text, out bool flag)) return flag;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return number;

        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
        {
            return new { x, y, z };
        }

        return text;
    }
}


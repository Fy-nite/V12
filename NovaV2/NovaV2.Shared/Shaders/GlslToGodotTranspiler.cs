using System;
using System.Collections.Generic;
using System.Text;
using V12.Rendering;

namespace NovaV2.Rendering.Shaders;

/// <summary>
/// Translates canonical V12 surface GLSL to a Godot 4 spatial shader.
///
/// Canonical V12 GLSL is a defined subset, not arbitrary GLSL: one source with
/// <c>void vertex()</c> / <c>void fragment()</c> entry points, GLSL helper
/// functions, <c>uniform</c> and <c>varying</c> declarations, and the R3D
/// surface-shader built-in names (<c>POSITION</c>, <c>TEXCOORD</c>,
/// <c>ALBEDO</c>, <c>METALNESS</c>, ...). Rockstar consumes the same source
/// natively through R3D surface shaders, so this transpiler is the only
/// backend that has to translate. Constructs outside the subset (strict
/// GLSL stage plumbing, Godot-only built-ins, R3D-only material sampling)
/// fail with a line-numbered <see cref="TranspileException"/> instead of
/// silently miscompiling: Godot's and R3D's built-in spaces differ (for
/// example fragment <c>NORMAL</c> is world space in R3D and view space in
/// Godot), so anything not in the documented mapping is rejected.
///
/// Pipeline framing is structured <see cref="ShaderFraming"/> data carried by
/// the shader program (authored in the <c>.v12shader</c> manifest); this
/// transpiler turns it into Godot's <c>render_mode</c> line. The legacy
/// <c>// v12-render-mode: unshaded, cull_disabled</c> comment still works for
/// programs created in code without framing, but the two must not disagree:
/// supplying both is an error.
/// </summary>
public static class GlslToGodotTranspiler
{
    public sealed class TranspileException : Exception
    {
        public TranspileException(string message, int line)
            : base($"V12 GLSL line {line}: {message}")
        {
            Line = line;
        }

        public int Line { get; }
    }

    private enum TokKind { White, LineComment, BlockComment, Preproc, Ident, Number, Symbol }

    private readonly record struct Tok(TokKind Kind, string Text, int Line);

    private enum Stage { Top, Vertex, Fragment, Helper }

    private static readonly HashSet<string> KnownRenderModes = new(StringComparer.Ordinal)
    {
        "blend_mix", "blend_add", "blend_sub", "blend_mul", "blend_premul_alpha",
        "depth_draw_opaque", "depth_draw_always", "depth_draw_never", "depth_prepass_alpha",
        "depth_test_disabled", "sss_mode_skin", "cull_back", "cull_front", "cull_disabled",
        "unshaded", "wireframe", "debug_shadow_splits", "diffuse_burley", "diffuse_lambert",
        "diffuse_lambert_wrap", "diffuse_toon", "specular_schlick_ggx", "specular_toon",
        "specular_disabled", "skip_vertex_transform", "world_vertex_coords",
        "ensure_correct_normals", "shadows_disabled", "ambient_light_disabled",
        "shadow_to_opacity", "vertex_lighting", "particle_trails", "alpha_to_coverage",
        "alpha_to_coverage_and_one", "fog_disabled",
    };

    private static readonly HashSet<string> StageBuiltIns = new(StringComparer.Ordinal)
    {
        "POSITION", "TEXCOORD", "NORMAL", "TANGENT", "BITANGENT", "COLOR", "EMISSION",
        "ALBEDO", "ALPHA", "METALNESS", "METALLIC", "ROUGHNESS", "SPECULAR", "OCCLUSION",
        "NORMAL_MAP", "MATRIX_MODEL", "MATRIX_NORMAL", "MATRIX_INV_VIEW",
        "MATRIX_VIEW_PROJECTION", "INSTANCE_POSITION", "INSTANCE_ROTATION",
        "INSTANCE_SCALE", "INSTANCE_COLOR", "INSTANCE_CUSTOM", "FRAME_INDEX", "JITTER_INDEX",
    };

    /// <summary>
    /// Translates one canonical V12 GLSL spatial shader to GDShader source.
    /// When <paramref name="framing"/> is supplied it becomes the emitted
    /// <c>render_mode</c> line and the legacy framing comment must not also
    /// be present.
    /// </summary>
    public static string Translate(string glslSource, ShaderFraming? framing = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(glslSource);

        var tokens = Tokenize(glslSource.TrimStart('\uFEFF'));
        var body = new StringBuilder(glslSource.Length + 64);
        string? renderModes = null;
        string? derivedModes = framing is { } f ? BuildRenderModes(f) : null;

        int depth = 0;
        string? activeFunction = null;
        string? candidateFunction = null;
        string? lastTopIdent = null;
        string? identBeforeLastTop = null;
        string? prevMeaningful = null;
        bool pendingSamplerHint = false;
        bool inStructDecl = false;
        bool hasVertex = false;
        bool hasFragment = false;

        Stage CurrentStage() =>
            activeFunction == "vertex" ? Stage.Vertex :
            activeFunction == "fragment" ? Stage.Fragment :
            activeFunction is not null || depth > 0 ? Stage.Helper : Stage.Top;

        int NextMeaningful(int from)
        {
            int i = from;
            while (i < tokens.Count && tokens[i].Kind is TokKind.White or TokKind.LineComment or TokKind.BlockComment)
                i++;
            return i;
        }

        void Fail(int line, string message) => throw new TranspileException(message, line);

        for (int ti = 0; ti < tokens.Count; ti++)
        {
            var tok = tokens[ti];
            switch (tok.Kind)
            {
                case TokKind.White:
                    body.Append(tok.Text);
                    continue;

                case TokKind.BlockComment:
                    body.Append(tok.Text);
                    continue;

                case TokKind.LineComment:
                {
                    string content = tok.Text.Substring(2).Trim();
                    const string marker = "v12-render-mode:";
                    if (content.StartsWith(marker, StringComparison.Ordinal))
                    {
                        if (framing is not null)
                            Fail(tok.Line, "shader carries structured framing and a legacy '// v12-render-mode:' comment; keep only the structured framing.");
                        if (renderModes is not null)
                            Fail(tok.Line, "duplicate '// v12-render-mode:' framing line.");
                        renderModes = content.Substring(marker.Length).Trim();
                        foreach (string mode in renderModes.Split(','))
                        {
                            string trimmed = mode.Trim();
                            if (trimmed.Length == 0 || !KnownRenderModes.Contains(trimmed))
                                Fail(tok.Line, $"'{trimmed}' is not a known Godot spatial render mode.");
                        }
                        continue; // framing comment becomes the render_mode line
                    }
                    body.Append(tok.Text);
                    continue;
                }

                case TokKind.Preproc:
                {
                    string text = tok.Text.Trim();
                    if (text.StartsWith("#version", StringComparison.Ordinal))
                        Fail(tok.Line, "canonical V12 GLSL is a surface dialect with no #version; remove strict-GLSL stage plumbing.");
                    if (text.StartsWith("#extension", StringComparison.Ordinal))
                        Fail(tok.Line, "#extension is not supported in canonical V12 GLSL.");
                    if (text.Contains("R3D_NO_AUTO_FETCH"))
                        Fail(tok.Line, "R3D material auto-fetch control (R3D_NO_AUTO_FETCH / FetchMaterial) has no Godot equivalent; sample textures through uniforms instead.");
                    if (text.StartsWith("#pragma", StringComparison.Ordinal) ||
                        text.StartsWith("#define R3D_", StringComparison.Ordinal) ||
                        text.StartsWith("#undef R3D_", StringComparison.Ordinal))
                        continue; // R3D-only pragmas/defines are dropped for Godot
                    body.Append(tok.Text);
                    continue;
                }

                case TokKind.Symbol:
                {
                    if (tok.Text == "(" && depth == 0 && activeFunction is null && lastTopIdent is not null)
                    {
                        candidateFunction = lastTopIdent;
                        if (candidateFunction is "vertex" or "fragment")
                        {
                            if (identBeforeLastTop != "void")
                                Fail(tok.Line, $"entry point must be declared as 'void {candidateFunction}()'.");
                        }
                        else if (candidateFunction is "light")
                        {
                            Fail(tok.Line, "light() has no R3D surface-shader equivalent and is not supported in canonical V12 GLSL v1.");
                        }
                        else if (candidateFunction == "main")
                        {
                            Fail(tok.Line, "strict GLSL main() is not canonical V12 GLSL; use void vertex() / void fragment() with surface built-ins.");
                        }
                    }
                    else if (tok.Text == "{" && depth == 0 && candidateFunction is not null)
                    {
                        activeFunction = candidateFunction;
                        if (activeFunction == "vertex") hasVertex = true;
                        if (activeFunction == "fragment") hasFragment = true;
                        candidateFunction = null;
                    }
                    else if (tok.Text == "{" && depth == 0)
                    {
                        candidateFunction = null;
                        inStructDecl = true;
                    }

                    if (tok.Text == ";" && depth == 0)
                    {
                        if (pendingSamplerHint)
                        {
                            body.Append(" : filter_linear, repeat_disable");
                            pendingSamplerHint = false;
                        }
                        candidateFunction = null;
                        lastTopIdent = null;
                        identBeforeLastTop = null;
                    }
                    else if (tok.Text == "," && depth == 0 && pendingSamplerHint)
                    {
                        body.Append(" : filter_linear, repeat_disable");
                    }

                    if (tok.Text == "{") depth++;
                    else if (tok.Text == "}")
                    {
                        depth--;
                        if (depth < 0)
                            Fail(tok.Line, "unbalanced braces.");
                        if (depth == 0)
                        {
                            activeFunction = null;
                            candidateFunction = null;
                            inStructDecl = false;
                            lastTopIdent = null;
                            identBeforeLastTop = null;
                        }
                    }

                    body.Append(tok.Text);
                    prevMeaningful = tok.Text;
                    continue;
                }

                case TokKind.Number:
                    body.Append(tok.Text);
                    prevMeaningful = tok.Text;
                    continue;

                case TokKind.Ident:
                {
                    if (inStructDecl)
                    {
                        // Field names are member names, not built-ins.
                        body.Append(tok.Text);
                        prevMeaningful = tok.Text;
                        continue;
                    }

                    bool member = prevMeaningful == ".";
                    var stage = CurrentStage();

                    if (!member)
                    {
                        switch (tok.Text)
                        {
                            case "gl_Position":
                            case "gl_FragColor":
                            case "gl_FragData":
                                Fail(tok.Line, $"'{tok.Text}' is strict GLSL plumbing; canonical V12 GLSL uses surface built-ins (POSITION writes the vertex, fragment outputs are ALBEDO/ALPHA/...).");
                                break;
                            case "shader_type":
                                Fail(tok.Line, "canonical V12 GLSL has no shader_type line; spatial is the only v1 shader type.");
                                break;
                            case "layout" when stage == Stage.Top && NextTextIsParen(tokens, ti):
                                Fail(tok.Line, "'layout(...)' qualifiers are strict GLSL; canonical V12 GLSL declares uniforms/varyings plainly.");
                                break;
                            case "in" when stage == Stage.Top && IsDeclStart(prevMeaningful):
                                Fail(tok.Line, "top-level 'in' declarations are strict GLSL; use 'varying' for vertex-to-fragment data.");
                                break;
                            case "out" when stage == Stage.Top && IsDeclStart(prevMeaningful):
                                Fail(tok.Line, "top-level 'out' declarations are strict GLSL; write ALBEDO/ALPHA/... in fragment() instead.");
                                break;
                            case "texture2D":
                                body.Append("texture");
                                prevMeaningful = "texture";
                                continue;
                        }

                        if (stage == Stage.Top)
                            HandleTopLevelIdent(tok.Text, tokens, ti, NextMeaningful, ref pendingSamplerHint, Fail);

                        string? renamed = RenameBuiltIn(tok.Text, stage, tokens, ti, Fail);
                        if (renamed is not null)
                        {
                            body.Append(renamed);
                            prevMeaningful = tok.Text;
                            continue;
                        }
                    }

                    if (depth == 0 && activeFunction is null && !member)
                    {
                        identBeforeLastTop = lastTopIdent;
                        lastTopIdent = tok.Text;
                    }

                    body.Append(tok.Text);
                    prevMeaningful = tok.Text;
                    continue;
                }
            }
        }

        if (depth != 0)
            Fail(1, "unbalanced braces.");
        if (!hasVertex && !hasFragment)
            Fail(1, "shader defines neither void vertex() nor void fragment().");

        var output = new StringBuilder(body.Length + 64);
        output.Append("shader_type spatial;\n");
        string? emittedModes = derivedModes ?? renderModes;
        if (!string.IsNullOrEmpty(emittedModes))
            output.Append("render_mode ").Append(emittedModes).Append(";\n");
        output.Append(body);
        return output.ToString();
    }

    /// <summary>
    /// Maps renderer-agnostic framing to Godot render modes. Only non-default
    /// pipeline state is emitted; <see cref="BlendMode.Cutout"/> has no Godot
    /// render-mode equivalent (alpha scissor is data, not pipeline state) and
    /// emits no blend token.
    /// </summary>
    private static string BuildRenderModes(in ShaderFraming framing)
    {
        var modes = new List<string>();
        switch (framing.Blend)
        {
            case BlendMode.Alpha: modes.Add("blend_mix"); break;
            case BlendMode.Additive: modes.Add("blend_add"); break;
            case BlendMode.Multiply: modes.Add("blend_mul"); break;
            case BlendMode.PremultipliedAlpha: modes.Add("blend_premul_alpha"); break;
        }
        if (!framing.DepthWrite)
            modes.Add("depth_draw_never");
        if (!framing.DepthTest)
            modes.Add("depth_test_disabled");
        switch (framing.Cull)
        {
            case CullMode.Front: modes.Add("cull_front"); break;
            case CullMode.None: modes.Add("cull_disabled"); break;
            case CullMode.Back: modes.Add("cull_back"); break;
        }
        if (!framing.Lit)
            modes.Add("unshaded");
        return string.Join(", ", modes);
    }

    private static bool IsDeclStart(string? prevMeaningful)
        => prevMeaningful is null or ";" or "}";

    private static bool NextTextIsParen(IReadOnlyList<Tok> tokens, int index)
    {
        int i = index + 1;
        while (i < tokens.Count && tokens[i].Kind is TokKind.White or TokKind.LineComment or TokKind.BlockComment)
            i++;
        return i < tokens.Count && tokens[i].Text == "(";
    }

    private static void HandleTopLevelIdent(
        string text,
        IReadOnlyList<Tok> tokens,
        int index,
        Func<int, int> nextMeaningful,
        ref bool pendingSamplerHint,
        Action<int, string> fail)
    {
        // `uniform sampler2D name;` -> Godot needs explicit hints. The hint is
        // injected by the caller when the terminating ';' (or a ',' in a
        // multi-declaration) is emitted.
        if (text != "uniform")
            return;

        int typeIndex = nextMeaningful(index + 1);
        if (typeIndex >= tokens.Count || tokens[typeIndex].Kind != TokKind.Ident)
            return;

        string type = tokens[typeIndex].Text;
        if (type is "sampler1D" or "sampler3D" or "samplerCube" or "sampler2DShadow" ||
            type.StartsWith("usampler", StringComparison.Ordinal) ||
            type.StartsWith("isampler", StringComparison.Ordinal))
        {
            fail(tokens[index].Line, $"sampler type '{type}' is not supported; canonical V12 GLSL v1 supports sampler2D only.");
        }
        if (type != "sampler2D")
            return;

        int nameIndex = nextMeaningful(typeIndex + 1);
        if (nameIndex >= tokens.Count || tokens[nameIndex].Kind != TokKind.Ident)
            return;

        int afterIndex = nextMeaningful(nameIndex + 1);
        if (afterIndex < tokens.Count && tokens[afterIndex].Text == ":")
            fail(tokens[afterIndex].Line, "Godot sampler hints do not belong in canonical GLSL; declare plain 'uniform sampler2D name;'.");
        if (afterIndex < tokens.Count && tokens[afterIndex].Text == "[")
            fail(tokens[afterIndex].Line, "sampler arrays are not supported in canonical V12 GLSL v1.");

        pendingSamplerHint = true;
    }

    private static string? RenameBuiltIn(
        string text,
        Stage stage,
        IReadOnlyList<Tok> tokens,
        int index,
        Action<int, string> fail)
    {
        int line = tokens[index].Line;

        switch (stage)
        {
            case Stage.Vertex:
                return text switch
                {
                    "POSITION" => "VERTEX",
                    "TEXCOORD" => "UV",
                    "NORMAL" => "NORMAL",
                    "COLOR" => "COLOR",
                    "TANGENT" => RenameTangent(tokens, index, line, fail),
                    "MATRIX_MODEL" => "MODEL_MATRIX",
                    "MATRIX_NORMAL" => "MODEL_NORMAL_MATRIX",
                    "MATRIX_INV_VIEW" => "INV_VIEW_MATRIX",
                    "MATRIX_VIEW_PROJECTION" => "(PROJECTION_MATRIX * VIEW_MATRIX)",
                    "INSTANCE_CUSTOM" => "INSTANCE_CUSTOM",
                    "TIME" => "TIME",
                    "EMISSION" or "INSTANCE_POSITION" or "INSTANCE_ROTATION" or
                    "INSTANCE_SCALE" or "INSTANCE_COLOR" or "FRAME_INDEX" =>
                        throw Unsupported(line, text, fail),
                    "ALBEDO" or "ALPHA" or "METALNESS" or "METALLIC" or "ROUGHNESS" or
                    "SPECULAR" or "OCCLUSION" or "NORMAL_MAP" or "BITANGENT" or "JITTER_INDEX" =>
                        throw WrongStage(line, text, "fragment", fail),
                    _ => null,
                };

            case Stage.Fragment:
                return text switch
                {
                    "TEXCOORD" => "UV",
                    // R3D fragment POSITION is world space; Godot fragment
                    // VERTEX is view space, so recover world position.
                    "POSITION" => "(INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz",
                    "NORMAL" => "NORMAL",
                    "TANGENT" => RenameTangent(tokens, index, line, fail),
                    "BITANGENT" => "BINORMAL",
                    "ALBEDO" => "ALBEDO",
                    "ALPHA" => "ALPHA",
                    "EMISSION" => "EMISSION",
                    "NORMAL_MAP" => "NORMAL_MAP",
                    "OCCLUSION" => "AO",
                    "ROUGHNESS" => "ROUGHNESS",
                    "METALNESS" => "METALLIC",
                    "SPECULAR" => "SPECULAR",
                    "TIME" => "TIME",
                    "COLOR" => throw new TranspileException(
                        "fragment COLOR is not a canonical built-in; pass vertex color through a varying.",
                        line),
                    "INSTANCE_POSITION" or "INSTANCE_ROTATION" or "INSTANCE_SCALE" or
                    "INSTANCE_COLOR" or "INSTANCE_CUSTOM" or "FRAME_INDEX" or "JITTER_INDEX" =>
                        throw Unsupported(line, text, fail),
                    "MATRIX_MODEL" or "MATRIX_NORMAL" or "MATRIX_INV_VIEW" or
                    "MATRIX_VIEW_PROJECTION" =>
                        throw WrongStage(line, text, "vertex", fail),
                    _ => null,
                };

            default:
                if (text == "TIME")
                    return "TIME";
                if (StageBuiltIns.Contains(text))
                    fail(line, $"'{text}' is a stage built-in and can only be used inside its entry point; pass it to helper functions as a parameter.");
                return null;
        }
    }

    private static string RenameTangent(IReadOnlyList<Tok> tokens, int index, int line, Action<int, string> fail)
    {
        int dot = NextMeaningfulIndex(tokens, index + 1);
        if (dot < tokens.Count && tokens[dot].Text == ".")
        {
            int memberIndex = NextMeaningfulIndex(tokens, dot + 1);
            if (memberIndex < tokens.Count && tokens[memberIndex].Kind == TokKind.Ident &&
                tokens[memberIndex].Text.StartsWith("w", StringComparison.Ordinal))
            {
                fail(line, "TANGENT.w handedness has no Godot equivalent (Godot splits tangent/bitangent); use BITANGENT/BINORMAL explicitly.");
            }
        }
        else if (dot < tokens.Count && tokens[dot].Text == "[")
        {
            int numIndex = NextMeaningfulIndex(tokens, dot + 1);
            if (numIndex < tokens.Count && tokens[numIndex].Text == "3")
                fail(line, "TANGENT[3] handedness has no Godot equivalent; use BITANGENT/BINORMAL explicitly.");
        }
        return "TANGENT";
    }

    private static int NextMeaningfulIndex(IReadOnlyList<Tok> tokens, int from)
    {
        int i = from;
        while (i < tokens.Count && tokens[i].Kind is TokKind.White or TokKind.LineComment or TokKind.BlockComment)
            i++;
        return i;
    }

    private static Exception Unsupported(int line, string text, Action<int, string> fail)
    {
        fail(line, $"'{text}' has no Godot spatial equivalent in canonical V12 GLSL v1.");
        return new InvalidOperationException("unreachable");
    }

    private static Exception WrongStage(int line, string text, string stage, Action<int, string> fail)
    {
        fail(line, $"'{text}' is a {stage}-stage built-in and cannot be used here.");
        return new InvalidOperationException("unreachable");
    }

    private static List<Tok> Tokenize(string source)
    {
        var tokens = new List<Tok>();
        int i = 0;
        int line = 1;
        bool lineOnlyWhite = true;

        while (i < source.Length)
        {
            char c = source[i];

            if (c == '\n')
            {
                tokens.Add(new Tok(TokKind.White, "\n", line));
                i++;
                line++;
                lineOnlyWhite = true;
                continue;
            }

            if (c is ' ' or '\t' or '\r')
            {
                int start = i;
                while (i < source.Length && source[i] is ' ' or '\t' or '\r')
                    i++;
                tokens.Add(new Tok(TokKind.White, source.Substring(start, i - start), line));
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                int start = i;
                while (i < source.Length && source[i] != '\n')
                    i++;
                tokens.Add(new Tok(TokKind.LineComment, source.Substring(start, i - start), line));
                lineOnlyWhite = false;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                int start = i;
                int startLine = line;
                i += 2;
                bool closed = false;
                while (i < source.Length)
                {
                    if (source[i] == '\n') line++;
                    if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed)
                    throw new TranspileException("unterminated block comment.", startLine);
                tokens.Add(new Tok(TokKind.BlockComment, source.Substring(start, i - start), startLine));
                lineOnlyWhite = false;
                continue;
            }

            if (c == '#' && lineOnlyWhite)
            {
                int start = i;
                while (i < source.Length && source[i] != '\n')
                    i++;
                tokens.Add(new Tok(TokKind.Preproc, source.Substring(start, i - start), line));
                lineOnlyWhite = false;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                    i++;
                tokens.Add(new Tok(TokKind.Ident, source.Substring(start, i - start), line));
                lineOnlyWhite = false;
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])))
            {
                int start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is '.' or '_'))
                    i++;
                tokens.Add(new Tok(TokKind.Number, source.Substring(start, i - start), line));
                lineOnlyWhite = false;
                continue;
            }

            tokens.Add(new Tok(TokKind.Symbol, c.ToString(), line));
            i++;
            lineOnlyWhite = false;
        }

        return tokens;
    }
}

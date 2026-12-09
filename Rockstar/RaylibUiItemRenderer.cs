using System;
using System.Collections.Generic;
using System.Numerics;
using Raylib_cs;
using V12.Rendering;
using RlColor = Raylib_cs.Color;
using RlTexture = Raylib_cs.Texture2D;

namespace Rockstar
{
    /// <summary>
    /// Draws the screen-space UI view as ordinary render-frame draw items. The
    /// engine already emitted positions, UVs, colours, textures and material
    /// parameters; this backend only binds them. It never reads Paper, a widget
    /// tree or a UI component.
    /// </summary>
    internal sealed class RaylibUiItemRenderer : IDisposable
    {
        private const string VertexShader = @"
#version 330
layout(location = 0) in vec3 vertexPosition;
layout(location = 1) in vec2 vertexTexCoord;
layout(location = 3) in vec4 vertexColor;

uniform vec2 viewportSize;

out vec2 fragPos;
out vec2 fragUV;
out vec4 fragColor;

void main()
{
    fragPos = vertexPosition.xy;
    fragUV = vertexTexCoord;
    fragColor = vertexColor;

    gl_Position = vec4(
        vertexPosition.x / viewportSize.x * 2.0 - 1.0,
        1.0 - vertexPosition.y / viewportSize.y * 2.0,
        0.0,
        1.0);
}
";

        private const string FragmentShader = @"
#version 330
in vec2 fragPos;
in vec2 fragUV;
in vec4 fragColor;

uniform sampler2D texture0;
uniform sampler2D fontTexture;

uniform vec4 scissorTransform;
uniform vec2 scissorTranslation;
uniform vec2 scissorExt;

uniform vec4 brushTransform;
uniform vec2 brushTranslation;
uniform int brushType;
uniform vec4 brushColor1;
uniform vec4 brushColor2;
uniform vec4 brushParams;
uniform vec2 brushParams2;

uniform vec4 textureTransform;
uniform vec2 textureTranslation;

uniform vec2 atlasTexelSize;
uniform float sdfPxRange;

out vec4 finalColor;

vec2 ApplyTransform(vec4 t, vec2 translation, vec2 p)
{
    return vec2(dot(t.xy, p), dot(t.zw, p)) + translation;
}

float BrushFactor(vec2 p)
{
    vec2 q = ApplyTransform(brushTransform, brushTranslation, p);

    if (brushType == 1)
    {
        vec2 start = brushParams.xy;
        vec2 dir = brushParams.zw - start;
        float len = length(dir);
        if (len < 0.001) return 0.0;
        return clamp(dot(q - start, dir) / (len * len), 0.0, 1.0);
    }

    if (brushType == 2)
    {
        return clamp(smoothstep(brushParams.z, brushParams.w, length(q - brushParams.xy)), 0.0, 1.0);
    }

    if (brushType == 3)
    {
        vec2 center = brushParams.xy;
        vec2 halfSize = brushParams.zw;
        float radius = brushParams2.x;
        float feather = brushParams2.y;
        if (halfSize.x < 0.001 || halfSize.y < 0.001) return 0.0;

        vec2 d = abs(q - center) - (halfSize - vec2(radius, radius));
        float dist = min(max(d.x, d.y), 0.0) + length(max(d, vec2(0.0))) - radius;
        return smoothstep(-feather * 0.5, feather * 0.5, dist);
    }

    return 0.0;
}

float ScissorMask(vec2 p)
{
    if (scissorExt.x < 0.0 || scissorExt.y < 0.0) return 1.0;
    vec2 smoothEdges = scissorExt - abs(ApplyTransform(scissorTransform, scissorTranslation, p));
    return clamp(smoothEdges.x, 0.0, 1.0) * clamp(smoothEdges.y, 0.0, 1.0);
}

float SdfScreenPxRange(vec2 uv)
{
    vec2 unitRange = vec2(sdfPxRange) * atlasTexelSize;
    vec2 screenTexSize = vec2(1.0) / max(fwidth(uv), vec2(0.00001));
    vec2 range = unitRange * screenTexSize;
    return max(min(range.x, range.y), 1.0);
}

void main()
{
    float mask = ScissorMask(fragPos);

    vec4 color = fragColor;
    if (brushType > 0)
        color = mix(brushColor1, brushColor2, vec4(BrushFactor(fragPos)));

    if (fragUV.x >= 2.0)
    {
        vec2 uv = fragUV - 2.0;
        float distance = texture(fontTexture, uv).x;
        float coverage = clamp(SdfScreenPxRange(uv) * (distance - 0.5) + 0.5, 0.0, 1.0);
        finalColor = color * coverage * mask;
        return;
    }

    float edgeAlpha = clamp(fragUV.x, 0.0, 1.0);
    vec4 fill = color * texture(texture0, ApplyTransform(textureTransform, textureTranslation, fragPos));
    finalColor = fill * edgeAlpha * mask;
}
";

        // Parameter indices are the fixed ones in V12.Rendering.BuiltInShaders,
        // which mirror the Paper UI shader reflection.
        private const int PScissorTransform = 0;
        private const int PScissorTranslation = 1;
        private const int PScissorExt = 2;
        private const int PBrushTransform = 3;
        private const int PBrushTranslation = 4;
        private const int PBrushType = 5;
        private const int PBrushColor1 = 6;
        private const int PBrushColor2 = 7;
        private const int PBrushParams = 8;
        private const int PBrushParams2 = 9;
        private const int PTextureTransform = 10;
        private const int PTextureTranslation = 11;
        private const int PAtlasTexelSize = 12;
        private const int PSdfPxRange = 13;

        private readonly Shader _shader;
        private readonly RlTexture _white;
        private readonly int _uViewportSize;
        private readonly int _uTexture0;
        private readonly int _uFontTexture;
        private readonly int _uScissorTransform;
        private readonly int _uScissorTranslation;
        private readonly int _uScissorExt;
        private readonly int _uBrushTransform;
        private readonly int _uBrushTranslation;
        private readonly int _uBrushType;
        private readonly int _uBrushColor1;
        private readonly int _uBrushColor2;
        private readonly int _uBrushParams;
        private readonly int _uBrushParams2;
        private readonly int _uTextureTransform;
        private readonly int _uTextureTranslation;
        private readonly int _uAtlasTexelSize;
        private readonly int _uSdfPxRange;

        public RaylibUiItemRenderer()
        {
            _shader = Raylib.LoadShaderFromMemory(VertexShader, FragmentShader);
            if (!Raylib.IsShaderValid(_shader))
                throw new InvalidOperationException("Failed to load the Rockstar UI item shader.");

            var image = Raylib.GenImageColor(1, 1, RlColor.White);
            _white = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);

            _uViewportSize = Raylib.GetShaderLocation(_shader, "viewportSize");
            _uTexture0 = Raylib.GetShaderLocation(_shader, "texture0");
            _uFontTexture = Raylib.GetShaderLocation(_shader, "fontTexture");
            _uScissorTransform = Raylib.GetShaderLocation(_shader, "scissorTransform");
            _uScissorTranslation = Raylib.GetShaderLocation(_shader, "scissorTranslation");
            _uScissorExt = Raylib.GetShaderLocation(_shader, "scissorExt");
            _uBrushTransform = Raylib.GetShaderLocation(_shader, "brushTransform");
            _uBrushTranslation = Raylib.GetShaderLocation(_shader, "brushTranslation");
            _uBrushType = Raylib.GetShaderLocation(_shader, "brushType");
            _uBrushColor1 = Raylib.GetShaderLocation(_shader, "brushColor1");
            _uBrushColor2 = Raylib.GetShaderLocation(_shader, "brushColor2");
            _uBrushParams = Raylib.GetShaderLocation(_shader, "brushParams");
            _uBrushParams2 = Raylib.GetShaderLocation(_shader, "brushParams2");
            _uTextureTransform = Raylib.GetShaderLocation(_shader, "textureTransform");
            _uTextureTranslation = Raylib.GetShaderLocation(_shader, "textureTranslation");
            _uAtlasTexelSize = Raylib.GetShaderLocation(_shader, "atlasTexelSize");
            _uSdfPxRange = Raylib.GetShaderLocation(_shader, "sdfPxRange");
        }

        public void Draw(in RenderFrame frame, in RenderView view, R3DRenderer renderer)
        {
            if (view.Viewport.Width <= 0f || view.Viewport.Height <= 0f)
                return;

            var items = new List<(DrawItem Item, int Order)>();
            int order = 0;
            foreach (var item in frame.Items.Span)
            {
                if (!item.Active || item.ViewId != view.Id)
                    continue;

                items.Add((item, order++));
            }

            if (items.Count == 0)
                return;

            items.Sort((a, b) =>
            {
                int byKey = a.Item.SortKey.CompareTo(b.Item.SortKey);
                return byKey != 0 ? byKey : a.Order.CompareTo(b.Order);
            });

            float width = view.Viewport.Width;
            float height = view.Viewport.Height;

            Rlgl.SetBlendMode(Raylib_cs.BlendMode.AlphaPremultiply);
            Rlgl.DisableDepthTest();
            Rlgl.DisableBackfaceCulling();

            Raylib.SetShaderValue(_shader, _uViewportSize, new[] { width, height }, ShaderUniformDataType.Vec2);

            foreach (var (item, _) in items)
            {
                if (!renderer.TryGetGeometry(item.Mesh, out var geometry) || !geometry.IsDrawable)
                    continue;
                if (!renderer.TryGetMaterialDesc(item.Material, out var material))
                    continue;

                var texture = renderer.GetTextureForMaterial(material, 0) ?? _white;
                var font = renderer.GetTextureForMaterial(material, 1) ?? _white;

                Raylib.BeginShaderMode(_shader);
                Rlgl.Begin(DrawMode.Triangles);
                Rlgl.SetTexture(texture.Id);
                Raylib.SetShaderValueTexture(_shader, _uFontTexture, font);

                ApplyUniforms(material);

                for (int i = 0; i + 2 < geometry.Indices.Length; i += 3)
                {
                    int i0 = (int)geometry.Indices[i];
                    int i1 = (int)geometry.Indices[i + 1];
                    int i2 = (int)geometry.Indices[i + 2];
                    if ((uint)i0 >= (uint)geometry.Positions.Length
                        || (uint)i1 >= (uint)geometry.Positions.Length
                        || (uint)i2 >= (uint)geometry.Positions.Length)
                        continue;

                    EmitVertex(geometry, i0, width, height);
                    EmitVertex(geometry, i1, width, height);
                    EmitVertex(geometry, i2, width, height);
                }

                Rlgl.End();
                Rlgl.DrawRenderBatchActive();
                Raylib.EndShaderMode();
            }

            Rlgl.SetTexture(0);
            Rlgl.EnableDepthTest();
            Rlgl.EnableBackfaceCulling();
            Rlgl.SetBlendMode(Raylib_cs.BlendMode.Alpha);
        }

        private void ApplyUniforms(in MaterialDesc material)
        {
            var v4 = GetVector4(material, PScissorTransform, new Vector4(1f, 0f, 0f, 1f));
            Raylib.SetShaderValue(_shader, _uScissorTransform, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            var v2 = GetVector2(material, PScissorTranslation, Vector2.Zero);
            Raylib.SetShaderValue(_shader, _uScissorTranslation, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            v2 = GetVector2(material, PScissorExt, new Vector2(-1f, -1f));
            Raylib.SetShaderValue(_shader, _uScissorExt, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            v4 = GetVector4(material, PBrushTransform, new Vector4(1f, 0f, 0f, 1f));
            Raylib.SetShaderValue(_shader, _uBrushTransform, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            v2 = GetVector2(material, PBrushTranslation, Vector2.Zero);
            Raylib.SetShaderValue(_shader, _uBrushTranslation, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            Raylib.SetShaderValue(_shader, _uBrushType, GetInt(material, PBrushType), ShaderUniformDataType.Int);

            v4 = GetVector4(material, PBrushColor1, Vector4.One);
            Raylib.SetShaderValue(_shader, _uBrushColor1, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            v4 = GetVector4(material, PBrushColor2, Vector4.One);
            Raylib.SetShaderValue(_shader, _uBrushColor2, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            v4 = GetVector4(material, PBrushParams, Vector4.Zero);
            Raylib.SetShaderValue(_shader, _uBrushParams, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            v2 = GetVector2(material, PBrushParams2, Vector2.Zero);
            Raylib.SetShaderValue(_shader, _uBrushParams2, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            v4 = GetVector4(material, PTextureTransform, new Vector4(1f, 0f, 0f, 1f));
            Raylib.SetShaderValue(_shader, _uTextureTransform, new[] { v4.X, v4.Y, v4.Z, v4.W }, ShaderUniformDataType.Vec4);

            v2 = GetVector2(material, PTextureTranslation, Vector2.Zero);
            Raylib.SetShaderValue(_shader, _uTextureTranslation, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            v2 = GetVector2(material, PAtlasTexelSize, new Vector2(1f / 1024f, 1f / 1024f));
            Raylib.SetShaderValue(_shader, _uAtlasTexelSize, new[] { v2.X, v2.Y }, ShaderUniformDataType.Vec2);

            Raylib.SetShaderValue(
                _shader,
                _uSdfPxRange,
                GetFloat(material, PSdfPxRange, 4f),
                ShaderUniformDataType.Float);
        }

        private static void EmitVertex(in MeshGeometry geometry, int index, float width, float height)
        {
            var p = geometry.Positions[index];
            var uv = index < geometry.Uvs.Length ? geometry.Uvs[index] : Vector2.Zero;
            var c = index < geometry.Colors.Length ? geometry.Colors[index] : Vector4.One;

            Rlgl.Color4ub(ToByte(c.X), ToByte(c.Y), ToByte(c.Z), ToByte(c.W));
            Rlgl.TexCoord2f(uv.X, uv.Y);
            Rlgl.Vertex3f(p.X + width * 0.5f, height * 0.5f - p.Y, 0f);
        }

        private static MaterialValue Parameter(in MaterialDesc material, int index)
        {
            if (index < 0 || index >= material.Parameters.Length)
                return default;
            return material.Parameters.Span[index];
        }

        private static Vector4 GetVector4(in MaterialDesc material, int index, Vector4 fallback)
        {
            var value = Parameter(material, index);
            return value.Kind == MaterialValueKind.Vector4 ? value.Vector4Value : fallback;
        }

        private static Vector2 GetVector2(in MaterialDesc material, int index, Vector2 fallback)
        {
            var value = Parameter(material, index);
            return value.Kind == MaterialValueKind.Vector2 ? value.Vector2Value : fallback;
        }

        private static int GetInt(in MaterialDesc material, int index)
        {
            var value = Parameter(material, index);
            return value.Kind == MaterialValueKind.Int ? value.IntValue : 0;
        }

        private static float GetFloat(in MaterialDesc material, int index, float fallback)
        {
            var value = Parameter(material, index);
            return value.Kind == MaterialValueKind.Float ? value.FloatValue : fallback;
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

        public void Dispose()
        {
            if (Raylib.IsTextureValid(_white))
                Raylib.UnloadTexture(_white);
            if (Raylib.IsShaderValid(_shader))
                Raylib.UnloadShader(_shader);
        }
    }
}

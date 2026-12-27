// V12 Simulation - procedural sky dome.
//
// Drawn on a camera-following, world-axis-aligned sphere. The sphere's
// model-space position direction is the sky direction, so the shader needs no
// UVs and has no pole seams. All colour is linear RGB.
//
// Uniforms are fed by SkyDomeComponent through MaterialComponent:
//   tint.rgb        horizon colour
//   tint.a          unused (1)
//   emission.rgb    sun colour (white by day, warm at the horizon)
//   emissionEnergy  sky exposure
//   roughness       twilight strength, 0..1 (1 at the horizon)
//   metallic        star visibility, 1 at night and 0 in daylight
//   uvOffset.xy     sun azimuth, sun elevation (radians)
//   uvScale.xy      star rotation about the pole (radians), pole elevation (radians)

uniform vec4 tint = vec4(0.55, 0.72, 0.92, 1.0);
uniform vec3 emission = vec3(1.0, 0.97, 0.92);
uniform float emissionEnergy = 1.0;
uniform float roughness = 0.0;
uniform float metallic = 0.0;
uniform vec2 uvScale = vec2(0.0, 0.6109);
uniform vec2 uvOffset = vec2(0.0, 1.0);

varying vec3 vSkyDir;

// Precision-safe hashes: the classic sin(dot(...)) hash loses precision and
// shows artefacts on mobile/mediump GPUs. These stay well-behaved in [0, 1].
float hash13(vec3 p)
{
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float hash12(vec2 p)
{
    vec3 p3 = fract(vec3(p.x, p.y, p.x) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

vec2 hash22(vec2 p)
{
    vec3 p3 = fract(vec3(p.x, p.y, p.x) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

vec3 hash33(vec3 p)
{
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.xxy + p.yxx) * p.zyx);
}

// Domain rotations between fbm octaves break the cubic lattice alignment that
// makes plain 3D value noise read as blocky cells on the sky.
vec3 rotateOctaveA(vec3 p)
{
    return vec3(0.6749 * p.x + 0.7379 * p.z,
                p.y,
               -0.7379 * p.x + 0.6749 * p.z);
}

vec3 rotateOctaveB(vec3 p)
{
    return vec3(p.x,
                0.5403 * p.y - 0.8415 * p.z,
                0.8415 * p.y + 0.5403 * p.z);
}

// 3D gradient (Perlin) noise with quintic fade - continuous and rounded, with
// no flat value-noise cells.
float gradientNoise3(vec3 p)
{
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float n000 = dot(hash33(i + vec3(0.0, 0.0, 0.0)) * 2.0 - 1.0, f - vec3(0.0, 0.0, 0.0));
    float n100 = dot(hash33(i + vec3(1.0, 0.0, 0.0)) * 2.0 - 1.0, f - vec3(1.0, 0.0, 0.0));
    float n010 = dot(hash33(i + vec3(0.0, 1.0, 0.0)) * 2.0 - 1.0, f - vec3(0.0, 1.0, 0.0));
    float n110 = dot(hash33(i + vec3(1.0, 1.0, 0.0)) * 2.0 - 1.0, f - vec3(1.0, 1.0, 0.0));
    float n001 = dot(hash33(i + vec3(0.0, 0.0, 1.0)) * 2.0 - 1.0, f - vec3(0.0, 0.0, 1.0));
    float n101 = dot(hash33(i + vec3(1.0, 0.0, 1.0)) * 2.0 - 1.0, f - vec3(1.0, 0.0, 1.0));
    float n011 = dot(hash33(i + vec3(0.0, 1.0, 1.0)) * 2.0 - 1.0, f - vec3(0.0, 1.0, 1.0));
    float n111 = dot(hash33(i + vec3(1.0, 1.0, 1.0)) * 2.0 - 1.0, f - vec3(1.0, 1.0, 1.0));

    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    return mix(mix(nx00, nx10, u.y), mix(nx01, nx11, u.y), u.z) * 1.35;
}

float fbm3(vec3 p)
{
    float sum = 0.0;
    float amp = 0.55;
    for (int i = 0; i < 4; i++)
    {
        sum += amp * (gradientNoise3(p) * 0.5 + 0.5);
        p = rotateOctaveB(rotateOctaveA(p)) * 2.03 + vec3(7.1, 3.3, 11.7);
        amp *= 0.5;
    }
    return clamp(sum / 1.03125, 0.0, 1.0);
}

vec3 rotateAround(vec3 v, vec3 axis, float angle)
{
    float c = cos(angle);
    float s = sin(angle);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
}

vec3 sunDirection()
{
    float ce = cos(uvOffset.y);
    return vec3(ce * sin(uvOffset.x), sin(uvOffset.y), -ce * cos(uvOffset.x));
}

vec3 celestialPole()
{
    float elevation = uvScale.y;
    return normalize(vec3(0.0, sin(elevation), -cos(elevation)));
}

// One layer of point stars across the six cube faces of the sky.
vec3 starLayer(vec3 dir, float grid, float density, float size, float seed, float time)
{
    vec3 a = abs(dir);
    vec2 uv;
    float face;

    if (a.x >= a.y && a.x >= a.z)
    {
        uv = dir.yz / max(a.x, 1e-4);
        face = dir.x > 0.0 ? 0.0 : 1.0;
    }
    else if (a.y >= a.z)
    {
        uv = dir.xz / max(a.y, 1e-4);
        face = dir.y > 0.0 ? 2.0 : 3.0;
    }
    else
    {
        uv = dir.xy / max(a.z, 1e-4);
        face = dir.z > 0.0 ? 4.0 : 5.0;
    }

    vec2 g = (uv * 0.5 + 0.5) * grid + vec2(face * 37.0 + seed, face * 17.0 + seed * 0.7);
    vec2 cell = floor(g);
    vec2 f = fract(g);

    float h = hash12(cell + vec2(face * 11.3 + seed, face * 5.7 - seed));
    float exists = step(1.0 - density, h);
    vec2 offset = hash22(cell * 1.13 + vec2(face + seed, face * 0.7 - seed));

    float d = length(f - (vec2(0.18) + 0.64 * offset));
    float radius = size * (0.5 + 0.75 * hash13(vec3(cell, h * 73.1 + seed)));
    float core = smoothstep(radius, 0.0, d);
    float brightness = 0.55 + 0.9 * hash13(vec3(cell * 0.37, face * 3.0 + h * 41.7 + seed));
    float twinkle = 0.78 + 0.22 * sin(time * (1.2 + 3.5 * h) + h * 97.0 + face);

    // Most stars are blue-white; roughly a quarter are warm amber/orange.
    float warm = smoothstep(0.58, 0.94, hash13(vec3(cell.x * 0.53 + seed, cell.y * 0.53 - seed, face * 2.7 + h * 91.0)));
    vec3 starTint = mix(vec3(0.70, 0.83, 1.00), vec3(1.00, 0.74, 0.46), warm);

    return starTint * (exists * core * brightness * twinkle);
}

// 4 sets of stars cus it looks cool.
vec3 starField(vec3 dir, float time)
{
    vec3 stars = vec3(0.0);
    stars += starLayer(dir, 46.0, 0.10, 0.11, 1.7, time) * 1.25;
    stars += starLayer(dir, 78.0, 0.09, 0.09, 5.3, time) * 0.75;
    stars += starLayer(dir, 130.0, 0.08, 0.08, 9.1, time) * 0.45;
    stars += starLayer(dir, 130.0, 0.08, 0.08, 9.1, time) * 0.25;
    return stars;
}

// The Milky Way: a vivid, multi-colour band around a fixed great circle in
// the star frame. Rotated gradient-noise octaves drive the clouds, dust lanes
// and colour drift: a gold/amber galactic core, hot magenta and rose nebulae,
// violet and indigo wings, and cyan/teal outer haze.
vec3 galaxyColour(vec3 starDir, float time)
{
    vec3 galacticPole = normalize(vec3(0.46, 0.62, -0.63));
    float latitude = dot(starDir, galacticPole);
    float wide = exp(-latitude * latitude * 6.5);
    float core = exp(-latitude * latitude * 28.0);
    float halo = exp(-latitude * latitude * 2.2);

    float detail = fbm3(starDir * 3.2 + vec3(1.3, 0.7, 2.1));
    float lanes = fbm3(starDir * 6.4 + vec3(0.31 * time * 0.05, 2.2, 0.7));
    float drift = fbm3(starDir * 1.9 + vec3(5.2, 3.8, 1.1));
    float hue = fbm3(starDir * 2.4 + vec3(9.3, 2.4, 5.7));
    float mosaic = fbm3(starDir * 4.1 + vec3(3.7, 8.9, 2.6));
    float dust = smoothstep(0.30, 0.70, detail);
    float fine = smoothstep(0.46, 0.80, lanes);
    float rift = smoothstep(0.52, 0.76, lanes) * smoothstep(0.22, 0.02, abs(latitude));

    vec3 indigo = vec3(0.12, 0.18, 0.75);
    vec3 violet = vec3(0.30, 0.12, 0.72);
    vec3 magenta = vec3(0.95, 0.14, 0.58);
    vec3 rose = vec3(1.00, 0.34, 0.42);
    vec3 amber = vec3(1.00, 0.58, 0.16);
    vec3 gold = vec3(1.00, 0.86, 0.46);
    vec3 cyan = vec3(0.10, 0.72, 0.95);
    vec3 teal = vec3(0.05, 0.62, 0.58);

    vec3 base = mix(indigo, violet, smoothstep(0.15, 0.75, drift));
    base = mix(base, magenta, smoothstep(0.42, 0.86, hue) * 0.85);
    base = mix(base, rose, smoothstep(0.55, 0.92, mosaic) * 0.55);
    base = mix(base, teal, halo * (1.0 - core) * smoothstep(0.45, 0.88, 1.0 - hue) * 0.70);
    base = mix(base, cyan, wide * (1.0 - core) * smoothstep(0.50, 0.92, mosaic) * 0.75);
    base = mix(base, amber, core * (0.55 + 0.45 * detail));
    base = mix(base, gold, core * (0.30 + 0.70 * fine));
    base = mix(base, magenta, fine * (1.0 - core) * 0.55);

    float knots = smoothstep(0.42, 0.80, detail * 0.65 + fine * 0.5);
    float density = wide * (0.26 + 0.62 * dust)
                    + core * (0.32 + 0.42 * detail)
                    + knots * wide * 0.24
                    - rift * 0.55 * wide;
    vec3 col = base * clamp(density, 0.0, 0.85) * 1.28;

    // Lift saturation a touch while keeping the core luminous.
    float luma = dot(col, vec3(0.2126, 0.7152, 0.0722));
    col = mix(vec3(luma), col, 1.18);
    return clamp(col, 0.0, 1.0);
}

void vertex()
{
    vSkyDir = normalize(POSITION);
}

void fragment()
{
    vec3 dir = normalize(vSkyDir);
    vec3 sun = sunDirection();
    float starVisibility = clamp(metallic, 0.0, 1.0);
    float day = 1.0 - starVisibility;
    float time = TIME;

    // --- Night: stars and galaxy rotate about the celestial pole ---------
    vec3 pole = celestialPole();
    vec3 starDir = rotateAround(dir, pole, -uvScale.x);

    float up = clamp(dir.y, 0.0, 1.0);
    vec3 nightBase = vec3(0.0035, 0.006, 0.014) + vec3(0.010, 0.016, 0.030) * pow(1.0 - up, 3.0);

    vec3 stars = starField(starDir, time);
    vec3 galaxy = galaxyColour(starDir, time);

    // Atmosphere extinguishes stars toward the horizon.
    float starFade = smoothstep(-0.02, 0.16, dir.y);
    vec3 night = nightBase + (stars * 1.35 + galaxy * 1.18) * starFade;

    // --- Day: gradient sky, horizon haze, sunset band, sun disc ----------
    vec3 horizonColour = tint.rgb;
    vec3 zenithColour = tint.rgb * vec3(0.07, 0.21, 0.66);
    vec3 daySky = mix(horizonColour, zenithColour, pow(up, 0.42));
    daySky = mix(daySky, horizonColour * 1.05, pow(1.0 - up, 6.0) * 0.42);

    float sd = dot(dir, sun);
    float sunAbove = smoothstep(-0.09, 0.02, sun.y);

    // Warm band hugging the horizon on the sun's side at dawn and dusk.
    vec3 flatDir = normalize(vec3(dir.x, 0.0001, dir.z));
    vec3 flatSun = normalize(vec3(sun.x, 0.0001, sun.z));
    float side = clamp(dot(flatDir, flatSun), 0.0, 1.0);
    float horizonBand = pow(1.0 - up, 7.0);
    daySky += emission.rgb * horizonBand * (0.10 + 0.90 * pow(side, 3.0)) * roughness * 1.35;

    // Solar glare and the disc (~0.5 degree radius).
    float glow = pow(max(sd, 0.0), 220.0) * 0.5 + pow(max(sd, 0.0), 20.0) * 0.10;
    daySky += emission.rgb * glow * sunAbove;
    float disc = smoothstep(0.999950, 0.999965, sd);
    daySky += emission.rgb * disc * 9.0 * sunAbove;

    vec3 colour = mix(night, daySky, day) * emissionEnergy;
    ALBEDO = clamp(colour, 0.0, 1.0);
}

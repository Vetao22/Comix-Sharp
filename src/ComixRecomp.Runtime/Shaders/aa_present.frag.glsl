#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uUpscaledTex;
uniform sampler2D uBloomTex;

uniform vec2 uTexSize;
uniform int uAaMode;        // 0=None, 1=FXAA, 2=SMAA-like directional edge AA
uniform int uBloomEnabled;

float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

vec3 sampleScene(sampler2D tex, vec2 uv)
{
    if (uAaMode == 0)
        return texture(tex, uv).rgb;

    vec2 px = 1.0 / uTexSize;
    vec3 rgbNW = texture(tex, uv + vec2(-1.0, -1.0) * px).rgb;
    vec3 rgbNE = texture(tex, uv + vec2( 1.0, -1.0) * px).rgb;
    vec3 rgbSW = texture(tex, uv + vec2(-1.0,  1.0) * px).rgb;
    vec3 rgbSE = texture(tex, uv + vec2( 1.0,  1.0) * px).rgb;
    vec3 rgbM  = texture(tex, uv).rgb;

    float lNW = lum(rgbNW), lNE = lum(rgbNE), lSW = lum(rgbSW), lSE = lum(rgbSE), lM = lum(rgbM);
    float lMin = min(lM, min(min(lNW, lNE), min(lSW, lSE)));
    float lMax = max(lM, max(max(lNW, lNE), max(lSW, lSE)));
    if (lMax - lMin < max(0.04, lMax * 0.12)) return rgbM;

    vec2 dir;
    dir.x = -((lNW + lNE) - (lSW + lSE));
    dir.y =  ((lNW + lSW) - (lNE + lSE));
    float dirReduce = max((lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
    float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
    dir = clamp(dir * rcpDirMin, vec2(-8.0), vec2(8.0)) * px;

    vec3 rgbA = 0.5 * (texture(tex, uv + dir * (1.0 / 3.0 - 0.5)).rgb +
                       texture(tex, uv + dir * (2.0 / 3.0 - 0.5)).rgb);
    vec3 rgbB = rgbA * 0.5 + 0.25 * (texture(tex, uv + dir * -0.5).rgb +
                                     texture(tex, uv + dir *  0.5).rgb);
    float lB = lum(rgbB);
    vec3 fx = (lB < lMin || lB > lMax) ? rgbA : rgbB;

    if (uAaMode == 1) return fx;

    vec3 l = texture(tex, uv - vec2(px.x, 0.0)).rgb;
    vec3 r = texture(tex, uv + vec2(px.x, 0.0)).rgb;
    vec3 u = texture(tex, uv - vec2(0.0, px.y)).rgb;
    vec3 d = texture(tex, uv + vec2(0.0, px.y)).rgb;
    float dH = abs(lum(l) - lum(r));
    float dV = abs(lum(u) - lum(d));
    if (max(dH, dV) < 0.06) return fx;

    vec2 stepDir = (dH > dV) ? vec2(0.0, px.y) : vec2(px.x, 0.0);
    vec3 n1 = texture(tex, uv - stepDir * 0.5).rgb;
    vec3 n2 = texture(tex, uv + stepDir * 0.5).rgb;
    return mix(fx, 0.5 * (n1 + n2), 0.35);
}

void main()
{
    float layerVal = texture(uUpscaledTex, vUv).a;
    bool isHud = (layerVal > 0.68 && layerVal < 0.82);
    vec3 col = isHud ? texture(uUpscaledTex, vUv).rgb : sampleScene(uUpscaledTex, vUv);

    if (uBloomEnabled != 0 && !isHud)
    {
        vec3 bloom = texture(uBloomTex, vUv).rgb;
        col = 1.0 - (1.0 - col) * (1.0 - clamp(bloom * 0.72, 0.0, 0.85));
    }

    FragColor = vec4(clamp(col, 0.0, 1.0), 1.0);
}

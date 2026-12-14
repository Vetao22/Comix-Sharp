#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uSourceTex;
uniform vec2 uSrcSize;
uniform vec2 uDstSize;
uniform int uFilter;        // 0=Nearest, 1=SharpBilinear, 2=Xbr, 3=ScaleFx, 4=Mmpx
uniform int uRemaster;
uniform float uSaturation;
uniform float uInkStrength;
uniform float uScanlineIntensity;
uniform int uVectorInk;

float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
float colorDist(vec3 a, vec3 b) { vec3 d = abs(a - b); return d.r * 2.0 + d.g * 3.0 + d.b; }
vec3 samplePx(vec2 p) { return texture(uSourceTex, (floor(p) + 0.5) / uSrcSize).rgb; }

float saturationOf(vec3 c)
{
    float mx = max(c.r, max(c.g, c.b));
    float mn = min(c.r, min(c.g, c.b));
    return (mx - mn) / max(mx, 0.001);
}

vec3 sharpBilinear(vec2 uv)
{
    vec2 texel = uv * uSrcSize;
    vec2 f = fract(texel - 0.5);
    vec2 scale = max(uDstSize / uSrcSize, vec2(1.0));
    vec2 region = clamp(0.5 / scale, 0.0, 0.5);
    vec2 s = clamp((f - 0.5) / (2.0 * region) + 0.5, 0.0, 1.0);
    vec2 target = (floor(texel - 0.5) + s + 0.5) / uSrcSize;
    return texture(uSourceTex, target).rgb;
}

vec3 xbrEdge(vec2 uv)
{
    vec2 p = uv * uSrcSize - 0.5;
    vec2 fp = fract(p);
    vec2 base = floor(p);

    vec3 E = samplePx(base);
    vec3 A = samplePx(base + vec2(-1, -1));
    vec3 B = samplePx(base + vec2( 0, -1));
    vec3 C = samplePx(base + vec2( 1, -1));
    vec3 D = samplePx(base + vec2(-1,  0));
    vec3 F = samplePx(base + vec2( 1,  0));
    vec3 G = samplePx(base + vec2(-1,  1));
    vec3 H = samplePx(base + vec2( 0,  1));
    vec3 I = samplePx(base + vec2( 1,  1));

    float dDF = colorDist(D, F);
    float dBH = colorDist(B, H);
    vec3 res = E;

    if (fp.x < 0.5 && fp.y < 0.5)
    {
        if (colorDist(B, D) < 0.25 && colorDist(E, A) > 0.15 && colorDist(E, B) > 0.15 && (fp.x + fp.y) < 0.65)
            res = mix(E, 0.5 * (B + D), smoothstep(0.65, 0.15, fp.x + fp.y));
    }
    else if (fp.x >= 0.5 && fp.y < 0.5)
    {
        float k = (1.0 - fp.x) + fp.y;
        if (colorDist(B, F) < 0.25 && colorDist(E, C) > 0.15 && colorDist(E, B) > 0.15 && k < 0.65)
            res = mix(E, 0.5 * (B + F), smoothstep(0.65, 0.15, k));
    }
    else if (fp.x < 0.5 && fp.y >= 0.5)
    {
        float k = fp.x + (1.0 - fp.y);
        if (colorDist(H, D) < 0.25 && colorDist(E, G) > 0.15 && colorDist(E, H) > 0.15 && k < 0.65)
            res = mix(E, 0.5 * (H + D), smoothstep(0.65, 0.15, k));
    }
    else
    {
        float k = (1.0 - fp.x) + (1.0 - fp.y);
        if (colorDist(H, F) < 0.25 && colorDist(E, I) > 0.15 && colorDist(E, H) > 0.15 && k < 0.65)
            res = mix(E, 0.5 * (H + F), smoothstep(0.65, 0.15, k));
    }

    if (uFilter == 3)
    {
        vec3 crossAvg = 0.25 * (B + D + F + H);
        float edge = clamp(abs(dDF - dBH) * 0.6, 0.0, 0.25);
        res = mix(res, crossAvg, edge * 0.22);
    }
    else if (uFilter == 4)
    {
        if (colorDist(B, H) < 0.05 && colorDist(D, F) < 0.05 && colorDist(E, B) > 0.3)
            res = E;
    }

    return res;
}

void main()
{
    vec2 centerUv = (floor(vUv * uSrcSize) + 0.5) / uSrcSize;
    float centerLayer = texture(uSourceTex, centerUv).a;
    bool isHud = (centerLayer > 0.68 && centerLayer < 0.82);

    vec3 col;
    if (uFilter == 0)
        col = samplePx(vUv * uSrcSize);
    else if (uFilter == 1)
        col = sharpBilinear(vUv);
    else
        col = xbrEdge(vUv);

    if (uRemaster != 0 && !isHud)
    {
        vec2 px = 1.0 / uSrcSize;
        if (uVectorInk != 0)
        {
            // Sub-texel adaptive vector silhouette outline + internal linework reinforcement
            vec2 eps = px * 0.42;
            float spL  = smoothstep(0.84, 0.96, texture(uSourceTex, vUv - vec2(eps.x, 0.0)).a);
            float spR  = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(eps.x, 0.0)).a);
            float spU  = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(0.0, eps.y)).a);
            float spD  = smoothstep(0.84, 0.96, texture(uSourceTex, vUv - vec2(0.0, eps.y)).a);
            float spTL = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(-eps.x, eps.y)).a);
            float spBR = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(eps.x, -eps.y)).a);
            float spTR = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(eps.x, eps.y)).a);
            float spBL = smoothstep(0.84, 0.96, texture(uSourceTex, vUv + vec2(-eps.x, -eps.y)).a);

            vec3 cL = texture(uSourceTex, vUv - vec2(px.x * 0.5, 0.0)).rgb;
            vec3 cR = texture(uSourceTex, vUv + vec2(px.x * 0.5, 0.0)).rgb;
            vec3 cU = texture(uSourceTex, vUv + vec2(0.0, px.y * 0.5)).rgb;
            vec3 cD = texture(uSourceTex, vUv - vec2(0.0, px.y * 0.5)).rgb;
            float colGrad = colorDist(cL, cR) + colorDist(cU, cD);
            float lumGrad = abs(lum(cL) - lum(cR)) + abs(lum(cU) - lum(cD));

            float silGrad = max(abs(spL - spR), abs(spU - spD)) + 0.5 * (abs(spTL - spBR) + abs(spTR - spBL));
            float visibleEdge = smoothstep(0.08, 0.30, colGrad);
            float silEdge = smoothstep(0.18, 0.62, silGrad) * visibleEdge;

            float innerEdge = (centerLayer > 0.88)
                ? smoothstep(0.20, 0.65, lumGrad) * 0.55
                : smoothstep(0.24, 0.70, lumGrad) * 0.20;
            float inkAmt = clamp(max(silEdge * 0.85, innerEdge) * clamp(uInkStrength, 0.0, 1.0), 0.0, 0.92);
            vec3 inked = mix(col, vec3(0.03, 0.025, 0.045), inkAmt);
            col = min(col, inked);
        }
        else
        {
            float lL = lum(texture(uSourceTex, vUv - vec2(px.x, 0.0)).rgb);
            float lR = lum(texture(uSourceTex, vUv + vec2(px.x, 0.0)).rgb);
            float lU = lum(texture(uSourceTex, vUv - vec2(0.0, px.y)).rgb);
            float lD = lum(texture(uSourceTex, vUv + vec2(0.0, px.y)).rgb);
            float grad = abs(lL - lR) + abs(lU - lD);
            float ink = smoothstep(0.18, 0.65, grad) * clamp(uInkStrength, 0.0, 1.0);
            col *= (1.0 - ink * 0.32);
        }

        float g = lum(col);
        col = clamp(mix(vec3(g), col, uSaturation), 0.0, 1.0);
    }

    if (uScanlineIntensity > 0.001)
    {
        float line = sin(vUv.y * uSrcSize.y * 3.14159265 * 2.0);
        col *= 1.0 - uScanlineIntensity * 0.35 * (0.5 - 0.5 * line);
    }

    FragColor = vec4(col, centerLayer);
}

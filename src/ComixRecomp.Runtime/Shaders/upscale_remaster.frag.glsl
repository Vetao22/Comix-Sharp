#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uSourceTex;
uniform usampler2D uHdLookupTex;
uniform sampler2D uHdAtlasTex;
uniform vec2 uSrcSize;
uniform vec2 uDstSize;
uniform int uFilter;        // 0=Nearest, 1=SharpBilinear, 2=Xbr, 3=ScaleFx, 4=Mmpx
uniform int uRemaster;
uniform float uSaturation;
uniform float uInkStrength;
uniform float uScanlineIntensity;
uniform int uVectorInk;
uniform int uUseTexturePack;
uniform int uDeDither;

float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
float colorDist(vec3 a, vec3 b) { vec3 d = abs(a - b); return d.r * 2.0 + d.g * 3.0 + d.b; }
vec3 rawPx(vec2 p) { return texture(uSourceTex, (floor(p) + 0.5) / uSrcSize).rgb; }

vec3 samplePx(vec2 p)
{
    vec2 base = floor(p);
    vec3 c = rawPx(base);
    if (uDeDither == 0)
        return c;

    vec3 l = rawPx(base + vec2(-1.0, 0.0));
    vec3 r = rawPx(base + vec2( 1.0, 0.0));
    vec3 u = rawPx(base + vec2( 0.0,-1.0));
    vec3 d = rawPx(base + vec2( 0.0, 1.0));

    // Preserve dark ink outlines (low max channel) and high-contrast 1px sprites/text
    if (max(c.r, max(c.g, c.b)) < 0.22 && colorDist(c, l) > 0.35)
        return c;

    // 2x2 Checkerboard dithering removal
    if (colorDist(l, r) < 0.18 && colorDist(u, d) < 0.18 && colorDist(l, u) < 0.25)
    {
        float crossD = colorDist(c, l);
        if (crossD > 0.10 && crossD < 1.8)
        {
            vec3 ul = rawPx(base + vec2(-1.0,-1.0));
            vec3 ur = rawPx(base + vec2( 1.0,-1.0));
            vec3 dl = rawPx(base + vec2(-1.0, 1.0));
            vec3 dr = rawPx(base + vec2( 1.0, 1.0));
            int votes = int(colorDist(c, ul) < 0.22) + int(colorDist(c, ur) < 0.22)
                      + int(colorDist(c, dl) < 0.22) + int(colorDist(c, dr) < 0.22);
            if (votes >= 3)
                return mix(c, 0.25 * (l + r + u + d), 0.5);
        }
    }

    // Mega Drive vertical-bar dithering removal
    if (colorDist(l, r) < 0.18 && colorDist(c, u) < 0.20 && colorDist(c, d) < 0.20 && colorDist(l, u) > 0.10)
    {
        float hD = colorDist(c, l);
        if (hD > 0.10 && hD < 1.6)
            return mix(c, 0.5 * (l + r), 0.5);
    }

    return c;
}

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

float ycbcrDist(vec3 a, vec3 b)
{
    vec3 d = abs(a - b);
    return dot(d, vec3(0.65, 1.0, 0.35));
}

vec3 evalXbrCorner(vec3 e, vec3 f, vec3 h, vec3 d, vec3 b,
                   vec3 g, vec3 c, vec3 i, vec3 f4, vec3 i4, vec3 h5, vec3 i5,
                   vec2 localUv)
{
    float eW = ycbcrDist(e, c) + ycbcrDist(e, g) + ycbcrDist(i, f4) + ycbcrDist(i, h5) + 4.0 * ycbcrDist(h, f);
    float fhW = ycbcrDist(h, d) + ycbcrDist(h, i5) + ycbcrDist(f, b) + ycbcrDist(f, i4) + 4.0 * ycbcrDist(e, i);
    if (eW >= fhW) return e;

    float dEF = ycbcrDist(e, f);
    float dEH = ycbcrDist(e, h);
    if (dEF <= 0.025 && dEH <= 0.025) return e;

    float dFG = ycbcrDist(f, g);
    float dHC = ycbcrDist(h, c);
    bool leftSlope = (2.0 * dFG <= dHC) && ycbcrDist(e, g) > 0.14 && ycbcrDist(d, g) > 0.14;
    bool upSlope = (2.0 * dHC <= dFG) && ycbcrDist(e, c) > 0.14 && ycbcrDist(b, c) > 0.14;

    vec3 fg = (ycbcrDist(f, h) < 0.10) ? 0.5 * (f + h) : ((dEF <= dEH) ? f : h);
    float sd;
    if (leftSlope && !upSlope)
        sd = (localUv.x + 2.0 * localUv.y) - 0.72;
    else if (upSlope && !leftSlope)
        sd = (2.0 * localUv.x + localUv.y) - 0.72;
    else
        sd = (localUv.x + localUv.y) - 0.50;

    float t = clamp(sd * 4.2 + 0.5, 0.0, 1.0);
    return mix(e, fg, t);
}

vec3 xbrEdge(vec2 uv)
{
    vec2 p = uv * uSrcSize;
    vec2 base = floor(p);
    vec2 fuv = fract(p) - 0.5; // -0.5 .. +0.5

    vec3 E = samplePx(base);
    vec3 A = samplePx(base + vec2(-1, -1));
    vec3 B = samplePx(base + vec2( 0, -1));
    vec3 C = samplePx(base + vec2( 1, -1));
    vec3 D = samplePx(base + vec2(-1,  0));
    vec3 F = samplePx(base + vec2( 1,  0));
    vec3 G = samplePx(base + vec2(-1,  1));
    vec3 H = samplePx(base + vec2( 0,  1));
    vec3 I = samplePx(base + vec2( 1,  1));

    vec3 A0 = samplePx(base + vec2(-2, -1));
    vec3 D0 = samplePx(base + vec2(-2,  0));
    vec3 G0 = samplePx(base + vec2(-2,  1));
    vec3 C4 = samplePx(base + vec2( 2, -1));
    vec3 F4 = samplePx(base + vec2( 2,  0));
    vec3 I4 = samplePx(base + vec2( 2,  1));
    vec3 A1 = samplePx(base + vec2(-1, -2));
    vec3 B1 = samplePx(base + vec2( 0, -2));
    vec3 C1 = samplePx(base + vec2( 1, -2));
    vec3 G5 = samplePx(base + vec2(-1,  2));
    vec3 H5 = samplePx(base + vec2( 0,  2));
    vec3 I5 = samplePx(base + vec2( 1,  2));

    vec3 res = E;
    if (fuv.x >= 0.0 && fuv.y >= 0.0)
        res = evalXbrCorner(E, F, H, D, B, G, C, I, F4, I4, H5, I5, vec2(fuv.x, fuv.y));
    else if (fuv.x < 0.0 && fuv.y >= 0.0)
        res = evalXbrCorner(E, H, D, B, F, A, I, G, H5, G5, D0, G0, vec2(fuv.y, -fuv.x));
    else if (fuv.x < 0.0 && fuv.y < 0.0)
        res = evalXbrCorner(E, D, B, F, H, C, G, A, D0, A0, B1, A1, vec2(-fuv.x, -fuv.y));
    else
        res = evalXbrCorner(E, B, F, H, D, I, A, C, B1, C1, F4, C4, vec2(-fuv.y, fuv.x));

    if (uFilter == 3)
    {
        vec3 crossAvg = 0.25 * (B + D + F + H);
        float edge = clamp(abs(colorDist(D, F) - colorDist(B, H)) * 0.6, 0.0, 0.25);
        res = mix(res, crossAvg, edge * 0.16);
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

    bool usedHdTile = false;
    if (uUseTexturePack != 0)
    {
        vec2 topDownCoord = vec2(vUv.x, 1.0 - vUv.y) * uSrcSize;
        ivec2 srcCoord = clamp(ivec2(floor(topDownCoord)), ivec2(0), ivec2(uSrcSize) - 1);
        uint meta = texelFetch(uHdLookupTex, srcCoord, 0).r;
        uint slot = meta & 0x3FFFu;

        if (slot > 0u)
        {
            uint fx = (meta >> 14) & 7u;
            uint fy = (meta >> 17) & 7u;
            bool hFlip = ((meta >> 20) & 1u) != 0u;
            bool vFlip = ((meta >> 21) & 1u) != 0u;
            uint shade = (meta >> 22) & 3u;

            vec2 sub = fract(topDownCoord);
            float tx = float(fx) + (hFlip ? (1.0 - sub.x) : sub.x);
            float ty = float(fy) + (vFlip ? (1.0 - sub.y) : sub.y);
            vec2 cellUv = clamp(vec2(tx, ty) / 8.0, vec2(0.015625), vec2(0.984375));
            uint s = slot - 1u;
            vec2 atlasUv = (vec2(float(s & 127u), float(s >> 7u)) + cellUv) / 128.0;

            vec4 hd = texture(uHdAtlasTex, atlasUv);
            if (shade == 1u)
                hd.rgb *= 0.54;
            else if (shade == 2u)
                hd.rgb = min(vec3(1.0), hd.rgb * 1.32 + vec3(0.14));

            if (hd.a > 0.02)
            {
                col = mix(col, hd.rgb, hd.a);
                usedHdTile = (hd.a > 0.65);
            }
        }
    }

    if (uRemaster != 0 && !isHud)
    {
        vec2 px = 1.0 / uSrcSize;
        float effInk = usedHdTile ? (uInkStrength * 0.30) : uInkStrength;
        if (!usedHdTile)
        {
            // Apply cel-painted flat shading + tone curve on non-cached fallback tiles
            float cL = lum(col);
            vec3 tone = col * 0.88 + (col * col * (3.0 - 2.0 * col)) * 0.12;
            col = mix(col, tone, 0.65);
            if (cL > 0.12 && cL < 0.88)
                col = clamp(col, 0.0, 1.0);
        }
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
            float inkAmt = clamp(max(silEdge * 0.85, innerEdge) * clamp(effInk, 0.0, 1.0), 0.0, 0.92);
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
            float ink = smoothstep(0.18, 0.65, grad) * clamp(effInk, 0.0, 1.0);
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

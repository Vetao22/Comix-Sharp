#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uPrevTex;
uniform sampler2D uCurrTex;
uniform sampler2D uLayerTex;
uniform float uAlpha;
uniform int uEnabled;
uniform vec2 uTexSize; // (viewportWidth, 224)

float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

vec3 sampleFrame(vec2 uv)
{
    vec4 curr = texture(uCurrTex, uv);
    if (uEnabled == 0 || uAlpha <= 0.001 || uAlpha >= 0.999)
        return curr.rgb;

    vec4 prev = texture(uPrevTex, uv);
    float diff0 = abs(lum(curr.rgb) - lum(prev.rgb));
    if (diff0 < 0.015)
        return curr.rgb;

    // Fast 7-tap motion-adaptive temporal blend (zero FPS drops)
    vec2 px = 1.0 / uTexSize;
    vec2 bestOff = vec2(0.0);
    float bestErr = dot(curr.rgb - prev.rgb, curr.rgb - prev.rgb);

    vec2 taps[6] = vec2[6](
        vec2(-px.x, 0.0), vec2(px.x, 0.0),
        vec2(-2.0 * px.x, 0.0), vec2(2.0 * px.x, 0.0),
        vec2(0.0, -px.y), vec2(0.0, px.y)
    );

    for (int i = 0; i < 6; i++)
    {
        vec3 p = texture(uPrevTex, uv + taps[i]).rgb;
        vec3 d = curr.rgb - p;
        float e = dot(d, d) + 0.001;
        if (e < bestErr)
        {
            bestErr = e;
            bestOff = taps[i];
        }
    }

    if (bestErr > 0.25)
        return curr.rgb;

    vec3 warpedPrev = texture(uPrevTex, uv + bestOff * uAlpha).rgb;
    vec3 warpedCurr = texture(uCurrTex, uv - bestOff * (1.0 - uAlpha)).rgb;
    return mix(warpedPrev, warpedCurr, uAlpha);
}

void main()
{
    vec2 uv = vec2(vUv.x, 1.0 - vUv.y);
    float layerVal = texture(uLayerTex, uv).r;
    if (layerVal > 0.68 && layerVal < 0.82)
    {
        FragColor = vec4(texture(uCurrTex, uv).rgb, layerVal);
        return;
    }

    vec3 col = sampleFrame(uv);
    FragColor = vec4(col, layerVal);
}

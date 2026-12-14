#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uUpscaledTex;

float lum(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

void main()
{
    vec4 s = texture(uUpscaledTex, vUv);
    vec3 col = s.rgb;
    float layer = s.a;
    if (layer > 0.68 && layer < 0.82)
    {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    float l = lum(col);
    float mx = max(col.r, max(col.g, col.b));
    float mn = min(col.r, min(col.g, col.b));
    float sat = (mx - mn) / max(mx, 0.001);

    // Exclude white comic-book page gutters and dialogue balloons (low saturation)
    float mask = smoothstep(0.52, 0.85, l) * smoothstep(0.18, 0.45, sat);
    float spriteBoost = (layer > 0.88) ? (smoothstep(0.68, 0.92, l) * smoothstep(0.14, 0.35, sat) * 1.25) : 0.75;
    float intensity = clamp(mask * spriteBoost, 0.0, 1.0);

    FragColor = vec4(col * intensity, 1.0);
}

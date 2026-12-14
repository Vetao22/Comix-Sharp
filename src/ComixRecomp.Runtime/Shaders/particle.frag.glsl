#version 330 core
in vec2 vLocalUv;
in vec4 vColor;
in float vShape;

out vec4 FragColor;

void main()
{
    vec2 p = vLocalUv * 2.0 - 1.0;
    float d = length(p);
    int shape = int(vShape + 0.5);

    if (shape == 0)
    {
        // High-res glowing spark / lightning streak
        float core = exp(-dot(p * vec2(1.0, 2.2), p * vec2(1.0, 2.2)) * 5.0);
        float halo = exp(-d * d * 2.2) * 0.55;
        float a = clamp(core + halo, 0.0, 1.0) * vColor.a;
        if (a < 0.01) discard;
        FragColor = vec4(vColor.rgb * (0.7 + core * 0.8), a);
    }
    else if (shape == 1)
    {
        // Soft comic-book smoke puff with subtle ink rim
        if (d > 1.0) discard;
        float body = smoothstep(1.0, 0.45, d);
        float rim = smoothstep(0.55, 0.88, d) * smoothstep(1.0, 0.85, d);
        vec3 col = mix(vColor.rgb, vec3(0.06, 0.05, 0.08), rim * 0.65);
        FragColor = vec4(col, body * vColor.a);
    }
    else if (shape == 2)
    {
        // Torn comic paper scrap with thin dark edge
        vec2 box = abs(p);
        float edge = max(box.x, box.y);
        if (edge > 0.92) discard;
        bool border = edge > 0.72;
        vec3 col = border ? vec3(0.08, 0.07, 0.10) : vColor.rgb;
        FragColor = vec4(col, vColor.a);
    }
    else
    {
        // Comic ink splatter drop
        float r = 0.85 + 0.15 * sin(atan(p.y, p.x) * 5.0);
        if (d > r) discard;
        float a = smoothstep(r, r - 0.15, d) * vColor.a;
        FragColor = vec4(vColor.rgb, a);
    }
}

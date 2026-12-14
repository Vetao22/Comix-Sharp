#version 330 core
layout (location = 0) in vec2 aPos;
layout (location = 1) in vec2 aLocalUv;
layout (location = 2) in vec4 aColor;
layout (location = 3) in float aShape;

uniform vec2 uScreenSize;

out vec2 vLocalUv;
out vec4 vColor;
out float vShape;

void main()
{
    vec2 ndc = (aPos / uScreenSize) * 2.0 - 1.0;
    gl_Position = vec4(ndc.x, -ndc.y, 0.0, 1.0);
    vLocalUv = aLocalUv;
    vColor = aColor;
    vShape = aShape;
}

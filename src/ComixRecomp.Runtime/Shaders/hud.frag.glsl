#version 330 core
in vec2 vUv;
in vec4 vColor;
out vec4 FragColor;

uniform sampler2D uFontTex;
uniform int uUseTex;

void main()
{
    if (uUseTex != 0)
    {
        float a = texture(uFontTex, vUv).r;
        FragColor = vec4(vColor.rgb, vColor.a * a);
    }
    else
    {
        FragColor = vColor;
    }
}

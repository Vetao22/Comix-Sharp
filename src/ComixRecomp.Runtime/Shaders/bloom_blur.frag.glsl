#version 330 core
in vec2 vUv;
out vec4 FragColor;

uniform sampler2D uTex;
uniform vec2 uTexelSize;
uniform vec2 uDirection;

void main()
{
    vec2 stepUv = uTexelSize * uDirection;
    vec3 sum = texture(uTex, vUv).rgb * 0.227027;
    sum += texture(uTex, vUv + stepUv * 1.384615).rgb * 0.316216;
    sum += texture(uTex, vUv - stepUv * 1.384615).rgb * 0.316216;
    sum += texture(uTex, vUv + stepUv * 3.230769).rgb * 0.070270;
    sum += texture(uTex, vUv - stepUv * 3.230769).rgb * 0.070270;
    FragColor = vec4(sum, 1.0);
}

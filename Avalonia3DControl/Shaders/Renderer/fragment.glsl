#version 300 es
precision highp float;
in vec4 vertexColor;

uniform float materialAlpha;

out vec4 fragColor;

uniform float uMute; // 0 = unchanged, 1 = grey and dark

vec3 mute(vec3 color)
{
    float brightness = dot(color, vec3(0.30, 0.59, 0.11));
    return mix(color, brightness * vec3(0.50, 0.51, 0.55), uMute);
}

void main()
{
    // Use vertex color for RGB, but ignore alpha (only use materialAlpha)
    fragColor = vec4(mute(vertexColor.rgb), materialAlpha);
}
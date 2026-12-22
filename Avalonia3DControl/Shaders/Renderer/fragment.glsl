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

uniform bool uEdgeLines;
in vec4 vEdge; // distance to each edge of the face

// Darkens the pixels on the outline of a face.
float edgeShade()
{
    if (!uEdgeLines) {
        return 1.0;
    }
    vec4 pixels = vEdge / max(fwidth(vEdge), vec4(0.00001));
    float nearest = min(min(pixels.x, pixels.y), min(pixels.z, pixels.w));
    return mix(0.6, 1.0, smoothstep(0.3, 1.3, nearest));
}

void main()
{
    // Use vertex color for RGB, but ignore alpha (only use materialAlpha)
    fragColor = vec4(mute(vertexColor.rgb) * edgeShade(), materialAlpha);
}
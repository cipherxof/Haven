#version 300 es
precision highp float;
in vec4 Color;
in vec2 TexCoord;

uniform bool hasTexture;
uniform sampler2D texture0;
uniform float materialAlpha;

uniform bool  uUseVertexAlpha;   // multiply coverage by vertex alpha (layer blend mask)
uniform float uAlphaTestRef;     // discard coverage < ref (0 = off, 0.5 = cutout)
uniform bool  uForceOpaqueAlpha; // opaque/cutout packets output alpha 1.0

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
    vec4 textureColor;

    if (hasTexture) {
        textureColor = texture(texture0, TexCoord);
    } else {
        float scale = 8.0;
        vec2 scaledCoord = TexCoord * scale;
        vec2 grid = floor(scaledCoord);
        float checker = mod(grid.x + grid.y, 2.0);
        vec3 checkerColor = mix(vec3(0.8, 0.8, 0.8), vec3(0.2, 0.2, 0.2), checker);
        textureColor = vec4(checkerColor, 1.0);
    }

    float coverage = textureColor.a;
    if (uUseVertexAlpha) {
        coverage *= Color.a;
    }
    if (coverage < uAlphaTestRef) {
        discard;
    }

    float outAlpha = uForceOpaqueAlpha ? 1.0 : coverage;
    fragColor = vec4(mute(textureColor.rgb * Color.rgb) * edgeShade(), outAlpha * materialAlpha);
}
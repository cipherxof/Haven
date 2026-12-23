in vec2 vUv;
in float vAlpha;
out vec4 fragColor;

// The names are those of the other shaders that draw models.
uniform bool hasTexture;
uniform sampler2D texture0;
uniform bool uUseVertexAlpha;
uniform float uAlphaTestRef;

// Marks the pixels that a model covers, without the holes of its texture.
void main()
{
    float coverage = hasTexture ? texture(texture0, vUv).a : 1.0;
    if (uUseVertexAlpha) coverage *= vAlpha;
    if (coverage < uAlphaTestRef) discard;
    fragColor = vec4(1.0);
}

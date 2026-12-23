in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uDistances;
uniform int uReach;
uniform bool uIsLine;
uniform float uLine;
uniform float uBorder;

// The distance to the nearest marked pixel, made from the distances in the rows.
void main()
{
    ivec2 texel = ivec2(gl_FragCoord.xy);
    int last = textureSize(uDistances, 0).y - 1;
    float reach = float(uReach);
    float nearest = reach + 1.0;
    for (int offset = -uReach; offset <= uReach; offset++)
    {
        int row = clamp(texel.y + offset, 0, last);
        float across = floor(texelFetch(uDistances, ivec2(texel.x, row), 0).r * 255.0 + 0.5);
        if (across <= reach) nearest = min(nearest, length(vec2(across, float(offset))));
    }
    if (!uIsLine)
    {
        fragColor = vec4(nearest > reach ? 1.0 : 0.0);
        return;
    }

    // The marked pixels are outside now. Everything out of their reach belongs to the models.
    float distance = reach - nearest;
    if (distance < 0.0) discard;
    float line = 1.0 - smoothstep(uLine - 1.0, uLine, distance);
    float cover = 1.0 - smoothstep(uLine + uBorder - 1.0, uLine + uBorder, distance);
    fragColor = vec4(vec3(line), cover * mix(0.75, 1.0, line));
}

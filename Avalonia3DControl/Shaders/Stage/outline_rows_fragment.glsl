in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uMarks;
uniform int uReach;

// How many pixels away the nearest marked pixel of the same row is.
void main()
{
    ivec2 texel = ivec2(gl_FragCoord.xy);
    int last = textureSize(uMarks, 0).x - 1;
    int nearest = uReach + 1;
    for (int offset = -uReach; offset <= uReach; offset++)
    {
        int column = clamp(texel.x + offset, 0, last);
        if (texelFetch(uMarks, ivec2(column, texel.y), 0).r > 0.5) nearest = min(nearest, abs(offset));
    }
    fragColor = vec4(float(nearest) / 255.0);
}

in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform sampler2D uDepth;

// Makes the picture half as large. The fourth value is how much of a pixel the stage covers.
void main()
{
    ivec2 last = textureSize(uPicture, 0) - 1;
    ivec2 corner = ivec2(gl_FragCoord.xy) * 2;
    vec4 sum = vec4(0.0);
    for (int index = 0; index < 4; index++)
    {
        ivec2 texel = min(corner + ivec2(index & 1, index >> 1), last);
        if (texelFetch(uDepth, texel, 0).r < 1.0) sum += vec4(texelFetch(uPicture, texel, 0).rgb, 1.0);
    }
    fragColor = sum * 0.25;
}

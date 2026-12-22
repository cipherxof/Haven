in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;

// The sum, the coverage and the largest value of the brightness in a part of the picture.
void main()
{
    vec2 size = vec2(textureSize(uPicture, 0));
    vec2 corner = floor(gl_FragCoord.xy) / 32.0;
    vec3 result = vec3(0.0);
    for (int y = 0; y < 8; y++)
    {
        for (int x = 0; x < 8; x++)
        {
            vec2 place = corner + (vec2(x, y) + 0.5) / 256.0;
            vec4 texel = texelFetch(uPicture, ivec2(place * size), 0);
            float brightness = dot(texel.rgb, vec3(0.30, 0.59, 0.11));
            result = vec3(result.xy + vec2(brightness, texel.a), max(result.z, brightness));
        }
    }
    fragColor = vec4(result.xy / 64.0, result.z, 1.0);
}

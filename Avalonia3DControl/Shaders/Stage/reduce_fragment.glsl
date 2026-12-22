in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform vec2 uStep;

// The middle and six places on a circle.
void main()
{
    vec4 circle = vec4(0.25881904, 0.9659258, 0.70710677, -0.70710677);
    vec3 color = texture(uPicture, vUv).rgb +
        texture(uPicture, vUv + uStep * circle.xy).rgb + texture(uPicture, vUv - uStep * circle.xy).rgb +
        texture(uPicture, vUv + uStep * circle.yx).rgb + texture(uPicture, vUv - uStep * circle.yx).rgb +
        texture(uPicture, vUv + uStep * circle.zw).rgb + texture(uPicture, vUv + uStep * circle.wz).rgb;
    fragColor = vec4(color / 7.0, 1.0);
}

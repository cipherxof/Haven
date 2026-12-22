in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform float uWeight;

void main()
{
    fragColor = vec4(texture(uPicture, vUv).rgb, uWeight);
}

in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform vec2 uStep;
uniform float uWeights[8];

void main()
{
    vec3 color = texture(uPicture, vUv).rgb * uWeights[0];
    for (int index = 1; index < 8; index++)
    {
        vec2 away = uStep * (float(index) * 2.0 - 0.5);
        color += (texture(uPicture, vUv + away).rgb + texture(uPicture, vUv - away).rgb) * uWeights[index];
    }
    // The game blurs into pictures that cannot be brighter than white.
    fragColor = vec4(min(color, 1.0), 1.0);
}

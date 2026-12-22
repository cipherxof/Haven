in vec2 vUv;

uniform sampler2D uBase;
uniform vec4 uUvArea;
uniform bool uIsCutOut;

void main()
{
    if (uIsCutOut && texture(uBase, vUv * uUvArea.xy + uUvArea.zw).a < 0.5) discard;
}

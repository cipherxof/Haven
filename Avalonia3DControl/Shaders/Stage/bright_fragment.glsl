in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform vec2 uExposure;
uniform vec3 uBloom;       // one over the limit, the threshold over the limit, the scale times the limit
uniform vec4 uGlare;       // the color with its strength, and the threshold
uniform float uBrightest;

// Keeps only what is bright enough to glow.
void main()
{
    const float away = 1.0 / 512.0;
    vec3 color = 0.25 * (
        texture(uPicture, vUv + vec2(away, away)).rgb + texture(uPicture, vUv + vec2(-away, away)).rgb +
        texture(uPicture, vUv + vec2(away, -away)).rgb + texture(uPicture, vUv + vec2(-away, -away)).rgb);
    vec3 exposed = color * uExposure.x;
    exposed = exposed * (1.0 + exposed * uExposure.y) / (1.0 + exposed);
    vec3 glow = clamp(exposed * uBloom.x - uBloom.y, 0.0, 1.0) * uBloom.z;
    float glare = max(dot(color, vec3(0.30, 0.59, 0.11)) - uGlare.w, 0.0);
    fragColor = vec4(clamp(glow + uGlare.rgb * glare, 0.0, uBrightest), 1.0);
}

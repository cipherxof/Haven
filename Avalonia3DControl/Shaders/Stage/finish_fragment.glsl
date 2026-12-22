in vec2 vUv;
out vec4 fragColor;

uniform sampler2D uPicture;
uniform sampler2D uDepth;
uniform sampler2D uGlow;
uniform bool uHasExposure;
uniform vec2 uExposure;
uniform vec4 uScaleGray;
uniform vec2 uContrastBrightness;
uniform vec3 uDarkest;
uniform vec3 uBrightest;

// Makes the picture for the screen, with its depth for everything that the editor draws after it.
void main()
{
    ivec2 texel = ivec2(gl_FragCoord.xy);
    float depth = texelFetch(uDepth, texel, 0).r;
    if (depth >= 1.0) discard;
    gl_FragDepth = depth;

    vec3 color = texelFetch(uPicture, texel, 0).rgb;
    if (uHasExposure)
    {
        color *= uExposure.x;
        color = color * (1.0 + color * uExposure.y) / (1.0 + color);
        color = clamp(color, 0.0, 1.0) + texture(uGlow, vUv).rgb;
    }
    color = clamp(color, 0.0, 1.0);

    // The game has these weights in this order.
    float gray = dot(color, vec3(0.59, 0.30, 0.11));
    color = mix(color, vec3(gray), uScaleGray.w) * uScaleGray.rgb;
    color = (color - 0.5) * uContrastBrightness.x + 0.5 + uContrastBrightness.y;
    fragColor = vec4(min(max(color, uDarkest), uBrightest), 1.0);
}

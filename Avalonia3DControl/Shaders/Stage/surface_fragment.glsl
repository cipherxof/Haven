in vec3 vPosition;
in vec3 vNormal;
in vec3 vTangent;
in vec4 vColor;
in vec3 vLight1;
in vec3 vLight2;
in vec3 vLight3;
in vec4 vUvBaseNormal;
in vec4 vUvSpecularLayer;
in vec4 vUvSecondDetail;
in float vDistance;

out vec4 fragColor;

const int SHADER_SURFACE = 0;
const int SHADER_PLAIN = 1;
const int SHADER_STAIN = 2;
const int SHADER_SKY = 3;
const int SHADER_LAMP = 4;

const int LAYER_NONE = 0;
const int LAYER_COVER = 1;
const int LAYER_ADD = 2;
const int LAYER_MULTIPLY = 3;

const int SHOW_TEXTURES = 1;
const int SHOW_NORMALS = 2;
const int SHOW_VERTEX_COLORS = 3;
const int SHOW_LIGHT = 4;

const float GLOW_STOPS = 10.676162;

uniform sampler2D uBase;
uniform sampler2D uNormalMap;
uniform sampler2D uSpecularMap;
uniform sampler2D uLayerMap;
uniform sampler2D uSecondLayerMap;
uniform sampler2D uDetailMap;
uniform samplerCube uReflectionMap;
uniform sampler2D uShadowMap;

uniform int uShown;
uniform int uShader;
uniform int uLayer;
uniform bool uIsOpaque;
uniform bool uReflectsThroughLayer;
uniform bool uHasNormal;
uniform bool uHasDetail;
uniform bool uHasReflection;
uniform bool uHasSecondLayer;
uniform vec4 uColor;
uniform vec4 uSpecularColor;
uniform vec4 uAmbientColor;
uniform vec4 uDetail;
uniform float uGlow;
uniform float uAlpha;
uniform float uAlphaTest;
uniform float uMute;

uniform vec3 uCamera;
uniform vec3 uSunDirection;
uniform vec3 uSunColor;
uniform vec3 uObjectSunColor;
uniform vec3 uHemisphereDirection;
uniform vec3 uHemisphereFront;
uniform vec3 uHemisphereBack;
uniform vec4 uFog;
uniform vec3 uFogColor;

// The shadow map has 2 x 2 parts. Each one ends farther away than the one before.
const int SHADOW_PARTS = 4;
uniform bool uHasShadow;
uniform mat4 uShadowMatrix[SHADOW_PARTS];
uniform float uShadowTexel[SHADOW_PARTS];
uniform float uShadowEnd[SHADOW_PARTS];

float shadowTap(ivec2 texel, ivec2 low, ivec2 high, float depth)
{
    return depth <= texelFetch(uShadowMap, clamp(texel, low, high), 0).r ? 1.0 : 0.0;
}

float getShadow(vec3 normal)
{
    if (!uHasShadow) return 1.0;
    int part = 0;
    while (part < SHADOW_PARTS - 1 && vDistance >= uShadowEnd[part]) part++;
    // Without a step along the normal a surface would put its own shadow on itself.
    vec3 position = vPosition + normal * (uShadowTexel[part] * 1.5);
    vec4 place = uShadowMatrix[part] * vec4(position, 1.0);
    if (any(lessThan(place.xyz, vec3(0.0))) || any(greaterThan(place.xyz, vec3(1.0)))) return 1.0;

    int size = textureSize(uShadowMap, 0).y / 2;
    ivec2 low = ivec2(part % 2, part / 2) * size;
    ivec2 high = low + ivec2(size - 1);
    ivec2 texel = low + ivec2(place.xy * float(size));
    float lit = 0.0;
    for (int y = -2; y <= 2; y++)
    {
        for (int x = -2; x <= 2; x++)
        {
            if (abs(x) + abs(y) <= 2) lit += shadowTap(texel + ivec2(x, y), low, high, place.z);
        }
    }
    return lit / 13.0;
}

vec3 addFog(vec3 color)
{
    return mix(color, uFogColor, clamp(vDistance * uFog.x + uFog.y, uFog.z, uFog.w));
}

vec3 mute(vec3 color)
{
    float brightness = dot(color, vec3(0.30, 0.59, 0.11));
    return mix(color, brightness * vec3(0.50, 0.51, 0.55), uMute);
}

void main()
{
    vec4 base = texture(uBase, vUvBaseNormal.xy);
    vec4 layer = uLayer == LAYER_NONE ? vec4(0.0) : texture(uLayerMap, vUvSpecularLayer.zw);
    float alpha = base.a * vColor.a;
    if (uShader == SHADER_LAMP) alpha = base.a * uColor.a;
    else if (uShader == SHADER_PLAIN && uLayer != LAYER_NONE) alpha = max(base.a, layer.a) * vColor.a;
    if (uIsOpaque) alpha = 1.0;
    // Some opaque materials are cut out by the alpha of their texture.
    if ((uIsOpaque ? base.a : alpha) < uAlphaTest) discard;

    vec3 normal = normalize(vNormal);
    // The normal in the space of the texture, for the light that is in the vertices.
    vec3 bump = vec3(0.0, 0.0, 1.0);
    vec3 bumped = normal;
    if (uHasNormal)
    {
        bump.xy = texture(uNormalMap, vUvBaseNormal.zw).ag * 2.0 - 1.0;
        bump.z = sqrt(max(1.0 - dot(bump.xy, bump.xy), 0.0));
        if (uHasDetail)
        {
            bump.xy += (texture(uDetailMap, vUvSecondDetail.zw * uDetail.xy).ag - 0.5) * uDetail.z * 2.0;
        }
        vec3 bitangent = cross(normal, normalize(vTangent)) * (uShader == SHADER_SURFACE ? uColor.w : 1.0);
        vec3 turned = vTangent * bump.x + bitangent * bump.y + vNormal * bump.z;
        if (dot(turned, turned) > 1e-8) bumped = normalize(turned);
    }

    if (uShown == SHOW_NORMALS || uShown == SHOW_VERTEX_COLORS)
    {
        // The game also doubles the colors of the vertices.
        fragColor = vec4(mute(uShown == SHOW_NORMALS ? bumped * 0.5 + 0.5 : vColor.rgb * 2.0), alpha * uAlpha);
        return;
    }
    // Lamps and the sky have no light on them, and a stain is a part of the light.
    bool hasLight = uShader != SHADER_LAMP && uShader != SHADER_SKY && uShader != SHADER_STAIN;
    if (uShown == SHOW_LIGHT && hasLight)
    {
        // About as bright as the textures of the stages, so the exposure stays close to that of the game.
        base.rgb = vec3(0.5);
        layer = vec4(0.0);
    }

    float towardsSun = -dot(uSunDirection, bumped);
    float shadow = towardsSun > 0.0 && uShader != SHADER_LAMP && uShader != SHADER_SKY ? getShadow(normal) : 0.0;
    float sun = shadow * max(towardsSun, 0.0);
    float halfShadow = shadow * 0.5 + 0.5;

    vec3 color;
    if (uShader == SHADER_SURFACE)
    {
        vec3 share = clamp(vec3(
            dot(bump, vec3(0.7071, -0.4082, 0.5774)),
            dot(bump, vec3(-0.7071, -0.4082, 0.5774)),
            dot(bump.yz, vec2(0.8165, 0.5774))), 0.0, 1.0);
        share *= share;
        vec3 light = vLight1 * share.x + vLight2 * share.y + vLight3 * share.z + vColor.rgb * 2.0 + uSunColor * sun;

        vec3 surface = base.rgb;
        float cover = layer.a * vColor.a;
        if (uLayer == LAYER_COVER) surface = mix(surface, layer.rgb, cover);
        else if (uLayer == LAYER_ADD) surface += layer.rgb * cover;
        else if (uLayer == LAYER_MULTIPLY) surface *= mix(vec3(1.0), layer.rgb, cover);
        vec3 second = vec3(1.0);
        if (uHasSecondLayer && uShown != SHOW_LIGHT)
        {
            vec4 texel = texture(uSecondLayerMap, vUvSecondDetail.xy);
            second = mix(vec3(1.0), texel.rgb, texel.a);
            surface *= second;
        }
        color = surface * (uShown == SHOW_TEXTURES ? vec3(1.0) : uColor.rgb * light);

        if (uHasReflection && uShown == 0)
        {
            vec3 mirrored = texture(uReflectionMap, reflect(normalize(vPosition - uCamera), bumped)).rgb;
            vec3 strength = texture(uSpecularMap, vUvSpecularLayer.xy).rgb * uSpecularColor.rgb;
            if (uHasSecondLayer) strength *= second * 0.5 + 0.5;
            float visible = uLayer == LAYER_NONE ? vColor.a : uReflectsThroughLayer ? 1.0 : 1.0 - cover;
            color += mirrored * strength * uSunColor * (halfShadow * visible * 2.0);
        }
    }
    else if (uShader == SHADER_PLAIN)
    {
        vec3 surface = uLayer == LAYER_NONE ? base.rgb : mix(base.rgb, layer.rgb, layer.a);
        color = surface * (uShown == SHOW_TEXTURES ? vec3(1.0) : uColor.rgb * (vColor.rgb * 2.0 + uSunColor * sun));
    }
    else if (uShader == SHADER_STAIN)
    {
        color = base.rgb * uColor.rgb * vColor.rgb * (exp2(GLOW_STOPS * uGlow) * halfShadow);
    }
    else if (uShader == SHADER_SKY)
    {
        vec3 clouds = uLayer == LAYER_NONE ? base.rgb : mix(base.rgb, layer.rgb, vColor.a);
        color = uShown == SHOW_TEXTURES ? clouds : mix(clouds * uColor.rgb * vColor.rgb, uFogColor, uFog.w > 0.0 ? uGlow : 0.0);
    }
    else if (uShader == SHADER_LAMP)
    {
        color = base.rgb;
        if (uShown != SHOW_TEXTURES) color *= uColor.rgb * (0.25 * exp2(GLOW_STOPS * uGlow) / max(alpha, 1.0 / 255.0));
    }
    else
    {
        vec3 around = mix(uHemisphereBack, uHemisphereFront, 0.5 - 0.5 * dot(bumped, uHemisphereDirection));
        color = base.rgb;
        if (uShown != SHOW_TEXTURES) color *= uObjectSunColor * sun * uColor.rgb + around * uAmbientColor.rgb;
        if (uHasReflection && uShown == 0)
        {
            vec3 mirrored = texture(uReflectionMap, reflect(normalize(vPosition - uCamera), bumped)).rgb;
            color += mirrored * uSunColor * uSpecularColor.rgb * 0.5;
        }
    }

    if (uShader != SHADER_SKY) color = addFog(color);
    // A value that is not a number would spread over the whole picture with the glow.
    color = clamp(color, vec3(0.0), vec3(1000.0));
    fragColor = vec4(mute(color), alpha * uAlpha);
}

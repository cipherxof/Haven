layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec3 aTangent;
layout(location = 3) in vec4 aUv01;
layout(location = 4) in vec4 aUv23;
layout(location = 5) in vec4 aColor;
layout(location = 6) in vec4 aLight1;
layout(location = 7) in vec4 aLight2;
layout(location = 8) in vec4 aLight3;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;

// For the base, normal, specular, layer and second layer texture.
uniform int uUvSet[5];
uniform vec4 uUvArea[5];

out vec3 vPosition;
out vec3 vNormal;
out vec3 vTangent;
out vec4 vColor;
out vec3 vLight1;
out vec3 vLight2;
out vec3 vLight3;
out vec4 vUvBaseNormal;
out vec4 vUvSpecularLayer;
out vec4 vUvSecondDetail;
out float vDistance;

void main()
{
    vec2 uv[4];
    uv[0] = aUv01.xy;
    uv[1] = aUv01.zw;
    uv[2] = aUv23.xy;
    uv[3] = aUv23.zw;
    vUvBaseNormal = vec4(uv[uUvSet[0]] * uUvArea[0].xy + uUvArea[0].zw, uv[uUvSet[1]] * uUvArea[1].xy + uUvArea[1].zw);
    vUvSpecularLayer = vec4(uv[uUvSet[2]] * uUvArea[2].xy + uUvArea[2].zw, uv[uUvSet[3]] * uUvArea[3].xy + uUvArea[3].zw);
    vUvSecondDetail = vec4(uv[uUvSet[4]] * uUvArea[4].xy + uUvArea[4].zw, uv[uUvSet[1]]);

    vec4 world = uModel * vec4(aPosition, 1.0);
    vec4 view = uView * world;
    vPosition = world.xyz;
    vNormal = mat3(uModel) * aNormal;
    vTangent = mat3(uModel) * aTangent;
    vColor = aColor;
    // The fourth value says how far a light that is brighter than white was reduced.
    vLight1 = aLight1.rgb / max(aLight1.a, 1.0 / 255.0);
    vLight2 = aLight2.rgb / max(aLight2.a, 1.0 / 255.0);
    vLight3 = aLight3.rgb / max(aLight3.a, 1.0 / 255.0);
    vDistance = -view.z;
    gl_Position = uProjection * view;
}

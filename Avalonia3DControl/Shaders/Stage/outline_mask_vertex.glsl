layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec4 aColor;
layout(location = 2) in vec2 aUv;

uniform mat4 model;
uniform mat4 view;
uniform mat4 projection;

out vec2 vUv;
out float vAlpha;

void main()
{
    vUv = aUv;
    vAlpha = aColor.a;
    gl_Position = projection * view * model * vec4(aPosition, 1.0);
}

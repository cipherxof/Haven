layout(location = 0) in vec3 aPosition;
layout(location = 3) in vec4 aUv01;

uniform mat4 uModel;
uniform mat4 uShadow;

out vec2 vUv;

void main()
{
    vUv = aUv01.xy;
    gl_Position = uShadow * (uModel * vec4(aPosition, 1.0));
}

// Original minimal combined GLSL ES 3.00 smoke-test shader authored for ShaderRipper CI.
#ifdef VERTEX
#version 300 es
layout(std140) uniform SmokeUniforms
{
    mat4 mvp;
    vec4 tint;
};

in vec4 in_POSITION0;
out vec4 vs_COLOR0;

void main()
{
    gl_Position = mvp * in_POSITION0;
    vs_COLOR0 = tint;
}
#endif

#ifdef FRAGMENT
#version 300 es
in vec4 vs_COLOR0;
out vec4 SV_Target0;

void main()
{
    SV_Target0 = vs_COLOR0;
}
#endif

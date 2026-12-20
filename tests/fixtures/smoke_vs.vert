#version 450
// Original minimal smoke-test vertex shader authored for ShaderRipper CI.
layout(std140, binding = 0) uniform SmokeUniforms
{
    mat4 mvp;
    vec4 tint;
};

layout(location = 0) in vec4 in_POSITION0;
layout(location = 0) out vec4 vs_COLOR0;

void main()
{
    gl_Position = mvp * in_POSITION0;
    vs_COLOR0 = tint;
}

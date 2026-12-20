// Original minimal smoke-test vertex shader authored for ShaderRipper CI.
// Contains no code or bytes from Unity shaders or commercial games.
cbuffer SmokeParams : register(b0)
{
    row_major float4x4 _Mvp;
    float4 _Tint;
};

struct VSIn
{
    float3 pos : POSITION;
    float2 uv : TEXCOORD0;
};

struct VSOut
{
    float4 pos : SV_Position;
    float2 uv : TEXCOORD0;
    float4 col : COLOR0;
};

VSOut main(VSIn input)
{
    VSOut o;
    o.pos = mul(float4(input.pos, 1.0), _Mvp);
    o.uv = input.uv;
    o.col = _Tint;
    return o;
}

namespace ShaderRipper.Core.Parsing;

/// <summary>
/// Serialized material property flags in Unity Shader assets.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/SerializedPropertyFlag.cs.
/// </summary>
[Flags]
public enum SerializedPropertyFlags : uint
{
    None = 0,
    HideInInspector = 1u << 0,
    PerRendererData = 1u << 1,
    NoScaleOffset = 1u << 2,
    Normal = 1u << 3,
    HDR = 1u << 4,
    Gamma = 1u << 5,
    NonModifiableTextureData = 1u << 6,
    MainTexture = 1u << 7,
    MainColor = 1u << 8
}

/// <summary>
/// Blend factors used by Blend directives in SerializedShaderRTBlendState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/BlendMode.cs.
/// </summary>
public enum ShaderBlendMode
{
    Zero = 0,
    One = 1,
    DstColor = 2,
    SrcColor = 3,
    OneMinusDstColor = 4,
    SrcAlpha = 5,
    OneMinusSrcColor = 6,
    DstAlpha = 7,
    OneMinusDstAlpha = 8,
    SrcAlphaSaturate = 9,
    OneMinusSrcAlpha = 10
}

/// <summary>
/// Blend operations used by BlendOp directives in SerializedShaderRTBlendState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/BlendOp.cs.
/// </summary>
public enum ShaderBlendOp
{
    Add = 0,
    Sub = 1,
    RevSub = 2,
    Min = 3,
    Max = 4,
    LogicalClear = 5,
    LogicalSet = 6,
    LogicalCopy = 7,
    LogicalCopyInverted = 8,
    LogicalNoop = 9,
    LogicalInvert = 10,
    LogicalAnd = 11,
    LogicalNand = 12,
    LogicalOr = 13,
    LogicalNor = 14,
    LogicalXor = 15,
    LogicalEquivalence = 16,
    LogicalAndReverse = 17,
    LogicalAndInverted = 18,
    LogicalOrReverse = 19,
    LogicalOrInverted = 20,
    Multiply = 21,
    Screen = 22,
    Overlay = 23,
    Darken = 24,
    Lighten = 25,
    ColorDodge = 26,
    ColorBurn = 27,
    HardLight = 28,
    SoftLight = 29,
    Difference = 30,
    Exclusion = 31,
    HSLHue = 32,
    HSLSaturation = 33,
    HSLColor = 34,
    HSLLuminosity = 35
}

/// <summary>
/// Channel mask used by ColorMask in SerializedShaderRTBlendState.
/// Verified directly against UnityEngine.Rendering.ColorWriteMask (UnityEngine.CoreModule.dll / UnityCsReference/Runtime/Export/Graphics/GraphicsEnums.cs);
/// note that AssetRipper's ColorWriteMask.cs has Red and Blue bits swapped.
/// </summary>
[Flags]
public enum ShaderColorWriteMask
{
    None = 0,
    Alpha = 1,
    Blue = 2,
    Green = 4,
    Red = 8,
    All = Red | Green | Blue | Alpha
}

/// <summary>
/// Polygon culling modes in SerializedShaderState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/CullMode.cs.
/// </summary>
public enum ShaderCullMode
{
    Off = 0,
    Front = 1,
    Back = 2
}

/// <summary>
/// Depth buffer write toggle in SerializedShaderState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/ZWrite.cs.
/// </summary>
public enum ShaderZWrite
{
    Off = 0,
    On = 1
}

/// <summary>
/// Depth clip toggle in SerializedShaderState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/ZClip.cs.
/// </summary>
public enum ShaderZClip
{
    Off = 0,
    On = 1
}

/// <summary>
/// Comparison function used by ZTest and Stencil Comp in SerializedShaderState.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/ZTest.cs
/// and ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/StencilComp.cs.
/// </summary>
public enum ShaderCompareFunction
{
    Disabled = 0,
    Never = 1,
    Less = 2,
    Equal = 3,
    LEqual = 4,
    Greater = 5,
    NotEqual = 6,
    GEqual = 7,
    Always = 8
}

/// <summary>
/// Stencil operations in SerializedStencilOp.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/StencilOp.cs.
/// </summary>
public enum ShaderStencilOp
{
    Keep = 0,
    Zero = 1,
    Replace = 2,
    IncrementSaturate = 3,
    DecrementSaturate = 4,
    Invert = 5,
    IncrementWrap = 6,
    DecrementWrap = 7
}

/// <summary>
/// Fog mode stored in SerializedShaderState.fogMode.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/FogMode.cs.
/// </summary>
public enum ShaderFogMode
{
    Unknown = -1,
    Off = 0,
    Linear = 1,
    Exp = 2,
    Exp2 = 3
}

/// <summary>
/// Serialized pass category in SerializedPass.m_Type.
/// Verified against ../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/SerializedShader/SerializedPassType.cs.
/// </summary>
public enum SerializedPassKind
{
    Pass = 0,
    UsePass = 1,
    GrabPass = 2
}

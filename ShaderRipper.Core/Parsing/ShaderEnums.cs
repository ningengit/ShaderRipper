using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Parsing;

/// <summary>
/// Unity's ShaderCompilerPlatform / GPUPlatform numeric identifiers.
/// </summary>
public enum UnityGpuPlatform
{
    Unknown = -1,
    OpenGL = 0,
    D3D9 = 1,
    Xbox360 = 2,
    PS3 = 3,
    D3D11 = 4,
    Gles20 = 5,
    GlesDesktop = 6,
    Flash = 7,
    D3D11_9x = 8,
    Gles3x = 9,
    Vita = 10,
    PS4 = 11,
    XboxOne = 12,
    PSM = 13,
    Metal = 14,
    GlCore = 15,
    N3DS = 16,
    WiiU = 17,
    Vulkan = 18,
    Switch = 19,
    XboxOneD3D12 = 20,
    GameCoreXboxOne = 21,
    GameCoreSeries = 22,
    PS5 = 23,
    PS5NGGC = 24,
    GameCore25 = 25,
    WebGPU = 26,
    Switch2 = 27
}

public static class ShaderEnumMappings
{
    public static GraphicsBackend ToGraphicsBackend(UnityGpuPlatform platform) => platform switch
    {
        UnityGpuPlatform.D3D11 or UnityGpuPlatform.D3D11_9x or UnityGpuPlatform.D3D9 => GraphicsBackend.Dxbc,
        UnityGpuPlatform.Vulkan => GraphicsBackend.Spirv,
        UnityGpuPlatform.OpenGL or UnityGpuPlatform.GlCore => GraphicsBackend.Glsl,
        UnityGpuPlatform.Gles20 or UnityGpuPlatform.Gles3x or UnityGpuPlatform.GlesDesktop => GraphicsBackend.Gles,
        UnityGpuPlatform.Metal => GraphicsBackend.Metal,
        UnityGpuPlatform.Xbox360 or UnityGpuPlatform.PS3 or UnityGpuPlatform.Vita or
        UnityGpuPlatform.PS4 or UnityGpuPlatform.XboxOne or UnityGpuPlatform.PSM or
        UnityGpuPlatform.N3DS or UnityGpuPlatform.WiiU or UnityGpuPlatform.Switch or
        UnityGpuPlatform.XboxOneD3D12 or UnityGpuPlatform.GameCoreXboxOne or UnityGpuPlatform.GameCoreSeries or
        UnityGpuPlatform.PS5 or UnityGpuPlatform.PS5NGGC or UnityGpuPlatform.GameCore25 or
        UnityGpuPlatform.Switch2 => GraphicsBackend.Console,
        _ => GraphicsBackend.Unknown
    };

    public static (string Name, GraphicsBackend Backend, ShaderStage? ImpliedStage) ResolveGpuProgramType(
        int rawId,
        UnityVersion version)
    {
        bool isPre55 = version.IsValid && version.IsLessThan(5, 5);
        if (isPre55)
        {
            return rawId switch
            {
                25 => ("ConsoleVS", GraphicsBackend.Console, ShaderStage.Vertex),
                26 => ("ConsoleFS", GraphicsBackend.Console, ShaderStage.Fragment),
                27 => ("ConsoleHS", GraphicsBackend.Console, ShaderStage.Hull),
                28 => ("ConsoleDS", GraphicsBackend.Console, ShaderStage.Domain),
                29 => ("ConsoleGS", GraphicsBackend.Console, ShaderStage.Geometry),
                _ => ResolveCommon55Plus(rawId)
            };
        }

        return ResolveCommon55Plus(rawId);
    }

    private static (string Name, GraphicsBackend Backend, ShaderStage? ImpliedStage) ResolveCommon55Plus(int rawId) => rawId switch
    {
        0 => ("Unknown", GraphicsBackend.Unknown, null),
        1 => ("GLLegacy", GraphicsBackend.Glsl, null),
        2 => ("GLES31AEP", GraphicsBackend.Gles, null),
        3 => ("GLES31", GraphicsBackend.Gles, null),
        4 => ("GLES3", GraphicsBackend.Gles, null),
        5 => ("GLES", GraphicsBackend.Gles, null),
        6 => ("GLCore32", GraphicsBackend.Glsl, null),
        7 => ("GLCore41", GraphicsBackend.Glsl, null),
        8 => ("GLCore43", GraphicsBackend.Glsl, null),
        9 => ("DX9VertexSM20", GraphicsBackend.Dxbc, ShaderStage.Vertex),
        10 => ("DX9VertexSM30", GraphicsBackend.Dxbc, ShaderStage.Vertex),
        11 => ("DX9PixelSM20", GraphicsBackend.Dxbc, ShaderStage.Fragment),
        12 => ("DX9PixelSM30", GraphicsBackend.Dxbc, ShaderStage.Fragment),
        13 => ("DX10Level9Vertex", GraphicsBackend.Dxbc, ShaderStage.Vertex),
        14 => ("DX10Level9Pixel", GraphicsBackend.Dxbc, ShaderStage.Fragment),
        15 => ("DX11VertexSM40", GraphicsBackend.Dxbc, ShaderStage.Vertex),
        16 => ("DX11VertexSM50", GraphicsBackend.Dxbc, ShaderStage.Vertex),
        17 => ("DX11PixelSM40", GraphicsBackend.Dxbc, ShaderStage.Fragment),
        18 => ("DX11PixelSM50", GraphicsBackend.Dxbc, ShaderStage.Fragment),
        19 => ("DX11GeometrySM40", GraphicsBackend.Dxbc, ShaderStage.Geometry),
        20 => ("DX11GeometrySM50", GraphicsBackend.Dxbc, ShaderStage.Geometry),
        21 => ("DX11HullSM50", GraphicsBackend.Dxbc, ShaderStage.Hull),
        22 => ("DX11DomainSM50", GraphicsBackend.Dxbc, ShaderStage.Domain),
        23 => ("MetalVS", GraphicsBackend.Metal, ShaderStage.Vertex),
        24 => ("MetalFS", GraphicsBackend.Metal, ShaderStage.Fragment),
        25 => ("SPIRV", GraphicsBackend.Spirv, null),
        26 => ("ConsoleVS", GraphicsBackend.Console, ShaderStage.Vertex),
        27 => ("ConsoleFS", GraphicsBackend.Console, ShaderStage.Fragment),
        28 => ("ConsoleHS", GraphicsBackend.Console, ShaderStage.Hull),
        29 => ("ConsoleDS", GraphicsBackend.Console, ShaderStage.Domain),
        30 => ("ConsoleGS", GraphicsBackend.Console, ShaderStage.Geometry),
        31 => ("RayTracing", GraphicsBackend.Unknown, ShaderStage.RayTracing),
        32 => ("PS5NGGC", GraphicsBackend.Console, null),
        33 => ("WebGPU", GraphicsBackend.Unknown, null),
        _ => ($"Unknown({rawId})", GraphicsBackend.Unknown, null)
    };

    public static UnityGpuPlatform? ResolveExpectedGpuPlatform(int rawId, UnityVersion version) => rawId switch
    {
        1 => UnityGpuPlatform.OpenGL,
        2 or 3 or 4 => UnityGpuPlatform.Gles3x,
        5 => UnityGpuPlatform.Gles20,
        6 or 7 or 8 => UnityGpuPlatform.GlCore,
        9 or 10 or 11 or 12 => UnityGpuPlatform.D3D9,
        13 or 14 => UnityGpuPlatform.D3D11_9x,
        >= 15 and <= 22 => UnityGpuPlatform.D3D11,
        23 or 24 => UnityGpuPlatform.Metal,
        25 => version.IsAtLeast(5, 5) ? UnityGpuPlatform.Vulkan : null,
        33 => UnityGpuPlatform.WebGPU,
        _ => null
    };

    public static string FormatTargetPlatform(uint targetPlatform) => targetPlatform switch
    {
        2 => "macOS",
        5 => "Win32",
        9 => "iOS",
        13 => "Android",
        17 => "Linux32",
        19 => "Win64",
        20 => "WebGL",
        21 => "WSA/UWP",
        24 => "Linux64",
        _ => $"Platform({targetPlatform})"
    };
}

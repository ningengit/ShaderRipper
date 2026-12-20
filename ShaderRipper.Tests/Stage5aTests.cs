using System.Text;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;
using Xunit;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Tests;

public sealed class Stage5aTests
{
    private sealed class StubConverter : IBackendConverter
    {
        public string ConverterId { get; }
        public string ConverterVersion { get; } = "1.0.0";
        public GraphicsBackend Backend { get; }
        private readonly Func<ShaderProgramVariant, bool> _canConvert;
        public int Calls { get; private set; }

        public StubConverter(GraphicsBackend backend, string id, Func<ShaderProgramVariant, bool>? canConvert = null)
        {
            Backend = backend;
            ConverterId = id;
            _canConvert = canConvert ?? (_ => true);
        }

        public bool CanConvert(ShaderProgramVariant variant) =>
            variant.GraphicsApi == Backend && _canConvert(variant);

        public Task<ConversionResult> ConvertAsync(
            ShaderProgramVariant variant,
            ConversionContext context,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ConversionResult(
                Hlsl: $"// converted by {ConverterId}",
                Success: true,
                Warnings: [],
                RawDisassembly: string.Empty,
                SourceBackend: Backend,
                Stage: variant.Stage,
                ShaderProfile: variant.Stage == ShaderStage.Fragment ? "ps_4_0" : "vs_4_0",
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main"));
        }
    }

    [Fact]
    public void HlslStageAssembler_MergesIdenticalDeclarations_AndRenamesStructsAndEntryPoints()
    {
        const string vsHlsl = """
            #include "should_be_removed.hlsl"
            cbuffer cb0_buf : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
            };
            static float4 gl_Position;
            static float4 COLOR;
            struct SPIRV_Cross_Input
            {
                float4 pos : POSITION;
                float4 COLOR : COLOR0;
            };
            struct SPIRV_Cross_Output
            {
                float4 COLOR : COLOR0;
                float4 gl_Position : SV_Position;
            };
            void vert_main()
            {
                gl_Position = COLOR + cb0_m0;
            }
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                COLOR = stage_input.COLOR;
                vert_main();
                SPIRV_Cross_Output stage_output;
                stage_output.COLOR = COLOR;
                stage_output.gl_Position = gl_Position;
                return stage_output;
            }
            """;

        const string fsHlsl = """
            cbuffer cb0_buf : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
            };
            static float4 COLOR;
            static float4 SV_Target;
            struct SPIRV_Cross_Input
            {
                float4 COLOR : COLOR0;
            };
            struct SPIRV_Cross_Output
            {
                float4 SV_Target : SV_Target0;
            };
            void frag_main()
            {
                SV_Target = COLOR * cb0_m0;
            }
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                COLOR = stage_input.COLOR;
                frag_main();
                SPIRV_Cross_Output stage_output;
                stage_output.SV_Target = SV_Target;
                return stage_output;
            }
            """;

        var vs = new ConversionResult(vsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc, Stage: ShaderStage.Vertex, ShaderProfile: "vs_4_0", ConverterId: "dxbc-spirv", EntryPoint: "main");
        var fs = new ConversionResult(fsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc, Stage: ShaderStage.Fragment, ShaderProfile: "ps_4_0", ConverterId: "dxbc-spirv", EntryPoint: "main");

        var variants = new List<ShaderProgramVariant>
        {
            new() { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Dxbc, Keywords = [] },
            new() { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = [] },
            new() { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["FOG_LINEAR"] },
            new() { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["FOG_LINEAR"] }
        };

        UnityVersion.TryParse("2020.3.49f1", out UnityVersion ver);
        AssembledPassResult res = HlslStageAssembler.Assemble(vs, fs, variants, ver, "(default / no keywords)", 2);

        Assert.Equal(PassAssemblyOutcome.Converted, res.Outcome);
        Assert.Empty(res.Conflicts);
        Assert.DoesNotContain("#include \"", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("#pragma vertex vert", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("#pragma fragment frag", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("#pragma target 4.0", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("1 other variant(s) not emitted yet - Stage 5c", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("// #pragma multi_compile", res.HlslProgramBody, StringComparison.Ordinal);

        // Identical cbuffer emitted exactly once
        int cbCount = res.HlslProgramBody.Split("cbuffer cb0_buf : register(b0)", StringSplitOptions.None).Length - 1;
        Assert.Equal(1, cbCount);

        // Unique IO structs and entry points, semantics preserved
        Assert.Contains("struct VertexInput", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("struct VertexOutput", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("struct FragmentInput", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("struct FragmentOutput", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("VertexOutput vert(VertexInput stage_input)", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("FragmentOutput frag(FragmentInput stage_input)", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("float4 pos : POSITION;", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("float4 SV_Target : SV_Target0;", res.HlslProgramBody, StringComparison.Ordinal);

        // Stage-local static globals prefixed so COLOR does not collide, while stage_input.COLOR stays intact
        Assert.Contains("static float4 _vs_COLOR;", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("static float4 _fs_COLOR;", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("stage_input.COLOR", res.HlslProgramBody, StringComparison.Ordinal);
    }

    [Fact]
    public void HlslStageAssembler_DisambiguatesDifferingSameRegisterAndDetectsIntraStageConflict()
    {
        const string vsHlsl = """
            cbuffer cb0_buf : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
            };
            Texture2D<float4> t0 : register(t0);
            Texture2D<float4> t0_dup : register(t0);
            float helper_x(float a) { return a + 1.0; }
            struct SPIRV_Cross_Input { float4 pos : POSITION; };
            struct SPIRV_Cross_Output { float4 pos : SV_Position; };
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                SPIRV_Cross_Output o;
                o.pos = stage_input.pos + cb0_m0 + helper_x(1.0);
                return o;
            }
            """;

        const string fsHlsl = """
            cbuffer cb0_buf : register(b0)
            {
                uint4 cb0_m0 : packoffset(c0);
                float4 cb0_m1 : packoffset(c1);
            };
            TextureCube<float4> t0 : register(t0);
            float helper_x(float a) { return a * 2.0; }
            struct SPIRV_Cross_Output { float4 col : SV_Target0; };
            SPIRV_Cross_Output main()
            {
                SPIRV_Cross_Output o;
                o.col = asfloat(cb0_m0) + cb0_m1 + helper_x(2.0);
                return o;
            }
            """;

        var vs = new ConversionResult(vsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc, Stage: ShaderStage.Vertex, ShaderProfile: "vs_4_0", EntryPoint: "main");
        var fs = new ConversionResult(fsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc, Stage: ShaderStage.Fragment, ShaderProfile: "ps_5_0", EntryPoint: "main");

        AssembledPassResult res = HlslStageAssembler.Assemble(vs, fs, [], default, "(default)", 1);

        Assert.Equal("5.0", res.PragmaTarget);
        Assert.Contains("#pragma target 5.0", res.HlslProgramBody, StringComparison.Ordinal);
        // Intra-stage t0 conflict detected
        Assert.Contains(res.Conflicts, c => c.Contains("Vertex has conflicting declarations on register(t0)", StringComparison.Ordinal));
        // Cross-stage helper conflict detected & disambiguated
        Assert.Contains(res.Conflicts, c => c.Contains("Helper function 'helper_x' differs", StringComparison.Ordinal));
        Assert.Contains("_vs_helper_x(", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("_fs_helper_x(", res.HlslProgramBody, StringComparison.Ordinal);
        // Both cb0 layouts kept with vs_/fs_ prefixes and member renames
        Assert.Contains("cbuffer vs_cb0_buf : register(b0)", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("cbuffer fs_cb0_buf : register(b0)", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("vs_cb0_m0", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("fs_cb0_m0", res.HlslProgramBody, StringComparison.Ordinal);
        Assert.Contains("fs_cb0_m1", res.HlslProgramBody, StringComparison.Ordinal);
    }

    [Fact]
    public void BackendSelector_RespectsDefaultAndCustomPriority_AndSkipsGles100BelowMetal()
    {
        var dx = new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Dxbc, GpuProgramTypeName = "DX11VertexSM40", RawBlob = [1, 2, 3, 4] };
        var vk = new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Spirv, GpuProgramTypeName = "SPIRV", RawBlob = new byte[24] };
        var gles2 = new ShaderProgramVariant
        {
            Stage = ShaderStage.Vertex,
            GraphicsApi = GraphicsBackend.Gles,
            GpuProgramTypeName = "GLES20",
            RawBlob = Encoding.UTF8.GetBytes("#version 100\nattribute vec4 pos;\n")
        };
        var metalText = new ShaderProgramVariant
        {
            Stage = ShaderStage.Vertex,
            GraphicsApi = GraphicsBackend.Metal,
            GpuProgramTypeName = "Metal",
            RawBlob = Encoding.UTF8.GetBytes("#include <metal_stdlib>\nusing namespace metal;\nvertex void xlatMtlMain() {}")
        };
        var console = new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Console, GpuProgramTypeName = "PSSL", RawBlob = [0xDE, 0xAD, 0xBE, 0xEF] };

        var selector = new BackendSelector();

        // Default priority picks DXBC over SPIR-V
        BackendSelectionResult sel1 = selector.Select([vk, dx, metalText]);
        Assert.Equal(GraphicsBackend.Dxbc, sel1.ChosenVariant?.GraphicsApi);
        Assert.Contains("Selected Dxbc", sel1.SelectionReason, StringComparison.Ordinal);

        // Custom priority picks SPIR-V over DXBC
        selector.UpdatePriorityOrder([GraphicsBackend.Spirv, GraphicsBackend.Dxbc]);
        BackendSelectionResult sel2 = selector.Select([vk, dx]);
        Assert.Equal(GraphicsBackend.Spirv, sel2.ChosenVariant?.GraphicsApi);

        // GLES #version 100 is skipped in favor of MSL text
        BackendSelectionResult sel3 = selector.Select([gles2, metalText]);
        Assert.Equal(GraphicsBackend.Metal, sel3.ChosenVariant?.GraphicsApi);
        Assert.Contains("skipped GLES (#version 100 unsupported)", sel3.SelectionReason, StringComparison.Ordinal);

        // Console-only falls through to UnsupportedBackendConverter
        BackendSelectionResult sel4 = selector.Select([console]);
        Assert.Equal(UnsupportedBackendConverter.Id, sel4.Converter?.ConverterId);
        Assert.Contains("Unsupported:", sel4.SelectionReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ConversionCache_SeparatesStages_TracksStats_RespectsOptionsAndClear()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ShaderRipperCacheTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new ConversionCache(dir, enabled: true);
            byte[] sharedCombinedBlob = [1, 2, 3, 4, 5, 6, 7, 8];

            var vs = new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Spirv, GpuProgramTypeName = "SPIRV", RawBlob = sharedCombinedBlob, ProgramHash = "abc123" };
            var fs = new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Spirv, GpuProgramTypeName = "SPIRV", RawBlob = sharedCombinedBlob, ProgramHash = "abc123" };

            string keyVs = ConversionCache.ComputeCacheKey(vs, "smolv-spirv", "1.0.0", "opts1");
            string keyFs = ConversionCache.ComputeCacheKey(fs, "smolv-spirv", "1.0.0", "opts1");
            string keyVsNewOpts = ConversionCache.ComputeCacheKey(vs, "smolv-spirv", "1.0.0", "opts2");
            string keyVsNewVer = ConversionCache.ComputeCacheKey(vs, "smolv-spirv", "1.0.1", "opts1");

            Assert.NotEqual(keyVs, keyFs);
            Assert.NotEqual(keyVs, keyVsNewOpts);
            Assert.NotEqual(keyVs, keyVsNewVer);

            Assert.False(cache.TryGet(keyVs, out _));
            cache.Put(keyVs, new ConversionResult("// vs", true, [], "", SourceBackend: GraphicsBackend.Spirv, Stage: ShaderStage.Vertex));
            Assert.True(cache.TryGet(keyVs, out ConversionResult? hit));
            Assert.True(hit!.FromCache);
            Assert.Equal("// vs", hit.Hlsl);
            Assert.False(cache.TryGet(keyFs, out _));

            // Transient failures are not cached
            cache.Put(keyFs, new ConversionResult("// fail", false, [], "", ErrorMessage: "timeout", UnsupportedReason: null));
            Assert.False(cache.TryGet(keyFs, out _));

            CacheStats stats = cache.GetStats();
            Assert.Equal(1, stats.Hits);
            Assert.Equal(3, stats.Misses);
            Assert.Equal(1, stats.FilesOnDisk);

            // Deterministic unsupported IS cached
            cache.Put(keyFs, new ConversionResult("// unsup", false, [], "", UnsupportedReason: "GLES 2.0 (#version 100)"));
            Assert.True(cache.TryGet(keyFs, out ConversionResult? unsupHit));
            Assert.Equal("GLES 2.0 (#version 100)", unsupHit!.UnsupportedReason);

            int cleared = cache.Clear();
            Assert.Equal(2, cleared);
            Assert.Equal(0, cache.GetStats().FilesOnDisk);

            // Disabled cache always misses
            cache.Configure(dir, enabled: false);
            cache.Put(keyVs, new ConversionResult("// vs", true, [], ""));
            Assert.False(cache.TryGet(keyVs, out _));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DxbcConverter_DetectsSm5Escalation_AndGlslRejectsVersion100()
    {
        Assert.True(DxbcConverter.NeedsSm5Escalation("ps_4_0", "float x = ddx_coarse(uv.x);"));
        Assert.False(DxbcConverter.NeedsSm5Escalation("ps_4_0", "float x = ddx(uv.x);"));
        Assert.False(DxbcConverter.NeedsSm5Escalation("ps_5_0", "float x = ddx_coarse(uv.x);"));
        Assert.Equal("ps_5_0", DxbcConverter.EscalateProfileToSm5("ps_4_0"));

        var gles100 = new ShaderProgramVariant
        {
            Stage = ShaderStage.Fragment,
            GraphicsApi = GraphicsBackend.Gles,
            GpuProgramTypeName = "GLES30",
            RawBlob = Encoding.UTF8.GetBytes("#version 100\nvoid main() { gl_FragColor = vec4(1.0); }\n")
        };
        Assert.True(GlslConverter.IsGles2Version100(gles100));
        Assert.False(new GlslConverter(GraphicsBackend.Gles).CanConvert(gles100));
    }

    [Fact]
    public void ConversionTempScope_DeletesDirectoryOnDispose()
    {
        string path;
        using (var scope = new ConversionTempScope())
        {
            path = scope.DirectoryPath;
            string file = scope.CreateFilePath("probe", ".tmp");
            File.WriteAllText(file, "hello");
            Assert.True(File.Exists(file));
        }
        Assert.False(Directory.Exists(path));
    }
}

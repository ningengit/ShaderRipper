using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DXDecompiler;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Cli;

internal static partial class Stage5bRunner
{
    public static async Task<int> RunAsync(
        string mode,
        string scanRoot,
        string? tpkPath,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string? configuredFxc,
        string? configuredSpirvVal,
        string? configuredDxbcCompiler,
        string outDir)
    {
        Directory.CreateDirectory(outDir);
        string fxcPath = AppSettings.ResolveFxcPath(configuredFxc);
        string dxbcCompilerPath = ResolveTool(string.IsNullOrWhiteSpace(configuredDxbcCompiler) ? "tools/dxbc_compiler.exe" : configuredDxbcCompiler);
        string spirvCrossPath = ResolveTool("tools/spirv-cross.exe");
        string glslangPath = ResolveTool("tools/glslangValidator.exe");
        string spirvValPath = ResolveTool(string.IsNullOrWhiteSpace(configuredSpirvVal) ? "tools/spirv-val.exe" : configuredSpirvVal);

        var loader = new BundleLoader(new ShaderRipperLogger(Path.Combine(outDir, "cli.log")));
        if (!string.IsNullOrWhiteSpace(tpkPath) && File.Exists(tpkPath))
        {
            loader.SetClassDataTpkPath(tpkPath);
        }

        var options = new ConversionOptions
        {
            DxbcCompilerPath = dxbcCompilerPath,
            SpirvCrossPath = spirvCrossPath,
            GlslangValidatorPath = glslangPath,
            SpirvValPath = spirvValPath,
            ValidateSpirv = false,
            EnableCache = false,
            ReadabilityMode = ReadabilityMode.Off,
            ProcessTimeout = TimeSpan.FromSeconds(30)
        };

        return mode.ToLowerInvariant() switch
        {
            "diagnose-offsets" => await RunDiagnoseOffsetsAsync(loader, gamePaths, buildDirs, options, outDir),
            "item4-diag" => await RunItem4DiagAsync(loader, buildDirs, options, fxcPath, outDir),
            "item1" => await RunItem1GroundTruthAsync(loader, buildDirs, options, outDir),
            "item2" => await RunItem2RdefVerifyAsync(loader, gamePaths, buildDirs, options, fxcPath, outDir),
            "item3" => await RunItem3ReadabilityAsync(loader, gamePaths, buildDirs, options, fxcPath, outDir),
            "item5" => await RunItem5EndToEndAsync(loader, gamePaths, buildDirs, options, fxcPath, outDir),
            "samples" => await RunSamplesAsync(loader, buildDirs, options, outDir),
            _ => await Task.FromResult(1)
        };
    }

    private static async Task<int> RunDiagnoseOffsetsAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions options,
        string outDir)
    {
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        var dxbc = new DxbcConverter();
        using var scope = new ConversionTempScope();
        var ctx = new ConversionContext(options, scope.DirectoryPath);

        int totalUnmatched = 0;
        int insideMatrix = 0;
        int insideArray = 0;
        int insideStruct = 0;
        int subRegSplitInsideVec = 0;
        int trulyAbsent = 0;
        var examples = new List<string>();
        var samplerFlagCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var texMissingExamples = new List<string>();

        foreach (var (buildLabel, shaderName, _, variant) in cands)
        {
            ShaderProgramParameters? prm = variant.Parameters;
            if (prm is null) continue;

            foreach (var sp in prm.Samplers)
            {
                string key = $"flags=0x{sp.SamplerFlags:X}@{sp.BindPoint}";
                samplerFlagCounts[key] = samplerFlagCounts.GetValueOrDefault(key) + 1;
            }

            ConversionResult res = await dxbc.ConvertAsync(variant, ctx);
            if (!res.Success) continue;

            string hlsl = res.Hlsl.Replace("\r\n", "\n");
            string bodyOnly = ExtractFunctionBodies(hlsl);

            var cbBySlot = prm.ConstantBufferBindings.GroupBy(b => b.BindIndex).ToDictionary(g => g.Key, g => g.First().Name);
            var cbDefByName = prm.ConstantBuffers.GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (Match tm in Regex.Matches(hlsl, @"\bTexture\w*(?:<[^>]+>)?\s+(?<name>\w+)\s*:\s*register\(t(?<slot>\d+)\)\s*;"))
            {
                int slot = int.Parse(tm.Groups["slot"].Value, CultureInfo.InvariantCulture);
                if (!prm.TextureParams.Any(t => t.BindIndex == slot) && texMissingExamples.Count < 8)
                {
                    texMissingExamples.Add($"{shaderName} ({variant.Stage}): t{slot}; UnityTex=[{string.Join(", ", prm.TextureParams.Select(t => $"{t.Name}@t{t.BindIndex}/s{t.SamplerIndex}"))}]");
                }
            }

            foreach (Match cm in Regex.Matches(hlsl, @"cbuffer\s+(?<cbName>\w+)\s*:\s*register\(b(?<slot>\d+)\)\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline))
            {
                int slot = int.Parse(cm.Groups["slot"].Value, CultureInfo.InvariantCulture);
                if (!cbBySlot.TryGetValue(slot, out string? cbName) || !cbDefByName.TryGetValue(cbName, out var cbDef)) continue;

                var exactOffsets = new HashSet<int>();
                foreach (var v in cbDef.VectorParams) exactOffsets.Add(v.ByteOffset);
                foreach (var m in cbDef.MatrixParams)
                {
                    int rows = Math.Max(1, (int)m.RowCount);
                    int cnt = Math.Max(1, m.ArraySize);
                    for (int r = 0; r < rows * cnt; r++) exactOffsets.Add(m.ByteOffset + r * 16);
                }
                foreach (var st in cbDef.StructParams) exactOffsets.Add(st.ByteOffset);

                foreach (Match mm in Regex.Matches(cm.Groups["body"].Value, @"\b(?<type>[A-Za-z0-9_]+)\s+(?<memName>[A-Za-z_][A-Za-z0-9_]*)(?<arr>\s*\[[^\]]*\])?\s*:\s*packoffset\(c(?<reg>\d+)(?:\.(?<comp>[xyzw]))?\)\s*;"))
                {
                    string memName = mm.Groups["memName"].Value;
                    if (!Regex.IsMatch(bodyOnly, $@"\b{Regex.Escape(memName)}\b")) continue;
                    int reg = int.Parse(mm.Groups["reg"].Value, CultureInfo.InvariantCulture);
                    int comp = mm.Groups["comp"].Value switch { "y" => 1, "z" => 2, "w" => 3, _ => 0 };
                    int byteOff = reg * 16 + comp * 4;
                    if (exactOffsets.Contains(byteOff)) continue;

                    totalUnmatched++;
                    var hitVec = cbDef.VectorParams.FirstOrDefault(v => byteOff >= v.ByteOffset && byteOff < v.ByteOffset + Math.Max(1, v.ArraySize) * 16);
                    var hitMat = cbDef.MatrixParams.FirstOrDefault(m => byteOff >= m.ByteOffset && byteOff < m.ByteOffset + Math.Max(1, m.ArraySize) * Math.Max(1, (int)m.RowCount) * 16);
                    var hitSt = cbDef.StructParams.FirstOrDefault(s => byteOff >= s.ByteOffset && byteOff < s.ByteOffset + Math.Max(1, s.ArraySize) * Math.Max(16, s.StructSize));

                    string cls;
                    if (hitVec is not null && hitVec.ArraySize > 1) { insideArray++; cls = $"vecArray:{hitVec.Name}[{hitVec.ArraySize}]@{hitVec.ByteOffset}"; }
                    else if (hitVec is not null) { subRegSplitInsideVec++; cls = $"subRegSplit:{hitVec.Name}(dim={hitVec.Dim})@{hitVec.ByteOffset}"; }
                    else if (hitMat is not null) { insideMatrix++; cls = $"mat:{hitMat.Name}({hitMat.RowCount}x4[{hitMat.ArraySize}])@{hitMat.ByteOffset}"; }
                    else if (hitSt is not null) { insideStruct++; cls = $"struct:{hitSt.Name}({hitSt.StructSize}B)@{hitSt.ByteOffset}"; }
                    else { trulyAbsent++; cls = "trulyAbsent"; }

                    if (examples.Count < 20)
                    {
                        examples.Add($"[{buildLabel}] {shaderName} ({variant.Stage}) {cbName}@b{slot} {mm.Groups["type"].Value} {memName} @ byte {byteOff} (c{reg}.{mm.Groups["comp"].Value}) -> {cls}");
                    }
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Diagnose offset_not_in_unity_cb_table (total={totalUnmatched})");
        sb.AppendLine($"- inside vec array (ArraySize > 1): **{insideArray}**");
        sb.AppendLine($"- sub-register split inside scalar/vec param: **{subRegSplitInsideVec}**");
        sb.AppendLine($"- inside matrix range: **{insideMatrix}**");
        sb.AppendLine($"- inside struct range: **{insideStruct}**");
        sb.AppendLine($"- truly absent from CB table: **{trulyAbsent}**");
        sb.AppendLine();
        sb.AppendLine("## Examples");
        foreach (string e in examples) sb.AppendLine($"- `{e}`");
        sb.AppendLine();
        sb.AppendLine("## Sampler Flags Observed");
        foreach (var kv in samplerFlagCounts.OrderByDescending(k => k.Value).Take(20)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");
        sb.AppendLine();
        sb.AppendLine("## Missing Texture Slot Examples");
        foreach (string e in texMissingExamples) sb.AppendLine($"- `{e}`");

        await File.WriteAllTextAsync(Path.Combine(outDir, "diag_offsets.md"), sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunItem4DiagAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions options,
        string fxcPath,
        string outDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5b Item 4 Diagnostics");
        sb.AppendLine();

        // 1. Legacy Shaders/VertexLit/ShadowCaster (Vulkan / Linux 2022.3.62f3)
        var linux = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("linux", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(linux.FullPath))
        {
            var reps = await loader.LoadDetailedAsync([linux.FullPath]);
            var sh = reps.SelectMany(r => r.Shaders).FirstOrDefault(s => s.Name == "Legacy Shaders/VertexLit");
            if (sh is not null)
            {
                var sc = sh.SubShaders.SelectMany(ss => ss.Passes).FirstOrDefault(p => p.Name.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase));
                if (sc is not null)
                {
                    var svc = new ShaderConversionService(options);
                    AssembledPassResult ap = await svc.ConvertAndAssemblePassAsync(sc, default);
                    FxcCompileResult vr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.VertexProfile ?? "vs_5_0", "vert");
                    FxcCompileResult fr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.FragmentProfile ?? "ps_5_0", "frag");
                    sb.AppendLine("## 1. Legacy Shaders/VertexLit/ShadowCaster (Vulkan/Linux)");
                    sb.AppendLine($"- VS fxc: {vr.Succeeded} `{vr.StdErr.Trim()}`");
                    sb.AppendLine($"- FS fxc: {fr.Succeeded} `{fr.StdErr.Trim()}`");
                    sb.AppendLine("```hlsl");
                    sb.AppendLine(ap.HlslProgramBody);
                    sb.AppendLine("```");
                    sb.AppendLine();
                }
            }
        }

        // 2. Old 5.x GLES (5.5.6f1/android) fragment glslangValidator failures
        var old5x = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("556f1", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(old5x.FullPath))
        {
            var reps = await loader.LoadDetailedAsync([old5x.FullPath]);
            var shaders = reps.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();
            var glslConv = new GlslConverter(GraphicsBackend.Gles);
            using var scope = new ConversionTempScope();
            var ctx = new ConversionContext(options, scope.DirectoryPath);

            var errGroups = new Dictionary<string, (int Count, string SampleShader, string SampleError, string SampleGlsl)>(StringComparer.Ordinal);
            int totalFragFail = 0;

            foreach (var s in shaders)
            {
                foreach (var ss in s.SubShaders)
                {
                    foreach (var p in ss.Passes)
                    {
                        if (!string.Equals(p.PassType, "Pass", StringComparison.Ordinal)) continue;
                        var grp = HlslStageAssembler.SelectDefaultVariantGroup(p.Variants);
                        if (grp is null) continue;
                        var fsVar = grp.Variants.FirstOrDefault(v => v.Stage == ShaderStage.Fragment && v.GraphicsApi == GraphicsBackend.Gles);
                        if (fsVar is null || GlslConverter.IsGles2Version100(fsVar)) continue;

                        ConversionResult res = await glslConv.ConvertAsync(fsVar, ctx);
                        if (res.Success) continue;
                        totalFragFail++;

                        string key = NormalizeGlslangErrorKey(res.ErrorMessage ?? "unknown");
                        if (!errGroups.TryGetValue(key, out var cur))
                        {
                            string snippet = string.Join("\n", res.RawDisassembly.Replace("\r\n", "\n").Split('\n').Take(30));
                            errGroups[key] = (1, $"{s.Name}/{p.Name}", (res.ErrorMessage ?? "").Trim(), snippet);
                        }
                        else
                        {
                            errGroups[key] = (cur.Count + 1, cur.SampleShader, cur.SampleError, cur.SampleGlsl);
                        }
                    }
                }
            }

            sb.AppendLine($"## 2. Old 5.x GLES (5.5.6f1/android) Fragment Failures (total={totalFragFail})");
            foreach (var kv in errGroups.OrderByDescending(k => k.Value.Count))
            {
                sb.AppendLine($"### ({kv.Value.Count}x) `{kv.Key}` — e.g. `{kv.Value.SampleShader}`");
                sb.AppendLine("```text");
                sb.AppendLine(kv.Value.SampleError.Length > 600 ? kv.Value.SampleError[..600] : kv.Value.SampleError);
                sb.AppendLine("```");
                sb.AppendLine("```glsl");
                sb.AppendLine(kv.Value.SampleGlsl);
                sb.AppendLine("```");
                sb.AppendLine();
            }
        }

        string path = Path.Combine(outDir, "item4_diag.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine($"Wrote {path}");
        return 0;
    }

    private static async Task<int> RunItem1GroundTruthAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions options,
        string outDir)
    {
        var dxbcConv = new DxbcConverter();
        var spirvConv = new SpirvConverter();
        var glslConv = new GlslConverter(GraphicsBackend.Glsl);
        var glesConv = new GlslConverter(GraphicsBackend.Gles);
        using var scope = new ConversionTempScope();
        var ctx = new ConversionContext(options, scope.DirectoryPath);

        var statsByBackend = new Dictionary<GraphicsBackend, (int Compared, int InMatch, int OutMatch, int ResolvedFields, int UnresolvedFields)>();
        var mismatchSamples = new List<string>();

        foreach (var (ver, plat, path) in buildDirs)
        {
            if (ver.StartsWith("60006") || ver.StartsWith("60007") || ver.StartsWith("7000")) continue;
            if (!plat.Contains("linux", StringComparison.OrdinalIgnoreCase) &&
                !plat.Contains("windows", StringComparison.OrdinalIgnoreCase) &&
                !plat.Contains("android", StringComparison.OrdinalIgnoreCase)) continue;

            var reps = await loader.LoadDetailedAsync([path]);
            foreach (var s in reps.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial))
            {
                if (!s.BackendsPresent.Contains(GraphicsBackend.Dxbc)) continue;
                if (s.BackendsPresent.Count < 2) continue;

                foreach (var ss in s.SubShaders)
                {
                    foreach (var p in ss.Passes)
                    {
                        var grp = HlslStageAssembler.SelectDefaultVariantGroup(p.Variants);
                        if (grp is null) continue;

                        foreach (ShaderStage st in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
                        {
                            var dxVar = grp.Variants.FirstOrDefault(v => v.Stage == st && v.GraphicsApi == GraphicsBackend.Dxbc && v.RawBlob.Length >= 16);
                            if (dxVar is null) continue;

                            int dxOff = DxbcConverter.FindDxbcOffset(dxVar.RawBlob);
                            if (dxOff < 0) continue;
                            BytecodeContainer dxContainer;
                            try { dxContainer = BytecodeContainer.Parse(dxVar.RawBlob.AsSpan(dxOff).ToArray()); }
                            catch { continue; }

                            var origIn = (dxContainer.InputSignature?.Parameters ?? [])
                                .Select(x => $"{x.SemanticName.ToUpperInvariant()}:{x.SemanticIndex}")
                                .ToHashSet(StringComparer.Ordinal);
                            var origOut = (dxContainer.OutputSignature?.Parameters ?? [])
                                .Select(x => $"{x.SemanticName.ToUpperInvariant()}:{x.SemanticIndex}")
                                .ToHashSet(StringComparer.Ordinal);

                            foreach (GraphicsBackend other in new[] { GraphicsBackend.Spirv, GraphicsBackend.Glsl, GraphicsBackend.Gles })
                            {
                                var otherVar = grp.Variants.FirstOrDefault(v => v.Stage == st && v.GraphicsApi == other && v.RawBlob.Length >= 16);
                                if (otherVar is null) continue;
                                if (other == GraphicsBackend.Gles && GlslConverter.IsGles2Version100(otherVar)) continue;

                                ConversionResult res = other switch
                                {
                                    GraphicsBackend.Spirv => await spirvConv.ConvertAsync(otherVar, ctx),
                                    GraphicsBackend.Glsl => await glslConv.ConvertAsync(otherVar, ctx),
                                    _ => await glesConv.ConvertAsync(otherVar, ctx)
                                };
                                if (!res.Success) continue;

                                var inFields = HlslStructSemanticParser.ParseInputFields(res.Hlsl, st == ShaderStage.Vertex);
                                var outFields = HlslStructSemanticParser.ParseOutputFields(res.Hlsl, st == ShaderStage.Vertex);
                                var restIn = inFields.Select(f => f.SemanticKey).ToHashSet(StringComparer.Ordinal);
                                var restOut = outFields.Select(f => f.SemanticKey).ToHashSet(StringComparer.Ordinal);

                                bool inOk = restIn.SetEquals(origIn) || (st == ShaderStage.Fragment && restIn.IsSubsetOf(origIn));
                                bool outOk = restOut.SetEquals(origOut);

                                int resFields = inFields.Count(f => !f.IsUnresolved) + outFields.Count(f => !f.IsUnresolved);
                                int unresFields = inFields.Count(f => f.IsUnresolved) + outFields.Count(f => f.IsUnresolved);

                                var cur = statsByBackend.GetValueOrDefault(other);
                                statsByBackend[other] = (
                                    cur.Compared + 1,
                                    cur.InMatch + (inOk ? 1 : 0),
                                    cur.OutMatch + (outOk ? 1 : 0),
                                    cur.ResolvedFields + resFields,
                                    cur.UnresolvedFields + unresFields);

                                if ((!inOk || !outOk) && mismatchSamples.Count < 15)
                                {
                                    mismatchSamples.Add($"[{ver}/{plat}] {s.Name} ({st}, {other}): origIn=[{string.Join(",", origIn.Order())}] vs gotIn=[{string.Join(",", restIn.Order())}] | origOut=[{string.Join(",", origOut.Order())}] vs gotOut=[{string.Join(",", restOut.Order())}] (unres={unresFields})");
                                }
                            }
                        }
                    }
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5b Item 1 — Non-DXBC Semantic Ground-Truth Check (vs DXBC ISGN/OSGN)");
        sb.AppendLine();
        sb.AppendLine("| Backend | Programs Compared | Input Sem Match | Output Sem Match | Resolved Fields | Unresolved Fields |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var kv in statsByBackend.OrderBy(k => k.Key))
        {
            var s = kv.Value;
            sb.AppendLine($"| `{kv.Key}` | **{s.Compared}** | **{s.InMatch}/{s.Compared} ({Pct(s.InMatch, s.Compared)})** | **{s.OutMatch}/{s.Compared} ({Pct(s.OutMatch, s.Compared)})** | {s.ResolvedFields} | **{s.UnresolvedFields}** |");
        }
        sb.AppendLine();
        if (mismatchSamples.Count > 0)
        {
            sb.AppendLine("## Sample Mismatches");
            foreach (string m in mismatchSamples) sb.AppendLine($"- `{m}`");
        }

        string outPath = Path.Combine(outDir, "item1_ground_truth.md");
        await File.WriteAllTextAsync(outPath, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunItem2RdefVerifyAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string fxcPath,
        string outDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5b Item 2 — Mechanical FXC RDEF Name Verification");
        sb.AppendLine();

        var cands60 = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        await VerifyRdefSetAsync(sb, "60 DXBC Programs", cands60.Select(c => (c.ShaderName, c.Variant)).ToList(), baseOptions, fxcPath);

        if (gamePaths.Count > 0 && Directory.Exists(gamePaths[0]))
        {
            var reps = await loader.LoadDetailedAsync([gamePaths[0]]);
            var gameShaders = reps.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();
            var gameVariants = new List<(string ShaderName, ShaderProgramVariant Variant)>();
            foreach (ParsedShader s in gameShaders)
            {
                foreach (ShaderSubShader ss in s.SubShaders)
                {
                    foreach (ShaderPass p in ss.Passes)
                    {
                        var grp = HlslStageAssembler.SelectDefaultVariantGroup(p.Variants);
                        if (grp is null) continue;
                        foreach (ShaderStage st in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
                        {
                            var v = grp.Variants.FirstOrDefault(x => x.Stage == st && x.GraphicsApi == GraphicsBackend.Dxbc && x.RawBlob.Length >= 16);
                            if (v is not null) gameVariants.Add((s.Name, v));
                        }
                    }
                }
            }
            await VerifyRdefSetAsync(sb, $"Game Build Default-Variant DXBC Programs ({gameShaders.Count} shaders)", gameVariants, baseOptions, fxcPath);
        }

        string path = Path.Combine(outDir, "item2_rdef_verify.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task VerifyRdefSetAsync(
        StringBuilder sb,
        string label,
        List<(string ShaderName, ShaderProgramVariant Variant)> items,
        ConversionOptions baseOptions,
        string fxcPath)
    {
        var opts = baseOptions with { ReadabilityMode = ReadabilityMode.Conservative };
        var dxbcConv = new DxbcConverter();
        using var scope = new ConversionTempScope();
        var ctx = new ConversionContext(opts, scope.DirectoryPath);

        int convOk = 0, fxcOk = 0;
        int cbExpected = 0, cbMatched = 0;
        int memExpected = 0, memMatched = 0, memOffsetSizeMatch = 0;
        int texExpected = 0, texMatched = 0;
        int sampExpected = 0, sampMatched = 0;
        var unmatchedMemReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var fxcErrors = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (shaderName, variant) in items)
        {
            ConversionResult res = await dxbcConv.ConvertAsync(variant, ctx);
            if (!res.Success) continue;
            convOk++;

            FxcCompileResult fxc = await FxcVerifier.CompileAsync(fxcPath, res.Hlsl, res.ShaderProfile, res.EntryPoint ?? "main");
            if (!fxc.Succeeded || fxc.CompiledDxbc is null)
            {
                string ek = fxc.ErrorCategory ?? "unknown";
                fxcErrors[ek] = fxcErrors.GetValueOrDefault(ek) + 1;
                continue;
            }
            fxcOk++;

            ShaderProgramParameters? prm = variant.Parameters;
            if (prm is null) continue;

            BytecodeContainer recomp;
            try { recomp = BytecodeContainer.Parse(fxc.CompiledDxbc); }
            catch { continue; }
            var rdef = recomp.ResourceDefinition;
            if (rdef is null) continue;

            // 1. Cbuffer bindings (name + bind point)
            var rdefCbBinds = rdef.ResourceBindings
                .Where(b => b.Type == DXDecompiler.Chunks.Rdef.ShaderInputType.CBuffer)
                .ToDictionary(b => (int)b.BindPoint, b => b.Name);
            var rdefCbDefs = rdef.ConstantBuffers
                .GroupBy(c => c.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (var bind in prm.ConstantBufferBindings)
            {
                if (!rdefCbBinds.TryGetValue(bind.BindIndex, out string? actualName)) continue;
                cbExpected++;
                if (string.Equals(actualName, bind.Name, StringComparison.Ordinal))
                {
                    cbMatched++;
                }

                // 2. Members inside this CB that are referenced (not marked unused in RDEF or matched by offset)
                var cbDef = prm.ConstantBuffers.FirstOrDefault(c => string.Equals(c.Name, bind.Name, StringComparison.Ordinal));
                if (cbDef is null || !rdefCbDefs.TryGetValue(bind.Name, out var rdefCb)) continue;

                foreach (var rv in rdefCb.Variables)
                {
                    bool isUsed = rv.Flags.HasFlag(DXDecompiler.Chunks.Rdef.ShaderVariableFlags.Used);
                    if (!isUsed) continue;

                    // Look up Unity parameter at this offset
                    var uVec = cbDef.VectorParams.FirstOrDefault(v => v.ByteOffset == (int)rv.StartOffset);
                    var uMat = cbDef.MatrixParams.FirstOrDefault(m => m.ByteOffset == (int)rv.StartOffset);
                    if (uVec is null && uMat is null) continue;

                    memExpected++;
                    if (uVec is not null)
                    {
                        bool nameOk = string.Equals(rv.Name, uVec.Name, StringComparison.Ordinal);
                        int expSize = Math.Clamp((int)uVec.Dim, 1, 4) * 4 * Math.Max(1, uVec.ArraySize);
                        bool sizeOk = (int)rv.Size == expSize || (uVec.ArraySize > 1 && (int)rv.Size == uVec.ArraySize * 16 - (16 - Math.Clamp((int)uVec.Dim, 1, 4) * 4));
                        if (nameOk) memMatched++;
                        if (nameOk && sizeOk) memOffsetSizeMatch++;
                        else if (!nameOk)
                        {
                            string r = rv.Name.StartsWith("cb", StringComparison.Ordinal) ? "kept_generic_type_or_split" : $"mismatch:{rv.Name}!={uVec.Name}";
                            unmatchedMemReasons[r] = unmatchedMemReasons.GetValueOrDefault(r) + 1;
                        }
                    }
                    else if (uMat is not null)
                    {
                        bool nameOk = string.Equals(rv.Name, uMat.Name, StringComparison.Ordinal);
                        int expSize = Math.Max(1, (int)uMat.RowCount) * 16 * Math.Max(1, uMat.ArraySize);
                        bool sizeOk = (int)rv.Size == expSize;
                        if (nameOk) memMatched++;
                        if (nameOk && sizeOk) memOffsetSizeMatch++;
                        else if (!nameOk)
                        {
                            string r = rv.Name.StartsWith("cb", StringComparison.Ordinal) ? "kept_generic_matrix_layout" : $"mismatch:{rv.Name}!={uMat.Name}";
                            unmatchedMemReasons[r] = unmatchedMemReasons.GetValueOrDefault(r) + 1;
                        }
                    }
                }
            }

            // 3. Textures (name + bind point)
            var rdefTexBinds = rdef.ResourceBindings
                .Where(b => b.Type == DXDecompiler.Chunks.Rdef.ShaderInputType.Texture)
                .ToDictionary(b => (int)b.BindPoint, b => b.Name);
            foreach (var tp in prm.TextureParams)
            {
                if (!rdefTexBinds.TryGetValue(tp.BindIndex, out string? actualTex)) continue;
                texExpected++;
                if (string.Equals(actualTex, tp.Name, StringComparison.Ordinal)) texMatched++;
            }

            // 4. Samplers (name + bind point)
            var rdefSampBinds = rdef.ResourceBindings
                .Where(b => b.Type == DXDecompiler.Chunks.Rdef.ShaderInputType.Sampler)
                .ToDictionary(b => (int)b.BindPoint, b => b.Name);
            foreach (var tp in prm.TextureParams.Where(t => t.SamplerIndex >= 0 && !string.IsNullOrEmpty(t.Name)))
            {
                if (!rdefSampBinds.TryGetValue(tp.SamplerIndex, out string? actualSamp)) continue;
                sampExpected++;
                if (string.Equals(actualSamp, "sampler" + tp.Name, StringComparison.Ordinal)) sampMatched++;
            }
        }

        sb.AppendLine($"## {label} (total={items.Count})");
        sb.AppendLine($"- Converted OK (full denom): **{convOk}/{items.Count} ({Pct(convOk, items.Count)})**");
        sb.AppendLine($"- Recompiled w/ `fxc` (full denom): **{fxcOk}/{items.Count} ({Pct(fxcOk, items.Count)})**");
        sb.AppendLine($"- RDEF Cbuffer name+slot match: **{cbMatched}/{cbExpected} ({Pct(cbMatched, cbExpected)})**");
        sb.AppendLine($"- RDEF Used member name match: **{memMatched}/{memExpected} ({Pct(memMatched, memExpected)})** (exact offset+size: **{memOffsetSizeMatch}/{memExpected} ({Pct(memOffsetSizeMatch, memExpected)})**)");
        sb.AppendLine($"- RDEF Texture name+slot match: **{texMatched}/{texExpected} ({Pct(texMatched, texExpected)})**");
        sb.AppendLine($"- RDEF Sampler name+slot match: **{sampMatched}/{sampExpected} ({Pct(sampMatched, sampExpected)})**");
        if (fxcErrors.Count > 0)
        {
            sb.AppendLine("- FXC errors:");
            foreach (var kv in fxcErrors.OrderByDescending(k => k.Value).Take(10)) sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
        }
        if (unmatchedMemReasons.Count > 0)
        {
            sb.AppendLine("- Unmatched used member reasons:");
            foreach (var kv in unmatchedMemReasons.OrderByDescending(k => k.Value).Take(10)) sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
        }
        sb.AppendLine();
    }

    private static async Task<int> RunItem3ReadabilityAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string fxcPath,
        string outDir)
    {
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        var modes = new[] { ReadabilityMode.Off, ReadabilityMode.Conservative, ReadabilityMode.Readable };
        var dxbc = new DxbcConverter();
        using var scope = new ConversionTempScope();

        var linesMap = modes.ToDictionary(m => m, _ => new List<int>());
        var tempsMap = modes.ToDictionary(m => m, _ => new List<int>());
        var depthMap = modes.ToDictionary(m => m, _ => new List<int>());
        var fxcOkMap = modes.ToDictionary(m => m, _ => 0);
        var changes = new List<string>();
        var samples = new List<(string Name, string Off, string Cons, string Read)>();

        foreach (var (_, shaderName, _, variant) in cands)
        {
            var hlslByMode = new Dictionary<ReadabilityMode, string>();
            bool offOk = false;
            string profile = "vs_4_0";
            string entry = "main";

            foreach (ReadabilityMode mode in modes)
            {
                var ctx = new ConversionContext(baseOptions with { ReadabilityMode = mode, MaxExpressionDepth = 4 }, scope.DirectoryPath);
                ConversionResult res = await dxbc.ConvertAsync(variant, ctx);
                if (!res.Success) break;
                hlslByMode[mode] = res.Hlsl;
                profile = res.ShaderProfile;
                entry = res.EntryPoint ?? "main";

                var m = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Measure(res.Hlsl);
                linesMap[mode].Add(m.LineCount);
                tempsMap[mode].Add(m.TempCount);
                depthMap[mode].Add(m.MaxExprNestingDepth);

                FxcCompileResult fxc = await FxcVerifier.CompileAsync(fxcPath, res.Hlsl, profile, entry);
                if (fxc.Succeeded) fxcOkMap[mode]++;
                if (mode == ReadabilityMode.Off) offOk = fxc.Succeeded;
                else if (fxc.Succeeded != offOk)
                {
                    changes.Add($"{shaderName} ({variant.Stage} {profile}) [{mode}]: Off={offOk} -> {fxc.Succeeded} ({fxc.ErrorCategory})");
                }
            }

            if (samples.Count < 3 &&
                hlslByMode.Count == 3 &&
                (shaderName.StartsWith("Hidden/", StringComparison.Ordinal) || shaderName.StartsWith("TextMeshPro/", StringComparison.Ordinal)) &&
                ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Measure(hlslByMode[ReadabilityMode.Off]).TempCount >= 10)
            {
                samples.Add((shaderName + $" ({variant.Stage})", hlslByMode[ReadabilityMode.Off], hlslByMode[ReadabilityMode.Conservative], hlslByMode[ReadabilityMode.Readable]));
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Stage 5b Item 3 — Readability Modes on 60 DXBC Programs (maxDepth=4)");
        sb.AppendLine();
        sb.AppendLine("| Mode | Programs Tested | Avg Lines | Avg Temps (`_NN`) | Avg Max Depth | `fxc` OK (Full Denom) |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (ReadabilityMode mode in modes)
        {
            int n = linesMap[mode].Count;
            sb.AppendLine($"| `{mode}` | {n} | {(n > 0 ? linesMap[mode].Average().ToString("F1", CultureInfo.InvariantCulture) : "n/a")} | {(n > 0 ? tempsMap[mode].Average().ToString("F1", CultureInfo.InvariantCulture) : "n/a")} | {(n > 0 ? depthMap[mode].Average().ToString("F1", CultureInfo.InvariantCulture) : "n/a")} | **{fxcOkMap[mode]}/{cands.Count} ({Pct(fxcOkMap[mode], cands.Count)})** |");
        }
        sb.AppendLine();
        sb.AppendLine($"- FXC status changes vs `Off`: **{changes.Count}**");
        foreach (string c in changes) sb.AppendLine($"  - {c}");
        sb.AppendLine();

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            sb.AppendLine($"## Sample {i + 1}: `{s.Name}`");
            sb.AppendLine("### `Off` (function body excerpt)");
            sb.AppendLine("```hlsl");
            foreach (string l in ExtractBodyExcerpt(s.Off, 20)) sb.AppendLine(l);
            sb.AppendLine("```");
            sb.AppendLine("### `Readable` (max depth 4, function body excerpt)");
            sb.AppendLine("```hlsl");
            foreach (string l in ExtractBodyExcerpt(s.Read, 20)) sb.AppendLine(l);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        string path = Path.Combine(outDir, "item3_readability.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static IEnumerable<string> ExtractBodyExcerpt(string hlsl, int maxLines)
    {
        string[] lines = hlsl.Replace("\r\n", "\n").Split('\n');
        int start = Array.FindIndex(lines, l => l.Contains("void vert_main()", StringComparison.Ordinal) || l.Contains("void frag_main()", StringComparison.Ordinal));
        if (start < 0) start = 0;
        return lines.Skip(start).Take(maxLines);
    }

    private static async Task<int> RunItem5EndToEndAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string fxcPath,
        string outDir)
    {
        var opts = baseOptions with { ReadabilityMode = ReadabilityMode.Conservative, MaxExpressionDepth = 4 };
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5b Item 5 — Full-Denominator End-to-End Verification");
        sb.AppendLine();

        if (gamePaths.Count > 0 && Directory.Exists(gamePaths[0]))
        {
            await VerifyBuildFullDenomAsync(sb, "Game Build (2020.3.49f1, Win DXBC)", loader, [gamePaths[0]], opts, fxcPath, Path.Combine(outDir, "game_export"));
        }

        var targets = new List<(string Label, (string VersionLabel, string PlatformLabel, string FullPath) Build)>();
        var android = buildDirs.FirstOrDefault(b => b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) && b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(android.FullPath)) targets.Add(("Android GLES3 (2022.3.62f3/android)", android));
        var linux = buildDirs.FirstOrDefault(b => b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) && b.PlatformLabel.Contains("linux", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(linux.FullPath)) targets.Add(("Vulkan / Linux (2022.3.62f3/linux)", linux));
        var old5x = buildDirs.FirstOrDefault(b => b.VersionLabel.Replace(".", "").Contains("556f1", StringComparison.OrdinalIgnoreCase) && b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(old5x.FullPath)) targets.Add(("Old 5.x GLES (5.5.6f1/android)", old5x));

        foreach (var (label, b) in targets)
        {
            await VerifyBuildFullDenomAsync(sb, label, loader, [b.FullPath], opts, fxcPath, exportDir: null);
        }

        string path = Path.Combine(outDir, "item5_e2e.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task VerifyBuildFullDenomAsync(
        StringBuilder sb,
        string label,
        BundleLoader loader,
        IReadOnlyList<string> inputs,
        ConversionOptions baseOptions,
        string fxcPath,
        string? exportDir)
    {
        var reps = await loader.LoadDetailedAsync(inputs);
        var allShaders = reps.SelectMany(r => r.Shaders).ToList();
        var exportable = allShaders.Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();

        string cacheDir = Path.Combine(Path.GetTempPath(), "ShaderRipper_5bCache_" + Guid.NewGuid().ToString("N"));
        try
        {
            var opts = baseOptions with { CacheDirectory = cacheDir, EnableCache = true };
            var coldSvc = new ShaderConversionService(opts);
            coldSvc.ResetCacheStats();
            var swCold = Stopwatch.StartNew();
            CacheStats coldStats = await coldSvc.ConvertShadersAsync(exportable);
            swCold.Stop();

            foreach (var s in exportable)
                foreach (var ss in s.SubShaders)
                    foreach (var p in ss.Passes) p.AssembledPass = null;

            var warmSvc = new ShaderConversionService(opts);
            warmSvc.ResetCacheStats();
            var swWarm = Stopwatch.StartNew();
            CacheStats warmStats = await warmSvc.ConvertShadersAsync(exportable);
            swWarm.Stop();

            if (!string.IsNullOrWhiteSpace(exportDir))
            {
                await new ShaderExporter(new ShaderLabWriter(), null, null).ExportAsync(allShaders, exportDir);
            }

            int nonEmptyPasses = 0, conv = 0, partial = 0, stub = 0, unsup = 0;
            int totalWithVs = 0, totalWithFs = 0;
            int vsOk = 0, fsOk = 0, fullPassOk = 0;
            int unresolvedSemFields = 0;
            var errClasses = new Dictionary<string, int>(StringComparer.Ordinal);
            var byBackend = new Dictionary<string, (int Total, int Ok)>(StringComparer.Ordinal);

            var work = new List<(string Name, ShaderPass Pass, AssembledPassResult Ap)>();
            foreach (var s in exportable)
            {
                foreach (var ss in s.SubShaders)
                {
                    foreach (var p in ss.Passes)
                    {
                        if (!string.Equals(p.PassType, "Pass", StringComparison.Ordinal)) continue;
                        var ap = p.AssembledPass;
                        if (ap is null || ap.Outcome == PassAssemblyOutcome.Empty) continue;
                        nonEmptyPasses++;
                        if (ap.Outcome == PassAssemblyOutcome.Converted) conv++;
                        else if (ap.Outcome == PassAssemblyOutcome.PartialFallback) partial++;
                        else if (ap.Outcome == PassAssemblyOutcome.FallbackStub) stub++;
                        else if (ap.Outcome == PassAssemblyOutcome.Unsupported) unsup++;

                        var grp = HlslStageAssembler.SelectDefaultVariantGroup(p.Variants);
                        if (grp is not null)
                        {
                            if (grp.Variants.Any(v => v.Stage == ShaderStage.Vertex)) totalWithVs++;
                            if (grp.Variants.Any(v => v.Stage == ShaderStage.Fragment)) totalWithFs++;
                        }
                        work.Add((s.Name, p, ap));
                    }
                }
            }

            object gate = new();
            await Parallel.ForEachAsync(
                work,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                async (item, ct) =>
                {
                    var ap = item.Ap;
                    string backendKey = (ap.VertexBackendSummary ?? ap.FragmentBackendSummary ?? "Unknown").Split(' ')[0];
                    int unres = Regex.Matches(ap.HlslProgramBody, @"// semantics unresolved", RegexOptions.IgnoreCase).Count;

                    bool hasVs = !string.IsNullOrWhiteSpace(ap.VertexProfile) && ap.VertexProfile != "msl_comment" && ap.VertexProfile != "unsupported";
                    bool hasFs = !string.IsNullOrWhiteSpace(ap.FragmentProfile) && ap.FragmentProfile != "msl_comment" && ap.FragmentProfile != "unsupported";
                    bool thisVsOk = !hasVs;
                    bool thisFsOk = !hasFs;
                    string? vsErr = null, fsErr = null;

                    if (ap.Outcome == PassAssemblyOutcome.Converted && !string.IsNullOrWhiteSpace(ap.PragmaTarget))
                    {
                        if (hasVs)
                        {
                            var vr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.VertexProfile!, "vert", ct);
                            thisVsOk = vr.Succeeded;
                            vsErr = vr.ErrorCategory;
                        }
                        if (hasFs)
                        {
                            var fr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.FragmentProfile!, "frag", ct);
                            thisFsOk = fr.Succeeded;
                            fsErr = fr.ErrorCategory;
                        }
                    }

                    bool passFullOk = ap.Outcome == PassAssemblyOutcome.Converted && thisVsOk && thisFsOk && (hasVs || hasFs);
                    lock (gate)
                    {
                        unresolvedSemFields += unres;
                        if (ap.Outcome == PassAssemblyOutcome.Converted && hasVs && thisVsOk) vsOk++;
                        if (ap.Outcome == PassAssemblyOutcome.Converted && hasFs && thisFsOk) fsOk++;
                        if (passFullOk) fullPassOk++;
                        else
                        {
                            string ek = ap.Outcome != PassAssemblyOutcome.Converted
                                ? $"{ap.Outcome}: {ShortErr(ap.FailureOrUnsupportedReason)}"
                                : (!thisVsOk ? $"VS {vsErr}" : $"FS {fsErr}");
                            errClasses[ek] = errClasses.GetValueOrDefault(ek) + 1;
                        }
                        var cur = byBackend.GetValueOrDefault(backendKey);
                        byBackend[backendKey] = (cur.Total + 1, cur.Ok + (passFullOk ? 1 : 0));
                    }
                });

            sb.AppendLine($"## {label}");
            sb.AppendLine($"- Shaders: **{exportable.Count}/{allShaders.Count}** exportable");
            sb.AppendLine($"- Passes (non-empty full denom = **{nonEmptyPasses}**): Converted={conv}, PartialFallback={partial}, FallbackStub={stub}, Unsupported={unsup}");
            sb.AppendLine($"- Vertex `fxc` OK (full denom): **{vsOk}/{totalWithVs} ({Pct(vsOk, totalWithVs)})**");
            sb.AppendLine($"- Fragment `fxc` OK (full denom): **{fsOk}/{totalWithFs} ({Pct(fsOk, totalWithFs)})**");
            sb.AppendLine($"- **Overall pass rate (full denom, no fallback allowed):** **{fullPassOk}/{nonEmptyPasses} ({Pct(fullPassOk, nonEmptyPasses)})**");
            sb.AppendLine($"- Unresolved semantic fields (`// semantics unresolved`): **{unresolvedSemFields}**");
            sb.AppendLine("- By backend: " + string.Join(", ", byBackend.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value.Ok}/{k.Value.Total} ({Pct(k.Value.Ok, k.Value.Total)})")));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- Cold: **{swCold.Elapsed.TotalSeconds:0.00}s** ({coldStats.Hits}/{coldStats.TotalLookups}, {coldStats.HitRatePercent:0.0}%) | Warm: **{swWarm.Elapsed.TotalSeconds:0.00}s** ({warmStats.Hits}/{warmStats.TotalLookups}, **{warmStats.HitRatePercent:0.0}%**)"));
            if (errClasses.Count > 0)
            {
                sb.AppendLine("- Failure / fallback classes:");
                foreach (var kv in errClasses.OrderByDescending(k => k.Value).Take(10)) sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
            }
            sb.AppendLine();
        }
        finally
        {
            try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true); } catch { }
        }
    }

    private static string ShortErr(string? err)
    {
        if (string.IsNullOrWhiteSpace(err)) return "unknown";
        string s = Regex.Replace(err.Replace("\r", " ").Replace("\n", " "), @"[A-Za-z]:\\[^\s:]+", "<tmp>");
        return s.Length > 72 ? s[..69] + "..." : s;
    }

    private static async Task<int> RunSamplesAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string outDir)
    {
        var opts = baseOptions with { EnableCache = false, ReadabilityMode = ReadabilityMode.Conservative };
        var svc = new ShaderConversionService(opts);
        var writer = new ShaderLabWriter();
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5b Samples (Unity Built-in / Package Shaders Only)");
        sb.AppendLine();

        var uwp = buildDirs.FirstOrDefault(b => b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) && b.PlatformLabel.Contains("uwp", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(uwp.FullPath))
        {
            var reps = await loader.LoadDetailedAsync([uwp.FullPath]);
            var oks = reps.SelectMany(r => r.Shaders).Where(s => s.Status == ShaderStatus.Ok).ToList();
            foreach (string name in new[] { "TextMeshPro/Bitmap", "Sprites/Default" })
            {
                var sh = oks.FirstOrDefault(s => s.Name == name);
                if (sh is null) continue;
                await svc.ConvertShadersAsync([sh]);
                AppendSample(sb, $"2022.3.62f3/UWP (DXBC, renamed + Conservative): `{sh.Name}`", writer.Write(sh));
            }
        }

        var old5x = buildDirs.FirstOrDefault(b => b.VersionLabel.Replace(".", "").Contains("556f1", StringComparison.OrdinalIgnoreCase) && b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(old5x.FullPath))
        {
            var reps = await loader.LoadDetailedAsync([old5x.FullPath]);
            var sh = reps.SelectMany(r => r.Shaders).FirstOrDefault(s => s.Status == ShaderStatus.Ok && s.Name == "Sprites/Default");
            if (sh is not null)
            {
                await svc.ConvertShadersAsync([sh]);
                AppendSample(sb, $"5.5.6f1/android (GLES 3.0, restored semantics + Conservative): `{sh.Name}`", writer.Write(sh));
            }
        }

        string path = Path.Combine(outDir, "item5_samples.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine($"Wrote {path}");
        return 0;
    }

    private static void AppendSample(StringBuilder sb, string title, string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        sb.AppendLine($"### {title} ({lines.Length} total lines, first {Math.Min(120, lines.Length)})");
        sb.AppendLine("```hlsl");
        foreach (string l in lines.Take(120)) sb.AppendLine(l);
        sb.AppendLine("```");
        sb.AppendLine();
    }

    private static string NormalizeGlslangErrorKey(string err)
    {
        string[] lines = err.Replace("\r", "").Split('\n');
        string? e = lines.FirstOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)) ?? lines[0];
        string cleaned = Regex.Replace(e, @"ERROR:\s*[^:]+:\d+:\s*", "ERROR: ");
        cleaned = Regex.Replace(cleaned, @"[A-Za-z]:\\[^\s:]+", "<tmp>");
        return cleaned.Length > 100 ? cleaned[..97] + "..." : cleaned.Trim();
    }

    private static string ExtractFunctionBodies(string hlsl)
    {
        string stripped = Regex.Replace(hlsl, @"cbuffer\s+\w+\s*:\s*register\([^)]+\)\s*\{[^}]*\}\s*;", string.Empty, RegexOptions.Singleline);
        stripped = Regex.Replace(stripped, @"struct\s+\w+\s*\{[^}]*\}\s*;", string.Empty, RegexOptions.Singleline);
        stripped = Regex.Replace(stripped, @"^\s*(?:Texture|Sampler|Buffer|StructuredBuffer|RW)\w*[^\n]*;\s*$", string.Empty, RegexOptions.Multiline);
        return stripped;
    }

    private static async Task<List<(string BuildLabel, string ShaderName, ShaderOrigin Origin, ShaderProgramVariant Variant)>> Load60DxbcCandidatesAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs)
    {
        var result = new List<(string, string, ShaderOrigin, ShaderProgramVariant)>();
        if (gamePaths.Count > 0 && Directory.Exists(gamePaths[0]))
        {
            var reports = await loader.LoadDetailedAsync([gamePaths[0]]);
            var shaders = reports.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();
            result.AddRange(SelectDxbcSpread(shaders, "Game (2020.3.49f1)", 45));
        }

        var uwp = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("uwp", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(uwp.FullPath) && Directory.Exists(uwp.FullPath))
        {
            var reports = await loader.LoadDetailedAsync([uwp.FullPath]);
            var shaders = reports.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();
            result.AddRange(SelectDxbcSpread(shaders, "2022.3.62f3/uwp", 15));
        }
        return result;
    }

    private static List<(string, string, ShaderOrigin, ShaderProgramVariant)> SelectDxbcSpread(List<ParsedShader> shaders, string buildLabel, int targetCount)
    {
        var all = new List<(string Build, string Name, ShaderOrigin Origin, ShaderProgramVariant Var)>();
        foreach (ParsedShader s in shaders)
        {
            var dxbcVars = s.Variants.Where(v => v.GraphicsApi == GraphicsBackend.Dxbc && v.RawBlob.Length >= 16).ToList();
            foreach (ShaderStage st in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                var sv = dxbcVars.Where(v => v.Stage == st).OrderBy(v => v.RawBlob.Length).ToList();
                if (sv.Count > 0) all.Add((buildLabel, s.Name, s.Classification.Origin, sv[sv.Count / 2]));
            }
        }

        var picked = new List<(string, string, ShaderOrigin, ShaderProgramVariant)>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var byOrigin = all.GroupBy(c => c.Origin)
            .OrderByDescending(g => g.Key is ShaderOrigin.ShaderGraph or ShaderOrigin.SrpHandwritten or ShaderOrigin.BuiltInRP)
            .ThenBy(g => g.Key.ToString()).ToList();

        int quota = Math.Max(1, targetCount / Math.Max(1, byOrigin.Count));
        foreach (var g in byOrigin)
        {
            var sorted = g.OrderBy(c => c.Var.GpuProgramTypeName.Contains("SM50", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(c => c.Var.Stage).ThenBy(c => c.Var.RawBlob.Length).ToList();
            foreach (var c in SampleEvenly(sorted, Math.Min(quota, sorted.Count)))
            {
                if (keys.Add($"{c.Name}|{c.Var.Stage}|{c.Var.ProgramHash}")) picked.Add(c);
            }
        }

        if (picked.Count < targetCount)
        {
            var rem = all.Where(c => !keys.Contains($"{c.Name}|{c.Var.Stage}|{c.Var.ProgramHash}")).OrderBy(c => c.Var.RawBlob.Length).ToList();
            picked.AddRange(SampleEvenly(rem, targetCount - picked.Count));
        }

        return picked.Take(targetCount).ToList();
    }

    private static List<T> SampleEvenly<T>(IReadOnlyList<T> items, int count)
    {
        if (count <= 0 || items.Count == 0) return [];
        if (count >= items.Count) return items.ToList();
        if (count == 1) return [items[items.Count / 2]];
        var res = new List<T>(count);
        for (int i = 0; i < count; i++) res.Add(items[(int)Math.Round(i * (items.Count - 1) / (double)(count - 1))]);
        return res;
    }

    private static string Pct(int num, int den) =>
        den == 0 ? "n/a" : string.Create(CultureInfo.InvariantCulture, $"{100.0 * num / den:0.0}%");

    private static string ResolveTool(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) return path;
        string b = Path.Combine(AppContext.BaseDirectory, path);
        return File.Exists(b) ? b : Path.Combine(Directory.GetCurrentDirectory(), path);
    }
}

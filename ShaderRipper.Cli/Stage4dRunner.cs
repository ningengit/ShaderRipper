using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Decoding;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Cli;

internal static partial class Stage4dRunner
{
    public static async Task<int> RunAsync(
        string mode,
        string scanRoot,
        string? tpkPath,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string fxcPath,
        string spirvValPath,
        string dxbcCompilerPath,
        string outDir)
    {
        Directory.CreateDirectory(outDir);
        string spirvCrossPath = ResolveTool("tools/spirv-cross.exe");
        string glslangPath = ResolveTool("tools/glslangValidator.exe");
        string resolvedVal = ResolveTool(spirvValPath);
        string resolvedDxbc = ResolveTool(dxbcCompilerPath);
        string resolvedFxc = ResolveTool(fxcPath);

        var logger = new ShaderRipperLogger();
        var loader = new BundleLoader(logger, tpkPath);

        return mode.ToLowerInvariant() switch
        {
            "smolv" => await RunSmolVDiagAsync(loader, buildDirs, resolvedVal, outDir),
            "item3" => await RunItem3Async(loader, gamePaths, buildDirs, resolvedDxbc, resolvedVal, spirvCrossPath, resolvedFxc, outDir),
            "item4" => await RunItem4ReadabilityAsync(loader, gamePaths, buildDirs, resolvedDxbc, resolvedVal, spirvCrossPath, resolvedFxc, outDir),
            "item5" => await RunItem5NameMatchAsync(loader, gamePaths, buildDirs, resolvedDxbc, resolvedVal, spirvCrossPath, outDir),
            "item6" => await RunItem6GlslAndMetalAsync(loader, buildDirs, glslangPath, spirvCrossPath, resolvedFxc, outDir),
            _ => UnknownMode(mode)
        };
    }

    private static int UnknownMode(string mode)
    {
        Console.Error.WriteLine($"Unknown --stage4d mode: {mode}");
        return 1;
    }

    private static async Task<int> RunSmolVDiagAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string spirvValPath,
        string outDir)
    {
        string spirvDis = ResolveVulkanTool("spirv-dis.exe");
        var targets = new[] { ("567f1", "android"), ("2019441f2", "linux"), ("2020349f1", "linux"), ("2022362f3", "linux"), ("6000329f1", "linux") };
        var sb = new StringBuilder();
        int dumpedTotal = 0;

        foreach (var (verKey, platKey) in targets)
        {
            var build = buildDirs.FirstOrDefault(b =>
                b.VersionLabel.Replace(".", "").Contains(verKey, StringComparison.OrdinalIgnoreCase) &&
                b.PlatformLabel.Contains(platKey, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(build.FullPath) || !Directory.Exists(build.FullPath))
            {
                sb.AppendLine($"Build {verKey}/{platKey} not found.");
                continue;
            }

            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([build.FullPath]);
            var spvVariants = reports.SelectMany(r => r.Shaders)
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
                .SelectMany(s => s.Variants.Select(v => (Shader: s.Name, Variant: v)))
                .Where(x => x.Variant.GraphicsApi == GraphicsBackend.Spirv && x.Variant.RawBlob.Length >= 20)
                .Take(25)
                .ToList();

            int ok = 0;
            int fail = 0;
            int okTrue = 0;
            int okFalse = 0;
            int smol0 = 0;
            int smol1 = 0;
            int failIdx = 0;
            foreach (var (shaderName, v) in spvVariants)
            {
                if (!SpirvSpikeConverter.TrySplitContainer(v.RawBlob, v.Stage, out byte[] smolv, out _, out _))
                {
                    continue;
                }

                uint verWord = BinaryPrimitives.ReadUInt32LittleEndian(smolv.AsSpan(4, 4));
                int sv = (int)(verWord >> 24);
                if (sv == 0) smol0++; else smol1++;

                bool decFalse = SmolVDecoder.TryDecodeCore(smolv, false, out byte[] spvFalse, out _, out _);
                bool decTrue = SmolVDecoder.TryDecodeCore(smolv, true, out byte[] spvTrue, out _, out _);

                if (decFalse)
                {
                    string t = Path.Combine(outDir, $"_chkF_{failIdx}.spv");
                    await File.WriteAllBytesAsync(t, spvFalse);
                    var vf = await ExternalProcessRunner.RunAsync(spirvValPath, [t], ExternalProcessRunner.DefaultTimeout);
                    if (vf.Succeeded) okFalse++;
                    File.Delete(t);
                }
                if (decTrue)
                {
                    string t = Path.Combine(outDir, $"_chkT_{failIdx}.spv");
                    await File.WriteAllBytesAsync(t, spvTrue);
                    var vt = await ExternalProcessRunner.RunAsync(spirvValPath, [t], ExternalProcessRunner.DefaultTimeout);
                    if (vt.Succeeded) okTrue++;
                    File.Delete(t);
                }

                bool decDefault = SmolVDecoder.TryDecode(smolv, out byte[] spv, out _);
                bool decLegacy = false;

                if (!decDefault && !decLegacy)
                {
                    fail++;
                    continue;
                }

                string tmpSpv = Path.Combine(outDir, $"{verKey}_{platKey}_{failIdx}_{v.Stage}.spv");
                await File.WriteAllBytesAsync(tmpSpv, spv);
                var val = await ExternalProcessRunner.RunAsync(spirvValPath, [tmpSpv], ExternalProcessRunner.DefaultTimeout);
                File.Delete(tmpSpv);
                if (val.Succeeded) ok++;
                else fail++;
                failIdx++;
            }

            sb.AppendLine($"SUMMARY {verKey}/{platKey}: smolV0={smol0}, smolV1={smol1}, currentOk={ok}/{ok + fail}, legacyFalseOk={okFalse}/{ok + fail}, legacyTrueOk={okTrue}/{ok + fail}");
            sb.AppendLine();
        }

        string report = Path.Combine(outDir, "smolv_diag.txt");
        await File.WriteAllTextAsync(report, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunItem3Async(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string dxbcCompilerPath,
        string spirvValPath,
        string spirvCrossPath,
        string fxcPath,
        string outDir)
    {
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        var sb = new StringBuilder();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Hidden/Internal-GUIRoundedRectWithColorPerBorder",
            "TextMeshPro/Bitmap Custom Atlas",
            "TextMeshPro/Distance Field (Surface)",
            "Hidden/GraphView/GraphViewUIE",
            "Hidden/TextCore/Distance Field SSD",
            "Hidden/Universal Render Pipeline/XR/XROcclusionMesh"
        };

        int compOk = 0, valOk = 0, crossOk = 0, rawFxcOk = 0, restFxcOk = 0;
        int semInOk = 0, semOutOk = 0, shexOk = 0, parsedBoth = 0;
        int sm40Pass = 0, sm40Fail = 0;

        foreach (var (buildLabel, shaderName, origin, variant) in cands)
        {
            var res = await DxbcSpirvSpikeConverter.ConvertAsync(variant, dxbcCompilerPath, spirvValPath, spirvCrossPath);
            if (res.DxbcCompilerSucceeded) compOk++;
            if (res.SpirvValSucceeded) valOk++;
            if (res.SpirvCrossSucceeded) crossOk++;

            var rawFxc = await FxcVerifier.CompileAsync(fxcPath, res.RawHlsl, res.TargetProfile, res.EntryPoint);
            if (rawFxc.Succeeded) rawFxcOk++;

            var restFxc = await FxcVerifier.CompileAsync(fxcPath, res.RestoredHlsl, res.TargetProfile, res.EntryPoint);
            if (restFxc.Succeeded) restFxcOk++;

            DxbcReflectionComparison? cmp = null;
            if (restFxc.Succeeded && restFxc.CompiledDxbc is not null && res.OriginalDxbc is not null)
            {
                cmp = DxbcReflectionComparer.Compare(res.OriginalDxbc, restFxc.CompiledDxbc);
                if (cmp.ParsedBoth)
                {
                    parsedBoth++;
                    if (cmp.InputSemanticsNameMatch) semInOk++;
                    if (cmp.OutputSemanticsNameMatch) semOutOk++;
                    if (cmp.ShexResourceSlotsMatch) shexOk++;
                }
            }

            if (targets.Contains(shaderName) || !restFxc.Succeeded)
            {
                string safe = Regex.Replace(shaderName, @"[^A-Za-z0-9_]", "_") + "_" + variant.Stage;
                await File.WriteAllTextAsync(Path.Combine(outDir, $"{safe}_raw.hlsl"), res.RawHlsl);
                await File.WriteAllTextAsync(Path.Combine(outDir, $"{safe}_restored.hlsl"), res.RestoredHlsl);
                sb.AppendLine($"[{buildLabel}] {shaderName} ({variant.Stage} {res.TargetProfile}): rawFxc={rawFxc.Succeeded}({rawFxc.ErrorCategory}) restFxc={restFxc.Succeeded}({restFxc.ErrorCategory})");
                if (res.ParsedOriginalContainer is not null)
                {
                    var isgn = res.ParsedOriginalContainer.InputSignature?.Parameters.Select(p => $"{p.SemanticName}:{p.SemanticIndex}@r{p.Register}:{p.Mask}").ToList() ?? [];
                    var osgn = res.ParsedOriginalContainer.OutputSignature?.Parameters.Select(p => $"{p.SemanticName}:{p.SemanticIndex}@r{p.Register}:{p.Mask}").ToList() ?? [];
                    sb.AppendLine($"  ISGN: [{string.Join(", ", isgn)}]");
                    sb.AppendLine($"  OSGN: [{string.Join(", ", osgn)}]");
                }
                if (cmp is not null && (!cmp.InputSemanticsNameMatch || !cmp.OutputSemanticsNameMatch))
                {
                    foreach (var d in cmp.Differences) sb.AppendLine($"  DIFF: {d}");
                }
                if (!restFxc.Succeeded)
                {
                    sb.AppendLine($"  FXC_ERR: {restFxc.StdErr.Trim()}");
                    // Also check SM5 profile compile for diagnostic comparison
                    string sm5Prof = variant.Stage == ShaderStage.Fragment ? "ps_5_0" : "vs_5_0";
                    if (res.TargetProfile != sm5Prof)
                    {
                        var fxc5 = await FxcVerifier.CompileAsync(fxcPath, res.RestoredHlsl, sm5Prof, res.EntryPoint);
                        sb.AppendLine($"  SM5_TEST ({sm5Prof}): ok={fxc5.Succeeded} ({fxc5.ErrorCategory})");
                        if (fxc5.Succeeded) sm40Pass++; else sm40Fail++;
                    }
                }
            }
        }

        sb.Insert(0, $"SUMMARY (n={cands.Count}): comp={compOk}, val={valOk}, cross={crossOk}, rawFxc={rawFxcOk}, restFxc={restFxcOk}, parsed={parsedBoth}, semIn={semInOk}/{parsedBoth}, semOut={semOutOk}/{parsedBoth}, shex={shexOk}/{parsedBoth}, sm5RetryOk={sm40Pass}/{sm40Pass + sm40Fail}\n\n");
        string report = Path.Combine(outDir, "item3_summary.txt");
        await File.WriteAllTextAsync(report, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunItem4ReadabilityAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string dxbcCompilerPath,
        string spirvValPath,
        string spirvCrossPath,
        string fxcPath,
        string outDir)
    {
        string spirvOptPath = ResolveVulkanTool("spirv-opt.exe");
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        Console.WriteLine($"Running Item 4 readability spike on {cands.Count} programs (spirv-opt={File.Exists(spirvOptPath)})...");

        // Compare: baseline, (a) strip precise, (b1) spirv-opt -O, (b2) spirv-opt focused passes, (c) safe single-use inline, (a+b1+c) combined
        string[] variants = ["baseline", "strip_precise", "spv_opt_O", "spv_opt_passes", "inline_temps", "combined_abc"];
        var linesByVar = variants.ToDictionary(v => v, _ => new List<int>());
        var tempsByVar = variants.ToDictionary(v => v, _ => new List<int>());
        var depthByVar = variants.ToDictionary(v => v, _ => new List<int>());
        var fxcOkByVar = variants.ToDictionary(v => v, _ => 0);
        var fxcChanges = new List<string>();
        var sampleBuffers = new List<(string Name, string BaseHlsl, string CombHlsl)>();

        foreach (var (buildLabel, shaderName, origin, variant) in cands)
        {
            int dxbcOffset = DxbcSpikeConverter.FindDxbcOffset(variant.RawBlob);
            if (dxbcOffset < 0) continue;
            byte[] dxbcBytes = variant.RawBlob.AsSpan(dxbcOffset).ToArray();

            DXDecompiler.BytecodeContainer? container = null;
            string profile = variant.Stage == ShaderStage.Fragment ? "ps_4_0" : "vs_4_0";
            try
            {
                container = DxbcSpikeConverter.RunWithInvariantCulture(() => DXDecompiler.BytecodeContainer.Parse(dxbcBytes));
                if (container.Version is not null) profile = DxbcSpikeConverter.MapFxcProfile(container.Version, variant);
            }
            catch { }

            string stem = $"sr_r4_{Guid.NewGuid():N}";
            string tmpDxbc = Path.Combine(Path.GetTempPath(), stem + ".dxbc");
            string tmpSpv = Path.Combine(Path.GetTempPath(), stem + ".spv");
            string tmpOptO = Path.Combine(Path.GetTempPath(), stem + "_O.spv");
            string tmpOptP = Path.Combine(Path.GetTempPath(), stem + "_P.spv");
            try
            {
                await File.WriteAllBytesAsync(tmpDxbc, dxbcBytes);
                var c = await ExternalProcessRunner.RunAsync(dxbcCompilerPath, ["--logical", "--spv", tmpSpv, tmpDxbc], ExternalProcessRunner.DefaultTimeout);
                if (!c.Succeeded || !File.Exists(tmpSpv)) continue;

                string baseHlsl = await CrossAndRestoreAsync(spirvCrossPath, tmpSpv, container);
                string optOHlsl = baseHlsl;
                string optPHlsl = baseHlsl;

                if (File.Exists(spirvOptPath))
                {
                    var optO = await ExternalProcessRunner.RunAsync(spirvOptPath, ["-O", tmpSpv, "-o", tmpOptO], ExternalProcessRunner.DefaultTimeout);
                    if (optO.Succeeded && File.Exists(tmpOptO))
                        optOHlsl = await CrossAndRestoreAsync(spirvCrossPath, tmpOptO, container);

                    var optP = await ExternalProcessRunner.RunAsync(spirvOptPath,
                        ["--eliminate-dead-code-aggressive", "--convert-local-access-chains", "--simplify-instructions", tmpSpv, "-o", tmpOptP],
                        ExternalProcessRunner.DefaultTimeout);
                    if (optP.Succeeded && File.Exists(tmpOptP))
                        optPHlsl = await CrossAndRestoreAsync(spirvCrossPath, tmpOptP, container);
                }

                string stripPreciseHlsl = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.StripPrecise(baseHlsl);
                string inlineHlsl = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.InlineSingleUseTemps(baseHlsl, 0);
                string combinedHlsl = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.InlineSingleUseTemps(ShaderRipper.Core.Conversion.HlslReadabilityTransforms.StripPrecise(optOHlsl), 0);

                var map = new Dictionary<string, string>
                {
                    ["baseline"] = baseHlsl,
                    ["strip_precise"] = stripPreciseHlsl,
                    ["spv_opt_O"] = optOHlsl,
                    ["spv_opt_passes"] = optPHlsl,
                    ["inline_temps"] = inlineHlsl,
                    ["combined_abc"] = combinedHlsl
                };

                bool baseFxcOk = false;
                foreach (string vName in variants)
                {
                    string h = map[vName];
                    var m = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Measure(h);
                    linesByVar[vName].Add(m.LineCount);
                    tempsByVar[vName].Add(m.TempCount);
                    depthByVar[vName].Add(m.MaxExprNestingDepth);

                    var fxc = await FxcVerifier.CompileAsync(fxcPath, h, profile, "main");
                    if (fxc.Succeeded) fxcOkByVar[vName]++;
                    if (vName == "baseline") baseFxcOk = fxc.Succeeded;
                    else if (fxc.Succeeded != baseFxcOk)
                    {
                        fxcChanges.Add($"{shaderName} ({variant.Stage} {profile}) [{vName}]: base={baseFxcOk} -> {fxc.Succeeded} ({fxc.ErrorCategory})");
                    }
                }

                if (sampleBuffers.Count < 3 && buildLabel.StartsWith("Baldi", StringComparison.Ordinal) &&
                    tempsByVar["baseline"][^1] >= 10 && linesByVar["baseline"][^1] <= 180)
                {
                    sampleBuffers.Add((shaderName + $" ({variant.Stage} {profile})", baseHlsl, combinedHlsl));
                }
            }
            finally
            {
                foreach (string f in new[] { tmpDxbc, tmpSpv, tmpOptO, tmpOptP })
                {
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Item 4 Readability Spike (n={linesByVar["baseline"].Count})");
        sb.AppendLine();
        sb.AppendLine("| Variant | Avg Lines | Med Lines | Avg Temps (`_NN`) | Avg Max Depth | FXC OK |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (string vName in variants)
        {
            var ls = linesByVar[vName].OrderBy(x => x).ToList();
            var ts = tempsByVar[vName];
            var ds = depthByVar[vName];
            sb.AppendLine($"| `{vName}` | {ls.Average():F1} | {ls[ls.Count / 2]} | {ts.Average():F1} | {ds.Average():F1} | {fxcOkByVar[vName]}/{ls.Count} |");
        }
        sb.AppendLine();
        sb.AppendLine($"## FXC Compile Status Changes vs Baseline ({fxcChanges.Count})");
        foreach (string ch in fxcChanges) sb.AppendLine($"- {ch}");
        sb.AppendLine();

        for (int i = 0; i < sampleBuffers.Count; i++)
        {
            var (name, b, c) = sampleBuffers[i];
            sb.AppendLine($"## Sample {i + 1}: `{name}`");
            sb.AppendLine("### Before (baseline, first 40 lines)");
            sb.AppendLine("```hlsl");
            foreach (string l in b.Replace("\r\n", "\n").Split('\n').Take(40)) sb.AppendLine(l);
            sb.AppendLine("```");
            sb.AppendLine("### After (combined a+b+c, first 40 lines)");
            sb.AppendLine("```hlsl");
            foreach (string l in c.Replace("\r\n", "\n").Split('\n').Take(40)) sb.AppendLine(l);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        string report = Path.Combine(outDir, "item4_readability.md");
        await File.WriteAllTextAsync(report, sb.ToString());
        Console.WriteLine(sb.ToString().Split("## Sample")[0]);
        return 0;
    }

    private static async Task<int> RunItem5NameMatchAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string dxbcCompilerPath,
        string spirvValPath,
        string spirvCrossPath,
        string outDir)
    {
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        int cbSlotsTotal = 0, cbSlotsMatched = 0;
        int cbMembersTotal = 0, cbMembersMatched = 0;
        int texSlotsTotal = 0, texSlotsMatched = 0;
        int sampSlotsTotal = 0, sampSlotsMatched = 0;
        int variantsWithParams = 0;
        var cbUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);
        var memberUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);
        var texUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (buildLabel, shaderName, origin, variant) in cands)
        {
            ShaderProgramParameters? prm = variant.Parameters;
            if (prm is not null) variantsWithParams++;

            var res = await DxbcSpirvSpikeConverter.ConvertAsync(variant, dxbcCompilerPath, spirvValPath, spirvCrossPath);
            if (!res.SpirvCrossSucceeded) continue;

            string hlsl = res.RestoredHlsl.Replace("\r\n", "\n");
            var cbBySlot = (prm?.ConstantBufferBindings ?? [])
                .GroupBy(b => b.BindIndex)
                .ToDictionary(g => g.Key, g => g.First().Name);
            var cbDefByName = (prm?.ConstantBuffers ?? [])
                .GroupBy(c => c.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var texBySlot = (prm?.TextureParams ?? [])
                .GroupBy(t => t.BindIndex)
                .ToDictionary(g => g.Key, g => g.First());
            var sampBySlot = (prm?.TextureParams ?? [])
                .Where(t => t.SamplerIndex >= 0)
                .GroupBy(t => t.SamplerIndex)
                .ToDictionary(g => g.Key, g => g.First());

            // Parse cbuffer blocks and members
            foreach (Match cm in Regex.Matches(hlsl, @"cbuffer\s+(?<cbName>\w+)\s*:\s*register\(b(?<slot>\d+)\)\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline))
            {
                string hlslCbName = cm.Groups["cbName"].Value;
                int slot = int.Parse(cm.Groups["slot"].Value);
                cbSlotsTotal++;

                string? unityCbName = null;
                if (cbBySlot.TryGetValue(slot, out string? n) && !string.IsNullOrEmpty(n))
                {
                    unityCbName = n;
                    cbSlotsMatched++;
                }
                else
                {
                    string reason = hlslCbName == "SPIRV_Cross_VertexInfo" ? "synthetic_spirv_cross_vertex_info"
                        : prm is null ? "no_parameter_table_on_variant"
                        : cbBySlot.ContainsKey(slot) ? "name_index_unresolved"
                        : "slot_absent_in_unity_cb_bindings";
                    cbUnmatched[reason] = cbUnmatched.GetValueOrDefault(reason) + 1;
                }

                // Collect known member byte offsets if we have the CB definition
                var offsetSet = new Dictionary<int, string>();
                if (unityCbName is not null && cbDefByName.TryGetValue(unityCbName, out var cbDef))
                {
                    foreach (var vec in cbDef.VectorParams) offsetSet.TryAdd(vec.ByteOffset, vec.Name);
                    foreach (var mat in cbDef.MatrixParams)
                    {
                        int rows = Math.Max(1, (int)mat.RowCount);
                        int count = Math.Max(1, mat.ArraySize);
                        for (int r = 0; r < rows * count; r++) offsetSet.TryAdd(mat.ByteOffset + r * 16, mat.Name);
                    }
                    foreach (var st in cbDef.StructParams) offsetSet.TryAdd(st.ByteOffset, st.Name);
                }

                foreach (Match mm in Regex.Matches(cm.Groups["body"].Value, @":\s*packoffset\(c(?<reg>\d+)(?:\.(?<comp>[xyzw]))?\)\s*;"))
                {
                    cbMembersTotal++;
                    int reg = int.Parse(mm.Groups["reg"].Value);
                    int comp = mm.Groups["comp"].Value switch { "y" => 1, "z" => 2, "w" => 3, _ => 0 };
                    int byteOff = reg * 16 + comp * 4;
                    if (offsetSet.TryGetValue(byteOff, out string? mName) && !string.IsNullOrEmpty(mName))
                    {
                        cbMembersMatched++;
                    }
                    else
                    {
                        string reason = unityCbName is null ? "parent_cb_unmatched"
                            : !cbDefByName.ContainsKey(unityCbName) ? "cb_def_missing_in_params"
                            : offsetSet.ContainsKey(byteOff) ? "member_name_unresolved"
                            : "offset_not_in_unity_cb_table (unused/padding or internal)";
                        memberUnmatched[reason] = memberUnmatched.GetValueOrDefault(reason) + 1;
                    }
                }
            }

            foreach (Match tm in Regex.Matches(hlsl, @"\bTexture\w*(?:<[^>]+>)?\s+\w+\s*:\s*register\(t(?<slot>\d+)\)\s*;"))
            {
                texSlotsTotal++;
                int slot = int.Parse(tm.Groups["slot"].Value);
                if (texBySlot.TryGetValue(slot, out var tp) && !string.IsNullOrEmpty(tp.Name)) texSlotsMatched++;
                else
                {
                    string reason = prm is null ? "no_parameter_table_on_variant"
                        : texBySlot.ContainsKey(slot) ? "name_index_unresolved"
                        : "slot_absent_in_unity_tex_params";
                    texUnmatched[reason] = texUnmatched.GetValueOrDefault(reason) + 1;
                }
            }

            foreach (Match sm in Regex.Matches(hlsl, @"\bSampler(?:Comparison)?State\s+\w+\s*:\s*register\(s(?<slot>\d+)\)\s*;"))
            {
                sampSlotsTotal++;
                int slot = int.Parse(sm.Groups["slot"].Value);
                if (sampBySlot.TryGetValue(slot, out var sp) && !string.IsNullOrEmpty(sp.Name)) sampSlotsMatched++;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Item 5 Unity Parameter Table Name-Match Coverage (n={cands.Count}, variantsWithParams={variantsWithParams})");
        sb.AppendLine();
        sb.AppendLine($"- **Cbuffer slots matched:** **{cbSlotsMatched}/{cbSlotsTotal} ({100.0 * cbSlotsMatched / Math.Max(1, cbSlotsTotal):F1}%)**");
        sb.AppendLine($"- **Cbuffer members matched by `(slot, byteOffset)`:** **{cbMembersMatched}/{cbMembersTotal} ({100.0 * cbMembersMatched / Math.Max(1, cbMembersTotal):F1}%)**");
        sb.AppendLine($"- **Texture slots matched:** **{texSlotsMatched}/{texSlotsTotal} ({100.0 * texSlotsMatched / Math.Max(1, texSlotsTotal):F1}%)**");
        sb.AppendLine($"- **Sampler slots matched:** **{sampSlotsMatched}/{sampSlotsTotal} ({100.0 * sampSlotsMatched / Math.Max(1, sampSlotsTotal):F1}%)**");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Cbuffer Slots");
        foreach (var kv in cbUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Cbuffer Members");
        foreach (var kv in memberUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Texture Slots");
        foreach (var kv in texUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");

        string report = Path.Combine(outDir, "item5_name_match.md");
        await File.WriteAllTextAsync(report, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunItem6GlslAndMetalAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string glslangPath,
        string spirvCrossPath,
        string fxcPath,
        string outDir)
    {
        var es300 = new List<(string Build, string Shader, ShaderProgramVariant Var)>();
        var desktop = new List<(string Build, string Shader, ShaderProgramVariant Var)>();
        int gles100Count = 0;
        int metalTotal = 0;
        int metalMslText = 0;
        int metalBinary = 0;

        foreach (var (ver, plat, path) in buildDirs)
        {
            if (ver.StartsWith("60006") || ver.StartsWith("60007") || ver.StartsWith("7000")) continue;
            if (!plat.Contains("android", StringComparison.OrdinalIgnoreCase) && !plat.Contains("linux", StringComparison.OrdinalIgnoreCase)) continue;

            int esThisBuild = 0;
            int dtThisBuild = 0;
            var reports = await loader.LoadDetailedAsync([path]);
            foreach (var s in reports.SelectMany(r => r.Shaders).Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial))
            {
                foreach (var v in s.Variants)
                {
                    if (v.GraphicsApi == GraphicsBackend.Metal)
                    {
                        metalTotal++;
                        if (MetalSpikeConverter.IsMslText(v.RawBlob)) metalMslText++;
                        else metalBinary++;
                    }
                    else if (v.GraphicsApi is GraphicsBackend.Glsl or GraphicsBackend.Gles && v.RawBlob.Length > 0)
                    {
                        string text = Encoding.UTF8.GetString(v.RawBlob);
                        if (!GlslSpikeConverter.TrySplitStageGlsl(text, v.Stage, out string stageGlsl, out _)) continue;
                        Match vm = VersionLineRegex().Match(stageGlsl);
                        string vl = vm.Success ? vm.Value.Trim() : "";
                        if (vl == "#version 100") gles100Count++;
                        else if (vl == "#version 300 es" && esThisBuild < 30) { es300.Add(($"{ver}/{plat}", s.Name, v)); esThisBuild++; }
                        else if ((vl == "#version 150" || Regex.IsMatch(vl, @"^#version\s+(3[3-9]\d|4\d\d)\b")) && dtThisBuild < 30)
                        {
                            desktop.Add(($"{ver}/{plat}", s.Name, v));
                            dtThisBuild++;
                        }
                    }
                }
            }
        }

        // Spread 60 across builds for each category
        var esPick = PickSpreadAcrossBuilds(es300, 60);
        var dtPick = PickSpreadAcrossBuilds(desktop, 60);

        var sb = new StringBuilder();
        sb.AppendLine($"# Item 6 GLSL Representative Sample & Metal Count");
        sb.AppendLine($"- Total `#version 100` programs counted (not converted): **{gles100Count}**");
        sb.AppendLine($"- Total Metal programs counted: **{metalTotal}** (MSL text: **{metalMslText}**, binary/other: **{metalBinary}**)");
        sb.AppendLine($"- ES 3.0 pool: {es300.Count} (sampled {esPick.Count})");
        sb.AppendLine($"- Desktop GLSL pool: {desktop.Count} (sampled {dtPick.Count})");
        sb.AppendLine();

        await MeasureGlslGroupAsync(sb, "ES 3.0 (`#version 300 es` -> `310 es`)", esPick, glslangPath, spirvCrossPath, fxcPath);
        await MeasureGlslGroupAsync(sb, "Desktop GLSL (`#version 150/330+` -> `330`/`430`)", dtPick, glslangPath, spirvCrossPath, fxcPath);

        string report = Path.Combine(outDir, "item6_glsl_metal.md");
        await File.WriteAllTextAsync(report, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task MeasureGlslGroupAsync(
        StringBuilder sb,
        string label,
        List<(string Build, string Shader, ShaderProgramVariant Var)> items,
        string glslangPath,
        string spirvCrossPath,
        string fxcPath)
    {
        int convOk = 0, fxcOk = 0;
        var errCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var buildCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (build, shader, v) in items)
        {
            buildCounts[build] = buildCounts.GetValueOrDefault(build) + 1;
            var res = await GlslSpikeConverter.ConvertAsync(v, glslangPath, spirvCrossPath);
            if (res.ConversionSucceeded)
            {
                convOk++;
                var fxc = await FxcVerifier.CompileAsync(fxcPath, res.Hlsl, res.TargetProfile, res.EntryPoint);
                if (fxc.Succeeded) fxcOk++;
                else
                {
                    string ek = "FXC: " + (fxc.ErrorCategory ?? "unknown");
                    errCounts[ek] = errCounts.GetValueOrDefault(ek) + 1;
                }
            }
            else
            {
                string ek = ExtractGlslangErrorClass(res.ErrorMessage);
                errCounts[ek] = errCounts.GetValueOrDefault(ek) + 1;
            }
        }

        sb.AppendLine($"## {label} (n={items.Count})");
        sb.AppendLine($"- Builds: {string.Join(", ", buildCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
        sb.AppendLine($"- glslang + spirv-cross OK: **{convOk}/{items.Count} ({100.0 * convOk / Math.Max(1, items.Count):F1}%)**");
        sb.AppendLine($"- fxc OK: **{fxcOk}/{items.Count} ({100.0 * fxcOk / Math.Max(1, items.Count):F1}%)**");
        if (errCounts.Count > 0)
        {
            sb.AppendLine("- Error classes:");
            foreach (var kv in errCounts.OrderByDescending(k => k.Value).Take(12))
                sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
        }
        sb.AppendLine();
    }

    private static string ExtractGlslangErrorClass(string? err)
    {
        if (string.IsNullOrWhiteSpace(err)) return "unknown";
        string[] lines = err.Replace("\r", "").Split('\n');
        string? errLine = lines.FirstOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)) ?? lines[0];
        // Strip temp filename path and line number so errors group cleanly
        string cleaned = Regex.Replace(errLine, @"^.*?ERROR:\s*[^:]+:\d+:\s*", "ERROR: ");
        cleaned = Regex.Replace(cleaned, @"[A-Za-z]:\\[^\s:]+", "<tmp>");
        return cleaned.Length > 120 ? cleaned[..117] + "..." : cleaned.Trim();
    }

    private static bool LooksLikeMslText(byte[] raw)
    {
        if (raw.Length < 10) return false;
        string s = Encoding.UTF8.GetString(raw, 0, Math.Min(raw.Length, 256));
        return s.Contains("metal_stdlib", StringComparison.Ordinal) ||
               s.Contains("using namespace metal", StringComparison.Ordinal) ||
               s.Contains("vertex ", StringComparison.Ordinal) ||
               s.Contains("fragment ", StringComparison.Ordinal);
    }

    private static List<(string Build, string Shader, ShaderProgramVariant Var)> PickSpreadAcrossBuilds(
        List<(string Build, string Shader, ShaderProgramVariant Var)> all,
        int target)
    {
        var groups = all.GroupBy(x => x.Build).OrderBy(g => g.Key).ToList();
        var picked = new List<(string Build, string Shader, ShaderProgramVariant Var)>();
        var idxByGroup = groups.Select(_ => 0).ToArray();
        while (picked.Count < target)
        {
            bool addedAny = false;
            for (int gi = 0; gi < groups.Count && picked.Count < target; gi++)
            {
                var list = groups[gi].ToList();
                if (idxByGroup[gi] < list.Count)
                {
                    picked.Add(list[idxByGroup[gi]++]);
                    addedAny = true;
                }
            }
            if (!addedAny) break;
        }
        return picked;
    }

    private static async Task<string> CrossAndRestoreAsync(string spirvCrossPath, string spvPath, DXDecompiler.BytecodeContainer? container)
    {
        var cross = await ExternalProcessRunner.RunAsync(spirvCrossPath, [spvPath, "--hlsl", "--shader-model", "50"], ExternalProcessRunner.DefaultTimeout);
        if (!cross.Succeeded || string.IsNullOrWhiteSpace(cross.StdOut)) return string.Empty;
        return container is not null ? ShaderRipper.Core.Conversion.HlslSemanticRestorer.RestoreSemantics(cross.StdOut, container).Hlsl : cross.StdOut;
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
            result.AddRange(SelectDxbcSpread(shaders, "Baldi (2020.3.49f1)", 45));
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

    private static string ResolveTool(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) return path;
        string b = Path.Combine(AppContext.BaseDirectory, path);
        return File.Exists(b) ? b : Path.Combine(Directory.GetCurrentDirectory(), path);
    }

    private static string ResolveVulkanTool(string exeName)
    {
        string? sdk = Environment.GetEnvironmentVariable("VULKAN_SDK");
        if (!string.IsNullOrWhiteSpace(sdk))
        {
            string p = Path.Combine(sdk, "Bin", exeName);
            if (File.Exists(p)) return p;
        }
        // Check PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(p)) return p;
            }
        }
        // Check standard Windows Vulkan SDK install root (no hardcoded user path)
        if (Directory.Exists(@"C:\VulkanSDK"))
        {
            string? found = Directory.EnumerateDirectories(@"C:\VulkanSDK")
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "Bin", exeName))
                .FirstOrDefault(File.Exists);
            if (found is not null) return found;
        }
        return exeName;
    }

    [GeneratedRegex(@"^#version\s+[^\r\n]+", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex VersionLineRegex();
}

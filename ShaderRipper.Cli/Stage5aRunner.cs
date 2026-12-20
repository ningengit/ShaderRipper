using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Cli;

internal static partial class Stage5aRunner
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
            EnableCache = true,
            ProcessTimeout = TimeSpan.FromSeconds(30)
        };

        return mode.ToLowerInvariant() switch
        {
            "item6" => await RunItem6Async(loader, gamePaths, buildDirs, options, fxcPath, outDir),
            "item7" => await RunItem7ReferencedParamsAsync(loader, gamePaths, buildDirs, options, outDir),
            "samples" => await RunSamplesAsync(loader, buildDirs, options, outDir),
            _ => await Task.FromResult(1)
        };
    }

    private sealed class BuildVerifyResult
    {
        public string Label { get; init; } = "";
        public int TotalShaders { get; init; }
        public int ExportableShaders { get; init; }
        public int PassesTotal { get; init; }
        public int PassesConverted { get; init; }
        public int PassesPartialFallback { get; init; }
        public int PassesFallbackStub { get; init; }
        public int PassesUnsupported { get; init; }
        public int PassesEmpty { get; init; }
        public int PassesWithHlsl { get; set; }
        public int VertexTested { get; set; }
        public int VertexFxcOk { get; set; }
        public int FragmentTested { get; set; }
        public int FragmentFxcOk { get; set; }
        public int BothTested { get; set; }
        public int BothFxcOk { get; set; }
        public double ColdSeconds { get; init; }
        public double WarmSeconds { get; init; }
        public CacheStats ColdCacheStats { get; init; } = new(0, 0, 0);
        public CacheStats WarmCacheStats { get; init; } = new(0, 0, 0);
        public Dictionary<string, (int Tested, int Ok)> FxcByBackend { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> ErrorClasses { get; } = new(StringComparer.Ordinal);
        public List<string> FallbackAndUnsupportedShaders { get; } = [];
    }

    private static async Task<int> RunItem6Async(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string fxcPath,
        string outDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5a Item 6 — End-to-End Verification");
        sb.AppendLine();

        // 1. Baldi's Basics Plus (all shaders) — save detailed game report under local_reports/
        if (gamePaths.Count > 0 && Directory.Exists(gamePaths[0]))
        {
            Console.WriteLine($"[Item6] Verifying game build from configured gamePaths[0]...");
            BuildVerifyResult gameRes = await VerifyBuildAsync(
                "Game Build (Unity 2020.3.49f1, Windows DXBC)",
                loader,
                [gamePaths[0]],
                baseOptions,
                fxcPath,
                Path.Combine(outDir, "game_export"));
            AppendBuildResult(sb, gameRes, includeShaderNamesInErrors: true);
            await File.WriteAllTextAsync(Path.Combine(outDir, "Stage5a_Game_Detailed.md"), sb.ToString());
        }

        // 2. Three template builds: Android GLES3, Vulkan (Linux), Old 5.x GLES
        var templateSb = new StringBuilder();
        templateSb.AppendLine("# Stage 5a Item 6 — Template Builds Verification");
        templateSb.AppendLine();

        var targets = new List<(string Label, (string VersionLabel, string PlatformLabel, string FullPath) Build)>();

        var androidGles3 = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(androidGles3.FullPath))
            targets.Add(("Android GLES3 (2022.3.62f3/android)", androidGles3));

        var vulkanLinux = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("linux", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(vulkanLinux.FullPath))
            targets.Add(("Vulkan / Linux (2022.3.62f3/linux)", vulkanLinux));

        var old5x = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("556f1", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(old5x.FullPath))
        {
            old5x = buildDirs.FirstOrDefault(b =>
                b.VersionLabel.Replace(".", "").Contains("567f1", StringComparison.OrdinalIgnoreCase) &&
                b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrEmpty(old5x.FullPath))
            targets.Add(($"Old 5.x GLES ({old5x.VersionLabel}/{old5x.PlatformLabel})", old5x));

        foreach (var (label, build) in targets)
        {
            Console.WriteLine($"[Item6] Verifying template build: {label}...");
            BuildVerifyResult res = await VerifyBuildAsync(
                label,
                loader,
                [build.FullPath],
                baseOptions,
                fxcPath,
                exportDir: null);
            AppendBuildResult(templateSb, res, includeShaderNamesInErrors: true);
        }

        await File.WriteAllTextAsync(Path.Combine(outDir, "Stage5a_Templates.md"), templateSb.ToString());
        Console.WriteLine(sb.ToString());
        Console.WriteLine(templateSb.ToString());
        return 0;
    }

    private static async Task<BuildVerifyResult> VerifyBuildAsync(
        string label,
        BundleLoader loader,
        IReadOnlyList<string> inputPaths,
        ConversionOptions baseOptions,
        string fxcPath,
        string? exportDir)
    {
        var reports = await loader.LoadDetailedAsync(inputPaths);
        var allShaders = reports.SelectMany(r => r.Shaders).ToList();
        var exportable = allShaders.Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial).ToList();

        string tempCacheDir = Path.Combine(Path.GetTempPath(), "ShaderRipper_5aCache_" + Guid.NewGuid().ToString("N"));
        try
        {
            var opts = baseOptions with { CacheDirectory = tempCacheDir, EnableCache = true };

            // Cold run
            var coldService = new ShaderConversionService(opts);
            coldService.ResetCacheStats();
            var swCold = Stopwatch.StartNew();
            CacheStats coldStats = await coldService.ConvertShadersAsync(exportable);
            swCold.Stop();

            // Clear assembled passes so warm run exercises disk cache genuinely
            foreach (ParsedShader s in exportable)
            {
                foreach (ShaderSubShader ss in s.SubShaders)
                {
                    foreach (ShaderPass p in ss.Passes)
                    {
                        p.AssembledPass = null;
                    }
                }
            }

            // Warm run
            var warmService = new ShaderConversionService(opts);
            warmService.ResetCacheStats();
            var swWarm = Stopwatch.StartNew();
            CacheStats warmStats = await warmService.ConvertShadersAsync(exportable);
            swWarm.Stop();

            // Optionally export files + export_report.txt
            if (!string.IsNullOrWhiteSpace(exportDir))
            {
                var exporter = new ShaderExporter(new ShaderLabWriter(), null, null);
                await exporter.ExportAsync(allShaders, exportDir);
            }

            int passesTotal = 0, conv = 0, partial = 0, stub = 0, unsup = 0, empty = 0;
            var result = new BuildVerifyResult
            {
                Label = label,
                TotalShaders = allShaders.Count,
                ExportableShaders = exportable.Count,
                ColdSeconds = swCold.Elapsed.TotalSeconds,
                WarmSeconds = swWarm.Elapsed.TotalSeconds,
                ColdCacheStats = coldStats,
                WarmCacheStats = warmStats
            };

            var fxcWork = new List<(string ShaderName, string PassName, AssembledPassResult Assembled)>();

            foreach (ParsedShader shader in exportable)
            {
                bool hadProblem = false;
                var shaderReasons = new List<string>();
                foreach (ShaderSubShader ss in shader.SubShaders)
                {
                    foreach (ShaderPass pass in ss.Passes)
                    {
                        if (!string.Equals(pass.PassType, "Pass", StringComparison.Ordinal)) continue;
                        passesTotal++;
                        AssembledPassResult? ap = pass.AssembledPass;
                        if (ap is null || ap.Outcome == PassAssemblyOutcome.Empty) { empty++; continue; }

                        switch (ap.Outcome)
                        {
                            case PassAssemblyOutcome.Converted: conv++; break;
                            case PassAssemblyOutcome.PartialFallback:
                                partial++; hadProblem = true;
                                if (!string.IsNullOrWhiteSpace(ap.FailureOrUnsupportedReason)) shaderReasons.Add(ap.FailureOrUnsupportedReason);
                                break;
                            case PassAssemblyOutcome.FallbackStub:
                                stub++; hadProblem = true;
                                if (!string.IsNullOrWhiteSpace(ap.FailureOrUnsupportedReason)) shaderReasons.Add(ap.FailureOrUnsupportedReason);
                                break;
                            case PassAssemblyOutcome.Unsupported:
                                unsup++; hadProblem = true;
                                if (!string.IsNullOrWhiteSpace(ap.FailureOrUnsupportedReason)) shaderReasons.Add(ap.FailureOrUnsupportedReason);
                                break;
                        }

                        if (!string.IsNullOrWhiteSpace(ap.PragmaTarget) &&
                            (ap.Outcome is PassAssemblyOutcome.Converted or PassAssemblyOutcome.PartialFallback))
                        {
                            fxcWork.Add((shader.Name, pass.Name, ap));
                        }
                    }
                }

                if (hadProblem)
                {
                    string reason = shaderReasons.FirstOrDefault() ?? "fallback/unsupported";
                    if (reason.Length > 140) reason = reason[..137] + "...";
                    result.FallbackAndUnsupportedShaders.Add($"{shader.Name}: {reason}");
                }
            }

            result.PassesWithHlsl = fxcWork.Count;

            object gate = new();
            await Parallel.ForEachAsync(
                fxcWork,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                async (item, ct) =>
                {
                    AssembledPassResult ap = item.Assembled;
                    bool hasVs = !string.IsNullOrWhiteSpace(ap.VertexProfile) && ap.VertexProfile != "msl_comment" && ap.VertexProfile != "unsupported";
                    bool hasFs = !string.IsNullOrWhiteSpace(ap.FragmentProfile) && ap.FragmentProfile != "msl_comment" && ap.FragmentProfile != "unsupported";
                    bool vsOk = true, fsOk = true;
                    string? vsErr = null, fsErr = null;

                    if (hasVs)
                    {
                        FxcCompileResult vr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.VertexProfile!, "vert", ct);
                        vsOk = vr.Succeeded;
                        vsErr = vr.ErrorCategory;
                    }
                    if (hasFs)
                    {
                        FxcCompileResult fr = await FxcVerifier.CompileAsync(fxcPath, ap.HlslProgramBody, ap.FragmentProfile!, "frag", ct);
                        fsOk = fr.Succeeded;
                        fsErr = fr.ErrorCategory;
                    }

                    string backendKey = ExtractBackendKey(ap.VertexBackendSummary ?? ap.FragmentBackendSummary ?? "Unknown");
                    lock (gate)
                    {
                        if (hasVs)
                        {
                            result.VertexTested++;
                            if (vsOk) result.VertexFxcOk++;
                            else AddError(result.ErrorClasses, $"VS {vsErr}", $"{item.ShaderName}/{item.PassName}");
                        }
                        if (hasFs)
                        {
                            result.FragmentTested++;
                            if (fsOk) result.FragmentFxcOk++;
                            else AddError(result.ErrorClasses, $"FS {fsErr}", $"{item.ShaderName}/{item.PassName}");
                        }
                        if (hasVs && hasFs)
                        {
                            result.BothTested++;
                            if (vsOk && fsOk) result.BothFxcOk++;
                            var cur = result.FxcByBackend.GetValueOrDefault(backendKey);
                            result.FxcByBackend[backendKey] = (cur.Tested + 1, cur.Ok + (vsOk && fsOk ? 1 : 0));
                        }
                    }
                });

            return new BuildVerifyResult
            {
                Label = result.Label,
                TotalShaders = result.TotalShaders,
                ExportableShaders = result.ExportableShaders,
                PassesTotal = passesTotal,
                PassesConverted = conv,
                PassesPartialFallback = partial,
                PassesFallbackStub = stub,
                PassesUnsupported = unsup,
                PassesEmpty = empty,
                PassesWithHlsl = result.PassesWithHlsl,
                VertexTested = result.VertexTested,
                VertexFxcOk = result.VertexFxcOk,
                FragmentTested = result.FragmentTested,
                FragmentFxcOk = result.FragmentFxcOk,
                BothTested = result.BothTested,
                BothFxcOk = result.BothFxcOk,
                ColdSeconds = result.ColdSeconds,
                WarmSeconds = result.WarmSeconds,
                ColdCacheStats = result.ColdCacheStats,
                WarmCacheStats = result.WarmCacheStats
            }.CopyCollectionsFrom(result);
        }
        finally
        {
            try { if (Directory.Exists(tempCacheDir)) Directory.Delete(tempCacheDir, recursive: true); } catch { }
        }
    }

    private static BuildVerifyResult CopyCollectionsFrom(this BuildVerifyResult target, BuildVerifyResult src)
    {
        foreach (var kv in src.FxcByBackend) target.FxcByBackend[kv.Key] = kv.Value;
        foreach (var kv in src.ErrorClasses) target.ErrorClasses[kv.Key] = kv.Value;
        target.FallbackAndUnsupportedShaders.AddRange(src.FallbackAndUnsupportedShaders);
        return target;
    }

    private static void AddError(Dictionary<string, List<string>> map, string key, string sample)
    {
        if (!map.TryGetValue(key, out List<string>? list))
        {
            list = [];
            map[key] = list;
        }
        list.Add(sample);
    }

    private static string ExtractBackendKey(string summary)
    {
        int sp = summary.IndexOf(' ');
        return sp > 0 ? summary[..sp] : summary;
    }

    private static void AppendBuildResult(StringBuilder sb, BuildVerifyResult r, bool includeShaderNamesInErrors)
    {
        int nonEmptyPasses = Math.Max(0, r.PassesTotal - r.PassesEmpty);
        int expectedVs = r.PassesTotal - r.PassesEmpty; // full denominator report note below
        sb.AppendLine($"## {r.Label}");
        sb.AppendLine($"- Shaders: **{r.TotalShaders}** total, **{r.ExportableShaders}** exportable (OK/Partial)");
        sb.AppendLine($"- Passes: **{r.PassesTotal}** total ({nonEmptyPasses} non-empty) — Converted: **{r.PassesConverted}**, PartialFallback: **{r.PassesPartialFallback}**, FallbackStub: **{r.PassesFallbackStub}**, Unsupported: **{r.PassesUnsupported}**, Empty: **{r.PassesEmpty}**");
        sb.AppendLine($"- Assembled passes with HLSL (`fxc` tested twice on same file): **{r.PassesWithHlsl}**");
        sb.AppendLine($"  - Vertex (`-E vert`, tested denom): **{r.VertexFxcOk}/{r.VertexTested} ({Pct(r.VertexFxcOk, r.VertexTested)})**");
        sb.AppendLine($"  - Fragment (`-E frag`, full non-empty denom): **{r.FragmentFxcOk}/{nonEmptyPasses} ({Pct(r.FragmentFxcOk, nonEmptyPasses)})** (tested: {r.FragmentTested})");
        sb.AppendLine($"  - Full-denominator pass rate (`both/all`, including FS-only passes that compiled): **{r.BothFxcOk}/{nonEmptyPasses} ({Pct(r.BothFxcOk, nonEmptyPasses)})** (VS+FS pairs tested: {r.BothTested}, expected non-empty: {expectedVs})");
        if (r.FxcByBackend.Count > 0)
        {
            sb.AppendLine("- Both-pass rate by backend: " + string.Join(", ", r.FxcByBackend.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value.Ok}/{k.Value.Tested} ({Pct(k.Value.Ok, k.Value.Tested)})")));
        }
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"- Cold run: **{r.ColdSeconds:0.00}s** (cache hits: {r.ColdCacheStats.Hits}/{r.ColdCacheStats.TotalLookups}, {r.ColdCacheStats.HitRatePercent:0.0}%)"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"- Warm run: **{r.WarmSeconds:0.00}s** (cache hits: {r.WarmCacheStats.Hits}/{r.WarmCacheStats.TotalLookups}, **{r.WarmCacheStats.HitRatePercent:0.0}%**)"));

        if (r.ErrorClasses.Count > 0)
        {
            sb.AppendLine("- FXC error classes:");
            foreach (var kv in r.ErrorClasses.OrderByDescending(k => k.Value.Count).Take(15))
            {
                string samples = includeShaderNamesInErrors ? $" (e.g. {string.Join(", ", kv.Value.Take(3))})" : string.Empty;
                sb.AppendLine($"  - ({kv.Value.Count}x) `{kv.Key}`{samples}");
            }
        }
        if (r.FallbackAndUnsupportedShaders.Count > 0)
        {
            sb.AppendLine($"- Fallback / Unsupported shaders ({r.FallbackAndUnsupportedShaders.Count}):");
            foreach (string s in r.FallbackAndUnsupportedShaders.Take(20))
            {
                sb.AppendLine($"  - `{s}`");
            }
            if (r.FallbackAndUnsupportedShaders.Count > 20)
            {
                sb.AppendLine($"  - ... (+{r.FallbackAndUnsupportedShaders.Count - 20} more)");
            }
        }
        sb.AppendLine();
    }

    private static async Task<int> RunItem7ReferencedParamsAsync(
        BundleLoader loader,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions options,
        string outDir)
    {
        var cands = await Load60DxbcCandidatesAsync(loader, gamePaths, buildDirs);
        var dxbcConv = new DxbcConverter();
        using var tempScope = new ConversionTempScope();
        var ctx = new ConversionContext(options, tempScope.DirectoryPath);

        int cbMemDeclared = 0, cbMemReferenced = 0, cbMemRefMatched = 0;
        int texDeclared = 0, texReferenced = 0, texRefMatched = 0;
        int sampDeclared = 0, sampReferenced = 0, sampRefMatched = 0;
        int variantsWithParams = 0;

        var memRefUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);
        var texRefUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampRefUnmatched = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (_, _, _, variant) in cands)
        {
            ShaderProgramParameters? prm = variant.Parameters;
            if (prm is not null) variantsWithParams++;

            ConversionResult res = await dxbcConv.ConvertAsync(variant, ctx);
            if (!res.Success) continue;

            string hlsl = res.Hlsl.Replace("\r\n", "\n");
            string bodyOnly = ExtractFunctionBodies(hlsl);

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

            foreach (Match cm in Regex.Matches(hlsl, @"cbuffer\s+(?<cbName>\w+)\s*:\s*register\(b(?<slot>\d+)\)\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline))
            {
                string hlslCbName = cm.Groups["cbName"].Value;
                int slot = int.Parse(cm.Groups["slot"].Value, CultureInfo.InvariantCulture);
                cbBySlot.TryGetValue(slot, out string? unityCbName);

                var offsetMap = new Dictionary<int, string>();
                if (!string.IsNullOrEmpty(unityCbName) && cbDefByName.TryGetValue(unityCbName, out var cbDef))
                {
                    foreach (var vec in cbDef.VectorParams) offsetMap.TryAdd(vec.ByteOffset, vec.Name);
                    foreach (var mat in cbDef.MatrixParams)
                    {
                        int rows = Math.Max(1, (int)mat.RowCount);
                        int count = Math.Max(1, mat.ArraySize);
                        for (int r = 0; r < rows * count; r++) offsetMap.TryAdd(mat.ByteOffset + r * 16, mat.Name);
                    }
                    foreach (var st in cbDef.StructParams) offsetMap.TryAdd(st.ByteOffset, st.Name);
                }

                foreach (Match mm in Regex.Matches(cm.Groups["body"].Value, @"\b(?<memName>[A-Za-z_][A-Za-z0-9_]*)(?<arr>\s*\[[^\]]*\])?\s*:\s*packoffset\(c(?<reg>\d+)(?:\.(?<comp>[xyzw]))?\)\s*;"))
                {
                    cbMemDeclared++;
                    string memName = mm.Groups["memName"].Value;
                    bool isArray = mm.Groups["arr"].Success;
                    bool isRef = Regex.IsMatch(bodyOnly, $@"\b{Regex.Escape(memName)}\b", RegexOptions.CultureInvariant);
                    if (!isRef) continue;

                    cbMemReferenced++;
                    int reg = int.Parse(mm.Groups["reg"].Value, CultureInfo.InvariantCulture);
                    int comp = mm.Groups["comp"].Value switch { "y" => 1, "z" => 2, "w" => 3, _ => 0 };
                    int byteOff = reg * 16 + comp * 4;

                    if (!string.IsNullOrEmpty(unityCbName) && offsetMap.TryGetValue(byteOff, out string? mName) && !string.IsNullOrEmpty(mName))
                    {
                        cbMemRefMatched++;
                    }
                    else
                    {
                        string reason = hlslCbName == "SPIRV_Cross_VertexInfo" ? "synthetic_spirv_cross_vertex_info"
                            : prm is null ? "no_parameter_table_on_variant"
                            : string.IsNullOrEmpty(unityCbName) ? "slot_absent_in_unity_cb_bindings"
                            : !cbDefByName.ContainsKey(unityCbName) ? "cb_def_missing_in_params"
                            : isArray ? "indexed_cb_array_base_offset_only"
                            : offsetMap.ContainsKey(byteOff) ? "member_name_unresolved"
                            : "offset_not_in_unity_cb_table";
                        memRefUnmatched[reason] = memRefUnmatched.GetValueOrDefault(reason) + 1;
                    }
                }
            }

            foreach (Match tm in Regex.Matches(hlsl, @"\bTexture\w*(?:<[^>]+>)?\s+(?<name>\w+)\s*:\s*register\(t(?<slot>\d+)\)\s*;"))
            {
                texDeclared++;
                string name = tm.Groups["name"].Value;
                if (!Regex.IsMatch(bodyOnly, $@"\b{Regex.Escape(name)}\b", RegexOptions.CultureInvariant)) continue;
                texReferenced++;
                int slot = int.Parse(tm.Groups["slot"].Value, CultureInfo.InvariantCulture);
                if (texBySlot.TryGetValue(slot, out var tp) && !string.IsNullOrEmpty(tp.Name))
                {
                    texRefMatched++;
                }
                else
                {
                    string reason = prm is null ? "no_parameter_table_on_variant"
                        : texBySlot.ContainsKey(slot) ? "name_index_unresolved"
                        : "slot_absent_in_unity_tex_params";
                    texRefUnmatched[reason] = texRefUnmatched.GetValueOrDefault(reason) + 1;
                }
            }

            foreach (Match sm in Regex.Matches(hlsl, @"\bSampler(?:Comparison)?State\s+(?<name>\w+)\s*:\s*register\(s(?<slot>\d+)\)\s*;"))
            {
                sampDeclared++;
                string name = sm.Groups["name"].Value;
                if (!Regex.IsMatch(bodyOnly, $@"\b{Regex.Escape(name)}\b", RegexOptions.CultureInvariant)) continue;
                sampReferenced++;
                int slot = int.Parse(sm.Groups["slot"].Value, CultureInfo.InvariantCulture);
                if (sampBySlot.TryGetValue(slot, out var sp) && !string.IsNullOrEmpty(sp.Name))
                {
                    sampRefMatched++;
                }
                else
                {
                    string reason = prm is null ? "no_parameter_table_on_variant"
                        : sampBySlot.ContainsKey(slot) ? "name_index_unresolved"
                        : "implicit_or_shared_sampler_no_tex_link";
                    sampRefUnmatched[reason] = sampRefUnmatched.GetValueOrDefault(reason) + 1;
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Stage 5a Item 7 — Referenced-Only Parameter Match Coverage (n={cands.Count}, variantsWithParams={variantsWithParams})");
        sb.AppendLine();
        sb.AppendLine("| Category | Declared | Referenced | Referenced Matched | Match Rate (Referenced) |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
        sb.AppendLine($"| Cbuffer members (`cbN_mK`) | {cbMemDeclared} | **{cbMemReferenced}** | **{cbMemRefMatched}** | **{Pct(cbMemRefMatched, cbMemReferenced)}** |");
        sb.AppendLine($"| Textures (`tN`) | {texDeclared} | **{texReferenced}** | **{texRefMatched}** | **{Pct(texRefMatched, texReferenced)}** |");
        sb.AppendLine($"| Samplers (`sN`) | {sampDeclared} | **{sampReferenced}** | **{sampRefMatched}** | **{Pct(sampRefMatched, sampReferenced)}** |");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Referenced Cbuffer Members");
        foreach (var kv in memRefUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Referenced Textures");
        foreach (var kv in texRefUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");
        sb.AppendLine();
        sb.AppendLine("### Unmatched Referenced Samplers");
        foreach (var kv in sampRefUnmatched.OrderByDescending(k => k.Value)) sb.AppendLine($"- ({kv.Value}x) `{kv.Key}`");

        string reportPath = Path.Combine(outDir, "Stage5a_Item7_RefMatch.md");
        await File.WriteAllTextAsync(reportPath, sb.ToString());
        Console.WriteLine(sb.ToString());
        return 0;
    }

    private static async Task<int> RunSamplesAsync(
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        ConversionOptions baseOptions,
        string outDir)
    {
        var opts = baseOptions with { EnableCache = false };
        var service = new ShaderConversionService(opts);
        var writer = new ShaderLabWriter();
        var sb = new StringBuilder();
        sb.AppendLine("# Stage 5a Exported Samples (Unity Built-in / Package Shaders Only)");
        sb.AppendLine();

        // 1. Unity URP / ShaderGraph shader from 2022.3 or 6000.x template build
        var win2022 = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("uwp", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(win2022.FullPath))
        {
            win2022 = buildDirs.FirstOrDefault(b =>
                b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
                b.PlatformLabel.Contains("linux", StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(win2022.FullPath))
        {
            var reports = await loader.LoadDetailedAsync([win2022.FullPath]);
            var okShaders = reports.SelectMany(r => r.Shaders).Where(s => s.Status == ShaderStatus.Ok).ToList();

            // Sample 1: ShaderGraph or URP package shader
            ParsedShader? sgOrUrp = okShaders.FirstOrDefault(s =>
                s.Classification.Origin == ShaderOrigin.ShaderGraph && s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));
            sgOrUrp ??= okShaders.FirstOrDefault(s =>
                s.Classification.Origin == ShaderOrigin.SrpHandwritten && s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));
            sgOrUrp ??= okShaders.FirstOrDefault(s =>
                s.Name.Contains("TextMeshPro", StringComparison.OrdinalIgnoreCase) && s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));

            if (sgOrUrp is not null)
            {
                await service.ConvertShadersAsync([sgOrUrp]);
                string text = writer.Write(sgOrUrp);
                AppendSample(sb, $"Sample 1 — {sgOrUrp.Classification.Origin} ({win2022.VersionLabel}/{win2022.PlatformLabel})", sgOrUrp.Name, text);
            }

            // Sample 2: Built-in RP Unity shader (UI/Default or Sprites/Default)
            ParsedShader? builtIn = okShaders.FirstOrDefault(s =>
                (s.Name == "UI/Default" || s.Name == "Sprites/Default") && s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));
            builtIn ??= okShaders.FirstOrDefault(s =>
                s.Classification.Origin == ShaderOrigin.BuiltInRP && s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));
            if (builtIn is not null)
            {
                await service.ConvertShadersAsync([builtIn]);
                string text = writer.Write(builtIn);
                AppendSample(sb, $"Sample 2 — Built-in RP ({win2022.VersionLabel}/{win2022.PlatformLabel})", builtIn.Name, text);
            }
        }

        // Sample 3: Old Unity 5.x shader
        var old5x = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("556f1", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(old5x.FullPath))
        {
            old5x = buildDirs.FirstOrDefault(b =>
                b.VersionLabel.Replace(".", "").Contains("567f1", StringComparison.OrdinalIgnoreCase) &&
                b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrEmpty(old5x.FullPath))
        {
            var reports = await loader.LoadDetailedAsync([old5x.FullPath]);
            var okShaders = reports.SelectMany(r => r.Shaders).Where(s => s.Status == ShaderStatus.Ok).ToList();
            ParsedShader? oldShader = okShaders.FirstOrDefault(s =>
                s.Name is "UI/Default" or "Sprites/Default" or "Unlit/Texture");
            oldShader ??= okShaders.FirstOrDefault(s => s.SubShaders.Any(ss => ss.Passes.Any(p => p.Variants.Count > 0)));
            if (oldShader is not null)
            {
                await service.ConvertShadersAsync([oldShader]);
                string text = writer.Write(oldShader);
                AppendSample(sb, $"Sample 3 — Old Unity 5.x ({old5x.VersionLabel}/{old5x.PlatformLabel})", oldShader.Name, text);
            }
        }

        string path = Path.Combine(outDir, "Stage5a_Samples.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Console.WriteLine($"Wrote samples to {path}");
        return 0;
    }

    private static void AppendSample(StringBuilder sb, string heading, string shaderName, string fullText)
    {
        string[] lines = fullText.Replace("\r\n", "\n").Split('\n');
        sb.AppendLine($"### {heading}: `{shaderName}` ({lines.Length} total lines, showing first {Math.Min(120, lines.Length)})");
        sb.AppendLine("```hlsl");
        foreach (string l in lines.Take(120)) sb.AppendLine(l);
        sb.AppendLine("```");
        sb.AppendLine();
    }

    private static string ExtractFunctionBodies(string hlsl)
    {
        // Remove cbuffer blocks, structs, and top-level Texture/Sampler declarations so we only scan executable code.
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

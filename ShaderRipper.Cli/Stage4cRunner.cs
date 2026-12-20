using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Decoding;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Cli;

internal static partial class Stage4cRunner
{
    private sealed record CandidateProgram(
        string BuildLabel,
        string ShaderName,
        ShaderOrigin Origin,
        ShaderProgramVariant Variant);

    private sealed record DxbcTrial(
        string BuildLabel,
        string ShaderName,
        ShaderOrigin Origin,
        ShaderStage Stage,
        string Profile,
        string Keywords,
        int RawDxbcBytes,
        bool DxbcCompilerOk,
        bool PhysicalPointers,
        string? DxbcCompilerErr,
        bool SpirvValOk,
        string? SpirvValErr,
        bool SpirvCrossOk,
        string? SpirvCrossErr,
        int HlslBytes,
        int HlslLines,
        bool RawFxcOk,
        string? RawFxcErrCat,
        DxbcReflectionComparison? RawCmp,
        bool RestoredFxcOk,
        string? RestoredFxcErrCat,
        DxbcReflectionComparison? RestoredCmp,
        int InputSemReplaced,
        int OutputSemReplaced,
        string RawHlsl,
        string RestoredHlsl);

    private sealed record GlslTrial(
        string Scenario,
        string BuildLabel,
        string ShaderName,
        ShaderOrigin Origin,
        ShaderStage Stage,
        string OriginalVersion,
        string? RewroteNote,
        bool ConversionOk,
        string? ConversionErr,
        bool FxcOk,
        string? FxcErrCat);

    public static async Task<int> RunAsync(
        string scanRoot,
        string? tpkPath,
        IReadOnlyList<string> gamePaths,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string fxcPath,
        string spirvValPath,
        string dxbcCompilerPath,
        string outPath)
    {
        string spirvCrossPath = Path.Combine(AppContext.BaseDirectory, "tools", "spirv-cross.exe");
        string glslangPath = Path.Combine(AppContext.BaseDirectory, "tools", "glslangValidator.exe");

        if (!File.Exists(spirvCrossPath))
        {
            spirvCrossPath = Path.Combine(Directory.GetCurrentDirectory(), "tools", "spirv-cross.exe");
        }
        if (!File.Exists(glslangPath))
        {
            glslangPath = Path.Combine(Directory.GetCurrentDirectory(), "tools", "glslangValidator.exe");
        }

        string resolvedFxc = ResolveToolPath(fxcPath);
        string resolvedVal = ResolveToolPath(spirvValPath);
        string resolvedDxbcCompiler = ResolveToolPath(dxbcCompilerPath);

        Console.WriteLine($"Tools:");
        Console.WriteLine($"  dxbc_compiler : {resolvedDxbcCompiler} (exists={File.Exists(resolvedDxbcCompiler)})");
        Console.WriteLine($"  spirv-val     : {resolvedVal} (exists={File.Exists(resolvedVal)})");
        Console.WriteLine($"  spirv-cross   : {spirvCrossPath} (exists={File.Exists(spirvCrossPath)})");
        Console.WriteLine($"  glslang       : {glslangPath} (exists={File.Exists(glslangPath)})");
        Console.WriteLine($"  fxc           : {resolvedFxc} (exists={File.Exists(resolvedFxc)})");

        var logger = new ShaderRipperLogger();
        var loader = new BundleLoader(logger, tpkPath);
        var sb = new StringBuilder();

        sb.AppendLine("# Stage 4c Raw Measurement Data");
        sb.AppendLine();
        sb.AppendLine($"Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();

        // 1. Select 60 DXBC programs from Baldi's Basics Plus + 2022.3.62f3/uwp
        var dxbcCandidates = new List<CandidateProgram>();

        if (gamePaths.Count > 0 && Directory.Exists(gamePaths[0]))
        {
            Console.WriteLine($"Loading Baldi from {gamePaths[0]}...");
            IReadOnlyList<LoadedFileReport> baldiReports = await loader.LoadDetailedAsync([gamePaths[0]]);
            var baldiShaders = baldiReports.SelectMany(r => r.Shaders)
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
                .ToList();
            dxbcCandidates.AddRange(SelectDxbcSpread(baldiShaders, "Baldi (2020.3.49f1)", 45));
        }

        var uwpBuild = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("uwp", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(uwpBuild.FullPath) && Directory.Exists(uwpBuild.FullPath))
        {
            Console.WriteLine($"Loading UWP from {uwpBuild.FullPath}...");
            IReadOnlyList<LoadedFileReport> uwpReports = await loader.LoadDetailedAsync([uwpBuild.FullPath]);
            var uwpShaders = uwpReports.SelectMany(r => r.Shaders)
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
                .ToList();
            dxbcCandidates.AddRange(SelectDxbcSpread(uwpShaders, "2022.3.62f3/uwp", 15));
        }

        Console.WriteLine($"Running DXBC-SPIRV pipeline on {dxbcCandidates.Count} programs...");
        var trials = new List<DxbcTrial>();
        for (int i = 0; i < dxbcCandidates.Count; i++)
        {
            CandidateProgram cand = dxbcCandidates[i];
            if ((i + 1) % 10 == 0 || i == 0 || i == dxbcCandidates.Count - 1)
            {
                Console.WriteLine($"  [{i + 1}/{dxbcCandidates.Count}] {cand.BuildLabel} | {cand.Origin} | {cand.ShaderName} | {cand.Variant.Stage} ({cand.Variant.GpuProgramTypeName}, {cand.Variant.RawBlob.Length} B)");
            }

            DxbcSpirvSpikeConverter.DxbcSpirvStageResult res = await DxbcSpirvSpikeConverter.ConvertAsync(
                cand.Variant,
                resolvedDxbcCompiler,
                resolvedVal,
                spirvCrossPath);

            bool rawFxcOk = false;
            string? rawFxcErrCat = null;
            DxbcReflectionComparison? rawCmp = null;
            bool resFxcOk = false;
            string? resFxcErrCat = null;
            DxbcReflectionComparison? resCmp = null;

            if (res.SpirvCrossSucceeded)
            {
                FxcCompileResult rawFxc = await FxcVerifier.CompileAsync(resolvedFxc, res.RawHlsl, res.TargetProfile, res.EntryPoint);
                rawFxcOk = rawFxc.Succeeded;
                rawFxcErrCat = rawFxc.ErrorCategory;
                if (rawFxc.Succeeded && rawFxc.CompiledDxbc is not null && res.OriginalDxbc is not null)
                {
                    rawCmp = DxbcReflectionComparer.Compare(res.OriginalDxbc, rawFxc.CompiledDxbc);
                }

                FxcCompileResult restFxc = await FxcVerifier.CompileAsync(resolvedFxc, res.RestoredHlsl, res.TargetProfile, res.EntryPoint);
                resFxcOk = restFxc.Succeeded;
                resFxcErrCat = restFxc.ErrorCategory;
                if (restFxc.Succeeded && restFxc.CompiledDxbc is not null && res.OriginalDxbc is not null)
                {
                    resCmp = DxbcReflectionComparer.Compare(res.OriginalDxbc, restFxc.CompiledDxbc);
                }
            }

            trials.Add(new DxbcTrial(
                cand.BuildLabel,
                cand.ShaderName,
                cand.Origin,
                cand.Variant.Stage,
                res.TargetProfile,
                string.Join(" ", cand.Variant.Keywords),
                res.OriginalDxbc?.Length ?? cand.Variant.RawBlob.Length,
                res.DxbcCompilerSucceeded,
                res.UnsupportedPhysicalPointers,
                res.DxbcCompilerError,
                res.SpirvValSucceeded,
                res.SpirvValError,
                res.SpirvCrossSucceeded,
                res.SpirvCrossError,
                Encoding.UTF8.GetByteCount(res.RestoredHlsl),
                CountLines(res.RestoredHlsl),
                rawFxcOk,
                rawFxcErrCat,
                rawCmp,
                resFxcOk,
                resFxcErrCat,
                resCmp,
                res.InputSemanticsReplaced,
                res.OutputSemanticsReplaced,
                res.RawHlsl,
                res.RestoredHlsl));
        }

        AppendDxbcSummary(sb, trials);

        // 2. Item 6a: GLSL #version rewrite re-measure on Scenario B (2022.3.62f3/android) and Scenario D
        var glslTrials = new List<GlslTrial>();
        var androidBuild = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("android", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(androidBuild.FullPath) && Directory.Exists(androidBuild.FullPath))
        {
            Console.WriteLine($"Running GLSL #version rewrite check on Scenario B ({androidBuild.VersionLabel}/{androidBuild.PlatformLabel})...");
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([androidBuild.FullPath]);
            var shaders = reports.SelectMany(r => r.Shaders)
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
                .ToList();
            var glslCands = SelectGlslSpread(shaders, "2022.3.62f3/android", 20);
            foreach (var cand in glslCands)
            {
                glslTrials.Add(await RunGlslTrialAsync("B", cand, glslangPath, spirvCrossPath, resolvedFxc));
            }
        }

        // Scenario D multi-backend GLSL/GLES from 2022.3.62f3/linux + 2022.3.62f3/uwp
        var linuxBuild = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains("2022362f3", StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains("linux", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(linuxBuild.FullPath) && Directory.Exists(linuxBuild.FullPath))
        {
            Console.WriteLine($"Running GLSL #version rewrite check on Scenario D ({linuxBuild.VersionLabel}/{linuxBuild.PlatformLabel})...");
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([linuxBuild.FullPath]);
            var shaders = reports.SelectMany(r => r.Shaders)
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
                .Where(s => s.BackendsPresent.Contains(GraphicsBackend.Spirv) && s.BackendsPresent.Contains(GraphicsBackend.Glsl))
                .ToList();
            var glslCands = SelectGlslSpread(shaders, "2022.3.62f3/linux", 20);
            foreach (var cand in glslCands)
            {
                glslTrials.Add(await RunGlslTrialAsync("D-GLSL", cand, glslangPath, spirvCrossPath, resolvedFxc));
            }
        }

        AppendGlslSummary(sb, glslTrials);

        // 3. Item 6b: Old-Unity SPIR-V validation (5.6.7f1/android, 2019.4.41f2/linux) + ViewIndex check on 2022.3.62f3/linux
        sb.AppendLine("## Item 6b — Old-Unity SPIR-V Validation & ViewIndex Reclassification");
        sb.AppendLine();
        await RunOldUnitySpirvCheckAsync(sb, loader, buildDirs, "5.6.7f1", "android", resolvedVal, spirvCrossPath, resolvedFxc);
        await RunOldUnitySpirvCheckAsync(sb, loader, buildDirs, "2019.4.41f2", "linux", resolvedVal, spirvCrossPath, resolvedFxc);
        await RunOldUnitySpirvCheckAsync(sb, loader, buildDirs, "2022.3.62f3", "linux", resolvedVal, spirvCrossPath, resolvedFxc);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"Wrote {outPath}");
        return 0;
    }

    private static List<CandidateProgram> SelectDxbcSpread(List<ParsedShader> shaders, string buildLabel, int targetCount)
    {
        var all = new List<CandidateProgram>();
        foreach (ParsedShader s in shaders)
        {
            var dxbcVars = s.Variants
                .Where(v => v.GraphicsApi == GraphicsBackend.Dxbc && v.RawBlob.Length >= 16)
                .ToList();
            if (dxbcVars.Count == 0)
            {
                continue;
            }

            // Pick up to 1 VS and 1 PS (median size per stage) from each shader first, to maximize shader diversity.
            foreach (ShaderStage stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                var stageVars = dxbcVars
                    .Where(v => v.Stage == stage)
                    .OrderBy(v => v.RawBlob.Length)
                    .ToList();
                if (stageVars.Count > 0)
                {
                    ShaderProgramVariant pick = stageVars[stageVars.Count / 2];
                    all.Add(new CandidateProgram(buildLabel, s.Name, s.Classification.Origin, pick));
                }
            }
        }

        // Group by Origin so we get a mix of ShaderGraph, SrpHandwritten, BuiltInRP, then spread by size & SM40/SM50.
        var picked = new List<CandidateProgram>();
        var pickedKeys = new HashSet<string>(StringComparer.Ordinal);
        var byOrigin = all
            .GroupBy(c => c.Origin)
            .OrderByDescending(g => g.Key is ShaderOrigin.ShaderGraph or ShaderOrigin.SrpHandwritten or ShaderOrigin.BuiltInRP)
            .ThenBy(g => g.Key.ToString())
            .ToList();

        int perOriginQuota = Math.Max(1, targetCount / Math.Max(1, byOrigin.Count));
        foreach (var group in byOrigin)
        {
            var sorted = group
                .OrderBy(c => c.Variant.GpuProgramTypeName.Contains("SM50", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(c => c.Variant.Stage)
                .ThenBy(c => c.Variant.RawBlob.Length)
                .ToList();

            int take = Math.Min(perOriginQuota, sorted.Count);
            foreach (CandidateProgram c in SampleEvenly(sorted, take))
            {
                string key = $"{c.ShaderName}|{c.Variant.Stage}|{c.Variant.ProgramHash}";
                if (pickedKeys.Add(key))
                {
                    picked.Add(c);
                }
            }
        }

        if (picked.Count < targetCount)
        {
            var remaining = all
                .Where(c => !pickedKeys.Contains($"{c.ShaderName}|{c.Variant.Stage}|{c.Variant.ProgramHash}"))
                .OrderBy(c => c.Variant.RawBlob.Length)
                .ToList();
            foreach (CandidateProgram c in SampleEvenly(remaining, targetCount - picked.Count))
            {
                picked.Add(c);
            }
        }

        return picked.Take(targetCount).ToList();
    }

    private static List<CandidateProgram> SelectGlslSpread(List<ParsedShader> shaders, string buildLabel, int maxShaders)
    {
        var eligible = shaders
            .Where(s => s.Variants.Any(v => v.GraphicsApi is GraphicsBackend.Glsl or GraphicsBackend.Gles && v.RawBlob.Length > 0))
            .OrderBy(s => s.Variants.Where(v => v.GraphicsApi is GraphicsBackend.Glsl or GraphicsBackend.Gles).Max(v => v.RawBlob.Length))
            .ToList();

        var selectedShaders = SampleEvenly(eligible, Math.Min(maxShaders, eligible.Count));
        var result = new List<CandidateProgram>();
        foreach (ParsedShader s in selectedShaders)
        {
            var glVars = s.Variants
                .Where(v => v.GraphicsApi is GraphicsBackend.Glsl or GraphicsBackend.Gles && v.RawBlob.Length > 0)
                .ToList();
            foreach (ShaderStage stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                var stVars = glVars.Where(v => v.Stage == stage).OrderBy(v => v.RawBlob.Length).ToList();
                if (stVars.Count == 0)
                {
                    continue;
                }
                result.Add(new CandidateProgram(buildLabel, s.Name, s.Classification.Origin, stVars[0]));
            }
        }

        return result;
    }

    private static List<T> SampleEvenly<T>(IReadOnlyList<T> items, int count)
    {
        if (count <= 0 || items.Count == 0)
        {
            return [];
        }
        if (count >= items.Count)
        {
            return items.ToList();
        }
        if (count == 1)
        {
            return [items[items.Count / 2]];
        }

        var result = new List<T>(count);
        for (int i = 0; i < count; i++)
        {
            int idx = (int)Math.Round(i * (items.Count - 1) / (double)(count - 1));
            result.Add(items[idx]);
        }
        return result;
    }

    private static async Task<GlslTrial> RunGlslTrialAsync(
        string scenario,
        CandidateProgram cand,
        string glslangPath,
        string spirvCrossPath,
        string fxcPath)
    {
        string origText = Encoding.UTF8.GetString(cand.Variant.RawBlob);
        string origVer = "(none)";
        if (GlslSpikeConverter.TrySplitStageGlsl(origText, cand.Variant.Stage, out string stageGlsl, out _))
        {
            Match vm = VersionLineRegex().Match(stageGlsl);
            if (vm.Success)
            {
                origVer = vm.Value.Trim();
            }
        }

        SpikePathResult res = await GlslSpikeConverter.ConvertAsync(cand.Variant, glslangPath, spirvCrossPath);
        string? rewriteNote = res.Warnings.FirstOrDefault(w => w.StartsWith("Rewrote ", StringComparison.Ordinal));

        bool fxcOk = false;
        string? fxcErrCat = null;
        if (res.ConversionSucceeded)
        {
            FxcCompileResult fxc = await FxcVerifier.CompileAsync(fxcPath, res.Hlsl, res.TargetProfile, res.EntryPoint);
            fxcOk = fxc.Succeeded;
            fxcErrCat = fxc.ErrorCategory;
        }

        return new GlslTrial(
            scenario,
            cand.BuildLabel,
            cand.ShaderName,
            cand.Origin,
            cand.Variant.Stage,
            origVer,
            rewriteNote,
            res.ConversionSucceeded,
            ShortenError(res.ErrorMessage),
            fxcOk,
            fxcErrCat);
    }

    private static async Task RunOldUnitySpirvCheckAsync(
        StringBuilder sb,
        BundleLoader loader,
        IReadOnlyList<(string VersionLabel, string PlatformLabel, string FullPath)> buildDirs,
        string versionSubstring,
        string platformSubstring,
        string spirvValPath,
        string spirvCrossPath,
        string fxcPath)
    {
        var build = buildDirs.FirstOrDefault(b =>
            b.VersionLabel.Replace(".", "").Contains(versionSubstring.Replace(".", ""), StringComparison.OrdinalIgnoreCase) &&
            b.PlatformLabel.Contains(platformSubstring, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(build.FullPath) || !Directory.Exists(build.FullPath))
        {
            sb.AppendLine($"### {versionSubstring}/{platformSubstring} — not found");
            sb.AppendLine();
            return;
        }

        Console.WriteLine($"Checking SPIR-V validation on {build.VersionLabel}/{build.PlatformLabel}...");
        IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([build.FullPath]);
        var spvVariants = reports.SelectMany(r => r.Shaders)
            .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
            .SelectMany(s => s.Variants.Select(v => (Shader: s.Name, Variant: v)))
            .Where(x => x.Variant.GraphicsApi == GraphicsBackend.Spirv && x.Variant.RawBlob.Length >= 20)
            .Take(25)
            .ToList();

        int decoded = 0;
        int valDefaultOk = 0;
        int valVk10Ok = 0;
        int valVk11Ok = 0;
        int crossOk = 0;
        int fxcOk = 0;
        int sm6MultiView = 0;
        var valErrors = new Dictionary<string, int>(StringComparer.Ordinal);
        var fxcErrors = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (shaderName, v) in spvVariants)
        {
            if (!SpirvSpikeConverter.TrySplitContainer(v.RawBlob, v.Stage, out byte[] smolv, out _, out _))
            {
                continue;
            }
            if (!SmolVDecoder.TryDecode(smolv, out byte[] spv, out _))
            {
                continue;
            }
            decoded++;

            string tmp = Path.Combine(Path.GetTempPath(), $"sr_oldspv_{Guid.NewGuid():N}.spv");
            try
            {
                await File.WriteAllBytesAsync(tmp, spv);
                var rDef = await ExternalProcessRunner.RunAsync(spirvValPath, [tmp], ExternalProcessRunner.DefaultTimeout);
                if (rDef.Succeeded) valDefaultOk++;
                else
                {
                    string key = NormalizeValError(rDef.StdErr + " " + rDef.StdOut);
                    valErrors[key] = valErrors.GetValueOrDefault(key) + 1;
                }

                var r10 = await ExternalProcessRunner.RunAsync(spirvValPath, ["--target-env", "vulkan1.0", tmp], ExternalProcessRunner.DefaultTimeout);
                if (r10.Succeeded) valVk10Ok++;

                var r11 = await ExternalProcessRunner.RunAsync(spirvValPath, ["--target-env", "vulkan1.1", tmp], ExternalProcessRunner.DefaultTimeout);
                if (r11.Succeeded) valVk11Ok++;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }

            SpikePathResult cross = await SpirvSpikeConverter.ConvertAsync(v, spirvCrossPath);
            if (cross.ConversionSucceeded)
            {
                crossOk++;
                FxcCompileResult fxc = await FxcVerifier.CompileAsync(fxcPath, cross.Hlsl, cross.TargetProfile, cross.EntryPoint);
                if (fxc.Succeeded)
                {
                    fxcOk++;
                }
                else if (SpirvSpikeConverter.IsSm6MultiViewError(fxc.StdErr))
                {
                    sm6MultiView++;
                }
                else
                {
                    string ek = fxc.ErrorCategory ?? "unknown";
                    fxcErrors[ek] = fxcErrors.GetValueOrDefault(ek) + 1;
                }
            }
            else if (SpirvSpikeConverter.IsSm6MultiViewError(cross.ErrorMessage))
            {
                sm6MultiView++;
            }
        }

        sb.AppendLine($"### {build.VersionLabel}/{build.PlatformLabel} (n={spvVariants.Count}, decoded={decoded})");
        sb.AppendLine($"- `spirv-val` (default): **{valDefaultOk}/{decoded}**");
        sb.AppendLine($"- `spirv-val --target-env vulkan1.0`: **{valVk10Ok}/{decoded}**");
        sb.AppendLine($"- `spirv-val --target-env vulkan1.1`: **{valVk11Ok}/{decoded}**");
        sb.AppendLine($"- `spirv-cross --hlsl --shader-model 50`: **{crossOk}/{decoded}**");
        sb.AppendLine($"- `fxc` OK: **{fxcOk}/{decoded}**, `unsupported_sm6_multiview` (ViewIndex/SV_ViewID): **{sm6MultiView}**");
        if (valErrors.Count > 0)
        {
            sb.AppendLine("- Validation errors:");
            foreach (var kv in valErrors.OrderByDescending(k => k.Value))
            {
                sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
            }
        }
        if (fxcErrors.Count > 0)
        {
            sb.AppendLine("- Other FXC errors:");
            foreach (var kv in fxcErrors.OrderByDescending(k => k.Value))
            {
                sb.AppendLine($"  - ({kv.Value}x) `{kv.Key}`");
            }
        }
        sb.AppendLine();
    }

    private static void AppendDxbcSummary(StringBuilder sb, List<DxbcTrial> trials)
    {
        int n = trials.Count;
        int physPtr = trials.Count(t => t.PhysicalPointers);
        int compOk = trials.Count(t => t.DxbcCompilerOk);
        int valOk = trials.Count(t => t.SpirvValOk);
        int crossOk = trials.Count(t => t.SpirvCrossOk);
        int rawFxcOk = trials.Count(t => t.RawFxcOk);
        int restFxcOk = trials.Count(t => t.RestoredFxcOk);

        int rawParsed = trials.Count(t => t.RawCmp?.ParsedBoth == true);
        int rawIn = trials.Count(t => t.RawCmp?.InputSignatureMatch == true);
        int rawOut = trials.Count(t => t.RawCmp?.OutputSignatureMatch == true);
        int rawInSem = trials.Count(t => t.RawCmp?.InputSemanticsNameMatch == true);
        int rawOutSem = trials.Count(t => t.RawCmp?.OutputSemanticsNameMatch == true);
        int rawShex = trials.Count(t => t.RawCmp?.ShexResourceSlotsMatch == true);
        int rawSlot = trials.Count(t => t.RawCmp?.ResourceBindingsSlotMatch == true);
        int rawRdefStripped = trials.Count(t => t.RawCmp?.OriginalRdefStripped == true);

        int restParsed = trials.Count(t => t.RestoredCmp?.ParsedBoth == true);
        int restIn = trials.Count(t => t.RestoredCmp?.InputSignatureMatch == true);
        int restOut = trials.Count(t => t.RestoredCmp?.OutputSignatureMatch == true);
        int restInSem = trials.Count(t => t.RestoredCmp?.InputSemanticsNameMatch == true);
        int restOutSem = trials.Count(t => t.RestoredCmp?.OutputSemanticsNameMatch == true);
        int restShex = trials.Count(t => t.RestoredCmp?.ShexResourceSlotsMatch == true);
        int restSlot = trials.Count(t => t.RestoredCmp?.ResourceBindingsSlotMatch == true);

        sb.AppendLine($"## 60-Program DXBC-SPIRV Scale Results (n={n})");
        sb.AppendLine();
        sb.AppendLine($"- `dxbc_compiler --logical`: **{compOk}/{n}** (unsupported_physical_pointers: **{physPtr}**)");
        sb.AppendLine($"- `spirv-val`: **{valOk}/{n}**");
        sb.AppendLine($"- `spirv-cross --hlsl --shader-model 50`: **{crossOk}/{n}**");
        sb.AppendLine($"- `fxc` (raw, matching profile): **{rawFxcOk}/{n}**");
        sb.AppendLine($"- `fxc` (after semantic restorer, matching profile): **{restFxcOk}/{n}**");
        sb.AppendLine($"- Original `RDEF` stripped: **{rawRdefStripped}/{rawParsed}**");
        sb.AppendLine($"- `DxbcReflectionComparer` BEFORE semantic restorer (parsed={rawParsed}): StrictIn=**{rawIn}/{rawParsed}**, StrictOut=**{rawOut}/{rawParsed}**, SemNameIn(subset)=**{rawInSem}/{rawParsed}**, SemNameOut(exact)=**{rawOutSem}/{rawParsed}**, ShexSlots=**{rawShex}/{rawParsed}**, RdefSlots=**{rawSlot}/{rawParsed}**");
        sb.AppendLine($"- `DxbcReflectionComparer` AFTER semantic restorer (parsed={restParsed}): StrictIn=**{restIn}/{restParsed}**, StrictOut=**{restOut}/{restParsed}**, SemNameIn(subset)=**{restInSem}/{restParsed}**, SemNameOut(exact)=**{restOutSem}/{restParsed}**, ShexSlots=**{restShex}/{restParsed}**, RdefSlots=**{restSlot}/{restParsed}**");

        var sizes = trials.Where(t => t.SpirvCrossOk).Select(t => t.HlslBytes).OrderBy(x => x).ToList();
        if (sizes.Count > 0)
        {
            sb.AppendLine($"- HLSL output size: min={sizes[0]} B, median={sizes[sizes.Count / 2]} B, avg={(int)sizes.Average()} B, max={sizes[^1]} B");
        }
        sb.AppendLine();

        // Breakdown by build, stage, profile, origin
        sb.AppendLine("### By Build");
        foreach (var g in trials.GroupBy(t => t.BuildLabel))
        {
            sb.AppendLine($"- {g.Key}: n={g.Count()}, comp={g.Count(t => t.DxbcCompilerOk)}, val={g.Count(t => t.SpirvValOk)}, cross={g.Count(t => t.SpirvCrossOk)}, fxcRest={g.Count(t => t.RestoredFxcOk)}, inSigAfter={g.Count(t => t.RestoredCmp?.InputSignatureMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}, outSigAfter={g.Count(t => t.RestoredCmp?.OutputSignatureMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}, slots={g.Count(t => t.RestoredCmp?.ResourceBindingsSlotMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}");
        }
        sb.AppendLine();

        sb.AppendLine("### By Profile");
        foreach (var g in trials.GroupBy(t => t.Profile).OrderBy(g => g.Key))
        {
            sb.AppendLine($"- {g.Key}: n={g.Count()}, comp={g.Count(t => t.DxbcCompilerOk)}, val={g.Count(t => t.SpirvValOk)}, cross={g.Count(t => t.SpirvCrossOk)}, fxcRest={g.Count(t => t.RestoredFxcOk)}, inSigAfter={g.Count(t => t.RestoredCmp?.InputSignatureMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}, outSigAfter={g.Count(t => t.RestoredCmp?.OutputSignatureMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}, slots={g.Count(t => t.RestoredCmp?.ResourceBindingsSlotMatch == true)}/{g.Count(t => t.RestoredCmp?.ParsedBoth == true)}");
        }
        sb.AppendLine();

        sb.AppendLine("### By Origin");
        foreach (var g in trials.GroupBy(t => t.Origin).OrderBy(g => g.Key.ToString()))
        {
            sb.AppendLine($"- {g.Key}: n={g.Count()}, comp={g.Count(t => t.DxbcCompilerOk)}, val={g.Count(t => t.SpirvValOk)}, cross={g.Count(t => t.SpirvCrossOk)}, fxcRest={g.Count(t => t.RestoredFxcOk)}");
        }
        sb.AppendLine();

        // Error details
        var failures = trials.Where(t => !t.RestoredFxcOk || !t.SpirvValOk || !t.DxbcCompilerOk).ToList();
        if (failures.Count > 0)
        {
            sb.AppendLine($"### Failures / Warnings ({failures.Count})");
            foreach (DxbcTrial f in failures.Take(30))
            {
                sb.AppendLine($"- `{f.BuildLabel}` | `{f.ShaderName}` ({f.Stage} {f.Profile}, {f.RawDxbcBytes}B): comp={f.DxbcCompilerOk}({ShortenError(f.DxbcCompilerErr)}) val={f.SpirvValOk}({ShortenError(f.SpirvValErr)}) cross={f.SpirvCrossOk}({ShortenError(f.SpirvCrossErr)}) fxcRaw={f.RawFxcOk}({f.RawFxcErrCat}) fxcRest={f.RestoredFxcOk}({f.RestoredFxcErrCat})");
            }
            sb.AppendLine();
        }

        // Reflection mismatches AFTER restoration (only real semantic-name or SHEX-slot mismatches)
        var semMismatches = trials.Where(t => t.RestoredCmp?.ParsedBoth == true &&
            (!t.RestoredCmp.InputSemanticsNameMatch || !t.RestoredCmp.OutputSemanticsNameMatch || !t.RestoredCmp.ShexResourceSlotsMatch)).ToList();
        if (semMismatches.Count > 0)
        {
            sb.AppendLine($"### Semantic-Name or SHEX-Slot Mismatches AFTER Restoration ({semMismatches.Count})");
            foreach (DxbcTrial m in semMismatches.Take(20))
            {
                sb.AppendLine($"- `{m.BuildLabel}` | `{m.ShaderName}` ({m.Stage} {m.Profile}): SemIn={m.RestoredCmp!.InputSemanticsNameMatch} SemOut={m.RestoredCmp.OutputSemanticsNameMatch} ShexSlots={m.RestoredCmp.ShexResourceSlotsMatch}");
                foreach (string d in m.RestoredCmp.Differences)
                {
                    sb.AppendLine($"  - `{d}`");
                }
            }
            sb.AppendLine();
        }

        // Sample 3b: Baldi shader with cbuffers + textures (prefer compact cbuffer header so declarations + body show in 80 lines)
        DxbcTrial? sample3b = trials
            .Where(t => t.BuildLabel.StartsWith("Baldi", StringComparison.Ordinal) &&
                        t.RestoredFxcOk &&
                        t.RestoredHlsl.Contains("Texture2D", StringComparison.Ordinal) &&
                        t.RestoredHlsl.Contains("cbuffer", StringComparison.Ordinal) &&
                        t.HlslLines <= 120)
            .OrderByDescending(t => t.HlslLines)
            .FirstOrDefault()
            ?? trials
                .Where(t => t.BuildLabel.StartsWith("Baldi", StringComparison.Ordinal) &&
                            t.RestoredFxcOk &&
                            t.RestoredHlsl.Contains("Texture2D", StringComparison.Ordinal) &&
                            t.RestoredHlsl.Contains("cbuffer", StringComparison.Ordinal))
                .OrderBy(t => t.HlslLines)
                .FirstOrDefault();

        if (sample3b is not null)
        {
            sb.AppendLine($"### Sample 3b — Resource Declarations (`{sample3b.ShaderName}`, {sample3b.Stage} {sample3b.Profile})");
            sb.AppendLine("```hlsl");
            foreach (string line in sample3b.RestoredHlsl.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.StartsWith("cbuffer ", StringComparison.Ordinal) ||
                    line.Contains("register(b", StringComparison.Ordinal) ||
                    line.Contains("register(t", StringComparison.Ordinal) ||
                    line.Contains("register(s", StringComparison.Ordinal) ||
                    line.Contains("register(u", StringComparison.Ordinal) ||
                    line.Contains(": packoffset(", StringComparison.Ordinal))
                {
                    sb.AppendLine(line);
                }
            }
            sb.AppendLine("```");
            sb.AppendLine();

            sb.AppendLine($"### Sample 3c — First 80 Lines (`{sample3b.ShaderName}`, {sample3b.Stage} {sample3b.Profile}, {sample3b.HlslLines} lines total, InSemReplaced={sample3b.InputSemReplaced}, OutSemReplaced={sample3b.OutputSemReplaced})");
            sb.AppendLine("```hlsl");
            foreach (string line in sample3b.RestoredHlsl.Replace("\r\n", "\n").Split('\n').Take(80))
            {
                sb.AppendLine(line);
            }
            sb.AppendLine("```");
            sb.AppendLine();
        }
    }

    private static void AppendGlslSummary(StringBuilder sb, List<GlslTrial> glslTrials)
    {
        sb.AppendLine("## Item 6a — GLSL `#version` Rewrite Re-Measure");
        sb.AppendLine();
        foreach (var sg in glslTrials.GroupBy(t => t.Scenario))
        {
            int n = sg.Count();
            int convOk = sg.Count(t => t.ConversionOk);
            int fxcOk = sg.Count(t => t.FxcOk);
            int rewrote = sg.Count(t => t.RewroteNote is not null);
            sb.AppendLine($"### Scenario {sg.Key} (n={n}, rewritten={rewrote})");
            sb.AppendLine($"- Conversion OK: **{convOk}/{n} ({100.0 * convOk / Math.Max(1, n):F1}%)**");
            sb.AppendLine($"- FXC OK: **{fxcOk}/{n} ({100.0 * fxcOk / Math.Max(1, n):F1}%)**");
            sb.AppendLine("- Original `#version` distribution:");
            foreach (var vg in sg.GroupBy(t => t.OriginalVersion).OrderByDescending(g => g.Count()))
            {
                sb.AppendLine($"  - `{vg.Key}`: {vg.Count()} total, convOk={vg.Count(t => t.ConversionOk)}, fxcOk={vg.Count(t => t.FxcOk)}");
            }
            var errs = sg.Where(t => !t.ConversionOk).GroupBy(t => t.ConversionErr ?? "unknown").OrderByDescending(g => g.Count()).Take(8);
            if (errs.Any())
            {
                sb.AppendLine("- Top conversion errors:");
                foreach (var eg in errs)
                {
                    sb.AppendLine($"  - ({eg.Count()}x) `{eg.Key}`");
                }
            }
            var ferrs = sg.Where(t => t.ConversionOk && !t.FxcOk).GroupBy(t => t.FxcErrCat ?? "unknown").OrderByDescending(g => g.Count()).Take(8);
            if (ferrs.Any())
            {
                sb.AppendLine("- Top FXC errors:");
                foreach (var eg in ferrs)
                {
                    sb.AppendLine($"  - ({eg.Count()}x) `{eg.Key}`");
                }
            }
            sb.AppendLine();
        }
    }

    private static string ResolveToolPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }
        if (Path.IsPathRooted(path))
        {
            return path;
        }
        string baseRel = Path.Combine(AppContext.BaseDirectory, path);
        if (File.Exists(baseRel))
        {
            return baseRel;
        }
        return Path.Combine(Directory.GetCurrentDirectory(), path);
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }
        int count = 1;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                count++;
            }
        }
        return count;
    }

    private static string ShortenError(string? err)
    {
        if (string.IsNullOrWhiteSpace(err))
        {
            return "";
        }
        string first = err.Replace("\r", "").Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
        return first.Length > 120 ? first[..117] + "..." : first;
    }

    private static string NormalizeValError(string text)
    {
        string first = text.Replace("\r", "").Split('\n').FirstOrDefault(l => l.Contains("error:", StringComparison.OrdinalIgnoreCase))?.Trim()
                       ?? ShortenError(text);
        return first.Length > 140 ? first[..137] + "..." : first;
    }

    [GeneratedRegex(@"^#version\s+[^\r\n]+", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex VersionLineRegex();
}

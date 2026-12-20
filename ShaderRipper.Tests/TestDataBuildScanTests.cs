using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class TestDataBuildScanTests
{
    [SkippableFact]
    public async Task Scan_2018_4_Windows_ParsesAllShadersWithDxbc()
    {
        string path = Path.Combine(TestDataConfig.Load().SampleBuildsPath, "2018436f1", "windows", "64");
        Skip.IfNot(Directory.Exists(path), $"Testdata build not found: {path}");

        var loader = new BundleLoader();
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([path]);

        Assert.NotEmpty(shaders);
        Assert.All(shaders, s => Assert.Equal(ShaderStatus.Ok, s.Status));
        Assert.Contains(shaders, s => s.BackendsPresent.Contains(GraphicsBackend.Dxbc) && s.Variants.Count > 0);
    }

    [SkippableFact]
    public async Task Scan_2022_3_Linux_ParsesGlAndVulkanWithCombinedStageQuirk()
    {
        string path = Path.Combine(TestDataConfig.Load().SampleBuildsPath, "2022362f3", "linux", "64");
        Skip.IfNot(Directory.Exists(path), $"Testdata build not found: {path}");

        var loader = new BundleLoader();
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([path]);

        Assert.NotEmpty(shaders);
        Assert.All(shaders, s => Assert.Equal(ShaderStatus.Ok, s.Status));
        Assert.Contains(shaders, s =>
            s.BackendsPresent.Contains(GraphicsBackend.Glsl) &&
            s.BackendsPresent.Contains(GraphicsBackend.Spirv));
        Assert.Contains(shaders.SelectMany(s => s.Variants), v => v.IsCombinedStagePayload && v.RawBlob.Length > 0);
    }

    [SkippableFact]
    public async Task Scan_2022_3_Windows_ParsesAllShadersWithDxbc()
    {
        string path = Path.Combine(TestDataConfig.Load().SampleBuildsPath, "2022362f3", "windows", "64");
        Skip.IfNot(Directory.Exists(path), $"Testdata build not found: {path}");

        var loader = new BundleLoader();
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([path]);

        Assert.NotEmpty(shaders);
        Assert.All(shaders, s => Assert.Equal(ShaderStatus.Ok, s.Status));
        Assert.Contains(shaders, s => s.BackendsPresent.Contains(GraphicsBackend.Dxbc));
    }

    [SkippableFact]
    public async Task Scan_5_5_6f1_Android_ParsesGlesShadersFromApk()
    {
        string path = Path.Combine(TestDataConfig.Load().SampleBuildsPath, "556f1", "android");
        Skip.IfNot(Directory.Exists(path), $"Testdata build not found: {path}");

        var loader = new BundleLoader();
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([path]);

        Assert.NotEmpty(shaders);
        Assert.Contains(shaders, s => s.Status == ShaderStatus.Ok && s.BackendsPresent.Contains(GraphicsBackend.Gles));
    }

    [SkippableFact]
    public async Task Scan_ConfiguredBundles_UsesTypeTreePath()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        string bundlesPath = cfg.BundlesPath;
        Skip.If(string.IsNullOrWhiteSpace(bundlesPath) || !Directory.Exists(bundlesPath), "No bundles path configured in testdata.json.");

        var loader = new BundleLoader(classDataTpkPath: cfg.ClassDataTpkPath);
        IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([bundlesPath]);
        List<ParsedShader> shaders = reports.SelectMany(r => r.Shaders).ToList();

        Assert.NotEmpty(shaders);
        Assert.All(shaders, s => Assert.NotEqual(ShaderStatus.Failed, s.Status));
        Assert.Contains(shaders, s => s.ParseMode is "TypeTree" or "ClassDatabase");
    }

    [SkippableFact]
    public async Task CrossCheck_ClassDatabaseAndBinaryFallback_ProduceIdenticalModels()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        Skip.IfNot(Directory.Exists(cfg.SampleBuildsPath), $"Testdata root not found: {cfg.SampleBuildsPath}");

        string resolvedTpk = AppSettings.ResolvePath(cfg.ClassDataTpkPath);
        Skip.IfNot(File.Exists(resolvedTpk), $"classdata.tpk not found: {resolvedTpk}");

        string[] relativeBuilds =
        [
            Path.Combine("531f1", "android"),
            Path.Combine("546f3", "android"),
            Path.Combine("556f1", "android"),
            Path.Combine("2018436f1", "windows", "64"),
            Path.Combine("2019441f2", "windows", "64"),
            Path.Combine("2020349f1", "windows", "64"),
            Path.Combine("2022362f3", "windows", "64"),
            Path.Combine("2022362f3", "linux", "64"),
            Path.Combine("6000329f1", "linux", "64")
        ];

        var cldbLoader = new BundleLoader(classDataTpkPath: resolvedTpk);
        var binLoader = new BundleLoader(classDataTpkPath: string.Empty);
        int compared = 0;
        var differences = new List<string>();

        foreach (string relBuild in relativeBuilds)
        {
            string buildPath = Path.Combine(cfg.SampleBuildsPath, relBuild);
            if (!Directory.Exists(buildPath))
            {
                continue;
            }

            IReadOnlyList<ParsedShader> cldbShaders = await cldbLoader.LoadAsync([buildPath]);
            IReadOnlyList<ParsedShader> binShaders = await binLoader.LoadAsync([buildPath]);
            Assert.Equal(cldbShaders.Count, binShaders.Count);

            for (int i = 0; i < cldbShaders.Count; i++)
            {
                ParsedShader c = cldbShaders[i];
                ParsedShader b = binShaders[i];
                if (c.ParseMode != "ClassDatabase" || c.Status != ShaderStatus.Ok ||
                    b.ParseMode != "BinaryFallback" || b.Status != ShaderStatus.Ok)
                {
                    continue;
                }

                compared++;

                if (!string.Equals(c.Name, b.Name, StringComparison.Ordinal))
                {
                    differences.Add($"[{relBuild}] #{i} Name: ClassDB='{c.Name}' vs Binary='{b.Name}'");
                }

                if (c.Properties.Count != b.Properties.Count)
                {
                    differences.Add($"[{relBuild}] '{c.Name}' Properties.Count: ClassDB={c.Properties.Count} vs Binary={b.Properties.Count}");
                }
                else
                {
                    for (int p = 0; p < c.Properties.Count; p++)
                    {
                        ShaderProperty cp = c.Properties[p];
                        ShaderProperty bp = b.Properties[p];
                        if (cp.Name != bp.Name || cp.Description != bp.Description ||
                            cp.PropertyType != bp.PropertyType || cp.DefaultValue != bp.DefaultValue ||
                            cp.Flags != bp.Flags ||
                            !cp.Attributes.SequenceEqual(bp.Attributes, StringComparer.Ordinal))
                        {
                            differences.Add($"[{relBuild}] '{c.Name}' Property[{p}] differs: ClassDB=({cp.Name},{cp.PropertyType},{cp.DefaultValue},{cp.Flags}) vs Binary=({bp.Name},{bp.PropertyType},{bp.DefaultValue},{bp.Flags})");
                            break;
                        }
                    }
                }

                if (c.FallbackName != b.FallbackName || c.CustomEditorName != b.CustomEditorName ||
                    !c.Dependencies.SequenceEqual(b.Dependencies) ||
                    !c.CustomEditorForRenderPipelines.SequenceEqual(b.CustomEditorForRenderPipelines))
                {
                    differences.Add($"[{relBuild}] '{c.Name}' Top-level metadata differs: Fallback '{c.FallbackName}' vs '{b.FallbackName}', Editor '{c.CustomEditorName}' vs '{b.CustomEditorName}'");
                }

                if (c.SubShaders.Count != b.SubShaders.Count)
                {
                    differences.Add($"[{relBuild}] '{c.Name}' SubShaders.Count: ClassDB={c.SubShaders.Count} vs Binary={b.SubShaders.Count}");
                }
                else
                {
                    for (int ss = 0; ss < c.SubShaders.Count; ss++)
                    {
                        ShaderSubShader css = c.SubShaders[ss];
                        ShaderSubShader bss = b.SubShaders[ss];
                        if (css.Passes.Count != bss.Passes.Count)
                        {
                            differences.Add($"[{relBuild}] '{c.Name}' SubShader[{ss}].Passes.Count: ClassDB={css.Passes.Count} vs Binary={bss.Passes.Count}");
                            continue;
                        }

                        for (int pa = 0; pa < css.Passes.Count; pa++)
                        {
                            ShaderPass cp = css.Passes[pa];
                            ShaderPass bp = bss.Passes[pa];
                            if (cp.Name != bp.Name || cp.PassType != bp.PassType ||
                                cp.UseName != bp.UseName || cp.TextureName != bp.TextureName ||
                                cp.Tags.Count != bp.Tags.Count ||
                                cp.Tags.Any(kv => !bp.Tags.TryGetValue(kv.Key, out string? bv) || bv != kv.Value))
                            {
                                differences.Add($"[{relBuild}] '{c.Name}' SubShader[{ss}].Pass[{pa}] metadata differs: ClassDB=({cp.Name},{cp.PassType}) vs Binary=({bp.Name},{bp.PassType})");
                            }
                            if (!Equals(cp.RenderState, bp.RenderState))
                            {
                                differences.Add($"[{relBuild}] '{c.Name}' SubShader[{ss}].Pass[{pa}].RenderState: ClassDB={cp.RenderState} vs Binary={bp.RenderState}");
                            }
                        }
                    }
                }

                if (c.VariantCountsByBackend.Count != b.VariantCountsByBackend.Count ||
                    c.VariantCountsByBackend.Any(kv => !b.VariantCountsByBackend.TryGetValue(kv.Key, out int bv) || bv != kv.Value))
                {
                    string cStr = string.Join(",", c.VariantCountsByBackend.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"));
                    string bStr = string.Join(",", b.VariantCountsByBackend.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"));
                    differences.Add($"[{relBuild}] '{c.Name}' VariantCountsByBackend: ClassDB=[{cStr}] vs Binary=[{bStr}]");
                }

                // Compare retained parameter tables (Item 5) across matched variants.
                var cVars = c.Variants.OrderBy(v => v.Stage).ThenBy(v => v.GpuPlatformId).ThenBy(v => v.BlobIndex).ToList();
                var bVars = b.Variants.OrderBy(v => v.Stage).ThenBy(v => v.GpuPlatformId).ThenBy(v => v.BlobIndex).ToList();
                if (cVars.Count == bVars.Count)
                {
                    for (int vi = 0; vi < cVars.Count; vi++)
                    {
                        ShaderProgramParameters? cp = cVars[vi].Parameters;
                        ShaderProgramParameters? bp = bVars[vi].Parameters;
                        if ((cp?.ConstantBuffers.Count ?? 0) != (bp?.ConstantBuffers.Count ?? 0) ||
                            (cp?.ConstantBufferBindings.Count ?? 0) != (bp?.ConstantBufferBindings.Count ?? 0) ||
                            (cp?.TextureParams.Count ?? 0) != (bp?.TextureParams.Count ?? 0) ||
                            (cp?.BufferParams.Count ?? 0) != (bp?.BufferParams.Count ?? 0) ||
                            (cp?.UavParams.Count ?? 0) != (bp?.UavParams.Count ?? 0))
                        {
                            differences.Add($"[{relBuild}] '{c.Name}' Variant[{vi}].Parameters counts differ: " +
                                $"ClassDB=(cb:{cp?.ConstantBuffers.Count ?? 0},cbb:{cp?.ConstantBufferBindings.Count ?? 0},tex:{cp?.TextureParams.Count ?? 0},buf:{cp?.BufferParams.Count ?? 0},uav:{cp?.UavParams.Count ?? 0}) vs " +
                                $"Binary=(cb:{bp?.ConstantBuffers.Count ?? 0},cbb:{bp?.ConstantBufferBindings.Count ?? 0},tex:{bp?.TextureParams.Count ?? 0},buf:{bp?.BufferParams.Count ?? 0},uav:{bp?.UavParams.Count ?? 0})");
                            break;
                        }
                    }
                }
            }
        }

        Assert.True(compared > 0, "Expected at least one shader parsed cleanly by both ClassDatabase and BinaryFallback.");
        Assert.Empty(differences);
    }

    [SkippableFact]
    public async Task ShaderLabWriter_RealParsedShaders_HaveBalancedBracesAndValidStructure()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        Skip.IfNot(Directory.Exists(cfg.SampleBuildsPath), $"Testdata root not found: {cfg.SampleBuildsPath}");

        string[] relativeBuilds =
        [
            Path.Combine("556f1", "android"),
            Path.Combine("2022362f3", "windows", "64"),
            Path.Combine("6000329f1", "windows", "64")
        ];

        var loader = new BundleLoader(classDataTpkPath: cfg.ClassDataTpkPath);
        int checkedCount = 0;

        foreach (string relBuild in relativeBuilds)
        {
            string buildPath = Path.Combine(cfg.SampleBuildsPath, relBuild);
            if (!Directory.Exists(buildPath))
            {
                continue;
            }

            IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([buildPath]);
            foreach (ParsedShader shader in shaders)
            {
                if (shader.Status is not (ShaderStatus.Ok or ShaderStatus.Partial))
                {
                    continue;
                }

                checkedCount++;
                string text = shader.ReconstructedShaderLab;
                Assert.StartsWith("// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost", text);
                Assert.Contains("Shader \"", text);
                Assert.True(AreBracesBalanced(text), $"Unbalanced braces in '{shader.Name}' ({relBuild}).");
                Assert.Equal(CountOccurrences(text, "HLSLPROGRAM"), CountOccurrences(text, "ENDHLSL"));
            }
        }

        Assert.True(checkedCount > 0, "Expected at least one real shader checked across testdata builds.");
    }

    private static bool AreBracesBalanced(string text)
    {
        int depth = 0;
        bool inLineComment = false;
        bool inBlockComment = false;
        bool inString = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (inLineComment)
            {
                if (c == '\n') inLineComment = false;
                continue;
            }

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '/' && next == '/') { inLineComment = true; i++; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
            if (c == '"') { inString = true; continue; }

            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth < 0) return false;
            }
        }

        return depth == 0;
    }

    private static int CountOccurrences(string text, string token)
    {
        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(token, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += token.Length;
        }
        return count;
    }
}

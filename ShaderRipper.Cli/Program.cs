using System.Globalization;
using System.Text;
using System.Text.Json;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;

namespace ShaderRipper.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch
        {
            // Ignore when stdout is redirected or the platform console does not support encoding changes.
        }

        ShaderRipper.Core.Configuration.ToolLocator.EnsureBundledToolsExecutable();

        string? rootArg = null;
        string? outArg = null;
        string? tpkArg = null;
        string? bundlesArg = null;
        string? fxcArg = null;
        bool runCheck0 = false;
        bool runSpike = false;
        bool runStage4c = false;
        string? stage4dMode = null;
        string? stage5aMode = null;
        string? stage5bMode = null;
        string? smokeTestDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--root" && i + 1 < args.Length)
            {
                rootArg = args[++i];
            }
            else if (args[i] == "--out" && i + 1 < args.Length)
            {
                outArg = args[++i];
            }
            else if (args[i] == "--tpk" && i + 1 < args.Length)
            {
                tpkArg = args[++i];
            }
            else if (args[i] == "--bundles" && i + 1 < args.Length)
            {
                bundlesArg = args[++i];
            }
            else if (args[i] == "--fxc" && i + 1 < args.Length)
            {
                fxcArg = args[++i];
            }
            else if (args[i] == "--check0")
            {
                runCheck0 = true;
            }
            else if (args[i] == "--spike")
            {
                runSpike = true;
            }
            else if (args[i] == "--stage4c")
            {
                runStage4c = true;
            }
            else if (args[i] == "--stage4d" && i + 1 < args.Length)
            {
                stage4dMode = args[++i];
            }
            else if (args[i] == "--stage5a" && i + 1 < args.Length)
            {
                stage5aMode = args[++i];
            }
            else if (args[i] == "--stage5b" && i + 1 < args.Length)
            {
                stage5bMode = args[++i];
            }
            else if (args[i] == "--smoke-test")
            {
                smokeTestDir = (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    ? args[++i]
                    : Path.Combine(Directory.GetCurrentDirectory(), "tests", "fixtures");
            }
            else if (args[i] == "--game-only")
            {
                // checked below
            }
        }

        if (!string.IsNullOrWhiteSpace(smokeTestDir))
        {
            return await SmokeTestRunner.RunAsync(smokeTestDir);
        }

        CliConfig cfg = LoadConfig();
        string scanRoot = rootArg ?? cfg.SampleBuildsPath;
        if (string.IsNullOrWhiteSpace(scanRoot) || !Directory.Exists(scanRoot))
        {
            Console.Error.WriteLine($"Scan root not found: '{scanRoot}'");
            return 1;
        }

        string? tpkPath = tpkArg ?? (string.IsNullOrWhiteSpace(cfg.ClassDataTpkPath) ? null : cfg.ClassDataTpkPath);
        string? bundlesRoot = bundlesArg ?? (string.IsNullOrWhiteSpace(cfg.BundlesPath) ? null : cfg.BundlesPath);
        string outPath = outArg ?? Path.Combine(Directory.GetCurrentDirectory(), "docs", runSpike ? "Stage4aReport.md" : "Stage2Report.md");

        var buildDirs = DiscoverBuildDirectories(scanRoot);
        if (runCheck0)
        {
            return await Stage4aSpikeRunner.RunCheck0Async(scanRoot, tpkPath, cfg.GamePaths, buildDirs, args.Contains("--game-only"));
        }

        if (!string.IsNullOrWhiteSpace(stage5bMode))
        {
            string stage5bOut = outArg ?? Path.Combine(Directory.GetCurrentDirectory(), "local_reports", "stage5b");
            return await Stage5bRunner.RunAsync(
                stage5bMode,
                scanRoot,
                tpkPath,
                cfg.GamePaths,
                buildDirs,
                fxcArg ?? cfg.FxcPath,
                cfg.SpirvValPath,
                cfg.DxbcCompilerPath,
                stage5bOut);
        }

        if (!string.IsNullOrWhiteSpace(stage5aMode))
        {
            string stage5aOut = outArg ?? Path.Combine(Directory.GetCurrentDirectory(), "local_reports", "stage5a");
            return await Stage5aRunner.RunAsync(
                stage5aMode,
                scanRoot,
                tpkPath,
                cfg.GamePaths,
                buildDirs,
                fxcArg ?? cfg.FxcPath,
                cfg.SpirvValPath,
                cfg.DxbcCompilerPath,
                stage5aOut);
        }

        if (!string.IsNullOrWhiteSpace(stage4dMode))
        {
            string stage4dOut = outArg ?? Path.Combine(Directory.GetCurrentDirectory(), "stage4d_out");
            return await Stage4dRunner.RunAsync(
                stage4dMode,
                scanRoot,
                tpkPath,
                cfg.GamePaths,
                buildDirs,
                fxcArg ?? cfg.FxcPath,
                cfg.SpirvValPath,
                cfg.DxbcCompilerPath,
                stage4dOut);
        }

        if (runStage4c)
        {
            string stage4cOut = outArg ?? Path.Combine(Directory.GetCurrentDirectory(), "docs", "Stage4cData.md");
            return await Stage4cRunner.RunAsync(
                scanRoot,
                tpkPath,
                cfg.GamePaths,
                buildDirs,
                fxcArg ?? cfg.FxcPath,
                cfg.SpirvValPath,
                cfg.DxbcCompilerPath,
                stage4cOut);
        }

        if (runSpike)
        {
            return await Stage4aSpikeRunner.RunFullSpikeAsync(
                scanRoot,
                tpkPath,
                cfg.GamePaths,
                buildDirs,
                fxcArg ?? cfg.FxcPath,
                cfg.SpirvValPath,
                outPath);
        }

        var logger = new ShaderRipperLogger();
        var loader = new BundleLoader(logger, tpkPath);

        var rawRows = new List<BuildScanRow>();

        foreach (var (versionLabel, platformLabel, buildPath) in buildDirs)
        {
            Console.WriteLine($"Scanning {versionLabel}/{platformLabel}...");
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([buildPath]);
            rawRows.Add(CreateBuildScanRow(versionLabel, platformLabel, reports));
        }

        // Backfill version for builds with only unsupported containers (e.g. WebGL / WebPlayer) from siblings in the same version folder.
        var fallbackVersionByFolder = rawRows
            .Where(r => r.HasDetectedUnityVersion)
            .GroupBy(r => r.VersionLabel, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => x.UnityVersion, StringComparer.OrdinalIgnoreCase)
                      .OrderByDescending(vg => vg.Count())
                      .ThenByDescending(vg => vg.Key, StringComparer.OrdinalIgnoreCase)
                      .First().Key,
                StringComparer.OrdinalIgnoreCase);

        var rows = rawRows
            .Select(r => !r.HasDetectedUnityVersion && fallbackVersionByFolder.TryGetValue(r.VersionLabel, out string? siblingVer)
                ? r with { UnityVersion = siblingVer }
                : r)
            .ToList();

        var versionSummaries = rows
            .GroupBy(r => r.UnityVersion, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => ParseSortKey(g.Key))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var bundleRows = new List<BundleScanRow>();
        if (!string.IsNullOrWhiteSpace(bundlesRoot) && (Directory.Exists(bundlesRoot) || File.Exists(bundlesRoot)))
        {
            Console.WriteLine($"Scanning bundles at {bundlesRoot}...");
            IReadOnlyList<LoadedFileReport> bundleReports = await loader.LoadDetailedAsync([bundlesRoot]);
            foreach (LoadedFileReport rep in bundleReports)
            {
                bundleRows.Add(CreateBundleScanRow(bundlesRoot, rep));
            }
        }

        var gameRows = new List<BuildScanRow>();
        if (rootArg is null && cfg.GamePaths.Count > 0)
        {
            foreach (string gamePath in cfg.GamePaths)
            {
                if (!Directory.Exists(gamePath) && !File.Exists(gamePath))
                {
                    continue;
                }

                string gameName = Path.GetFileName(gamePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Console.WriteLine($"Scanning gamePath '{gameName}'...");
                IReadOnlyList<LoadedFileReport> gReports = await loader.LoadDetailedAsync([gamePath]);
                gameRows.Add(CreateBuildScanRow(gameName, "(game)", gReports));
            }
        }

        string report = FormatMarkdownReport(scanRoot, bundlesRoot, loader, rows, versionSummaries, bundleRows, gameRows);
        string? outDir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }
        await File.WriteAllTextAsync(outPath, report);

        Console.WriteLine();
        Console.WriteLine(report);
        Console.WriteLine($"Report written to: {Path.GetFullPath(outPath)}");
        return 0;
    }

    private static BuildScanRow CreateBuildScanRow(
        string versionLabel,
        string platformLabel,
        IReadOnlyList<LoadedFileReport> reports)
    {
        var allShaders = reports.SelectMany(r => r.Shaders).ToList();

        string? headerVersion = reports
            .Select(r => r.UnityVersion)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        bool hasDetected = !string.IsNullOrWhiteSpace(headerVersion);
        string detectedVersion = headerVersion ?? versionLabel;

        string targetPlatforms = string.Join(", ", reports
            .Where(r => r.TargetPlatform != 0)
            .Select(r => ShaderEnumMappings.FormatTargetPlatform(r.TargetPlatform))
            .Distinct());
        if (string.IsNullOrEmpty(targetPlatforms))
        {
            targetPlatforms = platformLabel;
        }

        string parseModes = string.Join(", ", allShaders
            .Select(s => s.ParseMode)
            .Where(m => !string.IsNullOrWhiteSpace(m) && m != "None")
            .Distinct());
        if (string.IsNullOrEmpty(parseModes)) parseModes = "-";

        string classDbStatus = SummarizeClassDbStatus(reports, allShaders);

        int ok = allShaders.Count(s => s.Status == ShaderStatus.Ok);
        int partial = allShaders.Count(s => s.Status == ShaderStatus.Partial);
        int skipped = allShaders.Count(s => s.Status == ShaderStatus.Skipped);
        int unsupported = allShaders.Count(s => s.Status == ShaderStatus.Unsupported);
        int failed = allShaders.Count(s => s.Status == ShaderStatus.Failed);
        int trailerOk = allShaders.Count(s => s.Status == ShaderStatus.Ok && s.UnparsedTrailer.Length > 0);
        int noCodeOk = allShaders.Count(s => s.Status == ShaderStatus.Ok && s.Warnings.Any(w => w.Contains("No code in this entry", StringComparison.OrdinalIgnoreCase)));

        string backends = string.Join(", ", allShaders
            .SelectMany(s => s.VariantCountsByBackend)
            .GroupBy(kv => kv.Key)
            .OrderBy(g => g.Key)
            .Select(g => $"{g.Key}:{g.Sum(x => x.Value)}"));
        if (string.IsNullOrEmpty(backends)) backends = "-";

        var originSamples = allShaders
            .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
            .Select(s => (s.Classification.Origin, s.Classification.Confidence))
            .ToList();

        string originsSummary = originSamples.Count == 0
            ? "-"
            : string.Join(", ", originSamples
                .GroupBy(o => o.Origin)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Select(g => $"{g.Key}:{g.Count()}"));

        var blobHashes = allShaders
            .SelectMany(s => s.Variants)
            .Where(v => !string.IsNullOrEmpty(v.ProgramHash))
            .Select(v => (v.GraphicsApi, v.ProgramHash))
            .ToList();

        int uniqueBlobs = blobHashes.Select(h => h.ProgramHash).Distinct(StringComparer.Ordinal).Count();
        string blobDedupeSummary = blobHashes.Count == 0
            ? "-"
            : $"{uniqueBlobs}/{blobHashes.Count}";

        var unknownBreakdown = allShaders
            .SelectMany(s => s.Variants)
            .Where(v => v.GraphicsApi == GraphicsBackend.Unknown)
            .GroupBy(v => (v.GpuPlatformName, v.GpuPlatformId, v.GpuProgramTypeName, v.GpuProgramTypeId))
            .Select(g => new UnknownVariantGroup(
                $"{versionLabel}/{platformLabel}",
                detectedVersion,
                g.Key.GpuPlatformName,
                g.Key.GpuPlatformId,
                g.Key.GpuProgramTypeName,
                g.Key.GpuProgramTypeId,
                g.Count()))
            .ToList();

        var unsupportedContainers = reports
            .Where(r => !string.IsNullOrWhiteSpace(r.UnsupportedContainerReason))
            .Select(r => r.UnsupportedContainerReason!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var fileErrors = reports
            .Where(r => !string.IsNullOrWhiteSpace(r.Error))
            .Select(r => $"FileErr: {ShortenReason(r.Error)}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        string status = ComputeBuildStatus(allShaders.Count, ok, partial, skipped, unsupported, failed, unsupportedContainers.Count);
        string reason = BuildRowReason(allShaders, ok, partial, skipped, unsupported, failed, trailerOk, noCodeOk, unsupportedContainers, fileErrors);

        return new BuildScanRow(
            versionLabel,
            $"{versionLabel}/{platformLabel}",
            detectedVersion,
            hasDetected,
            targetPlatforms,
            status,
            parseModes,
            classDbStatus,
            allShaders.Count,
            ok,
            partial,
            skipped,
            unsupported,
            failed,
            trailerOk,
            noCodeOk,
            backends,
            originsSummary,
            blobDedupeSummary,
            originSamples,
            blobHashes,
            reason,
            unsupportedContainers,
            fileErrors,
            unknownBreakdown,
            allShaders.Where(s => s.Status == ShaderStatus.Failed).ToList(),
            allShaders.Where(s => s.Status == ShaderStatus.Partial).ToList());
    }

    private static string SummarizeClassDbStatus(IReadOnlyList<LoadedFileReport> reports, IReadOnlyList<ParsedShader> shaders)
    {
        var statuses = reports
            .Where(r => r.Shaders.Count > 0 && !string.IsNullOrWhiteSpace(r.ClassDatabaseStatus))
            .Select(r => r.ClassDatabaseStatus!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (statuses.Count == 0)
        {
            return "-";
        }

        var fallbackReasons = shaders
            .Where(s => !string.IsNullOrWhiteSpace(s.ClassDatabaseFallbackReason))
            .Select(s => ShortenReason(s.ClassDatabaseFallbackReason!, 60))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (statuses.Count == 1 && statuses[0] == "Used" && fallbackReasons.Count == 0)
        {
            return "Used";
        }

        if (fallbackReasons.Count > 0)
        {
            string baseTag = statuses.Contains("Used", StringComparer.Ordinal) ? "Partial fallback" : "Fallback";
            return $"{baseTag}: {string.Join("; ", fallbackReasons.Take(2))}";
        }

        return string.Join("; ", statuses.Take(2));
    }

    private static BundleScanRow CreateBundleScanRow(string bundlesRoot, LoadedFileReport rep)
    {
        string relPath = File.Exists(bundlesRoot)
            ? Path.GetFileName(rep.FilePath)
            : Path.GetRelativePath(bundlesRoot, rep.FilePath);

        int total = rep.Shaders.Count;
        int ok = rep.Shaders.Count(s => s.Status == ShaderStatus.Ok);
        int partial = rep.Shaders.Count(s => s.Status == ShaderStatus.Partial);
        int skipped = rep.Shaders.Count(s => s.Status == ShaderStatus.Skipped);
        int unsupported = rep.Shaders.Count(s => s.Status == ShaderStatus.Unsupported);
        int failed = rep.Shaders.Count(s => s.Status == ShaderStatus.Failed);
        int trailerOk = rep.Shaders.Count(s => s.Status == ShaderStatus.Ok && s.UnparsedTrailer.Length > 0);
        int noCodeOk = rep.Shaders.Count(s => s.Status == ShaderStatus.Ok && s.Warnings.Any(w => w.Contains("No code in this entry", StringComparison.OrdinalIgnoreCase)));

        string parseModes = string.Join(", ", rep.Shaders
            .Select(s => s.ParseMode)
            .Where(m => !string.IsNullOrWhiteSpace(m) && m != "None")
            .Distinct());
        if (string.IsNullOrEmpty(parseModes)) parseModes = "-";

        var unsupportedList = string.IsNullOrWhiteSpace(rep.UnsupportedContainerReason)
            ? new List<string>()
            : new List<string> { rep.UnsupportedContainerReason };
        var fileErrors = string.IsNullOrWhiteSpace(rep.Error)
            ? new List<string>()
            : new List<string> { $"FileErr: {ShortenReason(rep.Error)}" };

        string status = ComputeBuildStatus(total, ok, partial, skipped, unsupported, failed, unsupportedList.Count);
        string reason = BuildRowReason(rep.Shaders, ok, partial, skipped, unsupported, failed, trailerOk, noCodeOk, unsupportedList, fileErrors);

        return new BundleScanRow(
            relPath,
            string.IsNullOrWhiteSpace(rep.UnityVersion) ? "-" : rep.UnityVersion,
            string.IsNullOrWhiteSpace(rep.BundleCompression) ? "-" : rep.BundleCompression,
            status,
            parseModes,
            rep.ClassDatabaseStatus ?? "-",
            total,
            ok,
            partial,
            skipped,
            unsupported,
            failed,
            reason);
    }

    private static string ComputeBuildStatus(int total, int ok, int partial, int skipped, int unsupported, int failed, int unsupportedContainers)
    {
        if (total == 0 && unsupportedContainers > 0)
        {
            return "Unsupported";
        }
        if (ok > 0 && failed == 0 && partial == 0)
        {
            return "Supported";
        }
        if (ok > 0)
        {
            return "Partial";
        }
        if (total > 0 && skipped == total)
        {
            return "Supported";
        }
        return "Unsupported";
    }

    private static string ComputeVersionStatus(IReadOnlyList<BuildScanRow> builds)
    {
        int vOk = builds.Sum(b => b.Ok);
        int vPartial = builds.Sum(b => b.Partial);
        int vFailed = builds.Sum(b => b.Failed);

        if (vOk > 0 && vFailed == 0 && vPartial == 0)
        {
            return "Supported";
        }
        if (vOk > 0)
        {
            return "Partial";
        }
        return "Unsupported";
    }

    private static string BuildRowReason(
        IReadOnlyList<ParsedShader> shaders,
        int ok,
        int partial,
        int skipped,
        int unsupported,
        int failed,
        int trailerOk,
        int noCodeOk,
        IReadOnlyList<string> unsupportedContainers,
        IReadOnlyList<string> fileErrors)
    {
        var notes = new List<string>();

        if (ok > 0 && failed == 0 && partial == 0 && unsupported == 0)
        {
            if (trailerOk > 0) notes.Add($"{trailerOk} OK w/ 24B UnparsedTrailer");
            if (noCodeOk > 0) notes.Add($"{noCodeOk} w/ no code in entry");
            if (skipped > 0) notes.Add($"{skipped} skipped (empty object)");
            if (notes.Count == 0 && unsupportedContainers.Count == 0 && fileErrors.Count == 0)
            {
                return "OK";
            }
        }
        else if (failed > 0 || partial > 0 || unsupported > 0)
        {
            if (trailerOk > 0) notes.Add($"{trailerOk} OK w/ 24B UnparsedTrailer");

            if (unsupported > 0)
            {
                var unsupGroups = shaders
                    .Where(s => s.Status == ShaderStatus.Unsupported)
                    .GroupBy(s => ShortenReason(s.FailureReason, 75))
                    .OrderByDescending(g => g.Count())
                    .Take(2)
                    .Select(g => $"{g.Count()}x {g.Key}");
                notes.AddRange(unsupGroups);
            }

            if (failed > 0)
            {
                var failGroups = shaders
                    .Where(s => s.Status == ShaderStatus.Failed)
                    .GroupBy(s => ShortenReason(s.FailureReason, 75))
                    .OrderByDescending(g => g.Count())
                    .Take(2)
                    .Select(g => $"{g.Count()}x {g.Key}");
                notes.AddRange(failGroups);
            }

            if (partial > 0)
            {
                var partGroups = shaders
                    .Where(s => s.Status == ShaderStatus.Partial)
                    .GroupBy(s => ShortenReason(string.Join("; ", s.Warnings), 75))
                    .OrderByDescending(g => g.Count())
                    .Take(2)
                    .Select(g => $"{g.Count()}x Partial: {g.Key}");
                notes.AddRange(partGroups);
            }
        }
        else if (skipped > 0 && unsupportedContainers.Count == 0)
        {
            notes.Add($"{skipped} skipped (empty object)");
        }

        notes.AddRange(unsupportedContainers);
        notes.AddRange(fileErrors);

        return notes.Count == 0 ? "-" : string.Join("; ", notes);
    }

    private static string BuildVersionReason(string version, IReadOnlyList<BuildScanRow> builds, bool tpkLoaded)
    {
        int totalOk = builds.Sum(b => b.Ok);
        int totalPartial = builds.Sum(b => b.Partial);
        int totalSkipped = builds.Sum(b => b.Skipped);
        int totalUnsupported = builds.Sum(b => b.Unsupported);
        int totalFailed = builds.Sum(b => b.Failed);
        int totalTrailer = builds.Sum(b => b.TrailerOk);
        int totalNoCode = builds.Sum(b => b.NoCodeOk);

        var notes = new List<string>();
        bool hasWebGlUnsupported = builds.Any(b => b.UnsupportedContainers.Any(u => u.Contains("WebGL", StringComparison.OrdinalIgnoreCase)));
        bool hasWebPlayerUnsupported = builds.Any(b => b.UnsupportedContainers.Any(u => u.Contains("WebPlayer", StringComparison.OrdinalIgnoreCase)));

        if (totalFailed == 0 && totalPartial == 0 && totalUnsupported == 0 && totalOk > 0)
        {
            notes.Add("OK");
            if (totalTrailer > 0) notes.Add($"{totalTrailer} w/ 24B UnparsedTrailer");
            if (totalNoCode > 0) notes.Add($"{totalNoCode} entries had no code");
            if (totalSkipped > 0) notes.Add($"{totalSkipped} skipped (empty object)");
        }
        else if (totalUnsupported > 0 && totalOk == 0 && totalFailed == 0 && totalPartial == 0)
        {
            notes.Add($"Unsupported Unity version (pre-release): {version}");
        }
        else
        {
            if (totalTrailer > 0) notes.Add($"{totalTrailer} OK w/ 24B UnparsedTrailer");
            var topFail = builds.SelectMany(b => b.FailedShaders)
                .GroupBy(s => ShortenReason(s.FailureReason, 65))
                .OrderByDescending(g => g.Count())
                .Take(2)
                .Select(g => $"{g.Count()}x {g.Key}");
            notes.AddRange(topFail);

            var topPartial = builds.SelectMany(b => b.PartialShaders)
                .GroupBy(s => ShortenReason(string.Join("; ", s.Warnings), 65))
                .OrderByDescending(g => g.Count())
                .Take(1)
                .Select(g => $"{g.Count()}x Partial: {g.Key}");
            notes.AddRange(topPartial);

            if (!tpkLoaded && (totalFailed > 0 || totalPartial > 0))
            {
                notes.Add("classdata.tpk not loaded");
            }
        }

        if (hasWebGlUnsupported) notes.Add("WebGL container unsupported");
        if (hasWebPlayerUnsupported) notes.Add("WebPlayer container unsupported");

        return notes.Count == 0 ? "-" : string.Join("; ", notes);
    }

    private static List<(string VersionLabel, string PlatformLabel, string FullPath)> DiscoverBuildDirectories(string scanRoot)
    {
        if (IsSingleUnityGameOrBuildDirectory(scanRoot))
        {
            string trimmed = scanRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string label = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(label))
            {
                label = trimmed;
            }
            return [(label, "(game)", scanRoot)];
        }

        var result = new List<(string, string, string)>();
        foreach (string versionDir in Directory.EnumerateDirectories(scanRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string versionName = Path.GetFileName(versionDir);
            string[] subDirs = Directory.GetDirectories(versionDir);
            if (subDirs.Length == 0)
            {
                result.Add((versionName, "(root)", versionDir));
                continue;
            }

            foreach (string platDir in subDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                result.Add((versionName, Path.GetFileName(platDir), platDir));
            }
        }
        return result;
    }

    private static bool IsSingleUnityGameOrBuildDirectory(string dir)
    {
        if (Directory.EnumerateDirectories(dir).Any(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("globalgamemanagers", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("resources.assets", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("unity_builtin_extra", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("unity default resources", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatMarkdownReport(
        string scanRoot,
        string? bundlesRoot,
        BundleLoader loader,
        List<BuildScanRow> rows,
        List<IGrouping<string, BuildScanRow>> versionSummaries,
        List<BundleScanRow> bundleRows,
        List<BuildScanRow> gameRows)
    {
        int totalBuilds = rows.Count;
        int totalShaders = rows.Sum(r => r.TotalShaders);
        int totalOk = rows.Sum(r => r.Ok);
        int totalPartial = rows.Sum(r => r.Partial);
        int totalSkipped = rows.Sum(r => r.Skipped);
        int totalUnsupported = rows.Sum(r => r.Unsupported);
        int totalFailed = rows.Sum(r => r.Failed);
        int unsupportedContainerBuilds = rows.Count(r => r.TotalShaders == 0 && r.UnsupportedContainers.Count > 0);
        bool tpkLoaded = loader.LoadedClassDataPath is not null;

        string classDbSummary = tpkLoaded
            ? $"`{loader.LoadedClassDataPath}` ({loader.ClassDataVersionSummary})"
            : "Not loaded (`tools/classdata.tpk` missing — stripped builds use `BinaryFallback`)";

        var sb = new StringBuilder();
        sb.AppendLine("# Stage 2 Shader Scan Report (`docs/Stage2Report.md`)");
        sb.AppendLine();
        sb.AppendLine($"- **Scan Root**: `{scanRoot}`");
        sb.AppendLine($"- **Bundles Root (`testdata.json \"bundles\"`)**: {(string.IsNullOrWhiteSpace(bundlesRoot) ? "(not configured)" : $"`{bundlesRoot}`")}");
        sb.AppendLine($"- **ClassDatabase (`classdata.tpk`)**: {classDbSummary}");
        sb.AppendLine($"- **Builds Scanned**: {totalBuilds} ({unsupportedContainerBuilds} unsupported WebGL/WebPlayer container builds)");
        sb.AppendLine($"- **Total Shaders Found**: {totalShaders}");
        sb.AppendLine($"- **Parsed OK**: {totalOk}");
        sb.AppendLine($"- **Parsed Partial**: {totalPartial}");
        sb.AppendLine($"- **Skipped (empty object)**: {totalSkipped}");
        sb.AppendLine($"- **Unsupported (pre-release / version)**: {totalUnsupported}");
        sb.AppendLine($"- **Parsed Failed**: {totalFailed}");
        sb.AppendLine();

        sb.AppendLine("## Summary by Unity Version");
        sb.AppendLine();
        sb.AppendLine("| Unity Version | Status | Parse Mode | ClassDB Status | Builds | Shaders | OK | Partial | Skipped | Unsupported | Failed | Reason |");
        sb.AppendLine("|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---|");

        foreach (var group in versionSummaries)
        {
            var groupList = group.ToList();
            string status = ComputeVersionStatus(groupList);
            string parseModes = string.Join(", ", groupList
                .Select(b => b.ParseModes)
                .Where(m => m != "-")
                .SelectMany(m => m.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                .Distinct());
            if (string.IsNullOrEmpty(parseModes)) parseModes = "-";

            string classDbCol = string.Join("; ", groupList
                .Select(b => b.ClassDbStatus)
                .Where(c => c != "-")
                .Distinct(StringComparer.Ordinal));
            if (string.IsNullOrEmpty(classDbCol)) classDbCol = "-";

            string reason = BuildVersionReason(group.Key, groupList, tpkLoaded);
            sb.AppendLine(
                $"| `{group.Key}` | **{status}** | {EscapePipe(parseModes)} | {EscapePipe(classDbCol)} | {groupList.Count} | {groupList.Sum(b => b.TotalShaders)} | {groupList.Sum(b => b.Ok)} | {groupList.Sum(b => b.Partial)} | {groupList.Sum(b => b.Skipped)} | {groupList.Sum(b => b.Unsupported)} | {groupList.Sum(b => b.Failed)} | {EscapePipe(reason)} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Per-Build Results (Grouped by Unity Version)");
        sb.AppendLine();
        sb.AppendLine("| Unity Version | Build | Target Platform | Status | Parse Mode | ClassDB Status | Shaders | OK | Partial | Skipped | Unsupported | Failed | Origins | Blobs (Unique/Total) | Variants by Backend | Reason |");
        sb.AppendLine("|---|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|---|---|");

        foreach (var group in versionSummaries)
        {
            foreach (BuildScanRow r in group)
            {
                sb.AppendLine(
                    $"| `{r.UnityVersion}` | `{r.Build}` | {EscapePipe(r.Platform)} | {r.Status} | {EscapePipe(r.ParseModes)} | {EscapePipe(r.ClassDbStatus)} | {r.TotalShaders} | {r.Ok} | {r.Partial} | {r.Skipped} | {r.Unsupported} | {r.Failed} | {EscapePipe(r.OriginsSummary)} | {EscapePipe(r.BlobDedupeSummary)} | {EscapePipe(r.Backends)} | {EscapePipe(r.Reason)} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Unknown Backend Breakdown");
        sb.AppendLine();
        var unknownRows = rows
            .SelectMany(r => r.UnknownVariants)
            .GroupBy(u => (u.UnityVersion, u.Build, u.PlatformName, u.PlatformId, u.ProgramTypeName, u.ProgramTypeId))
            .OrderBy(g => ParseSortKey(g.Key.UnityVersion))
            .ThenBy(g => g.Key.Build, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.PlatformId)
            .ThenBy(g => g.Key.ProgramTypeId)
            .ToList();

        if (unknownRows.Count == 0)
        {
            sb.AppendLine("No `Unknown` backend variants were observed.");
        }
        else
        {
            sb.AppendLine("| Unity Version | Build | Graphics Platform | Raw GPU Program Type | Variants |");
            sb.AppendLine("|---|---|---|---|---:|");
            foreach (var g in unknownRows)
            {
                int total = g.Sum(x => x.Count);
                sb.AppendLine($"| `{g.Key.UnityVersion}` | `{g.Key.Build}` | `{g.Key.PlatformName}` (`{g.Key.PlatformId}`) | `{g.Key.ProgramTypeName}` (`{g.Key.ProgramTypeId}`) | {total} |");
            }
        }

        if (gameRows.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Configured Game Paths (`testdata.json` `\"gamePaths\"`)");
            sb.AppendLine();
            sb.AppendLine("| Game | Unity Version | Target Platform | Status | Parse Mode | ClassDB Status | Shaders | OK | Partial | Skipped | Unsupported | Failed | Origins | Blobs (Unique/Total) | Variants by Backend | Reason |");
            sb.AppendLine("|---|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|---|---|");
            foreach (BuildScanRow g in gameRows)
            {
                sb.AppendLine(
                    $"| `{EscapePipe(g.VersionLabel)}` | `{g.UnityVersion}` | {EscapePipe(g.Platform)} | {g.Status} | {EscapePipe(g.ParseModes)} | {EscapePipe(g.ClassDbStatus)} | {g.TotalShaders} | {g.Ok} | {g.Partial} | {g.Skipped} | {g.Unsupported} | {g.Failed} | {EscapePipe(g.OriginsSummary)} | {EscapePipe(g.BlobDedupeSummary)} | {EscapePipe(g.Backends)} | {EscapePipe(g.Reason)} |");
            }
        }

        AppendClassificationHistogram(sb, "Shader Classification Histogram (Template Builds)", rows);
        AppendBlobDedupeSection(sb, "Program Blob Deduplication — SHA-256 (Template Builds)", rows);

        if (gameRows.Count > 0)
        {
            foreach (BuildScanRow g in gameRows)
            {
                AppendClassificationHistogram(sb, $"Shader Classification Histogram ({g.VersionLabel})", [g]);
                AppendBlobDedupeSection(sb, $"Program Blob Deduplication — SHA-256 ({g.VersionLabel})", [g]);
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Bundle Scans (`testdata.json` `\"bundles\"`)");
        sb.AppendLine();
        if (bundleRows.Count == 0)
        {
            sb.AppendLine(string.IsNullOrWhiteSpace(bundlesRoot)
                ? "No `\"bundles\"` path is configured in `testdata.json`. Add a directory of `.bundle` files to verify embedded TypeTree (LZ4/LZMA) loading."
                : $"Configured `\"bundles\"` path `{bundlesRoot}` was not found or contained no candidate files.");
        }
        else
        {
            sb.AppendLine("| Bundle | Unity Version | Compression | Status | Parse Mode | ClassDB Status | Shaders | OK | Partial | Skipped | Unsupported | Failed | Reason |");
            sb.AppendLine("|---|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|");
            foreach (BundleScanRow b in bundleRows)
            {
                sb.AppendLine($"| `{EscapePipe(b.Bundle)}` | `{b.UnityVersion}` | {EscapePipe(b.Compression)} | {b.Status} | {EscapePipe(b.ParseModes)} | {EscapePipe(b.ClassDbStatus)} | {b.TotalShaders} | {b.Ok} | {b.Partial} | {b.Skipped} | {b.Unsupported} | {b.Failed} | {EscapePipe(b.Reason)} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Details for Partial / Failed / Unsupported Unity Versions");
        sb.AppendLine();

        bool anyDetails = false;
        foreach (var group in versionSummaries)
        {
            var groupList = group.ToList();
            string vStatus = ComputeVersionStatus(groupList);
            if (vStatus == "Supported")
            {
                continue;
            }

            anyDetails = true;
            int vTotal = groupList.Sum(x => x.TotalShaders);
            int vOk = groupList.Sum(x => x.Ok);
            int vPartial = groupList.Sum(x => x.Partial);
            int vSkipped = groupList.Sum(x => x.Skipped);
            int vUnsupported = groupList.Sum(x => x.Unsupported);
            int vFailed = groupList.Sum(x => x.Failed);

            sb.AppendLine($"### `{group.Key}` — **{vStatus}** ({vOk}/{vTotal} OK, {vPartial} partial, {vSkipped} skipped, {vUnsupported} unsupported, {vFailed} failed)");
            if (vUnsupported > 0 && vOk == 0 && vFailed == 0 && vPartial == 0)
            {
                sb.AppendLine($"- Unsupported Unity version (pre-release): {group.Key}");
                sb.AppendLine();
                continue;
            }

            foreach (BuildScanRow b in groupList.Where(x => x.Failed > 0 || x.Partial > 0 || x.TrailerOk > 0))
            {
                sb.AppendLine($"- **`{b.Build}`** ({b.Ok}/{b.TotalShaders} OK, {b.Partial} partial, {b.Skipped} skipped, {b.Unsupported} unsupported, {b.Failed} failed; ClassDB: `{b.ClassDbStatus}`):");
                if (b.TrailerOk > 0)
                {
                    sb.AppendLine($"  - [Warning] {b.TrailerOk} shader(s) parsed OK with 24-byte `UnparsedTrailer` after `m_ShaderIsBaked`.");
                }
                foreach (var g in b.FailedShaders
                    .GroupBy(s => $"{s.FailingField} @ {s.FailingOffset}/{s.ExpectedByteSize}: {s.FailureReason}")
                    .OrderByDescending(g => g.Count())
                    .Take(5))
                {
                    sb.AppendLine($"  - [Failed] {g.Count()} shader(s): {g.Key}");
                }
                foreach (var g in b.PartialShaders
                    .GroupBy(s => string.Join("; ", s.Warnings))
                    .OrderByDescending(g => g.Count())
                    .Take(5))
                {
                    sb.AppendLine($"  - [Partial] {g.Count()} shader(s): {g.Key}");
                }
            }
            sb.AppendLine();
        }

        if (!anyDetails)
        {
            sb.AppendLine("All discovered Unity versions parsed cleanly.");
        }

        return sb.ToString();
    }

    private static void AppendClassificationHistogram(StringBuilder sb, string heading, IReadOnlyList<BuildScanRow> sourceRows)
    {
        sb.AppendLine();
        sb.AppendLine($"## {heading}");
        sb.AppendLine();

        var allSamples = sourceRows.SelectMany(r => r.OriginSamples).ToList();
        if (allSamples.Count == 0)
        {
            sb.AppendLine("No classified shaders in this scope.");
            return;
        }

        sb.AppendLine("| ShaderOrigin | Shaders | High | Medium | Low |");
        sb.AppendLine("|---|---:|---:|---:|---:|");

        foreach (ShaderOrigin origin in Enum.GetValues<ShaderOrigin>())
        {
            var matches = allSamples.Where(s => s.Origin == origin).ToList();
            if (matches.Count == 0)
            {
                continue;
            }

            int high = matches.Count(m => m.Confidence == ClassificationConfidence.High);
            int med = matches.Count(m => m.Confidence == ClassificationConfidence.Medium);
            int low = matches.Count(m => m.Confidence == ClassificationConfidence.Low);
            sb.AppendLine($"| `{origin}` | {matches.Count} | {high} | {med} | {low} |");
        }

        int totalHigh = allSamples.Count(m => m.Confidence == ClassificationConfidence.High);
        int totalMed = allSamples.Count(m => m.Confidence == ClassificationConfidence.Medium);
        int totalLow = allSamples.Count(m => m.Confidence == ClassificationConfidence.Low);
        sb.AppendLine($"| **Total** | **{allSamples.Count}** | **{totalHigh}** | **{totalMed}** | **{totalLow}** |");
    }

    private static void AppendBlobDedupeSection(StringBuilder sb, string heading, IReadOnlyList<BuildScanRow> sourceRows)
    {
        sb.AppendLine();
        sb.AppendLine($"## {heading}");
        sb.AppendLine();

        var allHashes = sourceRows.SelectMany(r => r.BlobHashes).ToList();
        if (allHashes.Count == 0)
        {
            sb.AppendLine("No non-empty program blobs were present.");
            return;
        }

        sb.AppendLine("| Backend | Total Blobs | Unique Blobs (SHA-256) | Duplicate Savings |");
        sb.AppendLine("|---|---:|---:|---:|");

        foreach (var grp in allHashes.GroupBy(b => b.Backend).OrderBy(g => g.Key))
        {
            int total = grp.Count();
            int unique = grp.Select(x => x.ProgramHash).Distinct(StringComparer.Ordinal).Count();
            double pct = total > 0 ? 100.0 * (total - unique) / total : 0.0;
            sb.AppendLine($"| `{grp.Key}` | {total} | {unique} | {pct:0.0}% |");
        }

        int grandTotal = allHashes.Count;
        int grandUnique = allHashes.Select(x => x.ProgramHash).Distinct(StringComparer.Ordinal).Count();
        double grandPct = grandTotal > 0 ? 100.0 * (grandTotal - grandUnique) / grandTotal : 0.0;
        sb.AppendLine($"| **Total** | **{grandTotal}** | **{grandUnique}** | **{grandPct:0.0}%** |");
    }

    private static (ulong Major, int Minor, int Patch, string Raw) ParseSortKey(string versionStr)
    {
        if (UnityVersion.TryParse(versionStr, out UnityVersion uv))
        {
            return ((ulong)uv.Major, uv.Minor, uv.Patch, versionStr);
        }
        return (ulong.MaxValue, int.MaxValue, int.MaxValue, versionStr);
    }

    private static string ShortenReason(string? reason, int maxLen = 90)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "unknown";
        string oneLine = reason.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= maxLen ? oneLine : oneLine[..(maxLen - 3)] + "...";
    }

    private static string EscapePipe(string s) => s.Replace("|", "\\|");

    private static CliConfig LoadConfig()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "testdata.json");
        if (!File.Exists(path))
        {
            path = Path.Combine(Directory.GetCurrentDirectory(), "testdata.json");
        }
        if (!File.Exists(path))
        {
            return new CliConfig(string.Empty, string.Empty, string.Empty, Array.Empty<string>(), string.Empty, "tools/spirv-val.exe", "tools/dxbc_compiler.exe");
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        return new CliConfig(
            GetOptionalString(root, "sampleBuildsPath"),
            GetOptionalString(root, "bundles"),
            GetOptionalString(root, "classDataTpkPath"),
            GetOptionalStringArray(root, "gamePaths"),
            GetOptionalString(root, "fxcPath"),
            GetOptionalString(root, "spirvValPath"),
            GetOptionalString(root, "dxbcCompilerPath"));
    }

    private static string GetOptionalString(JsonElement root, string propName) =>
        root.TryGetProperty(propName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    private static IReadOnlyList<string> GetOptionalStringArray(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
        }
        return list;
    }

    private sealed record CliConfig(
        string SampleBuildsPath,
        string BundlesPath,
        string ClassDataTpkPath,
        IReadOnlyList<string> GamePaths,
        string FxcPath,
        string SpirvValPath,
        string DxbcCompilerPath);

    private sealed record UnknownVariantGroup(
        string Build,
        string UnityVersion,
        string PlatformName,
        int PlatformId,
        string ProgramTypeName,
        int ProgramTypeId,
        int Count);

    private sealed record BuildScanRow(
        string VersionLabel,
        string Build,
        string UnityVersion,
        bool HasDetectedUnityVersion,
        string Platform,
        string Status,
        string ParseModes,
        string ClassDbStatus,
        int TotalShaders,
        int Ok,
        int Partial,
        int Skipped,
        int Unsupported,
        int Failed,
        int TrailerOk,
        int NoCodeOk,
        string Backends,
        string OriginsSummary,
        string BlobDedupeSummary,
        List<(ShaderOrigin Origin, ClassificationConfidence Confidence)> OriginSamples,
        List<(GraphicsBackend Backend, string ProgramHash)> BlobHashes,
        string Reason,
        List<string> UnsupportedContainers,
        List<string> FileErrors,
        List<UnknownVariantGroup> UnknownVariants,
        List<ParsedShader> FailedShaders,
        List<ParsedShader> PartialShaders);

    private sealed record BundleScanRow(
        string Bundle,
        string UnityVersion,
        string Compression,
        string Status,
        string ParseModes,
        string ClassDbStatus,
        int TotalShaders,
        int Ok,
        int Partial,
        int Skipped,
        int Unsupported,
        int Failed,
        string Reason);
}

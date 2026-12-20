using System.IO.Compression;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Core.Loading;

public sealed record LoadedFileReport(
    string FilePath,
    string UnityVersion,
    uint TargetPlatform,
    bool HasTypeTree,
    IReadOnlyList<ParsedShader> Shaders,
    string? Error,
    string? UnsupportedContainerReason = null,
    string? BundleCompression = null,
    string? ClassDatabaseStatus = null);

/// <summary>
/// Discovers and streams Unity AssetBundles, serialized .assets files, data.unity3d, and APKs
/// without loading huge containers unnecessarily into RAM.
/// </summary>
public sealed class BundleLoader : IBundleLoader
{
    private const int ShaderClassId = 48;
    private const long LargeFileTempThresholdBytes = 64L * 1024 * 1024;
    private const long LargeZipEntryThresholdBytes = 32L * 1024 * 1024;

    private readonly ShaderRipperLogger _logger;
    private readonly ShaderParser _parser = new();
    private readonly object _tpkLock = new();
    private readonly Dictionary<string, (byte[]? Bytes, string? Error)> _cldbBytesCache = new(StringComparer.OrdinalIgnoreCase);
    private ClassPackageFile? _classPackage;

    public string? LoadedClassDataPath { get; private set; }
    public string? ClassDataVersionSummary { get; private set; }

    public BundleLoader(ShaderRipperLogger? logger = null, string? classDataTpkPath = null)
    {
        _logger = logger ?? new ShaderRipperLogger();
        SetClassDataTpkPath(classDataTpkPath);
    }

    public void SetClassDataTpkPath(string? configuredPath)
    {
        lock (_tpkLock)
        {
            _classPackage = null;
            _cldbBytesCache.Clear();
            LoadedClassDataPath = null;
            ClassDataVersionSummary = null;

            string? resolved = ResolveClassDataTpkPath(configuredPath);
            if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
            {
                _logger.Info("ClassDatabase", "No classdata.tpk found; stripped builds without embedded TypeTrees will use BinaryFallback.");
                return;
            }

            try
            {
                var pkg = new ClassPackageFile();
                pkg.Read(resolved);
                _classPackage = pkg;
                LoadedClassDataPath = resolved;

                List<AssetsTools.NET.Extra.UnityVersion>? versions = pkg.TpkTypeTree?.Versions;
                if (versions is { Count: > 0 })
                {
                    var ordered = versions
                        .Where(v => v.major > 0)
                        .OrderBy(v => v.ToUInt64())
                        .ToList();
                    ClassDataVersionSummary = ordered.Count > 0
                        ? $"{ordered[0]} .. {ordered[^1]} ({versions.Count} entries)"
                        : $"{versions.Count} entries";
                }
                else
                {
                    ClassDataVersionSummary = "loaded";
                }

                _logger.Info("ClassDatabase", $"Loaded classdata.tpk from '{resolved}' ({ClassDataVersionSummary}).");
            }
            catch (Exception ex)
            {
                _classPackage = null;
                LoadedClassDataPath = null;
                ClassDataVersionSummary = null;
                _logger.Warning("ClassDatabase", $"Failed to load classdata.tpk from '{resolved}': {ex.Message}");
            }
        }
    }

    private static string? ResolveClassDataTpkPath(string? explicitPath)
    {
        var candidates = new List<string>();
        if (explicitPath is not null)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                candidates.Add(AppSettings.ResolvePath(explicitPath));
                candidates.Add(Path.GetFullPath(explicitPath));
            }
        }
        else
        {
            AppSettings settings = AppSettings.Load();
            if (!string.IsNullOrWhiteSpace(settings.ClassDataTpkPath))
            {
                candidates.Add(AppSettings.ResolvePath(settings.ClassDataTpkPath));
            }

            candidates.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, AppSettings.DefaultClassDataTpkPath)));
            candidates.Add(Path.GetFullPath(AppSettings.DefaultClassDataTpkPath));
            candidates.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "classdata.tpk")));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<IReadOnlyList<ParsedShader>> LoadAsync(
        IEnumerable<string> paths,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<LoadedFileReport> reports = await LoadDetailedAsync(paths, progress, cancellationToken)
            .ConfigureAwait(false);
        return reports.SelectMany(r => r.Shaders).ToList();
    }

    public Task<IReadOnlyList<LoadedFileReport>> LoadDetailedAsync(
        IEnumerable<string> paths,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            List<string> discovered = DiscoverCandidateFiles(paths, cancellationToken);
            var reports = new List<LoadedFileReport>();

            for (int i = 0; i < discovered.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string filePath = discovered[i];
                progress?.Report(new LoadProgress(i + 1, Math.Max(1, discovered.Count), $"Scanning {Path.GetFileName(filePath)}..."));

                try
                {
                    ProcessDiskFile(filePath, reports, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Warning("BundleLoader", $"Skipped '{filePath}': {ex.Message}");
                    reports.Add(new LoadedFileReport(filePath, string.Empty, 0, false, Array.Empty<ParsedShader>(), ex.Message));
                }
            }

            return (IReadOnlyList<LoadedFileReport>)reports;
        }, cancellationToken);
    }

    public static List<string> DiscoverCandidateFiles(IEnumerable<string> inputPaths, CancellationToken cancellationToken = default)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawPath in inputPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string path = Path.GetFullPath(rawPath);
            if (File.Exists(path))
            {
                files.Add(path);
            }
            else if (Directory.Exists(path))
            {
                ScanDirectoryRecursive(path, files, cancellationToken);
            }
        }

        return files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanDirectoryRecursive(string rootDir, HashSet<string> files, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(rootDir);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = pending.Pop();

            string dirName = Path.GetFileName(dir);
            if (ShouldSkipDirectory(dirName))
            {
                continue;
            }

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(dir))
                {
                    pending.Push(subDir);
                }

                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    if (!IsStreamingCompanionFile(file))
                    {
                        files.Add(file);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Skip protected directories gracefully.
            }
            catch (IOException)
            {
                // Skip inaccessible directories gracefully.
            }
        }
    }

    private static bool ShouldSkipDirectory(string dirName) =>
        dirName.EndsWith("_BackUpThisFolder_ButDontShipItWithYourGame", StringComparison.OrdinalIgnoreCase) ||
        dirName.Equals("Il2CppOutputProject", StringComparison.OrdinalIgnoreCase) ||
        dirName.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
        dirName.Equals("bin", StringComparison.OrdinalIgnoreCase);

    public static bool IsStreamingCompanionFile(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".resS", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".resource", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUnsupportedWebGlDataFile(string filePath)
    {
        string name = Path.GetFileName(filePath);
        return name.EndsWith(".data.unityweb", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".data.br", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".data.gz", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".datagz", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".data", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCandidateUnityFile(string filePath)
    {
        if (IsStreamingCompanionFile(filePath))
        {
            return false;
        }

        if (IsUnsupportedWebGlDataFile(filePath))
        {
            return true;
        }

        string name = Path.GetFileName(filePath);
        string ext = Path.GetExtension(name);

        if (ext.Equals(".bundle", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".assets", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".apk", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Equals("globalgamemanagers", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("unity_builtin_extra", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("unity default resources", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.StartsWith("CAB-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("level", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("sharedassets", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private void ProcessDiskFile(string filePath, List<LoadedFileReport> reports, CancellationToken ct)
    {
        if (IsStreamingCompanionFile(filePath))
        {
            _logger.Debug("BundleLoader", $"Skipped streaming companion file '{filePath}'.");
            return;
        }

        if (IsUnsupportedWebGlDataFile(filePath))
        {
            const string reason = "Unsupported container: WebGL UnityWebData / compressed data archive is not supported.";
            _logger.Warning("BundleLoader", $"[{filePath}] {reason}");
            reports.Add(new LoadedFileReport(filePath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
            return;
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        if (fs.Length < 16)
        {
            _logger.Debug("BundleLoader", $"Skipped small/empty non-Unity file '{filePath}' ({fs.Length} bytes).");
            return;
        }

        byte[] magic = new byte[16];
        int read = fs.Read(magic, 0, magic.Length);
        fs.Position = 0;

        string ext = Path.GetExtension(filePath);
        if (read >= 4 && magic[0] == 'P' && magic[1] == 'K' && magic[2] == 0x03 && magic[3] == 0x04 &&
            (ext.Equals(".apk", StringComparison.OrdinalIgnoreCase) ||
             ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
             ext.Equals(".obb", StringComparison.OrdinalIgnoreCase)))
        {
            ProcessZipOrApk(fs, filePath, reports, ct);
            return;
        }

        if (HasKnownNonUnitySignature(magic, read))
        {
            _logger.Debug("BundleLoader", $"Skipped non-Unity file '{filePath}'.");
            return;
        }

        string asciiPrefix = Encoding.ASCII.GetString(magic, 0, Math.Min(12, read));
        if (asciiPrefix.StartsWith("UnityWebData", StringComparison.Ordinal))
        {
            const string reason = "Unsupported container: WebGL UnityWebData archive is not supported.";
            _logger.Warning("BundleLoader", $"[{filePath}] {reason}");
            reports.Add(new LoadedFileReport(filePath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
            return;
        }

        if (asciiPrefix.StartsWith("UnityWeb", StringComparison.Ordinal))
        {
            const string reason = "Unsupported container: legacy UnityWeb (WebPlayer) bundle is not supported.";
            _logger.Warning("BundleLoader", $"[{filePath}] {reason}");
            reports.Add(new LoadedFileReport(filePath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
            return;
        }

        if (asciiPrefix.StartsWith("UnityFS", StringComparison.Ordinal) ||
            asciiPrefix.StartsWith("UnityRaw", StringComparison.Ordinal))
        {
            ProcessBundleStream(fs, filePath, reports, ct);
            return;
        }

        if (AssetsFile.IsAssetsFile(new AssetsFileReader(fs), 0, fs.Length))
        {
            fs.Position = 0;
            ProcessAssetsStream(fs, filePath, reports, ct);
            return;
        }

        _logger.Debug("BundleLoader", $"Skipped non-Unity file '{filePath}'.");
    }

    private static bool HasKnownNonUnitySignature(byte[] magic, int count)
    {
        if (count < 2) return false;
        // PE executable/DLL ("MZ")
        if (magic[0] == 'M' && magic[1] == 'Z') return true;
        if (count >= 4)
        {
            // ELF
            if (magic[0] == 0x7F && magic[1] == 'E' && magic[2] == 'L' && magic[3] == 'F') return true;
            // PNG
            if (magic[0] == 0x89 && magic[1] == 'P' && magic[2] == 'N' && magic[3] == 'G') return true;
            // OGG / RIFF
            if (magic[0] == 'O' && magic[1] == 'g' && magic[2] == 'g' && magic[3] == 'S') return true;
            if (magic[0] == 'R' && magic[1] == 'I' && magic[2] == 'F' && magic[3] == 'F') return true;
        }
        return false;
    }

    private void ProcessZipOrApk(Stream zipStream, string archivePath, List<LoadedFileReport> reports, CancellationToken ct)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Length < 16 || string.IsNullOrEmpty(entry.Name) || IsStreamingCompanionFile(entry.Name))
            {
                continue;
            }

            string virtualPath = $"{archivePath}!/{entry.FullName}";
            if (IsUnsupportedWebGlDataFile(entry.Name))
            {
                const string reason = "Unsupported container: WebGL UnityWebData / compressed data archive is not supported.";
                _logger.Warning("BundleLoader", $"[{virtualPath}] {reason}");
                reports.Add(new LoadedFileReport(virtualPath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
                continue;
            }

            try
            {
                using Stream entryStream = entry.Open();
                using Stream seekable = CopyToSeekableStream(entryStream, entry.Length);
                byte[] magic = new byte[16];
                int read = seekable.Read(magic, 0, magic.Length);
                seekable.Position = 0;

                if (HasKnownNonUnitySignature(magic, read))
                {
                    continue;
                }

                string prefix = Encoding.ASCII.GetString(magic, 0, Math.Min(12, read));
                if (prefix.StartsWith("UnityWebData", StringComparison.Ordinal))
                {
                    const string reason = "Unsupported container: WebGL UnityWebData archive is not supported.";
                    _logger.Warning("BundleLoader", $"[{virtualPath}] {reason}");
                    reports.Add(new LoadedFileReport(virtualPath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
                }
                else if (prefix.StartsWith("UnityWeb", StringComparison.Ordinal))
                {
                    const string reason = "Unsupported container: legacy UnityWeb (WebPlayer) bundle is not supported.";
                    _logger.Warning("BundleLoader", $"[{virtualPath}] {reason}");
                    reports.Add(new LoadedFileReport(virtualPath, string.Empty, 0, false, Array.Empty<ParsedShader>(), null, reason));
                }
                else if (prefix.StartsWith("UnityFS", StringComparison.Ordinal) ||
                         prefix.StartsWith("UnityRaw", StringComparison.Ordinal))
                {
                    ProcessBundleStream(seekable, virtualPath, reports, ct);
                }
                else if (AssetsFile.IsAssetsFile(new AssetsFileReader(seekable), 0, seekable.Length))
                {
                    seekable.Position = 0;
                    ProcessAssetsStream(seekable, virtualPath, reports, ct);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning("BundleLoader", $"Skipped archive entry '{virtualPath}': {ex.Message}");
                reports.Add(new LoadedFileReport(virtualPath, string.Empty, 0, false, Array.Empty<ParsedShader>(), ex.Message));
            }
        }
    }

    private void ProcessBundleStream(Stream stream, string virtualPath, List<LoadedFileReport> reports, CancellationToken ct)
    {
        var manager = new AssetsManager();
        FileStream? unpackedTempStream = null;
        try
        {
            BundleFileInstance bunInst = manager.LoadBundleFile(stream, virtualPath, unpackIfPacked: false);
            string compression = FormatBundleCompression(bunInst.file);

            if (bunInst.file.Header != null && bunInst.file.DataIsCompressed)
            {
                if (stream.Length >= LargeFileTempThresholdBytes)
                {
                    string tempPath = Path.Combine(Path.GetTempPath(), $"sr_unpacked_{Guid.NewGuid():N}.bundle");
                    unpackedTempStream = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
                    bunInst.file.Unpack(new AssetsFileWriter(unpackedTempStream));
                    unpackedTempStream.Position = 0;
                    var unpackedFile = new AssetBundleFile();
                    unpackedFile.Read(new AssetsFileReader(unpackedTempStream));
                    bunInst.file.Close();
                    bunInst.file = unpackedFile;
                }
                else
                {
                    bunInst.file = BundleHelper.UnpackBundle(bunInst.file);
                }
            }

            int dirCount = bunInst.file.BlockAndDirInfo?.DirectoryInfos?.Count ?? 0;
            for (int i = 0; i < dirCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                string entryLabel = $"{virtualPath}/entry[{i}]";
                try
                {
                    if (!bunInst.file.IsAssetsFile(i))
                    {
                        continue;
                    }

                    string entryName = bunInst.file.GetFileName(i);
                    entryLabel = $"{virtualPath}/{entryName}";
                    AssetsFileInstance? assetsInst = manager.LoadAssetsFileFromBundle(bunInst, i, loadDeps: false);
                    if (assetsInst is not null)
                    {
                        LoadedFileReport report = ExtractShadersFromAssetsFile(manager, assetsInst, entryLabel, ct);
                        reports.Add(report with { BundleCompression = compression });
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Warning("BundleLoader", $"Error reading bundle entry '{entryLabel}': {ex.Message}");
                    reports.Add(new LoadedFileReport(entryLabel, string.Empty, 0, false, Array.Empty<ParsedShader>(), ex.Message, BundleCompression: compression));
                }
            }
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
            unpackedTempStream?.Dispose();
        }
    }

    private void ProcessAssetsStream(Stream stream, string sourcePath, List<LoadedFileReport> reports, CancellationToken ct)
    {
        var manager = new AssetsManager();
        try
        {
            AssetsFileInstance assetsInst = manager.LoadAssetsFile(stream, sourcePath, loadDeps: false);
            reports.Add(ExtractShadersFromAssetsFile(manager, assetsInst, sourcePath, ct));
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
        }
    }

    private LoadedFileReport ExtractShadersFromAssetsFile(
        AssetsManager manager,
        AssetsFileInstance assetsInst,
        string sourceLabel,
        CancellationToken ct)
    {
        AssetsFileMetadata meta = assetsInst.file.Metadata;
        UnityVersion.TryParse(meta.UnityVersion, out UnityVersion unityVersion);
        bool hasTypeTree = meta.TypeTreeEnabled;
        bool hasClassDatabase = false;
        string classDbStatus;

        if (hasTypeTree)
        {
            classDbStatus = "Not needed (embedded TypeTree)";
        }
        else if (_classPackage is null)
        {
            classDbStatus = "TPK not loaded";
        }
        else if (unityVersion.IsAtLeast(6000, 6))
        {
            classDbStatus = "Skipped (pre-release >= 6000.6)";
        }
        else if (string.IsNullOrWhiteSpace(meta.UnityVersion))
        {
            classDbStatus = "Empty UnityVersion metadata";
        }
        else
        {
            var (cldbBytes, cldbErr) = GetOrBuildClassDatabaseBytes(meta.UnityVersion);
            if (cldbBytes is { Length: > 0 })
            {
                try
                {
                    using var cldbMs = new MemoryStream(cldbBytes, writable: false);
                    ClassDatabaseFile? cldb = manager.LoadClassDatabase(cldbMs);
                    hasClassDatabase = cldb?.FindAssetClassByID(ShaderClassId) is not null;
                    classDbStatus = hasClassDatabase
                        ? "Used"
                        : $"ClassID 48 missing in TPK for {meta.UnityVersion}";
                }
                catch (Exception ex)
                {
                    hasClassDatabase = false;
                    classDbStatus = $"LoadClassDatabase failed: {ex.Message}";
                }
            }
            else
            {
                classDbStatus = cldbErr ?? $"Version {meta.UnityVersion} unavailable in TPK";
            }
        }

        var shaders = new List<ParsedShader>();
        int cldbSucceeded = 0;
        var cldbFallbacks = new List<string>();

        foreach (AssetFileInfo info in meta.AssetInfos)
        {
            ct.ThrowIfCancellationRequested();
            if (info.TypeId != ShaderClassId)
            {
                continue;
            }

            ParsedShader parsed;
            if (info.ByteSize == 0)
            {
                parsed = ShaderParser.BuildSkippedShader($"Shader_{info.PathId}", unityVersion, sourceLabel, "None", "Skipped (empty object)");
            }
            else if (hasTypeTree)
            {
                parsed = _parser.ParseFromTypeTree(manager, assetsInst, info, sourceLabel, unityVersion, "TypeTree");
            }
            else if (hasClassDatabase)
            {
                parsed = _parser.ParseFromTypeTree(manager, assetsInst, info, sourceLabel, unityVersion, "ClassDatabase");
                if (parsed.Status == ShaderStatus.Failed)
                {
                    string fallbackReason = $"{parsed.FailingField} @ {parsed.FailingOffset}/{parsed.ExpectedByteSize}: {parsed.FailureReason}";
                    cldbFallbacks.Add(fallbackReason);
                    _logger.Warning("ClassDatabase", $"[{sourceLabel}] {parsed.Name} ClassDatabase failed ({fallbackReason}); falling back to BinaryFallback.");

                    long absPos = info.GetAbsoluteByteOffset(assetsInst.file);
                    AssetsFileReader reader = assetsInst.file.Reader;
                    reader.Position = absPos;
                    byte[] objectBytes = reader.ReadBytes((int)info.ByteSize);
                    ParsedShader binaryParsed = _parser.ParseFromBinary(objectBytes, unityVersion, sourceLabel);
                    parsed = WithClassDatabaseFallbackReason(binaryParsed, fallbackReason);
                }
                else
                {
                    cldbSucceeded++;
                }
            }
            else
            {
                long absPos = info.GetAbsoluteByteOffset(assetsInst.file);
                AssetsFileReader reader = assetsInst.file.Reader;
                reader.Position = absPos;
                byte[] objectBytes = reader.ReadBytes((int)info.ByteSize);
                parsed = _parser.ParseFromBinary(objectBytes, unityVersion, sourceLabel);
            }

            if (parsed.Status == ShaderStatus.Failed)
            {
                _logger.Error("ShaderParser", $"[{sourceLabel}] {parsed.Name} failed ({parsed.FailingField} @ {parsed.FailingOffset}/{parsed.ExpectedByteSize}): {parsed.FailureReason}");
            }
            else if (parsed.Status == ShaderStatus.Skipped)
            {
                _logger.Info("ShaderParser", $"[{sourceLabel}] {parsed.Name} skipped: {parsed.FailureReason}");
            }
            else if (parsed.Status == ShaderStatus.Unsupported)
            {
                _logger.Info("ShaderParser", $"[{sourceLabel}] {parsed.Name} unsupported: {parsed.FailureReason}");
            }
            else if (parsed.Status == ShaderStatus.Partial || parsed.Warnings.Count > 0)
            {
                _logger.Warning("ShaderParser", $"[{sourceLabel}] {parsed.Name} ({parsed.Status}): {string.Join("; ", parsed.Warnings)}");
            }

            shaders.Add(parsed);
        }

        if (!hasTypeTree && hasClassDatabase && cldbFallbacks.Count > 0)
        {
            string topFallback = cldbFallbacks
                .GroupBy(r => r, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .First().Key;
            classDbStatus = cldbSucceeded > 0
                ? $"Partial fallback ({cldbFallbacks.Count} failed): {topFallback}"
                : $"Fallback: {topFallback}";
        }

        if (shaders.Count > 0)
        {
            _logger.Info("BundleLoader", $"Parsed {shaders.Count} shader(s) from '{sourceLabel}' (Unity {meta.UnityVersion}, TypeTree={hasTypeTree}, ClassDB={classDbStatus}).");
        }

        return new LoadedFileReport(
            sourceLabel,
            meta.UnityVersion ?? string.Empty,
            meta.TargetPlatform,
            hasTypeTree,
            shaders,
            null,
            ClassDatabaseStatus: classDbStatus);
    }

    private static ParsedShader WithClassDatabaseFallbackReason(ParsedShader source, string reason) => new()
    {
        Name = source.Name,
        UnityVersion = source.UnityVersion,
        SourceFile = source.SourceFile,
        ParseMode = source.ParseMode,
        Properties = source.Properties,
        SubShaders = source.SubShaders,
        FallbackName = source.FallbackName,
        CustomEditorName = source.CustomEditorName,
        Dependencies = source.Dependencies,
        CustomEditorForRenderPipelines = source.CustomEditorForRenderPipelines,
        DisableNoSubshadersMessage = source.DisableNoSubshadersMessage,
        LegacyScript = source.LegacyScript,
        BackendsPresent = source.BackendsPresent,
        VariantCountsByBackend = source.VariantCountsByBackend,
        Status = source.Status,
        Classification = source.Classification,
        ReconstructedShaderLab = source.ReconstructedShaderLab,
        Variants = source.Variants,
        Warnings = source.Warnings,
        FailureReason = source.FailureReason,
        FailingField = source.FailingField,
        FailingOffset = source.FailingOffset,
        ExpectedByteSize = source.ExpectedByteSize,
        UnparsedTrailer = source.UnparsedTrailer,
        ClassDatabaseFallbackReason = reason
    };

    private static string FormatBundleCompression(AssetBundleFile file)
    {
        AssetBundleBlockInfo[]? blocks = file.BlockAndDirInfo?.BlockInfos;
        if (blocks is { Length: > 0 })
        {
            var names = blocks
                .Select(b => FormatCompressionByte(b.GetCompressionType()))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (names.Count == 1)
            {
                return names[0];
            }
            if (names.Count > 1)
            {
                return string.Join("+", names);
            }
        }

        return file.Header is not null
            ? FormatCompressionByte(file.Header.GetCompressionType())
            : "Unknown";
    }

    private static string FormatCompressionByte(byte code) => code switch
    {
        0 => "None",
        1 => "LZMA",
        2 => "LZ4",
        3 => "LZ4HC",
        _ => $"Unknown({code})"
    };

    private (byte[]? Bytes, string? Error) GetOrBuildClassDatabaseBytes(string unityVersion)
    {
        lock (_tpkLock)
        {
            if (_cldbBytesCache.TryGetValue(unityVersion, out var cached))
            {
                return cached;
            }

            if (_classPackage is null)
            {
                return (null, "TPK not loaded");
            }

            try
            {
                ClassDatabaseFile cldb = _classPackage.GetClassDatabase(unityVersion);
                using var ms = new MemoryStream();
                using var writer = new AssetsFileWriter(ms);
                cldb.Write(writer, ClassFileCompressionType.Uncompressed);
                byte[] bytes = ms.ToArray();
                var result = (bytes, (string?)null);
                _cldbBytesCache[unityVersion] = result;
                return result;
            }
            catch (Exception ex)
            {
                var err = ($"GetClassDatabase({unityVersion}) failed: {ex.Message}");
                var result = ((byte[]?)null, (string?)err);
                _cldbBytesCache[unityVersion] = result;
                return result;
            }
        }
    }

    private static Stream CopyToSeekableStream(Stream source, long knownLength)
    {
        if (knownLength >= LargeZipEntryThresholdBytes)
        {
            string tempPath = Path.Combine(Path.GetTempPath(), $"sr_zip_{Guid.NewGuid():N}.tmp");
            var fs = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            source.CopyTo(fs);
            fs.Position = 0;
            return fs;
        }

        var ms = new MemoryStream((int)Math.Max(0, knownLength));
        source.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }
}

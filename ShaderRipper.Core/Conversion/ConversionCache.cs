using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

public sealed record CacheStats(long Hits, long Misses, int FilesOnDisk)
{
    public long TotalLookups => Hits + Misses;
    public double HitRatePercent => TotalLookups == 0 ? 0.0 : (100.0 * Hits) / TotalLookups;
}

/// <summary>
/// Disk-backed SHA-256 conversion cache keyed by:
/// ProgramHash + Stage + GpuProgramTypeName + ConverterId + ConverterVersion + OptionsHash.
/// </summary>
public sealed class ConversionCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private string _cacheDirectory;
    private bool _enabled;
    private long _hits;
    private long _misses;

    public string CacheDirectory => _cacheDirectory;
    public bool Enabled => _enabled;

    public ConversionCache(string? cacheDirectory = null, bool enabled = true)
    {
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? ConversionOptions.GetDefaultCacheDirectory()
            : cacheDirectory;
        _enabled = enabled;
    }

    public void Configure(string? cacheDirectory, bool enabled)
    {
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? ConversionOptions.GetDefaultCacheDirectory()
            : cacheDirectory;
        _enabled = enabled;
    }

    public static string ComputeProgramHash(ShaderProgramVariant variant)
    {
        ArgumentNullException.ThrowIfNull(variant);
        if (!string.IsNullOrWhiteSpace(variant.ProgramHash))
        {
            return variant.ProgramHash.ToLowerInvariant();
        }
        return Convert.ToHexString(SHA256.HashData(variant.RawBlob)).ToLowerInvariant();
    }

    public static string ComputeCacheKey(
        ShaderProgramVariant variant,
        string converterId,
        string converterVersion,
        string optionsHash)
    {
        ArgumentNullException.ThrowIfNull(variant);
        string programHash = ComputeProgramHash(variant);
        // Include Stage and GpuProgramTypeName because combined-stage Vulkan/GLSL blobs share RawBlob/ProgramHash.
        string raw = $"{programHash}|{variant.Stage}|{variant.GpuProgramTypeName}|{converterId}|{converterVersion}|{optionsHash}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    public bool TryGet(string cacheKey, out ConversionResult? result)
    {
        result = null;
        if (!_enabled || string.IsNullOrWhiteSpace(cacheKey))
        {
            return false;
        }

        string path = GetEntryPath(cacheKey);
        if (!File.Exists(path))
        {
            Interlocked.Increment(ref _misses);
            return false;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            ConversionResult? deserialized = JsonSerializer.Deserialize<ConversionResult>(json, JsonOptions);
            if (deserialized is null)
            {
                Interlocked.Increment(ref _misses);
                return false;
            }

            result = deserialized with { FromCache = true };
            Interlocked.Increment(ref _hits);
            return true;
        }
        catch
        {
            Interlocked.Increment(ref _misses);
            return false;
        }
    }

    public void Put(string cacheKey, ConversionResult result)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(cacheKey) || result is null)
        {
            return;
        }

        if (!ShouldCache(result))
        {
            return;
        }

        string path = GetEntryPath(cacheKey);
        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(dir);
            string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            ConversionResult toStore = result with { FromCache = false };
            string json = JsonSerializer.Serialize(toStore, JsonOptions);
            File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Cache write failures must never abort conversion or export.
        }
    }

    public static bool ShouldCache(ConversionResult result)
    {
        // Cache successful conversions and deterministic unsupported results;
        // do not cache transient errors (missing tools, timeouts, IO errors).
        if (result.Success)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(result.UnsupportedReason))
        {
            return true;
        }

        return false;
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
    }

    public int Clear()
    {
        int removed = 0;
        if (Directory.Exists(_cacheDirectory))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(_cacheDirectory, "*.json", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch
                    {
                        // Best-effort cleanup.
                    }
                }
            }
            catch
            {
                // Ignore enumeration error.
            }
        }

        ResetStats();
        return removed;
    }

    public CacheStats GetStats()
    {
        int files = 0;
        if (Directory.Exists(_cacheDirectory))
        {
            try
            {
                files = Directory.EnumerateFiles(_cacheDirectory, "*.json", SearchOption.AllDirectories).Count();
            }
            catch
            {
                files = 0;
            }
        }

        return new CacheStats(
            Interlocked.Read(ref _hits),
            Interlocked.Read(ref _misses),
            files);
    }

    private string GetEntryPath(string cacheKey)
    {
        string shard = cacheKey.Length >= 2 ? cacheKey[..2] : "00";
        return Path.Combine(_cacheDirectory, shard, cacheKey + ".json");
    }
}

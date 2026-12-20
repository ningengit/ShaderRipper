using System.Text.RegularExpressions;

namespace ShaderRipper.Core.Models;

/// <summary>
/// Parsed Unity engine version (e.g. 2022.3.62f3, 5.5.6f1, 7000.0.0a23).
/// </summary>
public readonly partial struct UnityVersion : IComparable<UnityVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public char ReleaseType { get; }
    public int Build { get; }
    public string Raw { get; }
    public bool IsValid { get; }

    public UnityVersion(int major, int minor, int patch, char releaseType, int build, string raw)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        ReleaseType = releaseType;
        Build = build;
        Raw = raw;
        IsValid = major > 0;
    }

    public bool IsAtLeast(int major, int minor, int patch = 0)
    {
        if (!IsValid)
        {
            return false;
        }

        if (Major != major)
        {
            return Major > major;
        }

        if (Minor != minor)
        {
            return Minor > minor;
        }

        return Patch >= patch;
    }

    public bool IsLessThan(int major, int minor, int patch = 0) => !IsAtLeast(major, minor, patch);

    public int CompareTo(UnityVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = ReleaseType.CompareTo(other.ReleaseType);
        return cmp != 0 ? cmp : Build.CompareTo(other.Build);
    }

    public override string ToString() => string.IsNullOrEmpty(Raw) ? $"{Major}.{Minor}.{Patch}" : Raw;

    public static bool TryParse(string? versionString, out UnityVersion version)
    {
        if (string.IsNullOrWhiteSpace(versionString))
        {
            version = default;
            return false;
        }

        Match match = VersionRegex().Match(versionString.Trim());
        if (!match.Success)
        {
            version = default;
            return false;
        }

        int major = int.Parse(match.Groups[1].Value);
        int minor = int.Parse(match.Groups[2].Value);
        int patch = int.Parse(match.Groups[3].Value);
        char releaseType = match.Groups[4].Success ? match.Groups[4].Value[0] : 'f';
        int build = match.Groups[5].Success ? int.Parse(match.Groups[5].Value) : 0;

        version = new UnityVersion(major, minor, patch, releaseType, build, versionString.Trim());
        return true;
    }

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)(?:([abfpcrx])(\d+))?", RegexOptions.Compiled)]
    private static partial Regex VersionRegex();
}

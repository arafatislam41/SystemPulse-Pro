using System.Globalization;

namespace SystemPulsePro.Core.Updates;

/// <summary>
/// Strict Semantic Versioning 2.0.0 representation supporting Stable and Beta/Pre-release ordering
/// with zero floating-point or string-sort ambiguity.
/// </summary>
public readonly record struct SemanticVersion : IComparable<SemanticVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }
    public string? BuildMetadata { get; }

    public bool IsPrerelease => !string.IsNullOrWhiteSpace(Prerelease);

    public SemanticVersion(int major, int minor, int patch, string? prerelease = null, string? buildMetadata = null)
    {
        if (major < 0 || minor < 0 || patch < 0)
            throw new ArgumentOutOfRangeException(nameof(major), "Version components cannot be negative.");

        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = string.IsNullOrWhiteSpace(prerelease) ? null : prerelease.Trim();
        BuildMetadata = string.IsNullOrWhiteSpace(buildMetadata) ? null : buildMetadata.Trim();
    }

    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..];

        string? build = null;
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
        {
            build = s[(plusIdx + 1)..];
            s = s[..plusIdx];
            if (string.IsNullOrWhiteSpace(build))
                return false;
        }

        string? prerelease = null;
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            prerelease = s[(dashIdx + 1)..];
            s = s[..dashIdx];
            if (string.IsNullOrWhiteSpace(prerelease))
                return false;

            foreach (string id in prerelease.Split('.'))
            {
                if (string.IsNullOrWhiteSpace(id))
                    return false;
                if (id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit))
                    return false;
                if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                    return false;
            }
        }

        string[] coreParts = s.Split('.');
        if (coreParts.Length < 2 || coreParts.Length > 3)
            return false;

        if (!TryParseCorePart(coreParts[0], out int major) ||
            !TryParseCorePart(coreParts[1], out int minor))
        {
            return false;
        }

        int patch = 0;
        if (coreParts.Length == 3 && !TryParseCorePart(coreParts[2], out patch))
            return false;

        version = new SemanticVersion(major, minor, patch, prerelease, build);
        return true;
    }

    public static SemanticVersion Parse(string raw)
    {
        if (!TryParse(raw, out var v))
            throw new FormatException($"Invalid semantic version: '{raw}'.");
        return v;
    }

    public int CompareTo(SemanticVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        // Per SemVer 2.0.0 §11: a normal version has higher precedence than a pre-release version.
        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease && other.IsPrerelease) return 1;
        if (IsPrerelease && !other.IsPrerelease) return -1;

        string[] leftIds = Prerelease!.Split('.');
        string[] rightIds = other.Prerelease!.Split('.');
        int count = Math.Min(leftIds.Length, rightIds.Length);

        for (int i = 0; i < count; i++)
        {
            string l = leftIds[i];
            string r = rightIds[i];
            bool lNum = ulong.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out ulong lv);
            bool rNum = ulong.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out ulong rv);

            if (lNum && rNum)
            {
                cmp = lv.CompareTo(rv);
                if (cmp != 0) return cmp;
            }
            else if (lNum != rNum)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers.
                return lNum ? -1 : 1;
            }
            else
            {
                cmp = string.CompareOrdinal(l, r);
                if (cmp != 0) return cmp;
            }
        }

        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

    public override string ToString()
    {
        string core = $"{Major}.{Minor}.{Patch}";
        if (IsPrerelease)
            core += $"-{Prerelease}";
        if (!string.IsNullOrWhiteSpace(BuildMetadata))
            core += $"+{BuildMetadata}";
        return core;
    }

    private static bool TryParseCorePart(string s, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s))
            return false;
        if (s.Length > 1 && s[0] == '0')
            return false;
        return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
    }
}

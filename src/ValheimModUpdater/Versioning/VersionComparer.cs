namespace ValheimModUpdater;

internal static class VersionComparer
{
    public static int Compare(string left, string right)
    {
        var a = Parse(left);
        var b = Parse(right);
        var coreLength = Math.Max(a.Core.Length, b.Core.Length);
        for (var index = 0; index < coreLength; index++)
        {
            var av = index < a.Core.Length ? a.Core[index] : 0;
            var bv = index < b.Core.Length ? b.Core[index] : 0;
            var comparison = av.CompareTo(bv);
            if (comparison != 0)
                return comparison;
        }

        if (a.Prerelease.Length == 0 && b.Prerelease.Length == 0)
            return 0;
        if (a.Prerelease.Length == 0)
            return 1;
        if (b.Prerelease.Length == 0)
            return -1;

        var identifierLength = Math.Max(a.Prerelease.Length, b.Prerelease.Length);
        for (var index = 0; index < identifierLength; index++)
        {
            if (index >= a.Prerelease.Length)
                return -1;
            if (index >= b.Prerelease.Length)
                return 1;

            var ai = a.Prerelease[index];
            var bi = b.Prerelease[index];
            var aNumeric = int.TryParse(ai, out var an);
            var bNumeric = int.TryParse(bi, out var bn);
            var result = (aNumeric, bNumeric) switch
            {
                (true, true) => an.CompareTo(bn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.Compare(ai, bi, StringComparison.OrdinalIgnoreCase)
            };
            if (result != 0)
                return result;
        }

        return 0;
    }

    public static void RunSelfCheck()
    {
        if (Compare("1.10.0", "1.9.9") <= 0 ||
            Compare("1.2.0", "1.2.0-rc.1") <= 0 ||
            Compare("1.2.0-beta.2", "1.2.0-beta.10") >= 0)
            throw new InvalidOperationException("Version comparison self-check failed.");
    }

    private static ParsedVersion Parse(string value)
    {
        var withoutMetadata = value.Split('+', 2)[0];
        var parts = withoutMetadata.Split('-', 2);
        var core = parts[0].Split('.').Select(part =>
        {
            if (!int.TryParse(part, out var number) || number < 0)
                throw new FormatException($"Invalid version: {value}");
            return number;
        }).ToArray();

        if (core.Length == 0)
            throw new FormatException($"Invalid version: {value}");
        var prerelease = parts.Length == 2 ? parts[1].Split('.') : [];
        return new ParsedVersion(core, prerelease);
    }

    private sealed record ParsedVersion(int[] Core, string[] Prerelease);
}

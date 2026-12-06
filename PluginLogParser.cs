using System.Text.RegularExpressions;

namespace ValheimModUpdater;

internal static partial class PluginLogParser
{
    private static readonly Regex PluginLine = PluginLineRegex();

    public static bool TryParse(string line, out string guid, out string version)
    {
        var match = PluginLine.Match(line);
        if (match.Success)
        {
            var candidate = match.Groups["version"].Value;
            try
            {
                _ = VersionComparer.Compare(candidate, candidate);
                guid = match.Groups["guid"].Value;
                version = candidate;
                return true;
            }
            catch (FormatException)
            {
            }
        }

        guid = "";
        version = "";
        return false;
    }

    [GeneratedRegex(@"Loading \[.+ (?<version>\d+(?:\.\d+)*(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?)\] \((?<guid>[^\)]+)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PluginLineRegex();
}

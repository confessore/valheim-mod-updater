namespace ValheimModUpdater;

internal sealed record PackageArchiveFile(string ArchivePath, string PluginRelativePath);

internal static class PackageArchiveLayout
{
    private static readonly string[] MetadataFiles = ["manifest.json", "README.md", "icon.png", "CHANGELOG.md", "LICENSE", "LICENSE.txt"];
    private static readonly string[] UnsupportedBepInExRoots = ["config", "core", "patchers", "monomod"];

    public static IReadOnlyList<PackageArchiveFile> MapPluginFiles(IEnumerable<string> archivePaths)
    {
        var paths = archivePaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && !path.EndsWith('/') && !path.EndsWith('\\'))
            .Select(path => path.Replace('\\', '/'))
            .Where(path => !IsMetadata(path))
            .ToList();

        for (var wrapperDepth = 0; wrapperDepth < 4; wrapperDepth++)
        {
            var prefixed = paths.Select(path => (Path: path, PrefixLength: PluginPrefixLength(path)))
                .Where(item => item.PrefixLength > 0)
                .ToList();
            if (prefixed.Count > 0)
            {
                return prefixed.Select(item => new PackageArchiveFile(
                    item.Path,
                    item.Path[item.PrefixLength..]))
                    .ToList();
            }

            var commonRoot = GetCommonRoot(paths);
            if (commonRoot is null || !paths.Any(path =>
                    path.StartsWith(commonRoot + "/", StringComparison.OrdinalIgnoreCase) &&
                    path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                break;

            paths = paths.Where(path => path.StartsWith(commonRoot + "/", StringComparison.OrdinalIgnoreCase))
                .Select(path => path[(commonRoot.Length + 1)..])
                .Where(path => !IsMetadata(path))
                .ToList();
        }

        return paths.Where(path => !StartsWithUnsupportedRoute(path))
            .Select(path => new PackageArchiveFile(path, path))
            .ToList();
    }

    private static int PluginPrefixLength(string path)
    {
        if (path.StartsWith("BepInEx/plugins/", StringComparison.OrdinalIgnoreCase))
            return "BepInEx/plugins/".Length;
        if (path.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase))
            return "plugins/".Length;
        return 0;
    }

    private static string? GetCommonRoot(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return null;
        string? root = null;
        foreach (var path in paths)
        {
            var separator = path.IndexOf('/');
            if (separator <= 0)
                return null;
            var current = path[..separator];
            if (root is not null && !root.Equals(current, StringComparison.OrdinalIgnoreCase))
                return null;
            root = current;
        }
        return root;
    }

    private static bool IsMetadata(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return MetadataFiles.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static bool StartsWithUnsupportedRoute(string path)
    {
        var firstSegment = path.Split('/', 2)[0];
        if (firstSegment.Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
        {
            var remainder = path.Length > firstSegment.Length ? path[(firstSegment.Length + 1)..] : "";
            firstSegment = remainder.Split('/', 2)[0];
        }
        return UnsupportedBepInExRoots.Contains(firstSegment, StringComparer.OrdinalIgnoreCase);
    }
}

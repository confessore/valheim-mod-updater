using System.Security.Cryptography;
using System.Text.Json;

namespace ValheimModUpdater;

internal static class LocalVersionReader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<Dictionary<string, string>> ReadVersionsAsync(
        string gameDirectory,
        IReadOnlyList<ModDefinition> mods,
        CancellationToken cancellationToken)
    {
        var logPath = Path.Combine(gameDirectory, "BepInEx", "LogOutput.log");
        var logVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var logWrittenUtc = DateTime.MinValue;

        if (File.Exists(logPath))
        {
            logWrittenUtc = File.GetLastWriteTimeUtc(logPath);
            try
            {
                await using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
                using var reader = new StreamReader(stream);
                var text = await reader.ReadToEndAsync(cancellationToken);
                foreach (var line in text.Split('\n'))
                {
                    if (PluginLogParser.TryParse(line, out var guid, out var version))
                        logVersions[guid] = version;
                }
            }
            catch (IOException)
            {
                // A running game may hold its active log exclusively. Online version checks can still proceed.
            }
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var state = await ReadStateAsync(cancellationToken);
        foreach (var mod in mods)
        {
            if (state.Packages.TryGetValue(mod.Key, out var saved) &&
                (string.IsNullOrWhiteSpace(mod.PluginGuid) || logWrittenUtc < saved.AppliedAtUtc.UtcDateTime) &&
                await SavedFilesMatchAsync(gameDirectory, saved, cancellationToken))
                result[mod.Key] = saved.Version;
            else if (!string.IsNullOrWhiteSpace(mod.PluginGuid) && logVersions.TryGetValue(mod.PluginGuid, out var version))
                result[mod.Key] = version;
        }

        return result;
    }

    internal static async Task<InstalledState> ReadStateAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(AppPaths.InstalledStatePath))
            return new InstalledState();

        await using var stream = File.OpenRead(AppPaths.InstalledStatePath);
        return await JsonSerializer.DeserializeAsync<InstalledState>(stream, JsonOptions, cancellationToken)
            ?? new InstalledState();
    }

    internal static string SafePath(string root, string relativePath)
    {
        if (Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
            throw new InvalidDataException($"Unsafe relative path: {relativePath}");

        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Path escapes the plugins directory: {relativePath}");
        return fullPath;
    }

    private static async Task<bool> SavedFilesMatchAsync(string gameDirectory, InstalledPackageState saved, CancellationToken cancellationToken)
    {
        if (saved.Files.Count == 0)
            return false;

        var plugins = AppPaths.PluginsDirectory(gameDirectory);
        foreach (var file in saved.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = SafePath(plugins, file.RelativePath);
            if (!File.Exists(fullPath))
                return false;
            await using var stream = File.OpenRead(fullPath);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}

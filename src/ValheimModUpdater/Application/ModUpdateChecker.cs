namespace ValheimModUpdater;

internal sealed class ModUpdateChecker
{
    private readonly ModRepositoryClient _repositories = new();

    public async Task<IReadOnlyList<ModRow>> CheckAsync(
        string gameDirectory,
        IReadOnlyList<ModDefinition> mods,
        CancellationToken cancellationToken,
        Action<int, int, ModDefinition, bool>? reportProgress = null)
    {
        ValidateGameDirectory(gameDirectory);
        var installedVersions = await LocalVersionReader.ReadVersionsAsync(gameDirectory, mods, cancellationToken);
        var rows = new List<ModRow>();

        for (var index = 0; index < mods.Count; index++)
        {
            var mod = mods[index];
            cancellationToken.ThrowIfCancellationRequested();
            reportProgress?.Invoke(index, mods.Count, mod, false);
            var installed = installedVersions.GetValueOrDefault(mod.Key, "Unknown");
            try
            {
                var latest = await _repositories.GetLatestAsync(mod, cancellationToken);
                var comparison = installed == "Unknown" ? -1 : VersionComparer.Compare(installed, latest.Version);
                var updateAvailable = installed != "Unknown" && comparison < 0;
                var status = installed == "Unknown"
                    ? "Version not found in BepInEx log — install available"
                    : updateAvailable
                        ? "Update available"
                        : comparison == 0 ? "Up to date" : "Installed version is newer";
                rows.Add(new ModRow(mod, installed, latest.Version, status, latest.DownloadUrl, updateAvailable));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                rows.Add(new ModRow(mod, installed, "—", $"Check failed: {exception.Message}", null, false));
            }
            reportProgress?.Invoke(index + 1, mods.Count, mod, true);
        }

        return rows;
    }

    public static void ValidateGameDirectory(string gameDirectory)
    {
        var fullPath = Path.GetFullPath(gameDirectory);
        if (!File.Exists(Path.Combine(fullPath, "valheim.exe")) ||
            !Directory.Exists(Path.Combine(fullPath, "BepInEx", "plugins")))
            throw new DirectoryNotFoundException("Choose the Valheim game folder containing valheim.exe and BepInEx\\plugins.");
    }
}

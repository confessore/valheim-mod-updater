using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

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

internal sealed class ModPackageCommandHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ModRepositoryClient _repositories = new();

    public async Task<string> ApplyAsync(
        string gameDirectory,
        ModRow row,
        CancellationToken cancellationToken,
        Action<string>? reportProgress = null)
    {
        if (!row.CanApply)
            throw new InvalidOperationException("This mod does not have an available install or update.");
        if (!IsAdministrator())
            throw new InvalidOperationException("Administrator approval is required before downloading mods.");

        ModUpdateChecker.ValidateGameDirectory(gameDirectory);
        EnsureGameStopped();
        Directory.CreateDirectory(AppPaths.StagingDirectory);

        var id = Guid.NewGuid().ToString("N");
        var archivePath = Path.Combine(AppPaths.StagingDirectory, $"{id}.zip");
        var jobPath = Path.Combine(AppPaths.StagingDirectory, $"{id}.job.json");
        var resultPath = Path.Combine(AppPaths.StagingDirectory, $"{id}.result.json");
        var release = new RepositoryRelease(row.LatestVersion, row.DownloadUrl!);
        reportProgress?.Invoke("Downloading package");
        await _repositories.DownloadArchiveAsync(row.Definition, release, archivePath, cancellationToken);
        reportProgress?.Invoke("Validating package and preparing installation");
        ValidateArchive(archivePath, row.Definition, row.LatestVersion);

        var job = new UpdateJob
        {
            GameDirectory = Path.GetFullPath(gameDirectory),
            ArchivePath = archivePath,
            StatePath = AppPaths.InstalledStatePath,
            ResultPath = resultPath,
            DisplayName = row.Definition.DisplayName,
            Namespace = row.Definition.Namespace,
            PackageName = row.Definition.PackageName,
            Version = row.LatestVersion,
            LegacyFiles = row.Definition.LegacyFiles,
            Source = row.Definition.Source
        };
        await File.WriteAllTextAsync(jobPath, JsonSerializer.Serialize(job, JsonOptions), cancellationToken);

        reportProgress?.Invoke("Installing package files and recording the backup");
        var result = PackageInstaller.Apply(job);
        if (!result.Success)
            throw new IOException(result.Message);
        CleanupSuccessfulJob(archivePath, jobPath, resultPath);
        return result.BackupDirectory ?? "";
    }

    private static void CleanupSuccessfulJob(params string[] paths)
    {
        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }

    private static void ValidateArchive(string archivePath, ModDefinition mod, string expectedVersion)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(archivePath);
        var manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("The repository package has no root manifest.json.");
        using var stream = manifestEntry.Open();
        var manifest = JsonSerializer.Deserialize<PackageManifest>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("The repository package manifest is invalid.");

        if (!manifest.Name.Equals(mod.PackageName, StringComparison.OrdinalIgnoreCase) ||
            !manifest.VersionNumber.Equals(expectedVersion, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Downloaded package identity/version did not match {mod.Key} {expectedVersion}.");
    }

    private static void EnsureGameStopped()
    {
        if (Process.GetProcessesByName("valheim").Length > 0)
            throw new InvalidOperationException("Close Valheim before applying a mod update.");
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

internal static class ModBatchRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<int> RunElevatedJobAsync(string requestPath)
    {
        ModBatchRequest? request = null;
        try
        {
            EnsureUnderRoot(AppPaths.StagingDirectory, requestPath);
            request = JsonSerializer.Deserialize<ModBatchRequest>(await File.ReadAllTextAsync(requestPath), JsonOptions)
                ?? throw new InvalidDataException("The batch request is invalid.");
            if (!IsAdministrator())
                throw new InvalidOperationException("The batch worker was not started with administrator approval.");
            ModUpdateChecker.ValidateGameDirectory(request.GameDirectory);

            var settings = SettingsStore.Load();
            settings.Mods ??= [];
            var checker = new ModUpdateChecker();
            var packages = new ModPackageCommandHandler();
            EnsureUnderRoot(AppPaths.StagingDirectory, request.ProgressPath);
            var completedItems = 0;
            var results = await ModBatchProcessor.RunAsync(request.Items, async item =>
            {
                var itemResult = new ModBatchItemResult { Key = item.Key, Action = item.Action };
                if (!Enum.IsDefined(item.Action))
                    throw new InvalidDataException("The requested batch action is not supported.");
                var mod = settings.Mods.SingleOrDefault(candidate =>
                    candidate.Key.Equals(item.Key, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{item.Key} is no longer in the configured mod list.");

                if (item.Action == ModBatchAction.Remove)
                {
                    ReportProgress(request.ProgressPath, completedItems, request.Items.Count,
                        $"Backing up and removing tracked files for {mod.DisplayName}", isWorking: true);
                    itemResult.BackupDirectory = PackageInstaller.Remove(request.GameDirectory, mod);
                    settings.Mods.RemoveAll(candidate => candidate.Key.Equals(mod.Key, StringComparison.OrdinalIgnoreCase));
                    SettingsStore.Save(settings);
                    itemResult.Message = "Uninstalled tracked files and removed from the mod list. Modified or untracked files were left untouched.";
                }
                else
                {
                    ReportProgress(request.ProgressPath, completedItems, request.Items.Count,
                        $"Checking latest release for {mod.DisplayName}", isWorking: true);
                    var row = (await checker.CheckAsync(request.GameDirectory, [mod], CancellationToken.None)).Single();
                    if (!row.CanApply)
                        throw new InvalidOperationException(row.Status);
                    if (item.Action == ModBatchAction.Install && row.InstalledVersion != "Unknown")
                        throw new InvalidOperationException("The mod is already installed; it was not installed again.");
                    if (item.Action == ModBatchAction.Update && !row.UpdateAvailable)
                        throw new InvalidOperationException("No update is currently available.");

                    itemResult.BackupDirectory = await packages.ApplyAsync(request.GameDirectory, row, CancellationToken.None,
                        stage => ReportProgress(request.ProgressPath, completedItems, request.Items.Count,
                            $"{stage}: {mod.DisplayName}", isWorking: true));
                    itemResult.Message = $"{item.Action} completed ({row.LatestVersion}).";
                }
                itemResult.Success = true;
                return itemResult;
            }, (completed, total, item, isComplete) =>
            {
                if (isComplete)
                    completedItems = completed;
                var mod = settings.Mods.FirstOrDefault(candidate => candidate.Key.Equals(item.Key, StringComparison.OrdinalIgnoreCase));
                var name = mod?.DisplayName ?? item.Key;
                var message = isComplete
                    ? $"Finished {item.Action.ToString().ToLowerInvariant()}: {name}"
                    : $"Starting {item.Action.ToString().ToLowerInvariant()}: {name}";
                ReportProgress(request.ProgressPath, completed, total, message, isWorking: !isComplete);
            });
            var result = new ModBatchResult { Items = results.ToList() };

            var resultPath = Path.ChangeExtension(requestPath, ".result.json");
            await File.WriteAllTextAsync(resultPath, JsonSerializer.Serialize(result, JsonOptions));
            return result.Items.All(item => item.Success) ? 0 : 1;
        }
        catch (Exception exception)
        {
            try
            {
                EnsureUnderRoot(AppPaths.StagingDirectory, requestPath);
                var fallbackPath = Path.ChangeExtension(requestPath, ".result.json");
                var result = new ModBatchResult();
                if (request is not null)
                    result.Items.AddRange(request.Items.Select(item => new ModBatchItemResult
                    {
                        Key = item.Key,
                        Action = item.Action,
                        Message = exception.Message
                    }));
                await File.WriteAllTextAsync(fallbackPath, JsonSerializer.Serialize(result, JsonOptions));
            }
            catch { }
            return 1;
        }
    }

    private static void ReportProgress(string path, int completed, int total, string message, bool isWorking)
    {
        try
        {
            var temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new ModBatchProgress
            {
                Completed = completed,
                Total = total,
                IsWorking = isWorking,
                Message = message
            }, JsonOptions));
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void EnsureUnderRoot(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Path is outside the updater staging directory: {path}");
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

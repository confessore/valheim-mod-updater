using System.Security.Principal;
using System.Text.Json;

namespace ValheimModUpdater;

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

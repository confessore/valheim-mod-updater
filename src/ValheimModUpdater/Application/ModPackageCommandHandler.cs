using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace ValheimModUpdater;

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

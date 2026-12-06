using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValheimModUpdater;

internal static class PackageInstaller
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static int RunElevatedJob(string jobPath)
    {
        UpdateJobResult result;
        UpdateJob? job = null;
        try
        {
            EnsureUnderRoot(AppPaths.StagingDirectory, jobPath);
            job = JsonSerializer.Deserialize<UpdateJob>(File.ReadAllText(jobPath), JsonOptions)
                ?? throw new InvalidDataException("The update job is invalid.");
            result = Apply(job);
        }
        catch (Exception exception)
        {
            result = new UpdateJobResult { Success = false, Message = exception.Message };
        }

        try
        {
            if (job is not null)
            {
                EnsureUnderRoot(AppPaths.StagingDirectory, job.ResultPath);
                File.WriteAllText(job.ResultPath, JsonSerializer.Serialize(result, JsonOptions));
            }
            else
            {
                MessageBox.Show(result.Message, "Valheim Mod Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show($"Could not write updater result: {exception.Message}", "Valheim Mod Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        if (!result.Success)
            MessageBox.Show(result.Message, "Valheim Mod Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return result.Success ? 0 : 1;
    }

    public static UpdateJobResult Apply(UpdateJob job)
    {
        var mod = ModCatalog.GetAll(SettingsStore.Load().Mods).SingleOrDefault(item =>
            item.Namespace.Equals(job.Namespace, StringComparison.OrdinalIgnoreCase) &&
            item.PackageName.Equals(job.PackageName, StringComparison.OrdinalIgnoreCase) &&
            item.Source == job.Source)
            ?? throw new InvalidDataException("The update job refers to a package outside the supported catalog.");
        EnsureUnderRoot(AppPaths.StagingDirectory, job.ArchivePath);
        if (!Path.GetFullPath(job.StatePath).Equals(Path.GetFullPath(AppPaths.InstalledStatePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update job has an unexpected state-file path.");
        job.LegacyFiles = mod.LegacyFiles;
        job.DisplayName = mod.DisplayName;

        ModUpdateChecker.ValidateGameDirectory(job.GameDirectory);
        if (Process.GetProcessesByName("valheim").Length > 0)
            throw new InvalidOperationException("Valheim started while the update was being prepared. Close it and retry.");
        if (!File.Exists(job.ArchivePath))
            throw new FileNotFoundException("Staged package archive not found.", job.ArchivePath);

        var pluginsRoot = AppPaths.PluginsDirectory(job.GameDirectory);
        var packageDirectory = $"{Sanitize(mod.Namespace)}-{Sanitize(mod.PackageName)}";
        var stagingRoot = Path.Combine(AppPaths.StagingDirectory, Guid.NewGuid().ToString("N"));
        var packageKey = mod.Key;
        var backupRoot = Path.Combine(AppPaths.BackupsDirectory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Sanitize(mod.Namespace)}-{Sanitize(mod.PackageName)}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(backupRoot);

        var originalStateText = File.Exists(job.StatePath) ? File.ReadAllText(job.StatePath) : null;
        var state = originalStateText is null
            ? new InstalledState()
            : JsonSerializer.Deserialize<InstalledState>(originalStateText, JsonOptions) ?? new InstalledState();
        state.Packages = new Dictionary<string, InstalledPackageState>(state.Packages, StringComparer.OrdinalIgnoreCase);
        state.Packages.TryGetValue(packageKey, out var previousPackage);

        var changedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stagedFiles = new List<(string RelativePath, string StagedPath)>();
        var backupEntries = new List<BackupFile>();
        var backupManifestPath = Path.Combine(backupRoot, "backup-manifest.json");

        try
        {
            using (var archive = ZipFile.OpenRead(job.ArchivePath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (IsSymbolicLink(entry))
                        throw new InvalidDataException($"Package contains a symbolic link: {entry.FullName}");
                    var archivePath = entry.FullName.Replace('\\', '/');
                    if (archivePath.EndsWith('/'))
                        archivePath = archivePath[..^1];
                    if (archivePath.Length > 0)
                        ValidateRelativePath(archivePath);
                }

                var manifestEntry = archive.GetEntry("manifest.json") ?? throw new InvalidDataException("Package manifest missing.");
                using var manifestStream = manifestEntry.Open();
                var manifest = JsonSerializer.Deserialize<PackageManifest>(manifestStream, JsonOptions)
                    ?? throw new InvalidDataException("Package manifest is invalid.");
                if (!manifest.Name.Equals(mod.PackageName, StringComparison.OrdinalIgnoreCase) ||
                    !manifest.VersionNumber.Equals(job.Version, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Staged package identity or version changed after validation.");

                var archiveFiles = archive.Entries.Where(entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\')).ToList();
                if (archiveFiles.Select(entry => entry.FullName.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archiveFiles.Count)
                    throw new InvalidDataException("Package contains duplicate archive paths.");
                var mappedFiles = PackageArchiveLayout.MapPluginFiles(archiveFiles.Select(entry => entry.FullName));
                if (!mappedFiles.Any(file => Path.GetExtension(file.PluginRelativePath).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Package has no recognizable BepInEx plugin DLL.");

                long expandedBytes = 0;
                foreach (var file in mappedFiles)
                {
                    var entry = archiveFiles.Single(item => item.FullName.Replace('\\', '/').Equals(file.ArchivePath, StringComparison.Ordinal));
                    var relativePath = Path.Combine(packageDirectory, file.PluginRelativePath).Replace('\\', '/');
                    ValidateRelativePath(relativePath);
                    if (stagedFiles.Count >= 2000 || entry.Length > 500_000_000 - expandedBytes)
                        throw new InvalidDataException("Package exceeds the safe extraction limits.");

                    var stagePath = LocalVersionReader.SafePath(stagingRoot, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagePath)!);
                    expandedBytes = checked(expandedBytes + CopyEntry(entry, stagePath, 500_000_000 - expandedBytes));
                    stagedFiles.Add((relativePath, stagePath));
                }
            }

            if (stagedFiles.Count == 0)
                throw new InvalidDataException("Package contains no installable BepInEx plugin files.");
            if (stagedFiles.Select(file => file.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != stagedFiles.Count)
                throw new InvalidDataException("Package contains duplicate plugin paths.");

            var newRelativePaths = stagedFiles.Select(file => file.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removals = new HashSet<string>(mod.LegacyFiles, StringComparer.OrdinalIgnoreCase);
            if (previousPackage is not null)
            {
                foreach (var oldFile in previousPackage.Files)
                {
                    ValidateRelativePath(oldFile.RelativePath);
                    if (newRelativePaths.Contains(oldFile.RelativePath))
                        continue;

                    var oldPath = LocalVersionReader.SafePath(pluginsRoot, oldFile.RelativePath);
                    if (File.Exists(oldPath) && HashMatches(oldPath, oldFile.Sha256))
                        removals.Add(oldFile.RelativePath);
                }
            }

            foreach (var path in stagedFiles.Select(file => file.RelativePath).Concat(removals).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var destination = LocalVersionReader.SafePath(pluginsRoot, path);
                EnsureNoReparsePoints(pluginsRoot, destination);
                var existed = File.Exists(destination);
                var backupPath = LocalVersionReader.SafePath(Path.Combine(backupRoot, "files"), path);
                if (existed)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(destination, backupPath, overwrite: false);
                }
                backupEntries.Add(new BackupFile(path, existed));
                changedPaths.Add(path);
            }
            File.WriteAllText(backupManifestPath, JsonSerializer.Serialize(new
            {
                package = packageKey,
                version = job.Version,
                createdAtUtc = DateTimeOffset.UtcNow,
                files = backupEntries
            }, JsonOptions));

            foreach (var file in stagedFiles)
            {
                var destination = LocalVersionReader.SafePath(pluginsRoot, file.RelativePath);
                EnsureNoReparsePoints(pluginsRoot, destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var temporaryDestination = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(file.StagedPath, temporaryDestination, overwrite: false);
                File.Move(temporaryDestination, destination, overwrite: true);
            }

            foreach (var relativePath in removals.Except(newRelativePaths, StringComparer.OrdinalIgnoreCase))
            {
                var path = LocalVersionReader.SafePath(pluginsRoot, relativePath);
                EnsureNoReparsePoints(pluginsRoot, path);
                if (File.Exists(path))
                    File.Delete(path);
            }

            var installedFiles = new List<ManagedFile>();
            foreach (var file in stagedFiles)
            {
                var destination = LocalVersionReader.SafePath(pluginsRoot, file.RelativePath);
                installedFiles.Add(new ManagedFile { RelativePath = file.RelativePath, Sha256 = Hash(destination) });
            }

            state.Packages[packageKey] = new InstalledPackageState
            {
                Version = job.Version,
                AppliedAtUtc = DateTimeOffset.UtcNow,
                Files = installedFiles
            };
            Directory.CreateDirectory(Path.GetDirectoryName(job.StatePath)!);
            var temporaryStatePath = job.StatePath + ".tmp";
            File.WriteAllText(temporaryStatePath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryStatePath, job.StatePath, overwrite: true);

            return new UpdateJobResult
            {
                Success = true,
                Message = $"{job.DisplayName} {job.Version} installed.",
                BackupDirectory = backupRoot
            };
        }
        catch (Exception exception)
        {
            foreach (var relativePath in changedPaths)
            {
                try
                {
                    var destination = LocalVersionReader.SafePath(pluginsRoot, relativePath);
                    var backupPath = LocalVersionReader.SafePath(Path.Combine(backupRoot, "files"), relativePath);
                    if (File.Exists(backupPath))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Copy(backupPath, destination, overwrite: true);
                    }
                    else if (File.Exists(destination))
                    {
                        File.Delete(destination);
                    }
                }
                catch
                {
                    // Keep the backup for manual recovery if a rollback step itself fails.
                }
            }

            try
            {
                if (originalStateText is null)
                {
                    if (File.Exists(job.StatePath))
                        File.Delete(job.StatePath);
                }
                else
                {
                    File.WriteAllText(job.StatePath, originalStateText);
                }
            }
            catch { }

            return new UpdateJobResult
            {
                Success = false,
                Message = $"Update failed and rollback was attempted. Backup: {backupRoot}{Environment.NewLine}{exception.Message}",
                BackupDirectory = backupRoot
            };
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingRoot))
                    Directory.Delete(stagingRoot, recursive: true);
            }
            catch { }
        }
    }

    public static string Remove(string gameDirectory, ModDefinition mod)
    {
        ModUpdateChecker.ValidateGameDirectory(gameDirectory);
        if (Process.GetProcessesByName("valheim").Length > 0)
            throw new InvalidOperationException("Close Valheim before uninstalling a mod.");

        var statePath = AppPaths.InstalledStatePath;
        var originalStateText = File.Exists(statePath) ? File.ReadAllText(statePath) : null;
        var state = originalStateText is null
            ? new InstalledState()
            : JsonSerializer.Deserialize<InstalledState>(originalStateText, JsonOptions) ?? new InstalledState();
        state.Packages = new Dictionary<string, InstalledPackageState>(state.Packages, StringComparer.OrdinalIgnoreCase);
        if (!state.Packages.TryGetValue(mod.Key, out var package))
            return "";

        var pluginsRoot = AppPaths.PluginsDirectory(gameDirectory);
        var backupRoot = Path.Combine(AppPaths.BackupsDirectory,
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-remove-{Sanitize(mod.Namespace)}-{Sanitize(mod.PackageName)}-{Guid.NewGuid():N}");
        var changedPaths = new List<string>();
        var deletedPaths = new List<string>();
        var modifiedPaths = new List<string>();
        var backupFilesRoot = Path.Combine(backupRoot, "files");
        var backupManifestPath = Path.Combine(backupRoot, "backup-manifest.json");
        Directory.CreateDirectory(backupFilesRoot);

        try
        {
            foreach (var managedFile in package.Files)
            {
                ValidateRelativePath(managedFile.RelativePath);
                var fullPath = LocalVersionReader.SafePath(pluginsRoot, managedFile.RelativePath);
                EnsureNoReparsePoints(pluginsRoot, fullPath);
                if (!File.Exists(fullPath))
                    continue;
                if (!HashMatches(fullPath, managedFile.Sha256))
                {
                    modifiedPaths.Add(managedFile.RelativePath);
                    continue;
                }

                var backupPath = LocalVersionReader.SafePath(backupFilesRoot, managedFile.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Copy(fullPath, backupPath, overwrite: false);
                if (!HashMatches(backupPath, managedFile.Sha256) || !HashMatches(fullPath, managedFile.Sha256))
                {
                    File.Delete(backupPath);
                    modifiedPaths.Add(managedFile.RelativePath);
                    continue;
                }
                changedPaths.Add(managedFile.RelativePath);
            }

            File.WriteAllText(backupManifestPath, JsonSerializer.Serialize(new
            {
                package = mod.Key,
                action = "remove",
                createdAtUtc = DateTimeOffset.UtcNow,
                files = changedPaths.Select(path => new BackupFile(path, true)).ToList()
            }, JsonOptions));

            foreach (var relativePath in changedPaths)
            {
                var fullPath = LocalVersionReader.SafePath(pluginsRoot, relativePath);
                EnsureNoReparsePoints(pluginsRoot, fullPath);
                var managedFile = package.Files.Single(file => file.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
                if (!File.Exists(fullPath))
                    continue;
                if (!HashMatches(fullPath, managedFile.Sha256))
                {
                    modifiedPaths.Add(relativePath);
                    continue;
                }
                File.Delete(fullPath);
                deletedPaths.Add(relativePath);
            }

            state.Packages.Remove(mod.Key);
            var temporaryStatePath = statePath + ".tmp";
            File.WriteAllText(temporaryStatePath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryStatePath, statePath, overwrite: true);

            if (changedPaths.Count == 0)
            {
                try { Directory.Delete(backupRoot, recursive: true); }
                catch { }
                return "";
            }

            return backupRoot;
        }
        catch
        {
            foreach (var relativePath in deletedPaths)
            {
                try
                {
                    var destination = LocalVersionReader.SafePath(pluginsRoot, relativePath);
                    var backupPath = LocalVersionReader.SafePath(backupFilesRoot, relativePath);
                    if (File.Exists(backupPath))
                    {
                        EnsureNoReparsePoints(pluginsRoot, destination);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Copy(backupPath, destination, overwrite: true);
                    }
                }
                catch { }
            }

            try
            {
                if (originalStateText is null)
                {
                    if (File.Exists(statePath))
                        File.Delete(statePath);
                }
                else
                {
                    File.WriteAllText(statePath, originalStateText);
                }
            }
            catch { }
            throw;
        }
    }

    private static long CopyEntry(ZipArchiveEntry entry, string path, long maximumBytes)
    {
        using var input = entry.Open();
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long copiedBytes = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            copiedBytes = checked(copiedBytes + read);
            if (copiedBytes > maximumBytes)
                throw new InvalidDataException("Package exceeds the safe extraction limits.");
            output.Write(buffer, 0, read);
        }
        if (copiedBytes != entry.Length)
            throw new InvalidDataException($"Package entry is incomplete: {entry.FullName}");
        return copiedBytes;
    }

    private static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':'))
            throw new InvalidDataException($"Unsafe package path: {path}");
        if (path.Replace('\\', '/').Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"Unsafe package path: {path}");
    }

    private static bool IsSymbolicLink(ZipArchiveEntry entry) =>
        ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool HashMatches(string path, string expected) =>
        string.Equals(Hash(path), expected, StringComparison.OrdinalIgnoreCase);

    private static void EnsureUnderRoot(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(fullRoot, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Path is outside the updater staging directory: {path}");
    }

    private static void EnsureNoReparsePoints(string root, string target)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(target));
        var current = Path.GetFullPath(root);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Refusing to update through a symbolic link or junction: {current}");
            }
        }
    }

    private static string Sanitize(string value) =>
        string.Concat(value.Select(character => char.IsLetterOrDigit(character) ? character : '_'));
}

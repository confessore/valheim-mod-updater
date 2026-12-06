using System.Text.Json.Serialization;

namespace ValheimModUpdater;

internal enum ModSource
{
    Hexium,
    Thunderstore
}

internal sealed record ModDefinition(
    string DisplayName,
    string Namespace,
    string PackageName,
    string PluginGuid,
    string[] LegacyFiles,
    ModSource Source = ModSource.Hexium)
{
    public string Key => $"{Namespace}/{PackageName}";
    public string SourceName => Source.ToString();
    public string? PageUrl { get; init; }
}

internal sealed record ModRow(
    ModDefinition Definition,
    string InstalledVersion,
    string LatestVersion,
    string Status,
    string? DownloadUrl,
    bool UpdateAvailable)
{
    public bool CanApply => (UpdateAvailable || InstalledVersion == "Unknown") && DownloadUrl is not null;
}

internal sealed class HexiumPackageResponse
{
    [JsonPropertyName("namespace")]
    public string Namespace { get; set; } = "";

    [JsonPropertyName("package_name")]
    public string PackageName { get; set; } = "";

    [JsonPropertyName("versions")]
    public List<HexiumVersion> Versions { get; set; } = [];
}

internal sealed class ThunderstorePackageResponse
{
    [JsonPropertyName("namespace")]
    public string Namespace { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("latest")]
    public ThunderstoreVersion Latest { get; set; } = new();

    [JsonPropertyName("community_listings")]
    public List<ThunderstoreCommunityListing> CommunityListings { get; set; } = [];
}

internal sealed class ThunderstoreVersion
{
    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = "";

    [JsonPropertyName("download_url")]
    public string DownloadUrl { get; set; } = "";

    [JsonPropertyName("is_active")]
    public bool IsActive { get; set; }
}

internal sealed class ThunderstoreCommunityListing
{
    [JsonPropertyName("community")]
    public string Community { get; set; } = "";
}

internal sealed record ModPageAddress(ModSource Source, string Namespace, string PackageName);

internal sealed record ModPageImport(ModDefinition Definition);

internal sealed class HexiumVersion
{
    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = "";

    [JsonPropertyName("download_url")]
    public string DownloadUrl { get; set; } = "";

    [JsonPropertyName("is_active")]
    public bool IsActive { get; set; }
}

internal sealed class PackageManifest
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = "";
}

internal sealed class UpdateJob
{
    public string GameDirectory { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public string StatePath { get; set; } = "";
    public string ResultPath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string Version { get; set; } = "";
    public string[] LegacyFiles { get; set; } = [];
    public ModSource Source { get; set; }
}

internal enum ModBatchAction
{
    Install,
    Update,
    Remove
}

internal sealed class ModBatchRequest
{
    public string GameDirectory { get; set; } = "";
    public string ProgressPath { get; set; } = "";
    public List<ModBatchItem> Items { get; set; } = [];
}

internal sealed class ModBatchProgress
{
    public int Completed { get; set; }
    public int Total { get; set; }
    public bool IsWorking { get; set; }
    public string Message { get; set; } = "";
}

internal sealed class ModBatchItem
{
    public string Key { get; set; } = "";
    public ModBatchAction Action { get; set; }
}

internal sealed class ModBatchResult
{
    public List<ModBatchItemResult> Items { get; set; } = [];
}

internal sealed class ModBatchItemResult
{
    public string Key { get; set; } = "";
    public ModBatchAction Action { get; set; }
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? BackupDirectory { get; set; }
}

internal sealed class UpdateJobResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? BackupDirectory { get; set; }
}

internal sealed class InstalledState
{
    public Dictionary<string, InstalledPackageState> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class InstalledPackageState
{
    public string Version { get; set; } = "";
    public DateTimeOffset AppliedAtUtc { get; set; }
    public List<ManagedFile> Files { get; set; } = [];
}

internal sealed class ManagedFile
{
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

internal sealed record BackupFile(string RelativePath, bool Existed);

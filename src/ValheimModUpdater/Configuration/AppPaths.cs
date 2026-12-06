namespace ValheimModUpdater;

internal static class AppPaths
{
    public const string DefaultGameDirectory = @"C:\Program Files (x86)\Steam\steamapps\common\Valheim";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ValheimModUpdater");
    public static string SettingsPath => Path.Combine(Root, "settings.json");
    public static string DefaultModsPath => Path.Combine(AppContext.BaseDirectory, "default-mods.json");
    public static string InstalledStatePath => Path.Combine(Root, "installed-state.json");
    public static string StagingDirectory => Path.Combine(Root, "Staging");
    public static string BackupsDirectory => Path.Combine(Root, "Backups");
    public static string PluginsDirectory(string gameDirectory) => Path.Combine(gameDirectory, "BepInEx", "plugins");
}

internal sealed class AppSettings
{
    public string GameDirectory { get; set; } = AppPaths.DefaultGameDirectory;
    public List<ModDefinition> Mods { get; set; } = [];
}

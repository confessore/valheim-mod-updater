using System.Text.Json;

namespace ValheimModUpdater;

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static AppSettings Load()
    {
        if (!File.Exists(AppPaths.SettingsPath))
        {
            var initial = new AppSettings { Mods = ModCatalog.ReadDefaultMods(AppPaths.DefaultModsPath).ToList() };
            Save(initial);
            return initial;
        }

        var json = File.ReadAllText(AppPaths.SettingsPath);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
            ?? throw new InvalidDataException("The saved updater settings are invalid.");

        if (TryGetProperty(root, "mods", out _))
        {
            settings.Mods ??= [];
            var validMods = ModCatalog.GetAll(settings.Mods);
            if (validMods.Count != settings.Mods.Count || TryGetProperty(root, "protectedNexusApiKey", out _))
            {
                settings.Mods = validMods.ToList();
                Save(settings);
            }
            return settings;
        }

        var legacyMods = TryGetProperty(root, "customMods", out var customModsElement)
            ? customModsElement.Deserialize<List<ModDefinition>>(JsonOptions) ?? []
            : [];
        var defaults = ModCatalog.ReadDefaultMods(AppPaths.DefaultModsPath);
        settings.Mods = ModCatalog.MergeLegacySettings(legacyMods, defaults).ToList();
        Save(settings);
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.Root);
        var temporaryPath = AppPaths.SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporaryPath, AppPaths.SettingsPath, overwrite: true);
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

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

        if (!TryGetProperty(root, "mods", out _))
            throw new InvalidDataException("The saved updater settings use an unsupported format. Back up or delete settings.json to start with fresh settings.");

        settings.Mods ??= [];
        settings.Mods = ModCatalog.GetAll(settings.Mods).ToList();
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

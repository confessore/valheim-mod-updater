using System.Text.Json;

namespace ValheimModUpdater;

internal static class ModCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ModDefinition> ReadDefaultMods(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<List<ModDefinition>>(stream, JsonOptions)
            ?? throw new InvalidDataException("The default mod configuration is empty or invalid.");
    }

    public static IReadOnlyList<ModDefinition> GetAll(IEnumerable<ModDefinition>? mods)
    {
        var all = (mods ?? []).Where(mod => Enum.IsDefined(mod.Source)).ToList();
        if (all.GroupBy(mod => mod.Key, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidDataException("The mod list contains duplicate package identities.");
        return all;
    }

    public static IReadOnlyList<ModDefinition> MergeLegacySettings(
        IEnumerable<ModDefinition> existing,
        IEnumerable<ModDefinition> defaults)
    {
        var merged = GetAll(existing).ToList();
        var keys = merged.Select(mod => mod.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in defaults.Where(mod => Enum.IsDefined(mod.Source)))
        {
            if (keys.Add(mod.Key))
                merged.Add(mod);
        }
        return merged;
    }
}

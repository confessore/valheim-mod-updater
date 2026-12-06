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
        var all = (mods ?? []).ToList();
        if (all.Any(mod => !Enum.IsDefined(mod.Source)))
            throw new InvalidDataException("The mod list contains an unsupported repository source.");
        if (all.GroupBy(mod => mod.Key, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidDataException("The mod list contains duplicate package identities.");
        return all;
    }
}

using System.Text.Json;
using ValheimModUpdater;

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

var defaults = ModCatalog.ReadDefaultMods(Path.Combine(AppContext.BaseDirectory, "default-mods.json"));
var expectedDefaultKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "Azumatt/Build_Camera_Custom_Hammers_Edition",
    "BetterUI_ForeverMaintained/BetterUI_ForeverMaintained",
    "incompletionists/FiresFixes",
    "incompletionists/FiresGhettoNetworking",
    "Advize/PlantEasily",
    "Advize/PlantEverything",
    "Goldenrevolver/Quick_Stack_Store_Sort_Trash_Restock",
    "Ivvty/FarLands",
    "Ivvty/WeatherOverhaul",
    "Ivvty/SteadyFrame",
    "djcdevelopment/IsModded",
    "MSchmoecker/ContentsWithin",
    "Hoose/CraftFromStorage",
    "Hoose/CookFromStorage"
};
Assert(defaults.Select(mod => mod.Key).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expectedDefaultKeys),
    "The default mod configuration does not match the configured mod catalog.");
foreach (var mod in defaults)
{
    Assert(!string.IsNullOrWhiteSpace(mod.PageUrl), $"Default package {mod.Key} has no page URL.");
    var page = ModRepositoryClient.ParseModPageUrl(mod.PageUrl!);
    Assert(page.Source == mod.Source && page.Namespace == mod.Namespace && page.PackageName == mod.PackageName,
        $"Default package {mod.Key} has a page URL for a different package.");
}
using (var catalogDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-mods.json"))))
    Assert(catalogDocument.RootElement.EnumerateArray().All(mod => !mod.TryGetProperty("legacyFiles", out _)),
        "Default packages must not contain legacy file mappings.");
var quickStack = defaults.Single(mod => mod.PackageName == "Quick_Stack_Store_Sort_Trash_Restock");
Assert(quickStack.Namespace == "Goldenrevolver", "Quick Stack package namespace changed.");
Assert(quickStack.PluginGuid == "goldenrevolver.quick_stack_store", "Quick Stack plugin GUID changed.");
Assert(PluginLogParser.TryParse("[Info   :   BepInEx] Loading [Stack - Store - Sort - Restock 1.4.16] (goldenrevolver.quick_stack_store)", out var quickStackGuid, out var quickStackVersion) &&
       quickStackGuid == quickStack.PluginGuid && quickStackVersion == "1.4.16",
    "A multi-word plugin name was incorrectly parsed as its installed version.");
try
{
    _ = ModCatalog.GetAll([new ModDefinition("Unsupported source", "old", "mod", "", (ModSource)2)]);
    throw new InvalidOperationException("An unsupported repository source was accepted.");
}
catch (InvalidDataException)
{
}

var installed = new ModDefinition("Check", "Check", "Check", "check.guid");
Assert(new ModRow(installed, "Unknown", "1.0.0", "", "https://example.test/package.zip", false).CanApply,
    "A detected latest package should be installable when no installed version is known.");
Assert(new ModRow(installed, "1.0.0", "2.0.0", "", "https://example.test/package.zip", true).CanApply,
    "An available update should be applicable.");
Assert(!new ModRow(installed, "1.0.0", "1.0.0", "", "https://example.test/package.zip", false).CanApply,
    "An up-to-date package should not be applicable.");
Assert(!new ModRow(installed, "Unknown", "—", "", null, false).CanApply,
    "A package whose repository check failed should not be applicable.");

var laterItemRan = false;
var progressReports = new List<(int Completed, int Total, string Key, bool IsComplete)>();
var batchResults = await ModBatchProcessor.RunAsync(
    [new ModBatchItem { Key = "bad", Action = ModBatchAction.Install }, new ModBatchItem { Key = "good", Action = ModBatchAction.Install }],
    item => item.Key == "bad"
        ? Task.FromException<ModBatchItemResult>(new IOException("Expected test failure."))
        : Task.FromResult(new ModBatchItemResult { Key = item.Key, Action = item.Action, Success = laterItemRan = true }),
    (completed, total, item, isComplete) => progressReports.Add((completed, total, item.Key, isComplete)));
Assert(batchResults.Count == 2 && !batchResults[0].Success && batchResults[1].Success && laterItemRan,
    "A failed batch item prevented later items from being processed.");
Assert(progressReports.SequenceEqual([
        (0, 2, "bad", false), (1, 2, "bad", true), (1, 2, "good", false), (2, 2, "good", true)]),
    "Batch progress did not report item starts and completions in order.");

var quickStackFiles = PackageArchiveLayout.MapPluginFiles([
    "QuickStackStore.dll",
    "Translations/QuickStackStore.English.json",
    "manifest.json",
    "README.md",
    "icon.png"
]);
Assert(quickStackFiles.Any(file => file.PluginRelativePath == "QuickStackStore.dll"),
    "Root-level Thunderstore plugin DLL was not recognized.");
Assert(quickStackFiles.Any(file => file.PluginRelativePath == "Translations/QuickStackStore.English.json"),
    "Root-level plugin resources lost their folder structure.");
Assert(quickStackFiles.All(file => !file.PluginRelativePath.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)),
    "Thunderstore package metadata should not be installed as a plugin file.");

var conventionalFiles = PackageArchiveLayout.MapPluginFiles([
    "BepInEx/plugins/Example/Example.dll",
    "BepInEx/plugins/Example/Assets/data.json",
    "BepInEx/config/example.cfg"
]);
Assert(conventionalFiles.Count == 2 && conventionalFiles.Any(file => file.PluginRelativePath == "Example/Assets/data.json"),
    "BepInEx/plugins paths were not mapped while preserving plugin-relative directories.");

var wrappedFiles = PackageArchiveLayout.MapPluginFiles([
    "DownloadedArchive/BepInEx/plugins/Example.dll",
    "DownloadedArchive/BepInEx/plugins/Translations/en.json",
    "README.md"
]);
Assert(wrappedFiles.Count == 2 && wrappedFiles.All(file => file.PluginRelativePath.StartsWith("Example", StringComparison.OrdinalIgnoreCase) || file.PluginRelativePath.StartsWith("Translations", StringComparison.OrdinalIgnoreCase)),
    "A single wrapper directory around a plugin archive was not normalized.");

Assert(PackageArchiveLayout.MapPluginFiles(["BepInEx/config/example.cfg"]).Count == 0,
    "Config-only package content must not be installed into the plugin directory.");

var thunderstorePage = ModRepositoryClient.ParseModPageUrl(
    "https://thunderstore.io/c/valheim/p/Goldenrevolver/Quick_Stack_Store_Sort_Trash_Restock/");
Assert(thunderstorePage.Source == ModSource.Thunderstore && thunderstorePage.Namespace == "Goldenrevolver" &&
       thunderstorePage.PackageName == "Quick_Stack_Store_Sort_Trash_Restock",
    "Thunderstore page URL did not resolve to its package identity.");
try
{
    _ = ModRepositoryClient.ParseModPageUrl("https://www.nexusmods.com/valheim/mods/2094?tab=files");
    throw new InvalidOperationException("A Nexus page URL was accepted.");
}
catch (InvalidDataException)
{
}
var hexiumPage = ModRepositoryClient.ParseModPageUrl("https://hexium.gg/valheim/p/example/ExampleMod/");
Assert(hexiumPage.Source == ModSource.Hexium && hexiumPage.Namespace == "example" && hexiumPage.PackageName == "ExampleMod",
    "Hexium page URL did not resolve to its package identity.");
try
{
    _ = ModRepositoryClient.ParseModPageUrl("https://evil.example/valheim/mods/12");
    throw new InvalidOperationException("An untrusted mod-page host was accepted.");
}
catch (InvalidDataException)
{
}

Console.WriteLine("Default configuration, supported repository URLs, package layout, and install/update checks passed.");

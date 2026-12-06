# Valheim Mod Updater

A small Windows desktop app targeting .NET 10. It checks Valheim mods against Hexium and Thunderstore, and can install or update supported BepInEx plugin packages.

## Run

1. Build with the .NET 10 SDK: `dotnet build`.
2. To publish a Windows x64 executable: `dotnet publish src\ValheimModUpdater\ValheimModUpdater.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true`. The output is `src\ValheimModUpdater\bin\Release\net10.0-windows\win-x64\publish\ValheimModUpdater.exe`.
3. Run the app. It defaults to `C:\Program Files (x86)\Steam\steamapps\common\Valheim`; use **Browse…** if Valheim is installed elsewhere. The published app requires the .NET 10 Windows Desktop Runtime.
4. The app checks managed packages on startup. Built-in plugin versions can be read from the last BepInEx startup log; packages installed by this updater are also tracked by file hashes.
5. Use **Add mod URL…** to add a Hexium or Thunderstore package page.
6. Check the boxes beside mods, or use **Check all**/**Check none**. Use **Install selected**, **Update selected**, or **Remove selected** for bulk actions. Windows requests administrator approval once before any selected package downloads or file changes begin. Valheim must be closed before applying changes.
7. The progress bar and status line show which package is being checked, downloaded, validated, installed, or removed, along with completed package counts during bulk actions.

## Mod configuration

The managed mod list and game path are saved in `%LOCALAPPDATA%\ValheimModUpdater\settings.json`. The initial list of managed packages is stored in `src\ValheimModUpdater\Resources\default-mods.json` and copied into settings on first run. After first run, the user settings file is the single source of truth; edit it to add, change, or remove entries. Older settings formats are not migrated. Back up or delete an unsupported `settings.json` to start with fresh settings and the default game path.

The initial managed packages are defined in `src\ValheimModUpdater\Resources\default-mods.json`; the user settings file becomes the single source of truth after first run.

**Remove selected** uninstalls files installed and tracked by this updater, then removes the mods from the settings list. It backs up files before deleting them. Files that have been modified since installation, or were installed outside this updater, are left untouched.

## Update safety

- Downloads come from the selected repository, retry transient failures, and are validated as ZIPs with matching package name and version where available. Redirects are checked against the selected provider's allowed hosts.
- Package contents are installed into a package-specific folder under `BepInEx\plugins`; common `plugins/` and `BepInEx/plugins/` archive prefixes are recognized, and root-level payloads/resource folders are preserved. Package metadata and standard BepInEx config/core/patcher routes are not installed.
- Archives are checked for safe paths, symbolic links, duplicate entries, expansion limits, and a recognizable plugin DLL.
- Existing plugin files are backed up under `%LOCALAPPDATA%\ValheimModUpdater\Backups`.
- Bulk operations continue through the selected mods if an individual download, install, update, or removal fails, and report per-mod results.
- Installed versions and file hashes are recorded under `%LOCALAPPDATA%\ValheimModUpdater`, so a successful update is recognized even before the next game launch.

The repositories do not provide a package checksum through the public metadata used here. The app checks download size, ZIP structure, package identity/version manifests where available, and safe install paths before writing files. Dependencies are not installed automatically; add them separately.

## Development check

Run `dotnet run --project checks\catalog-check\CatalogCheck.csproj` to verify default configuration identities, supported page URLs, package layouts, and install/update availability rules.

## Project structure

- `src/ValheimModUpdater/` contains the Windows desktop app; see [Architecture](docs/architecture.md).
- `checks/` contains the runnable catalog and package behavior check.
- `docs/` contains the [architecture overview](docs/architecture.md).

## Releases

Pushes to `main` build the app and run the development check. If the commits since the previous release require a version bump, semantic-release creates a GitHub Release and tag. Releases include `ValheimModUpdater-win-x64.zip`, a self-contained Windows x64 build with the default mod catalog; extract the ZIP and run `ValheimModUpdater.exe` without installing the .NET runtime. Use [Conventional Commit](https://www.conventionalcommits.org/) messages, such as `feat: add package search` or `fix: handle missing version metadata`; use `!` or a `BREAKING CHANGE:` footer for breaking changes.

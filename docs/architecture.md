# Architecture

Valheim Mod Updater is a single-process Windows Forms application targeting .NET 10. The same executable starts the UI or handles elevated package jobs; it is not split into client, API, or shared projects.

## Project layout

```text
src/ValheimModUpdater/
  Application/    Update checks, batch workflows, and catalog logic
  Configuration/  Settings persistence and application/game paths
  Game/           Installed-version and BepInEx log readers
  Models/         Application, package, and job data types
  Packages/       Archive layout and safe package installation
  Repositories/   Hexium and Thunderstore HTTP integration
  Resources/      Bundled default mod catalog
  UI/             Windows Forms entry UI
  Versioning/     Version comparison
  Program.cs      Startup and command-mode dispatch
checks/           Runnable behavior checks
docs/             Architecture and project documentation
```

These folders are organizational boundaries within one assembly, not separate projects or enforced dependency layers. The app keeps its existing `ValheimModUpdater` namespace to make this structural reorganization behavior-neutral.

## Runtime flow

- `Program` dispatches `--apply-job`, `--batch-job`, and `--self-test` modes; otherwise it starts `MainForm`.
- `MainForm` presents package status and invokes application workflows.
- Application workflows coordinate catalog and version checks, repository lookups, and package operations.
- Repository, game-file, settings, and package operations are grouped by their external concern.
- The default mod catalog is included in the app output as `default-mods.json`. User settings and installation state remain under `%LOCALAPPDATA%\ValheimModUpdater`.

The elevated worker remains part of the same executable so Windows elevation and the existing job-file protocol are unchanged.

## Checks and builds

The root `ValheimModUpdater.slnx` contains the app and the lightweight console check. Build from the repository root with `dotnet build`; run the check with `dotnet run --project checks\catalog-check\CatalogCheck.csproj`. The check links the selected production source files rather than introducing a new test framework or project dependency.

# Building 6edit

Build on Windows x64 with the .NET SDK version pinned in [global.json](global.json) (10.0.405). Install that SDK on PATH. The first restore requires access to nuget.org. The desktop target is `net10.0-windows10.0.26100.0` / `win-x64`, using WinUI 3.

## Build a release folder

Double-click `BUILD_6EDIT.bat` in the source folder. Output goes to the folder named in `.release-root`, or to `artifacts/release/6edit-<version>` when that file is absent. The version is set once, in `Directory.Build.props`. The batch builds Release, checks the published files, and preserves existing settings and save protection records when updating a release folder. Close that copy of 6edit before updating it.

To choose an output folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build-to-folder.ps1 -Destination "C:\Builds\6edit-<version>"
```

The output contains `6edit.exe`, `6edit.ini` and `data`. Distribute the complete folder. This is a framework-dependent release: it does not bundle the shared runtimes. Users need the x64 .NET 10 Runtime, Windows App Runtime 2.7.2 (or a compatible servicing update), and Visual C++ v14 Redistributable. Download links are included in [Runtime-requirements.txt](src/SixEdit.Desktop/Runtime-requirements.txt) and the release folder. The SDK is only needed for building.

The native .NET apphost provides its missing-.NET download prompt before managed launcher code can run. The managed launcher then checks the x64 VC runtime DLLs from System32 and uses Microsoft's bootstrap resolver with the pinned Windows App Runtime release/minimum constants before starting WinUI. It offers fixed Microsoft download URLs and rechecks after Retry; Cancel exits without opening the app. Downloads and installer execution are not performed silently. Keep `Microsoft.WindowsAppRuntime.Bootstrap.dll` in the support folder.

## Compile and test

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build.ps1
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\test.ps1
```

These commands use locked package restore. Build and test accept `-Configuration Debug`; Release is the default. Use `build.ps1 -UpdateLocks` only when intentionally updating dependency locks. `scripts/publish-portable.ps1` creates an isolated release candidate with a source/payload hash manifest under `artifacts/portable`.

Some integration tests require private save fixtures and skip when those fixtures are absent. Set `SIXEDIT_EXAMPLE_FOLDER` to a frozen PC save tree and `SIXEDIT_REPLACEMENT_INPUT` to a replacement save to enable those tests. `SIXEDIT_EXAMPLE_DETAILS` optionally supplies independently observed save details in JSON. Never use live saves as writable test fixtures. The test suite creates disposable copies; simulated Xbox tests do not authenticate or contact Microsoft. Scripts under `tests` also provide optional native UI checks, which launch isolated app copies.

`SIXEDIT_RUNTIME_FOLDER` optionally points to a built support folder containing the app and bootstrap DLL for a real, noninteractive runtime-resolution test on a machine with the prerequisites installed. The dependency-prompt unit tests use fake probes and never open a browser or installer.

`SIXEDIT_OPERATIONS_BEFORE` and `SIXEDIT_OPERATIONS_AFTER` optionally point to frozen copies of the owner's same-playthrough illegal-operation discovery pair. Operation reset tests check cleared locations, unknown/uncollected valuables, expiry of recovery timers, completion counters, unchanged possessions and unrelated sections, original backup hashes, idempotence and simulated Xbox transfer. The experimental reset registers missing operations with an empty task list and never borrows tasks from another location. Existing task identities are retained with progress reset. Operation completion contributes three percentage points to overall completion; the cached total and save header are updated together. In-game raid and valuable regeneration behaviour still requires owner testing.

## Local settings

The ignored `.artifacts-root` file can contain a path to an external build/cache directory. The ignored `.release-root` file can contain the default release destination; an explicit `-Destination` overrides it. Relative paths resolve from the source folder. Neither file is required in a fresh clone. `scripts/build-to-folder.ps1 -Check` prints the resolved destination without building or changing files.

Runtime settings are stored in `6edit.ini`; records and backups remain under `data/Store`. The build-to-folder script migrates an existing `6edit-data` folder while preserving settings and records. Xbox support requires the Windows Xbox app signed into the intended console account. Console support is experimental. Keep the game closed and allow it to sync before importing or uploading.

## Mods

The Mods screen reads and edits each selected launcher's own folders directly. VISE is the only officially supported script extender. VISE plugins, scripts, packages and asset mods stay in its configured runtime subfolders. Launcher folder overrides and launcher-config.json paths are respected. Opening 6edit or launching a game does not copy or synchronize mods into a central library beside 6edit.exe. Existing central libraries are left untouched and are no longer used automatically. Close the game before changing native plugins.

The Saves action uses the launcher's configured dataDir or its local data/saves folder. If no save folder can be detected, it asks for that launcher's save folder rather than recursively scanning the entire installation. Saves remain in their original locations. 6edit keeps its own protected operation records and recovery backups under data/Store.

Other script extenders can be used, without official support. 6edit never installs, configures, updates or uninstalls them. Mods in the launcher's own mods folder are still listed, and can be switched on or off and removed.

Add mod accepts VISE mods (`.vmod`), VISE packages, x64 `.asi`/`.dll` plugins, `.luau` scripts and ZIPs. With VISE installed, `ViseImport` sorts files into the folders VISE reads: `plugins/`, `scripts/`, `mods/stream/`, `mods/textures/` and the `common`, `platform`, `update` and `g` mounts under `mods/`. A ZIP can combine these. Tuning patches (`.vpatch.json`, with an optional `preset.json`) go to `mods/patches/<mod>/`. A root `mods.json` in VISE's package format is skipped, and `mods/.vise_cache` and `mods/.vise_presets.json` are left out because VISE writes them. ViceHook-style ZIPs (`mods/<name>.asi`) go to `plugins/`, where VISE's bridge loads them. Bundled `ViceHook.dll` and `xinput1_4.dll` copies are left out, VISE's own files cannot be replaced, and `.lua` mods are refused. Without VISE, a plugin or Lua package can only be copied to the launcher's own mods folder, after a note that 6edit cannot tell whether it will load. ZIP traversal, symbolic links, case-insensitive duplicate paths, oversized packages and installers are rejected. Existing INI files and disabled states are preserved on import. Overwritten and removed files are retained under the store's `mod-history` folder.

Before anything is prepared, `ModDocuments` looks through a ZIP or `.vmod` for readmes, install notes and other author text, and shows them with Continue and Cancel. Licences and changelogs do not count. Formats that cannot be shown, such as PDF, are named. When nothing is found, or the file is a loose plugin or script, the install review starts with a warning.

Plugins and scripts that ship with VISE, including `hello.asi`, are hidden from the list unless Show default and example mods is ticked. The choice resets when 6edit restarts. Kerosene and edited scripts stay visible.

Remove deletes one mod with the files 6edit recorded for it. Edited files stay, and mods installed by hand are removed by their own file or folder. VISE's own plugins are removed only with VISE.

`ModManagerTests` use disposable folders and synthetic ZIP packages. They never install into a real runtime or execute downloaded code.

### Mod catalogue

Browse mods reads [LibertyCity's GTA 6 Mods category](https://libertycity.net/files/gta-6/mods/) using its structured listing metadata, with pagination and a filter for the current page. Selecting a listing retrieves its full author notes, download variants and available SHA-256 identifiers. No website JavaScript or downloaded mod code is executed. Public author GitHub release assets may be used only when their published SHA-256 matches the exact selected LibertyCity archive. Downloads and redirects are limited to HTTPS on the catalogue and supported GitHub/CDN hosts. A browser/sign-in/verification requirement is not bypassed: users can download through the source page and return with Review downloaded file, which still verifies the selected variant's checksum. Listings without a published hash, unsupported archives and packages with additional loader changes require manual installation rather than an unverified automatic download.

The compatibility review inspects declared tools and versions, the selected runtime, enabled ViceHook/ViceMenu, Lua minimum-version metadata, package README/manifest files, Windows x64/native versus managed binaries, direct and delay-loaded DLL imports, named/ordinal exports, and transitive non-system DLL dependencies. The documented Xbox 1.0.2.1 game build can be checked against a supplied `game_scarlett_master.exe`; the launcher's version alone is insufficient. Archive paths/layout, bundled replacement hooks, installation targets, locks and available staging space are checked too. Common `mods/` and single native wrapper folders are supported; files omitted from the mod-folder install are listed in the review. Dependencies and target fingerprints are rechecked before committing through the existing installer.

Missing or incompatible known requirements block installation. Unverifiable requirements are marked Unknown and require explicit review acknowledgment. This is static analysis, not proof of runtime compatibility: arbitrary author prose, undeclared dynamic dependencies, custom fork semantics, GPU/driver behaviour, key bindings and in-game stability cannot all be proven automatically. The author notes remain available alongside the checks; external tools such as VISE, ScriptHook VI, ReShade, archive editors and companion services are not silently installed. `ModCatalogueTests` use synthetic metadata/PE files and fake HTTP replies, with no live game changes.

Browse mods is currently disabled at the user's request; the catalogue implementation is retained for later use.

### VISE

The VISE card installs the official stable Windows Runner Bundle beside the runner executable. Recognized runtime folders are detected locally; existing launcher-specific folder overrides are respected. ZIP SHA-256, each bundled file checksum, the Windows manifest, required payload and x64 native headers are validated before the shared protected installer runs. No downloaded command script or mod is executed. The optional VISE Menu is distinct from ViceMenu. Existing INI/JSON settings, custom mods, scripts, locales and disabled plugin/proxy states are retained. Replaced files are recorded in the same mod history used by other installs. The panel supports installation, updates, settings, turning VISE off and on, a health check and uninstall.

The integration was last checked against VISE v0.9.9:

- Updates replace shipped scripts, libraries and menu translations only while they still match a hash recorded by 6edit or VISE's own installers. Edited and unrecorded files are kept.
- Mods switched off in VISE folders move to `.disabled/`, matching `vise-manage`. The older `.disabled` suffix is still recognized, and updates keep either form disabled.
- `.vmod` mods are installed, updated, listed and removed through `.vise-mods-manifest.json`, the record `vise-manage mod` uses. Hashes, dependencies, minimum VISE version and file conflicts are checked. Switching one off moves its plugins and scripts to `.disabled/`.
- Asset mods are listed by pack or mount. VISE documents no off state for them, so they can only be removed.
- Tuning patches are listed by mod folder from `mods/patches/` and `mods/<mod>/patches/`. Presets are switched in VISE's in-game menu, so the list shows In game for them; 6edit never writes `mods/.vise_presets.json`. VISE's guide describes `mods/patches/.disabled/`, but the 0.9.9 loader still reads that folder, so 6edit does not use it and Check VISE reports it.
- Turn off renames `xinput1_4.dll` to `xinput1_4.dll.off`, as `vise-manage` does. Another loader's proxy is never renamed.
- Check VISE is a read-only subset of `vise-manage doctor`: missing core files, conflicting hooks, unloadable plugins, asset mods without their plugin, script limits and the last run's `vise.log` warnings.
- `.vise-install-manifest.json` and `.vise-manage-manifest.json` are kept current when 6edit updates an install made by VISE's own tools. Uninstall uses them, restores the newest `.pre-vise.bak` file and removes the records.
- Another native `xinput1_4.dll` is kept as `xinput1_4_orig.dll`, which VISE chains. Uninstall restores the original.
- Packages (`packages/<id>/vise.mod.json`) are listed, imported from ZIP and toggled as whole folders. A ZIP in the runtime layout can carry other files, such as patches, beside its package. Import requires `packages` in the installed `vise-bundle.json` features, and the review names any native files. VISE updates and uninstall leave packages alone.
- Runner detection follows `vise-manage`'s runner list plus Spirit, excluding launchers and setup programs. For a launcher with a `launcher-config.json`, the runner named in `paths.larpExe` is used whatever its name.
- VISE still ships VISE Menu as `plugins/vise-menu.asi`, controlled by its own checkbox.
- The Kerosene checkbox (off by default) installs `optional/kerosene.zip` from the verified bundle into `plugins/`, using the same file mapping as VISE's installer. New installs get its hotkey defaults in `plugins/Kerosene/settings.ini` and `ViceHook.ini`; existing INI files are kept. VISE updates also update a Kerosene copy that 6edit or VISE installed, and leave any other copy alone.

Compatibility research is based on the [VISE v0.9.9 compatibility guide](https://github.com/letilav0/VISE/blob/v0.9.9/docs/compat-layer.md), [launcher integration guide](https://github.com/letilav0/VISE/blob/v0.9.9/docs/launcher-integration.md) and [patching guide](https://github.com/letilav0/VISE/blob/v0.9.9/docs/xml-patching-guide.md). From v0.9.9 VISE hands compatible plugins to a standalone ViceHook that loaded first, so Check VISE lists one as a note rather than a problem. VISE ships a ViceHook-compatible bridge; API compatibility does not establish that standalone ViceHook's independent runtime and arbitrary ViceMenu releases can run together without conflicts. Install reviews and Check VISE warn about standalone ViceHook or ViceMenu, and reviews explain what happens to an unrelated `xinput1_4.dll`. VISE's own bridge is identified by its bridge export, so it is not falsely reported as standalone ViceHook. This does not automatically migrate or disable external mods. Neither co-loading nor live-game compatibility was tested by 6edit's automated tests.

`ViseManagerTests` cover bundle integrity, settings/custom-content preservation, disabled states, optional trainer installation, runtime selection and coexistence warnings, using synthetic packages and simulated HTTP downloads. Set `SIXEDIT_VISE_BUNDLE` to a downloaded official `VISE-Runner-Bundle-<version>-windows-x64.zip` to also install and uninstall it in a disposable folder. `VisePackagesTests` cover packages. `ViseModsTests` cover `.vmod` mods, ZIP layouts, removal, turning VISE off, the health check and VISE's install records.

Uninstall shows a file review and asks for confirmation. It uses completed install receipts to remove unchanged owned files and restore verified pre-install files, including an earlier XInput loader. Enabled/disabled filename variants retain their ownership history. Settings, custom content and files modified after installation are kept. Earlier 6edit operation records support recovery of a previous loader; unrecorded files are removed only when framework-specific binary/manifest identification succeeds. Unverified leftover content is reported rather than recursively deleting folders. Removed bytes are archived and verified before any removal, stale/locked targets are rejected and an interrupted operation attempts rollback. No game or mod code is run. `ModUninstallTests` exercise these behaviours in disposable folders.

On each 6edit startup, configured launchers are inspected locally and an installed VISE is checked against its official stable release in the background. The metadata check is cached for that application session, including failures, and does not download ZIP packages or install anything. VISE discovered later during that session is checked automatically too. The button reads Update VISE only when the installed version is known and the official version is strictly newer. Otherwise it reads Reinstall VISE, which restores missing files from the current official release and can add a trainer left out earlier. Edited files and settings are kept, and a local version newer than the official one is never replaced. Closing the window cancels a pending check. FrameworkUpdateTests cover session caching, version comparisons, failures and cancellation.

### Discord Rich Presence

Settings includes Discord Rich Presence, disabled by default. `DiscordRichPresence` and the public `DiscordApplicationId` are stored in the `[6edit]` section of `6edit.ini`. The bundled application ID is 1582627952661897349; users only need to enable the toggle. Missing or blank IDs in older settings use this default. No account token, bot token or client secret is used. The desktop Discord client must be running and its activity-sharing settings must allow presence. The displayed application name comes from the application's Discord Developer Portal configuration. This integration uses the documented local RPC named pipes without adding a package or runtime dependency: https://github.com/discord/discord-api-docs/blob/main/developers/topics/rpc.mdx

Presence shows In the launcher when enabled without a tracked game, including on startup. Games launched through 6edit show Playing GTA VI and elapsed session time; launcher labels, paths, arguments and save/account data are not shared. Process-tree tracking handles batch-file children, with a ten-second hand-off window for newly started recognized runtimes within the launcher's working/executable folders. Existing unrelated processes are excluded. Unusual scripts that detach into an unrecognized runtime without an observable parent-child relationship may not be trackable. Presence requires 6edit to stay open. Turning the setting off or closing 6edit clears the local connection; ending the last tracked launch returns to In the launcher. Multiple tracked launches use the most recent active session. Game exit detection allows ten seconds for process hand-offs. Discord can start or restart later; the connection retries every fifteen seconds while enabled. Nothing connects while disabled.

DiscordPresenceTests use isolated named pipes to validate the handshake, SET_ACTIVITY payload, ping/pong, disconnection, and process-tree selection. IniPreferencesTests verify the default-off setting and persistence. No automated test posts activity to a real Discord account.

# Building 6edit 0.6.0

Build on Windows x64 with the .NET SDK version pinned in [global.json](global.json) (10.0.405). Install that SDK on PATH. The first restore requires access to nuget.org. The desktop target is `net10.0-windows10.0.26100.0` / `win-x64`, using WinUI 3.

## Build a release folder

Double-click `BUILD_6EDIT.bat` in the source folder. The default output is `artifacts/release/6edit-0.6.0`. The batch builds Release, checks the published files, and preserves existing settings and save protection records when updating a release folder. Close that copy of 6edit before updating it.

To choose an output folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build-to-folder.ps1 -Destination "C:\Builds\6edit-0.6.0"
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

The Mods screen reads and edits each selected launcher's own loader folders directly. ViceHook/ViceMenu files stay in that launcher's mods folder; VISE plugins and Luau scripts stay in its configured runtime subfolders. Launcher folder overrides and launcher-config.json paths are respected. Opening 6edit or launching a game does not copy or synchronize mods into a central library beside 6edit.exe. Existing central libraries are left untouched and are no longer used automatically. Close the game before changing native plugins.

The Saves action uses the launcher's configured dataDir or its local data/saves folder. If no save folder can be detected, it asks for that launcher's save folder rather than recursively scanning the entire installation. Saves remain in their original locations. 6edit keeps its own protected operation records and recovery backups under data/Store.

Install/Update downloads the latest stable x64 ViceHook ZIP from the official GitHub repository and checks its published SHA-256 before inspecting its native binaries. Only `bin/ViceHook.dll` and, when requested, `bin/ViceMenu.asi` are installed. No downloaded installer is run. Existing settings and disabled states are retained; replacing a different ViceHook fork is shown in the file replacement review, so keep a mod's required fork when applicable.

Add mod accepts x64 `.asi`/`.dll`, standalone `.lua`/`.luau`, and ZIP packages. ViceMenu layouts include `scripts/<id>/main.lua`, a single Lua folder or flat `main.lua`. VISE script packages need a top-level `.luau` entry or `scripts/<name>.luau`, preserving `lib` modules and resource folders. VISE scripts require an enabled VISE runtime with its Luau plugin. Native plugins use VISE when it is the installed loader; if both frameworks are installed, the user chooses the loader. Mixed VISE script/native packages must be imported separately. ZIP traversal, symbolic links, case-insensitive duplicate paths, oversized packages, installers and bundled `ViceHook.dll` replacements are rejected. Existing INI files and disabled states (including `.disabled` directories) are preserved on import. Settings edits framework settings in place and detects concurrent changes; overwritten imports are retained under the store's `mod-history` folder.

`ModManagerTests` use disposable folders, synthetic ZIP packages and a fake GitHub HTTP handler. They never install into a real runtime or execute downloaded code. Folder layouts and Lua package structure follow [ViceHook's documentation](https://github.com/0x000NULL/vicehook).

### Mod catalogue

Browse mods reads [LibertyCity's GTA 6 Mods category](https://libertycity.net/files/gta-6/mods/) using its structured listing metadata, with pagination and a filter for the current page. Selecting a listing retrieves its full author notes, download variants and available SHA-256 identifiers. No website JavaScript or downloaded mod code is executed. Public author GitHub release assets may be used only when their published SHA-256 matches the exact selected LibertyCity archive. Downloads and redirects are limited to HTTPS on the catalogue and supported GitHub/CDN hosts. A browser/sign-in/verification requirement is not bypassed: users can download through the source page and return with Review downloaded file, which still verifies the selected variant's checksum. Listings without a published hash, unsupported archives and packages with additional loader changes require manual installation rather than an unverified automatic download.

The compatibility review inspects declared tools and versions, the selected runtime, enabled ViceHook/ViceMenu, Lua minimum-version metadata, package README/manifest files, Windows x64/native versus managed binaries, direct and delay-loaded DLL imports, named/ordinal exports, and transitive non-system DLL dependencies. The documented Xbox 1.0.2.1 game build can be checked against a supplied `game_scarlett_master.exe`; the launcher's version alone is insufficient. Archive paths/layout, bundled replacement hooks, installation targets, locks and available staging space are checked too. Common `mods/` and single native wrapper folders are supported; files omitted from the mod-folder install are listed in the review. Dependencies and target fingerprints are rechecked before committing through the existing installer.

Missing or incompatible known requirements block installation. Unverifiable requirements are marked Unknown and require explicit review acknowledgment. This is static analysis, not proof of runtime compatibility: arbitrary author prose, undeclared dynamic dependencies, custom fork semantics, GPU/driver behaviour, key bindings and in-game stability cannot all be proven automatically. The author notes remain available alongside the checks; external tools such as VISE, ScriptHook VI, ReShade, archive editors and companion services are not silently installed. `ModCatalogueTests` use synthetic metadata/PE files and fake HTTP replies, with no live game changes.

Browse mods is currently disabled at the user's request; the catalogue implementation is retained for later use.

### VISE

The VISE card installs the official stable Windows Runner Bundle beside the runner executable, independently of ViceHook's mods-folder location. Recognized runtime folders are detected locally; existing launcher-specific folder overrides are respected. ZIP SHA-256, each bundled file checksum, the Windows manifest, required payload and x64 native headers are validated before the shared protected installer runs. No downloaded command script or mod is executed. The optional VISE Menu is distinct from ViceMenu. Existing INI/JSON settings, custom mods, scripts, locales and disabled plugin/proxy states are retained. Replaced files are recorded in the same mod history used by other installs. The panel supports installation/update and editing `vise.ini`, `plugins/vise-menu-settings.json` and `plugins/vise-mnk.ini`. This integration uses 6edit's own install records; it does not create the upstream command installer's uninstall manifest or offer an upstream uninstall action.

Compatibility research is based on the [VISE v0.6.2 compatibility guide](https://github.com/letilav0/VISE/blob/v0.6.2/docs/compat-layer.md) and [launcher integration guide](https://github.com/letilav0/VISE/blob/v0.6.2/docs/launcher-integration.md). VISE ships a ViceHook-compatible bridge; API compatibility does not establish that standalone ViceHook's independent runtime and arbitrary ViceMenu releases can run together without conflicts. Install reviews warn in both directions when the other framework is detected, and warn before replacing an unrelated `xinput1_4.dll`. VISE's own bridge is identified by its bridge export, so it is not falsely reported as standalone ViceHook. This does not automatically migrate or disable external mods. Neither co-loading nor live-game compatibility was tested by 6edit's automated tests.

`ViseManagerTests` cover bundle integrity, settings/custom-content preservation, disabled states, optional trainer installation, runtime selection and symmetric coexistence warnings, using synthetic packages and simulated HTTP downloads.

Both framework cards provide Uninstall with a file review and confirmation. ViceHook removal includes ViceMenu but preserves VISE's shared bridge. VISE removal uses completed install receipts to remove unchanged owned files and restore verified pre-install files, including an earlier XInput loader. Enabled/disabled filename variants retain their ownership history. Settings, custom content and files modified after installation are kept. Earlier 6edit operation records support recovery of a previous loader; unrecorded files are removed only when framework-specific binary/manifest identification succeeds. Unverified leftover content is reported rather than recursively deleting folders. Removed bytes are archived and verified before any removal, stale/locked targets are rejected and an interrupted operation attempts rollback. No game or mod code is run. `ModUninstallTests` exercise these behaviours in disposable folders.

On each 6edit startup, configured launchers are inspected locally and installed ViceHook/VISE frameworks are checked against official stable releases in the background. Metadata checks are cached for that application session, including failures, and do not download ZIP packages or install anything. A framework discovered later during that session is checked automatically too. Update buttons appear only when the installed version is known and the official version is strictly newer; equal/newer local versions, unknown versions and failed checks do not offer updates. Missing frameworks retain their Install buttons. VISE's compatibility bridge does not count as standalone ViceHook. Closing the window cancels pending checks. FrameworkUpdateTests cover conditional requests, session caching, version comparisons, failure isolation, cancellation and read-only local detection.

### Discord Rich Presence

Settings includes Discord Rich Presence, disabled by default. `DiscordRichPresence` and the public `DiscordApplicationId` are stored in the `[6edit]` section of `6edit.ini`. The bundled application ID is 1582627952661897349; users only need to enable the toggle. Missing or blank IDs in older settings use this default. No account token, bot token or client secret is used. The desktop Discord client must be running and its activity-sharing settings must allow presence. The displayed application name comes from the application's Discord Developer Portal configuration. This integration uses the documented local RPC named pipes without adding a package or runtime dependency: https://github.com/discord/discord-api-docs/blob/main/developers/topics/rpc.mdx

Presence shows In the launcher when enabled without a tracked game, including on startup. Games launched through 6edit show Playing GTA VI and elapsed session time; launcher labels, paths, arguments and save/account data are not shared. Process-tree tracking handles batch-file children, with a ten-second hand-off window for newly started recognized runtimes within the launcher's working/executable folders. Existing unrelated processes are excluded. Unusual scripts that detach into an unrecognized runtime without an observable parent-child relationship may not be trackable. Presence requires 6edit to stay open. Turning the setting off or closing 6edit clears the local connection; ending the last tracked launch returns to In the launcher. Multiple tracked launches use the most recent active session. Game exit detection allows ten seconds for process hand-offs. Discord can start or restart later; the connection retries every fifteen seconds while enabled. Nothing connects while disabled.

DiscordPresenceTests use isolated named pipes to validate the handshake, SET_ACTIVITY payload, ping/pong, disconnection, and process-tree selection. IniPreferencesTests verify the default-off setting and persistence. No automated test posts activity to a real Discord account.

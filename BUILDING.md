# Building 6edit 0.5.1

Build on Windows x64 with the .NET SDK version pinned in [global.json](global.json) (10.0.405). Install that SDK on PATH. The first restore requires access to nuget.org. The desktop target is `net10.0-windows10.0.26100.0` / `win-x64`, using WinUI 3.

## Build a release folder

Double-click `BUILD_6EDIT.bat` in the source folder. The default output is `artifacts/release/6edit-0.5.1`. The batch builds Release, checks the published files, and preserves existing settings and save protection records when updating a release folder. Close that copy of 6edit before updating it.

To choose an output folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build-to-folder.ps1 -Destination "C:\Builds\6edit-0.5.1"
```

The output contains `6edit.exe`, `6edit.ini` and `6edit-data`. Distribute the complete folder. This is a framework-dependent release: it does not bundle the shared runtimes. Users need the x64 .NET 10 Runtime, Windows App Runtime 2.7.2 (or a compatible servicing update), and Visual C++ v14 Redistributable. Download links are included in [Runtime-requirements.txt](src/SixEdit.Desktop/Runtime-requirements.txt) and the release folder. The SDK is only needed for building.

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

Runtime settings are stored in `6edit.ini`; records and backups remain under `6edit-data/Store`. Xbox support requires the Windows Xbox app signed into the intended console account. Console support is experimental. Keep the game closed and allow it to sync before importing or uploading.

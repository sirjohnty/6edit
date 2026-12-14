# Local Windows x64 build

Double-click BUILD_6EDIT.bat to build the Release app into C:\Users\mjohn\Desktop\GTA6\6edit-1.0. Close that copy of 6edit first. The root contains 6edit.exe, 6edit.ini and Data. Program assemblies, native SQLite, assets and notices live under Data. Runtime state, originals, backups and journals live in Data/Store. Working directories are created on demand.

Users need the x64 .NET 10 runtime, Windows App Runtime 2.7.2 or a compatible servicing update, and the Visual C++ v14 redistributable. Official download links ship in Data/Runtime-requirements.txt. The package uses shared runtimes. The launcher delegates to the application in Data, where WinUI resolves its resources normally.

The batch verifies publication and copy hashes. It retains the existing INI and runtime state. It moves a legacy store from the Data root into Data/Store while holding both ownership locks, flattens the old Application folder, and removes only recognised empty working or initialisation directories. When upgrading a recognised older flat distribution, it moves manifest-listed application files into other/artifacts/deployment-backups, then removes their empty directories. Unknown files remain in place. Failed updates attempt to put the previous program files back. The batch works from any working directory.

The batch file can also be placed in the GTA6 folder. It checks for a neighbouring scripts directory, then uses the established source path. Run it with --check to verify script discovery without building.

Make routine requested changes in source. Generate a new portable build when the user requests one.

In this checkout, `artifacts/` in development records refers to the sibling directory `../other/artifacts/`. The untracked `.artifacts-root` file contains that path. PowerShell and MSBuild resolve it relative to the checkout. This keeps the SDK, dependency cache, build output, portable candidates and test copies together outside the source. A checkout without the setting uses its own `artifacts/` directory.

Run the scripts in Windows PowerShell from any working directory, passing the absolute path to the script when outside the checkout. Supply SDK 10.0.405 on PATH or extract Microsoft's verified win-x64 SDK ZIP into artifacts/tools/dotnet. Read the SHA-512 from Microsoft's 10.0 release metadata. First restore needs nuget.org access. The offline package cache lives in artifacts/tools/packages.

```powershell
.\scripts\build.ps1
.\scripts\test.ps1
.\scripts\publish-portable.ps1
```

Release is the default. Build and test also accept -Configuration Debug. On this host the default PowerShell script policy was Restricted. Use `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build.ps1` and the same invocation for test and publish. This scopes the policy to that child process. Use build.ps1 -UpdateLocks only for deliberate graph creation/servicing and review the resulting package locks. Ordinary builds/tests/publication use locked restore. The scripts fail on an unsuccessful child command. Per-invocation logs are under artifacts/logs. Build and intermediate outputs use the SDK artifacts layout.

Publish creates a fresh artifacts/portable/{buildId}/win-x64 folder with an adjacent manifest.json covering source inputs and distribution bytes. A failed staging folder is not a release. Launch 6edit.exe inside the complete folder after installing the shared runtimes. Move a closed installation as a complete folder, including 6edit.ini and Data.

6edit.ini is the preference entry point. Theme and picker hints live in [6edit], and saved window bounds live in [Window]. On the first run of an existing store, preferences migrate from Data/settings.json when the INI is absent. Last-good INI generations and legacy JSON records are retained under Data/Store. A malformed INI can recover from its previous generation. Unknown INI sections and keys are preserved on save.

To include the read-only example in the test suite, set SIXEDIT_EXAMPLE_FOLDER in the test process to the authorised example from this session, then run scripts/test.ps1. Without that explicit folder the private-example case is skipped. For desktop qualification, tests/native-smoke.ps1 and tests/measure-native.ps1 accept -Candidate pointing to a pristine win-x64 folder and -ExampleFolder pointing to that example. tests/measure-interaction.ps1 accepts -Candidate alone. The native tests launch isolated copies and keep observations under artifacts/native-checks and artifacts/performance. Those local directories may contain private runtime Data and must stay outside source history.

For the optional details comparison, point SIXEDIT_EXAMPLE_DETAILS and native-smoke.ps1 -ExampleDetails to the same private JSON observation file. Each occupied slot label maps to sha256 (uppercase digest of component 0), balance, playtimeMs, playtime (formatted display), jasonScore, luciaScore, jason, lucia and relationship. Use a frozen example and independently observed values. A changing live autosave can have a new digest and playtime.

For the replacement integration cases, set SIXEDIT_REPLACEMENT_INPUT to the authorised extensionless Recalibration donor and SIXEDIT_EXAMPLE_FOLDER to the two-slot reference. Tests create their own ordinary disposable destination profiles. SIXEDIT_EXPECTED_REPLACEMENT_DATA and SIXEDIT_EXPECTED_REPLACEMENT_HEADER optionally supply independent SHA-256 results for slot 01. Historical replacement-test-data folders remain usable reference copies. Replacement also works through normal profile selection.

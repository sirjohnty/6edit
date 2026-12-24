# How to check 6edit before using it

This text was written by AI

These checks help assess a particular source revision or release. They do not guarantee that software is safe. Record the version, commit and file hashes you checked so your findings can be reproduced.

## 1. Verify the download

Download from the project's [GitHub releases](https://github.com/sirjohnty/6edit/releases). Install prerequisites from the Microsoft links in [Runtime-requirements.txt](src/SixEdit.Desktop/Runtime-requirements.txt), which is also in the release folder.

Before extracting a release ZIP, calculate its SHA-256 in PowerShell:

```powershell
Get-FileHash -LiteralPath ".\6edit-<version>-win-x64.zip" -Algorithm SHA256
```

Compare the result with the SHA-256 published by the maintainer for that exact asset. A matching hash establishes matching bytes, not that those bytes are harmless. A checksum supplied only inside the same download is not independent proof of authenticity. See [Microsoft's Get-FileHash documentation](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/get-filehash).

Extract the whole archive. Check that it contains the executable, default INI and support files, without another person's save data, configured game paths or Xbox workspace. The release's `data/release-manifest.json`, when present, records payload hashes for comparison; it is an unsigned record and can be changed with the files.

## 2. Scan the extracted files

Scan the complete extracted folder with your installed antivirus. With Microsoft Defender available and enabled, its PowerShell command is:

```powershell
Start-MpScan -ScanType CustomScan -ScanPath "C:\Checks\6edit-<version>"
```

Replace the example path with your extracted folder. Review the result in Windows Security. A scan with no detections is useful evidence, not a full source or behaviour audit. Investigate detections before proceeding rather than disabling protection. See [Microsoft's Start-MpScan documentation](https://learn.microsoft.com/en-us/powershell/module/defender/start-mpscan).

## 3. Inspect the source and build process

Review the exact release commit. Read `BUILD_6EDIT.bat`, `scripts`, `Directory.Build.props`, project files and `NuGet.Config` before running any build commands: build definitions and package tooling can execute code.

Use this map to focus the review:

| Area | Files to inspect | Checks |
| --- | --- | --- |
| Startup dependencies | `src/SixEdit.Launcher/Program.cs`, `RuntimePrerequisites.cs`, `WindowsRuntimeProbe.cs` | Native runtime probing precedes WinUI. Download URLs are fixed Microsoft addresses, opening them requires agreement, and Cancel exits. The launcher must not run installers or alter system protection settings. |
| Game launching | `src/SixEdit.Application/GameLaunch.cs`, `src/SixEdit.Desktop/MainWindow.Launch.cs` | The launched file, working folder and arguments correspond to the selected configuration. Removing a configuration leaves game files intact. |
| Save editing/replacing/deleting | `src/SixEdit.Infrastructure/SaveEditing.cs`, `SlotReplacement.cs`, `SaveDeletion.cs` | Validate the selected slot, reject changed targets, preserve the prior data and limit writes to the intended save. Deletion must handle older revisions. |
| Backups and recovery | `src/SixEdit.Infrastructure/ProtectedCommit.cs`, `FileProtection.cs` | Verify backup readback, recorded intent, link/path checks, cancellation and recovery after uncertain effects. |
| Xbox authentication | `src/SixEdit.Infrastructure/NativeXboxConnection.cs`, `src/SixEdit.Desktop/Xbox/*.ps1` | Authentication uses the signed-in Xbox app. Inspect named-pipe access, token handling, request validation and process launch arguments. |
| Xbox changes | `src/SixEdit.Infrastructure/XboxWorkspace.cs`, `XboxSend.cs`, `XboxCloudProtocol.cs` | Original/edited separation, account binding, cloud locks, fresh backups, conditional updates/deletes, readback and lost-response recovery. |
| Dependencies | `NuGet.Config`, `*.csproj`, `packages.lock.json` | Expected package sources and pinned dependencies; investigate unexpected build targets, executables or downloads. |

The current Xbox connection starts local PowerShell helpers hidden and passes `-ExecutionPolicy Bypass` to those child processes. Inspect that code explicitly: the helper should remain scoped to the selected Xbox operation and must not change the machine's execution policy, antivirus settings or startup configuration.

Check for unrelated credential access, remote code downloads, scheduled tasks, services, startup entries, unexpected elevation and code that runs without a corresponding user action.

## 4. Build and check dependencies yourself

After reviewing the build definitions, follow [BUILDING.md](BUILDING.md) in a disposable checkout. Run the tests and examine failures and skipped cases. Private-fixture integration tests skip when their input files are absent; passing tests alone does not establish a security audit.

With the pinned .NET SDK installed on PATH, this command checks direct and transitive packages against available vulnerability advisories:

```powershell
dotnet package list --project SixEdit.slnx --include-transitive --vulnerable
```

This contacts the configured advisory/package sources and can restore packages when needed. Review the results and any feed errors. See [Microsoft's package-list documentation](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-list).

Running your own reviewed build reduces reliance on a downloaded executable. Do not assume two builds have identical hashes without establishing matching source, toolchain, dependencies and build settings; a deterministic-build setting alone does not prove reproducibility.

## 5. Observe behaviour with disposable data

Use a disposable Windows VM or test account first. Install the documented runtimes and run 6edit as a standard user. Supply copies of saves, keep independent originals outside the test environment, and avoid giving the environment access to unrelated personal folders.

Check that opening/cancelling dialogs changes no saves, removing a launcher leaves its game files intact, and save changes affect only the selected slot. Reopen changed saves to check readback. Verify that the previous bytes remain recoverable and that modifying a target after reviewing it causes the operation to stop.

Observe file, process and network activity. Local operation should have an explainable relationship to the chosen game/save files, `6edit.ini`, and `data`. Treat unexpected access as something to investigate.

For Xbox, review before signing in or uploading: cloud operations affect real account storage. The code uses `profile.xboxlive.com` for account verification, `titlestorage.xboxlive.com` for the supported GTA VI storage scope, and HTTPS `*.blob.core.windows.net` destinations for storage-service upload URLs. Authentication can also involve Microsoft/Xbox services through the Xbox app. Inspect process ownership and request purpose when reviewing traffic. Do not publish tokens, signed headers or temporary signed upload URLs in reports.

Xbox edits and deletions should remain local until Upload is confirmed. Review the destination account, preserve independent backups and close the game before any deliberate cloud test. The headless Xbox tests simulate a service; they do not prove every live cloud or console outcome.

## 6. Record what you found

Record the commit/release hash, environment, commands, scan results, test results and observed file/network changes. Include file names and line numbers for suspicious code. Describe what was actually checked and what remains unverified. Remove private save contents, account identifiers, paths and credentials from anything you share publicly.

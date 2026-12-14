# Local Windows x64 build

In this checkout, `artifacts/` in development records refers to the sibling directory `../other/artifacts/`. The untracked `.artifacts-root` file contains that path. PowerShell and MSBuild resolve it relative to the checkout. This keeps the SDK, dependency cache, build output, portable candidates and test copies together outside the source. A checkout without the setting uses its own `artifacts/` directory.

Run the scripts in Windows PowerShell from any working directory, passing the absolute path to the script when outside the checkout. Supply SDK 10.0.405 on PATH or extract Microsoft's verified win-x64 SDK ZIP into artifacts/tools/dotnet. Read the SHA-512 from Microsoft's 10.0 release metadata. First restore needs nuget.org access. The offline package cache lives in artifacts/tools/packages.

```powershell
.\scripts\build.ps1
.\scripts\test.ps1
.\scripts\publish-portable.ps1
```

Release is the default. Build and test also accept -Configuration Debug. On this host the default PowerShell script policy was Restricted. Use `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\build.ps1` and the same invocation for test and publish. This scopes the policy to that child process. Use build.ps1 -UpdateLocks only for deliberate graph creation/servicing and review the resulting package locks. Ordinary builds/tests/publication use locked restore. The scripts fail on an unsuccessful child command. Per-invocation logs are under artifacts/logs. Build and intermediate outputs use the SDK artifacts layout.

Publish creates a fresh artifacts/portable/{buildId}/win-x64 folder with an adjacent manifest.json covering source inputs and distribution bytes. A failed staging folder is not a release. Launch 6edit.exe inside the complete folder. Keep a compatible closed store as a complete Data directory, including journals. New builds do not automatically adopt it.

To include the read-only example in the test suite, set SIXEDIT_EXAMPLE_FOLDER in the test process to the authorised example from this session, then run scripts/test.ps1. Without that explicit folder the private-example case is skipped. For desktop qualification, tests/native-smoke.ps1 and tests/measure-native.ps1 accept -Candidate pointing to a pristine win-x64 folder and -ExampleFolder pointing to that example. tests/measure-interaction.ps1 accepts -Candidate alone. The native tests launch isolated copies and keep observations under artifacts/native-checks and artifacts/performance. Those local directories may contain private runtime Data and must stay outside source history.

For the optional details comparison, point SIXEDIT_EXAMPLE_DETAILS and native-smoke.ps1 -ExampleDetails to the same private JSON observation file. Each occupied slot label maps to sha256 (uppercase digest of component 0), balance, playtimeMs, playtime (formatted display), jasonScore, luciaScore, jason, lucia and relationship. Use a frozen example and independently observed values. A changing live autosave can have a new digest and playtime.

For the replacement integration case, set SIXEDIT_REPLACEMENT_INPUT to the authorised extensionless Recalibration donor and SIXEDIT_EXAMPLE_FOLDER to the two-slot reference. The test creates its own disposable destination. SIXEDIT_EXPECTED_REPLACEMENT_DATA and SIXEDIT_EXPECTED_REPLACEMENT_HEADER optionally supply independent SHA-256 results for slot 01. A candidate test profile belongs under replacement-test-data/7952987A/saves beside its win-x64 directory. It is a private local fixture outside the portable payload.

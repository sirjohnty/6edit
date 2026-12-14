# Build inputs

The lightweight release now selects Microsoft.WindowsAppSDK.WinUI and Microsoft.WindowsAppSDK.Runtime 2.7.2, using framework-dependent .NET and Windows App SDK deployment. The small SixEdit.Launcher project uses the SDK's CreateAppHost task to locate its managed entry point under Data/Application. It then starts the WinUI application from that directory. See BUILD.md for the runtime prerequisites and release layout. This supersedes the original bundled-runtime release choice.

14 December 2026. The baseline is master 1.2, SHA-256 `0edc8b81249d1a70ae59cc024b4c375fb810226271be0ff14420e4a3e06df1fa`, and clean source revision `37f222e`. The PATH inventory was SDKs 8.0.428 and 11.0.101 with runtime 10.0.16. The repository-local Microsoft win-x64 SDK archive was checked against the SHA-512 in the 10.0 release metadata before extraction. SDK 10.0.405, runtime 10.0.16 and MSBuild 18.9.25+13555f31c are selected via global.json and the explicit dotnet host.

The desktop target is net10.0-windows10.0.26100.0 / win-x64. Windows SDK targeting pack 10.0.26100.57 comes from the pinned SDK. Native command-line packaging tools candidate 10.0.28000.3231, Windows App SDK Stable 2.7.2, Microsoft.Data.Sqlite 10.0.16 and MSTest 4.5.3. The lock files govern transitives. Installed Windows Kit 10.0.26100.0. Visual Studio inventories 17.14.37930.15 and 18.13.12503.80. Compilation uses the SDK MSBuild.

See repository references R060 onward and the per-project locks for resolved versions. SQLitePCLRaw bundle/core/provider/lib.e_sqlite3 resolved to 2.1.14. Runtime SQL returned SQLite 3.54.0. Release build and native qualification are tracked in TEST_EVIDENCE.md.

The downloaded win-x64 SDK ZIP SHA-512 was `0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282`. The SDK's bundled versions select runtime 10.0.16 and the Windows reference pack separately. Applying RuntimeFrameworkVersion globally initially produced NU1102 for a fictitious Windows reference pack 10.0.16. The repaired lock restore selects the SDK-bundled versions.

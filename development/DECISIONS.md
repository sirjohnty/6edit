# Implementation decisions

Use the 6edit master 1.2 and the later name/layout decisions. Keep the existing README and frozen UI archive. Use the repository-local SDK when available and isolated package/build outputs. Ship the full unpackaged x64 WinUI directory. Keep user Data next to the actual application. Source access is explicit per session.

Use the observed PC container layout only for structural, read-only evidence. The prototype's slot labels have a documented working mapping. No writer, account identity, mission or timestamp follows from directory names.

Use a single named Windows mutex for the initial protected effect path across 6edit stores. Overlapping targets are serialised conservatively. Each operation also protects its entire declared scope, rechecks it, records durable intent and verifies the target. The mutex gives no ownership over external writers. An unresolved effect requires review against freshly selected matching context. Keep a verified copy of current state during reconciliation. Never replay an interrupted writer automatically.

Limit this development candidate's portable store and export paths to local fixed NTFS. Export is the four-file dataset's original story-data component with a .dat extension. Ordinary existing exports receive verified protection. Additional NTFS streams or hard links are outside this overwrite scope. Unknown game metadata stays unavailable.

The 14 December UI revision labels the selected source as `Source: PC Recomp · <profile folder>`. The native Save as type entry displays `*.dat`. The dialog title and export receipt describe the scope of the exported component.

The selected sidebar item uses its background fill alone. This supersedes the earlier stationary accent line.

The navigation pane toggle displays a static three-line glyph in each pointer state. The Saves navigation item uses the Windows floppy-disk symbol, and the page heading reads “Saves”. Backups sits immediately to the right of Change source and stays disabled pending a defined management workflow.

The selected sidebar row uses a purple fill in dark mode and lavender in light mode. Windows contrast themes keep their native selection brushes. The packaged Windows icon is a byte-for-byte copy of the project artwork supplied as ../icon.ico. Both the executable and the window use that asset.

Saves stays at the top of the navigation pane. Settings uses the native footer in both pane states and opens the same settings page.

For a recognised story header, show its recorded title verbatim in the Mission column and its embedded UTC timestamp in the user's local date and time format. Check the internal slot name and compare each field with the provider copy. A missing, malformed or conflicting field stays unavailable. Completion and gameplay stats require separate evidence.

Append a whole-number completion percentage to an available story title when the recognised ASAV layout supplies a finite value from 0 through 100. The supplied menus show 17% for a recorded 16.83. 6edit rounds to the nearest integer, rounding exact half points upward as a display convention. The game screenshots establish the 17% case.

This checkout stores its generated artifacts and dedicated toolchain under the sibling other/artifacts directory. The checkout-local path setting supports the scripts and direct MSBuild evaluation.

Read gameplay details on selection from the fingerprinted PC revision. Verify the provider digest, decode the recognised ASAV/JSAV body in memory, and query only the character, statistics and banking sections. Show the final checking balance when it agrees with the matching account owner's bank statistic. Use the shared playing-time statistic and resolve characters by identity. Map observed labels and retain the numeric score when a label is unknown. The game menu supplied for this PC progress state places saved relationship level 2 at Crazy in Love (3/4). Keep the shared placeholder artwork until per-mission images can be identified.

The first occupied-slot replacement candidate accepts a single PC ASAV file by content, including an extensionless file. Use the selected destination slot in the comparison and commit. For a change of manual slot, preserve the gameplay payload and update the slot name, index, header checksum, integrity trailer and provider companion. Keep the incoming original and verified protection of the previous slot. Publish a new, complete numbered generation with a no-overwrite directory rename. The previous generation stays available until the provider performs its normal cleanup.

The owner will perform the game and desktop checks. The candidate can publish only under its separately supplied disposable replacement-test-data profile until the observed load/save/reload qualifies a wider target. Its ordinary source selection still supports read-only review. The candidate keeps manual and autosave classes separate.

Use the documented build 1.0.2.1 criminal profile bands across -100 through +10 and the separate permanent-state override. Relationship grades are zero-based 0 through 3. This replaces the original display mapping limited to a few observed scores and one grade. Use Partners in Crime for the second English relationship tier, supported by published game menu captures. Preserve numeric fallback when the grade is unavailable.

The lightweight release uses shared .NET 10 and Windows App Runtime 2.7.2. This supersedes the earlier bundled-runtime requirement following the owner's size preference. Reference the WinUI and Runtime component packages to omit unused AI, search and widgets components. Keep full compatible managed projections and SQLite.

Expose 6edit.exe, 6edit.ini and Data at the root. Use the .NET SDK apphost to resolve a small managed launcher in Data/Application. The launcher starts WinUI from its application directory so native resources and DLL lookup keep their normal locations. Resolve the portable store relative to the release root.

Treat 6edit.ini as the user preference entry point, migrating legacy JSON settings when it is absent. Retain prior settings and recovery records in Data. Package updates preserve the existing INI, originals, backups and operation records. Archive recognised prior program files outside the release folder, with rollback on a failed update. Routine source edits do not trigger a new distributed candidate.

Replace is available for both occupied and empty slots through normal PC source selection, as requested by the owner. The former qualification-folder-only write restriction is superseded. Retain that historical fixture location solely as a discovery exception for private reference copies.

An empty review displays Empty slot beside the incoming summary and records explicit absence. Publish the complete prepared container by no-overwrite rename after rechecking absence. For an occupied slot, protect the complete selected generation and publish a higher generation. Resolve the highest complete committed generation during discovery. Keep the previous and incomplete generations. A source file from another slot in the same profile is allowed because its bytes are held read-only and preserved before publication. Manual/autosave class conversion remains outside the supported PC transformation.

Flatten the program payload into Data and keep the root EXE and INI in place. Group persistent records under Data/Store. This supersedes Data/Application. Optional originals, backups, operations, staging, cache and logs directories are created only when an operation needs them. Retain populated recovery records and remove an initialisation stage only when successful initialisation has left it empty.

The batch migrates recognised legacy state into Data/Store under both store locks and archives the older program files. Revert tracked moves when an update fails. Compact startup can still read an unmigrated legacy store after a direct copy upgrade. Keep the INI anchored to the release root independently of the chosen store path.

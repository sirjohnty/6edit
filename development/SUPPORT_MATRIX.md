# Supported scope of development candidates

The current lightweight release requires shared x64 Microsoft runtimes and uses 6edit.exe, 6edit.ini and Data at the top level. The program payload is in Data/Application. Headless migration and launcher checks passed. Native startup with the shared Windows App Runtime and a clean-machine installation await owner verification.

| Route | Available on local Windows x64 candidate | Evidence boundary |
| --- | --- | --- |
| PC Recomp explicit folder selection | Native picker and bounded CNF layout reader | Single-session source, nested profiles, four components. No automatic reads of previous game folders. |
| PC structural story rows | Autosave corresponds to SARC0015, manual 01–15 to SARC0000–0014 for this observed layout | Two-slot example and synthetic controls. Directory association has no game-build validation. |
| Save metadata | Recorded title, date and whole-number completion from the recognised PC headers | Save and Load screens agree with both example rows at 17%. |
| Selected story details | Shared Buckme checking balance, total playtime, separate character profiles and shared relationship status | The character score bands and four stored relationship grades are mapped for build 1.0.2.1. A valid relationship score is shown if its grade is unavailable. The user's Building a Life screens confirm Hardened and Crazy in Love (3/4). The artwork is a placeholder. |
| Original-data export | Targeted Save as, unchanged component 0 only | Complete four-component input retained in adjacent Data. Output is a .dat data component without game packaging. |
| Replace PC story slot | Native single-file selection and Current/New comparison for occupied and empty slots in the selected profile | Extensionless ASAV v2 and .dat files use the same integrity checks. Manual saves target manual slots. Autosave accepts an autosave. Existing saves are protected before a new generation is published. An empty destination receives a complete new container. Game load/save/reload remains owner-verified. |
| Import, Delete | Disabled | Each operation requires qualification of its own effects. |
| Edit, Stats, Backups management | Disabled | Scope awaits product decisions. |
| Xbox Series X\|S, PlayStation 5, other recomp builds | Disabled | M6, access/identity/compatibility unqualified. |

The licensed/distributable status of the placeholder and package obligations remains a public-release gate. There is no confirmed cross-platform transfer or game-compatible writer.

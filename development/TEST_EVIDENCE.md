# Test evidence

Reference date 14 December 2026. Observer is Codex local commands and Windows UI Automation. Historical planning/prototype results are separate. Private component digests and folder identities are excluded from tracked records.

| Run under artifacts/logs or artifacts/native-checks | Result and observation |
| --- | --- |
| 20261214T123015787Z-8def6946 | Failed desktop compilation when a WinRT-generated identifier began with a digit. Retained SixEdit.Desktop assembly identity and named the native host 6edit.exe. |
| 20261214T123039267Z-3a6214de | Failed duplicate background PRI entry. Updated the SDK content item. |
| 20261214T123103222Z-2b6f7063 | Release build passed with zero warnings/errors. |
| 20261214T123205262Z-21b591fa | 9/9 foundation tests passed, loaded SQLite 3.54.0. |
| edbad557-71da-4a67-9b0d-aa748e625fb4 and 0782e70e-d1c0-40c8-bbfa-cb6ae5708925 | First package failed native Saves check. Actual process displayed a XAML failure because publish omitted the application markup and resource index. |
| 503d604a-d361-416b-a706-60081a7dfe0e | Isolated copy of 20261214T123453467Z-4d410f4c launched from another working directory. Native Saves shell and no-source state observed, Import and consoles disabled. Native PC folder dialog opened and Cancel retained no source. |
| 20261214T124400266Z-40b32ad9 | 11 passed, 3 failed. GetLongPathName required directory enumeration rights unavailable on this account. Switched to inspecting the final path by opened handle. |
| 20261214T124429094Z-6afdd0ca | 14/14 passed including the opt-in real example. The actual reader recognised Autosave and 01 plus 14 blanks. Independent original file-0 hashes matched both exports and all 16 source files retained their hashes. SQLite migration snapshot and damaged settings fallback passed on isolated temporary stores. |

The opt-in test receives the folder through SIXEDIT_EXAMPLE_FOLDER only in the test process. Ordinary launches have no configured game folder. Test output .dat files and copies of private components were confined to disposable test stores. The original location was opened for read access only.

## Reviewed native candidate

Source 846f842, candidate 20261214T130116414Z-c315e54a. The solution built in Release with zero warnings/errors. All 25 MSTest cases ran and passed, with zero skipped. Commands and the environment-scoped example option are in BUILD.md and RESUME_PROMPT.md.

| Local evidence | Observation |
| --- | --- |
| artifacts/logs/20261214T130016419Z-46ba5d50/SixEdit.Tests_net10.0_x64.trx | Independent original byte comparisons, two real slots, missing/locked/oversized/ambiguous data, depth limit, cancellation and source retention. Disposable cases covered SQLite policy readback, migration protection, interruption during bootstrap, closed move, damaged settings, shared-target contention, partial effects, failure during recovery and changed targets. A separate test process exited with code 89 between two filesystem effects. The next owner found both original protected files, the durable intent and the mixed target state. Named-stream overwrite was refused with both streams preserved. |
| artifacts/logs/20261214T130023519Z-af197894/build.binlog | Locked six-project Release build passed. |
| artifacts/logs/20261214T130116414Z-c315e54a/publish.binlog | Self-contained x64 publication passed. All 535 files, the exact copied PNG and 47 build-input hashes were independently checked. |
| artifacts/native-checks/6eafc94a-de89-4813-8b02-6216991af09d/observations.txt | Separate native copy, alternate working directory. Real PC picker opened, Cancel retained no source, subsequent explicit example selection showed both expected rows. Shift+F10 opened the row menu, write commands were disabled, native Save as cancellation retained the slot, successful native Save as produced original Autosave bytes by independent digest. Later Change source cancellation retained the profile. Settings applied/persisted dark, Backups remained disabled, relaunch cleared source. |
| artifacts/performance/2f999e01-9d7c-482e-bef2-d0d58ba36cb2/samples.json | Ten new-process trials per workload. Raw UI timings and working sets recorded. |

During development the operation fault fixture initially failed to count reads when its optional callback was unset. The test suite caught the missing injection. Correcting the fixture produced the observed recovery failure. Earlier UI Automation failures exposed a disabled-button timing race in the driver and an incorrect native edit-control identifier. The final native checks used the actual Windows edit control and verified the resulting files.

Separate clean offline machine, Narrator, contrast accessibility and multiple display scales are pending. Host discovery found no Windows Sandbox executable or Hyper-V Get-VM command. Game load/save/reload has no observation from this candidate.

## Source and export label revision

Candidate 20261214T132546005Z-852a2d02 from fbf2b41. The locked Release build passed with zero warnings and errors (artifacts/logs/20261214T132249932Z-edbbc8f5). All 25 tests passed (artifacts/logs/20261214T132303365Z-33111e8b). Native UI Automation observed the selected profile beside the Source label, the no-source label on relaunch and exactly `*.dat` in the Save as type dropdown. An actual export matched the original Autosave component. See artifacts/native-checks/d3d1a28f-15f0-4636-ba7d-42bded60fd1e/observations.txt. All 535 payload and 48 build-input hashes matched the candidate manifest.

## Static sidebar selection

Candidate 20261214T133538415Z-9606c88d from 2abc058. The Release build passed with zero warnings or errors (artifacts/logs/20261214T133152770Z-ae0551fc). All 25 tests passed (artifacts/logs/20261214T133347711Z-acbb705c).

A visual check sampled the accent at the left edge of the sidebar. The previous candidate exhibited intermediate positions in 128 of 195 samples on one selection change. In the new portable build, four alternating mouse clicks produced 781 samples over four 650 ms intervals. Every sample matched one of the two stationary positions and every click ended at the selected item. Local observations are in artifacts/sidebar-check/e5a810f8-901c-4d5c-a87a-3829a34da434/observations.txt. The native smoke check also passed (artifacts/native-checks/ad83cec8-b8a2-40fc-8240-1ff39a6e52c4/observations.txt). All 535 payload and 48 build-input hashes matched the manifest.

## Saves toolbar and navigation toggle

Candidate 20261214T134712075Z-ef352bfa from 17e6a9d. The Release build passed with zero warnings or errors (artifacts/logs/20261214T134616214Z-141a7171). All 25 tests passed (artifacts/logs/20261214T134644040Z-09148434). Independent hashing matched every one of the 535 published files and 48 build inputs to the manifest.

Native UI Automation found the Saves heading and disabled Backups button immediately to the right of Change source on the same row. Settings contained Appearance and omitted Backups. The pane button toggled both ways. Source selection, exact file type, export byte comparison, cancellation and theme persistence also passed (artifacts/native-checks/c102d740-1b43-4cc2-8d9c-9bd2fc275d83/observations.txt).

Two mouse clicks closed and reopened the sidebar. Across 600 pixel samples during pointer entry, press, release and exit, all three horizontal lines retained their resting lengths and positions. The accessible action changed from Close Navigation to Open Navigation and back (artifacts/toggle-check/4ff67f7c-86e5-457f-9d24-a901d8be648d/observations.txt).

## Sidebar contrast and Windows icons

Candidate 20261214T135624580Z-f1f87a7b from 1217fe0. The locked Release build passed with zero warnings or errors (artifacts/logs/20261214T135416138Z-8ce9d78e). All 25 tests passed (artifacts/logs/20261214T135440399Z-72024cc7). All 536 published files and 49 build inputs matched the manifest on independent readback.

A pixel check on the packaged app found the light selection fill #C39ED5 and dark fill #705483 on the active row when selecting Saves and Settings, in both expanded and compact navigation. The small and large shell icons extracted from 6edit.exe and the running window's small and large icons each rendered identically to the supplied ICO at the tested 16- or 32-pixel size. Packaging preserved the original ICO bytes. See artifacts/nav-brand-check/0ff1a2b6-a972-4a8f-8a6f-83a469371f80/observations.txt.

The native smoke check passed source selection, cancellation, the disabled command paths, byte-verified export and theme persistence (artifacts/native-checks/affa004f-11da-4239-b911-6ae59b384265/observations.txt).

## Footer navigation and story header metadata

Candidate 20261214T140623356Z-c94b5c50 from b97d596. The locked Release build had zero warnings or errors (artifacts/logs/20261214T140409356Z-39418e53). All 33 tests passed, including eight header cases and the opt-in example (artifacts/logs/20261214T140433362Z-35e646fe). Tests cover Unicode, disagreement on a single field, unterminated or malformed text, a timestamp outside the representable range, a different internal slot and an unfamiliar header layout. The synthetic filesystem modification time differs deliberately from the encoded save time.

The native smoke check found Settings at the bottom in expanded and compact navigation. For both occupied example rows the accessible title and local save date matched separately read provider bytes. The exported Autosave digest matched component 0. See artifacts/native-checks/2571e783-dbf8-423f-a373-c31f7a68a451/observations.txt. All 536 published files and all 49 build inputs matched the manifest.

The footer Settings item retained the selected fill when it was active in both pane sizes and both themes. The independent pixel check also confirmed both window icons and both executable icon sizes (artifacts/nav-brand-check/373c3cc9-cb44-400a-99ce-112833f38fcd/observations.txt).

The installed runtime's BUILD.txt identifies LarpCity 1.3.1, commit 01a5913403c77f5f86823079791e963f92998daf. The larp.exe SHA-256 matched the build record at 8e0461e4868939d031b71e47aa9490d1a5b1c22535f41941280db9664ea2da96. Both the configured game's AppxManifest.xml and MicrosoftGame.Config reported version 1.0.2.1. The game_scarlett_master.exe SHA-256 was e95020b2fa4a721db3df59fdecf75621730ac559d8835252f6c3b658d5a08993. These identify installed binaries. The authoring runtime of historical saves has no independent observation.

The two occupied story slots each had a 368-byte ASAV v2 header and a 296-byte provider v6 header. The UTF-16LE titles agreed across the two copies in each slot, as did the Unix timestamps. Actual file times were used only as an external comparison. Two independent tree reads retained the same relative paths, lengths and hashes for all 16 example files. The private baseline is artifacts/game-checks/b201b7a111564842b90b64f56757d0e2/source-baseline.json. Game-screen confirmation, shared storage effects, completion, other gameplay values and game writes remain open.

## Game-menu comparison and external build directory

The user supplied separate Save and Load screenshots from LarpCity 1.3.1. On 13 December 2026 the Save menu showed manual slot 01, Building a Life, 17%, at 14:22. The Load menu showed the same manual save and (Autosave) Building a Life, 17%, at 14:21. Both authorised story headers contained 16.83 at byte 344 as a little-endian float. The displayed titles and minutes matched the recorded title and UTC timestamp on this host. The screenshots establish menu listings. A disposable game-write qualification remains outstanding.

Relocated the full generated artifacts directory to ../other/artifacts. The source, tests, original project assets and Git history remain in the checkout. After the move all 5,349 manifest-listed payload files across the ten existing candidates matched their recorded lengths and hashes. Existing portable Data folders stayed beside their respective executables.

Candidate 20261214T141933606Z-fcfb35b4 from 4ab5969. The locked build succeeded with zero warnings or errors (artifacts/logs/20261214T141803568Z-3c06863e). All 39 tests passed (artifacts/logs/20261214T141845667Z-b1f433dc). Synthetic cases cover rounding, the 0–100 endpoints, non-finite and out-of-range values, an unrecognised mode and missing titles. The packaged UI displayed both rows at 17% and exported the original Autosave bytes (artifacts/native-checks/b1adf7c2-49fe-4063-a370-d465ec44cded/observations.txt). All 536 payload entries and 50 recorded build inputs matched the new manifest. The build, test, publish and native smoke scripts wrote their output under the external artifacts directory.

## Selected story details and sidebar fill

14 December 2026. Candidate 20261214T144123318Z-ad89cf74 from 832f703. The release build had zero warnings and errors (artifacts/logs/20261214T144105364Z-840025dd). All 43 tests passed with the explicit read-only example and independent observations (artifacts/logs/20261214T144116470Z-734b00fc). Synthetic cases exercise distinct character identities, balance zero and disagreement, duplicate records, partial JSON, overlapping sections and invalid compressed streams.

The first example comparison detected that the running game had advanced the Autosave by 94 seconds. For the accepted run, a separate frozen copy and an independent Python reader established the expected data for both rows. The private snapshot and digest-indexed observations are under artifacts/game-checks/selected-details-20261214T144123318Z-ad89cf74. The suite compared all sixteen source files before and after reading and export.

| Frozen row | Buckme | Total playtime | Jason Duval | Lucia Caminos | Relationship |
| --- | --- | --- | --- | --- | --- |
| Autosave | $3,120 | 11h 01m 54s | Hardened | Hardened | Crazy in Love (3/4) |
| 01 | $3,120 | 11h 00m 56s | Hardened | Hardened | Crazy in Love (3/4) |

The user supplied a profile screenshot for each character and a HUD screenshot for the balance and relationship. The frozen PC records have Jason at -29.4 and Lucia at -25, each with zero breaking points. The relationship record contains level 2 and score 69. The playtimes come from the shared statistic, independently decoded to 39,714,055 ms and 39,656,800 ms respectively. The title and playtime have different meanings. Each displayed balance agreed with both the final checking entry and its owner's bank statistic. Playtime has no in-game screenshot comparison.

The native test selected both occupied slots and an empty slot, checked each named value, and exported the exact Autosave data component. See artifacts/native-checks/346704d6-ddc1-489c-94b4-6f083706f63a/observations.txt. The independent pixel check compared the left edge to the row fill at two heights for both items, themes and pane sizes (artifacts/nav-brand-check/8bcc39d4-61c7-4138-811b-def5490a022a/observations.txt). All 537 payload files and all 55 recorded inputs matched the candidate manifest.

## PC replacement on a disposable profile

14 December 2026, candidate 20261214T153629801Z-0817b307, source 3ad3aa1. Locked Release build completed with zero warnings or errors (artifacts/logs/20261214T153541529Z-0c533374). The headless suite passed all 46 tests, including both private examples (artifacts/logs/20261214T153555883Z-bb1b95eb). The published manifest matched all 537 payload files and all 61 source inputs.

The supplied extensionless examplesave was a 377,776-byte PC ASAV v2 manual 03 containing Recalibration at 20.79%. A separate reference calculation using the installed OpenSSL SHA-256 implementation verified its original trailer and gave expected SHA-256 values for the slot-01 data and provider companion. Both matched the newly committed generation byte for byte. The protected gameplay payload was identical to the input. Reopening the new slot showed the expected summary, and assigning the data back to manual 03 reproduced the original input bytes.

The test compared the bytes of all 16 pre-existing provider files, verified the retained full incoming file and all four previous slot components in the operation backup, and checked that only the four files of the new generation appeared. A changed donor, a damaged trailer, a stale review, cross-class input and cancellation all prevented a replacement. After simulating a lost acknowledgement, explicit reconciliation recognised the prepared state. The ordinary source profile allowed comparison only.

The fresh user-review copy includes the saves and storage trees and the two runner settings files. All 33 files matched independent source reads before and after copying. No replacement was pre-applied to that copy. Native interaction and in-game load/save/reload were left to the user. These results establish filesystem behaviour and input/output integrity.

## Complete side-panel labels after replacement

Candidate 20261214T155150235Z-2dfd6237, source e138c76. The Release build passed with zero warnings or errors (artifacts/logs/20261214T155110926Z-48d12e42). All 63 tests passed (artifacts/logs/20261214T155126823Z-d9d69dbc). Cases cover tier boundaries, permanent-state override, valid positive scores through +10, invalid individual scores, all four relationship grades and a missing-grade fallback. All 537 payload files and 61 recorded inputs matched the manifest.

A headless read of the user's original Afternoon Delight input and replaced slot found the same Jason -0.15/state 0, Lucia -6.9/state 0 and relationship grade 3/score 95. Both now display Professional, Professional and Hot Together (4/4). The balance is 29,778 and total playtime is 78,215,069 milliseconds. The prior limitation was the partial display mapping. The saved gameplay records agree across input and replacement. Published build 1.0.2.1 research supplies the full ranges. The owner could not check the game labels directly. The copied test profile contains 37 files, each verified against its prior-candidate source. Native UI and in-game checks remain owner-run.

## Runtime-root discovery

Candidate 20261214T160534554Z-89b19d33, source 73a847a. The headless suite passed 62 tests with two opt-in private-fixture tests skipped (artifacts/logs/20261214T160442872Z-66d271f3). The regression fixture places oversized-depth derived trees beside a valid runtime data tree and in a game installation. Selecting the enclosing folder still finds the real save profile while generic unknown trees retain the traversal limit.

A read-only headless check of the supplied CNF-Larp-Community runtime found one profile and two occupied slots in 46 ms. Direct saves selection found the same profile in 7 ms. All published payload and source hashes matched the manifest. The prior candidate's disposable profile was copied with matching per-file hashes.

## Lightweight shared-runtime release and INI preferences

The isolated working-tree publication 20261214T162705761Z-9b0dc2ca contains 53 files and 43,818,234 bytes (41.79 MiB). Its root has only 6edit.exe, 6edit.ini and Data. The earlier payload measured 249,817,951 bytes. Shared .NET and Windows App SDK binaries and the unused ML/AI components are absent. Managed SDK projection assemblies remain part of the application.

Compilation passed with zero warnings and errors (artifacts/logs/20261214T162416102Z-85c9f8ff). Headless tests passed 64 cases, with two private-example cases skipped (artifacts/logs/20261214T162636769Z-b6160133). Added cases cover a fresh store beside application assets, migration of JSON preferences, manual INI edits, unknown section preservation, recovery and retention of an invalid INI, and window bounds.

A separate temporary test used the published root launcher and a small headless child assembly. It confirmed apphost resolution of Data/Application/SixEdit.Launcher.dll and delegation to the application directory from a different working directory. It did not launch WinUI or the game.

A deployment test substituted the validation payload for the build command and used a disposable target. A recognised earlier flat distribution was archived and replaced with the three-item root layout. Existing INI content and a backup fixture retained their bytes. Locking the top-level EXE forced failure after application-directory preparation, and rollback restored the previous application and launcher. The retained fixture evidence is under artifacts/deployment-backups/4b206ae297754ee897140fdcead7d1e1 and 46f1468551d84df5bcb03a104a35b35e.

Native shared-runtime startup, first-machine dependency installation, and UI review remain owner-run. The actual 6edit-1.0 folder was not deployed during validation.

## Replacement through normal selection, including empty slots

The source enables Replace for complete and empty PC slots. The build passed with zero warnings and errors (artifacts/logs/20261214T164352399Z-55fa7ba7). All 73 tests passed, with no skips (artifacts/logs/20261214T164402032Z-c77de550). These tests used the frozen two-slot reference and extensionless Recalibration input, copied into independent temporary profiles.

Empty manual 02 and 15 acquired the expected destination name, index, blob count and four length-prefixed manifest strings. The protected gameplay payload matched the donor byte for byte, all prior profile files retained their hashes, and the empty-state backup recorded absence for all five scope entries. After simulated loss of the completion record and reopening the app store, explicit reconciliation recognised the installed state. Filling an empty Autosave reproduced its autosave input exactly. Incomplete containers stayed unavailable.

Further cases covered a stale empty-slot review after another write, repeated replacement of the latest generation, source input taken read-only from a different slot in the same profile, changed donor data, cancellation and preservation of previous generations. Discovery now follows the provider's highest-complete-generation rule, retaining incomplete newer generations.

Preparation uses a unique excluded directory beside the destination profile so publication can rename on the destination volume. It publishes an entire container for an absent slot and one generation for an occupied slot. The global protected-effect path rechecks the reviewed state, preserves originals or absence, records intent, and verifies readback. Failed preparation records its staging path for diagnosis. Successful publication removes only empty preparation directories.

The first run found a test passing a row from a separately rediscovered profile object. That fixture was corrected to use the same selected profile as its row. The accepted run above passed. No game or native UI automation was performed and no new portable candidate was published.

## Compact Data directory

Inspection of the installed Data tree found the Application layer, four unused empty working directories, and an empty initialisation stage. The source now puts program files directly in Data, uses Data/Store for persistent records, creates optional areas when first needed, and retires an initial-stage directory only after completed initialisation and an empty-directory check.

The build passed with zero warnings or errors (artifacts/logs/20261214T170253187Z-ddfe7065). All 75 tests passed with the frozen fixtures enabled (artifacts/logs/20261214T170423066Z-4b0802e7). Tests cover fresh compact stores with no empty subdirectories, legacy store compatibility, correct INI placement, export creating its originals directory, protected operations creating backup paths, and initialisation recovery with explicitly reconstructed incomplete state.

A disposable migration preserved identity, preferences, INI bytes, all stored record hashes and populated backup/operation directories. It left no empty folders. A locked root EXE forced an update failure, and rollback restored the previous program and usable store. Test evidence is under artifacts/deployment-backups/daca80b3a06f4aa79568445f633b0b88 and 34cf0fa52bc74ef69c3c294350a636c8.

The final flat layout was published as 20261214T170701645Z-938ae1bc. The tested updater then applied it to the explicitly requested 6edit-1.0 installation without another compilation. All 22 stored files and 6edit.ini matched their pre-migration digests. All installed program files matched the publication manifest. The original program is archived under artifacts/deployment-backups/df9098f1f29240edb8ce5437fd9e16ea. The real migrated store reopened at Data/Store with its original identity and theme.

A temporary headless child confirmed the published root launcher resolves its managed entry point and child executable directly in Data from another working directory. The installed Data tree contains Assets, Notices and Store as its direct subdirectories and has zero empty directories. Native WinUI and in-game automation were not used.
